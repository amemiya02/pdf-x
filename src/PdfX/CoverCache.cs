using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PdfX.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PdfX;

/// <summary>A first-page picture of a document, as a PNG on disk.</summary>
internal readonly record struct Cover(string Path, int Width, int Height);

/// <summary>
/// First-page covers for the start page. Rendering one means opening the document, so each is
/// rendered once and kept as a small PNG next to the settings; later launches only decode a file.
/// Files are named <c>{path hash}-{version hash}_{width}x{height}.png</c>: the version covers size,
/// modification time and resolution, so an edited document gets a new cover, and the path hash
/// lets one document's covers be found and deleted.
/// </summary>
internal static class CoverCache
{
    private const int MaxFiles = 48;
    private static readonly SemaphoreSlim Gate = new(1, 1); // one document open at a time is plenty
    private static readonly Lock EpochGate = new();
    private static CancellationTokenSource _epoch = new();

    private static string Folder => Path.Combine(WorkspacePaths.DefaultRoot, "covers");

    /// <summary>Returns the cached cover, rendering it first if needed; null when the document cannot be shown.</summary>
    public static async Task<Cover?> GetAsync(string filePath, int pixelWidth)
    {
        CancellationToken ct;
        lock (EpochGate) ct = _epoch.Token;

        string pathKey, prefix;
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists) return null;
            pathKey = PathKey(info.FullName);
            prefix = $"{pathKey}-{Hash($"{info.Length}|{info.LastWriteTimeUtc.Ticks}|{pixelWidth}", 6)}";
        }
        catch (Exception)
        {
            return null;
        }

        if (Find(prefix) is { } cached) return cached;

        try
        {
            await Gate.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        try
        {
            return Find(prefix) ?? await RenderAsync(filePath, pathKey, prefix, pixelWidth, ct);
        }
        catch (Exception)
        {
            return null; // locked, damaged, protected or cancelled: the tile keeps its placeholder
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Forgets one document's covers (it was removed from the recent list).</summary>
    public static void Remove(string filePath)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var path in Directory.EnumerateFiles(Folder, PathKey(Path.GetFullPath(filePath)) + "-*.png"))
                File.Delete(path);
        }
        catch (Exception)
        {
            // Best effort.
        }
    }

    /// <summary>Forgets every cover (the user cleared the recent list), including any still being rendered.</summary>
    public static void Clear()
    {
        lock (EpochGate)
        {
            _epoch.Cancel();
            _epoch = new CancellationTokenSource();
        }
        try
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        }
        catch (Exception)
        {
            // Best effort: a cover in use is overwritten or pruned later.
        }
    }

    private static string PathKey(string fullPath) => Hash(fullPath.ToUpperInvariant(), 10);

    private static string Hash(string text, int bytes) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, bytes);

    // The pixel size rides in the file name, so a hit never has to decode the image to lay it out.
    private static Cover? Find(string prefix)
    {
        try
        {
            if (!Directory.Exists(Folder)) return null;
            foreach (var path in Directory.EnumerateFiles(Folder, prefix + "_*.png"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                var size = name[(name.LastIndexOf('_') + 1)..].Split('x');
                if (size.Length == 2 && int.TryParse(size[0], out int w) && int.TryParse(size[1], out int h) && w > 0 && h > 0)
                    return new Cover(path, w, h);
            }
        }
        catch (Exception)
        {
            // Fall through to rendering.
        }
        return null;
    }

    private static async Task<Cover?> RenderAsync(string filePath, string pathKey, string prefix, int pixelWidth, CancellationToken ct)
    {
        // No password is offered, so a protected document normally fails to open here. It can
        // still arrive unlocked — the engine shares one instance per file, and the reader may
        // have just opened it in a tab — so the document itself is asked as well. Nothing of a
        // protected document is ever written to disk in the clear.
        var document = await PdfDocument.OpenAsync(filePath, null, ct);
        try
        {
            if (document.IsPasswordProtected || document.PageCount == 0) return null;
            if (document.IsFilledIn) return null; // nor is what the reader has filled in
            var size = document.PageSizes[0];
            float w = size.Width > 0 ? size.Width : 612f, h = size.Height > 0 ? size.Height : 792f;
            float scale = pixelWidth / w;
            // A very tall first page (a receipt, a poster strip) contributes only its top.
            int height = Math.Clamp((int)Math.Ceiling(h * scale - 0.01f), 1, pixelWidth * 2);

            using var tile = await document.RenderAsync(new TileRequest(0, scale, 0, 0, pixelWidth, height), RenderPriority.Thumbnail, ct);
            if (tile is null || document.IsFilledIn) return null;

            int tw = tile.Width, th = tile.Height;
            var pixels = new byte[tw * th * 4];
            for (int y = 0; y < th; y++)
                Marshal.Copy(tile.Pixels + y * tile.Stride, pixels, y * tw * 4, tw * 4);

            return await Task.Run(() => SaveAsync(pathKey, prefix, pixels, tw, th, ct), ct);
        }
        finally
        {
            document.Release();
        }
    }

    private static async Task<Cover?> SaveAsync(string pathKey, string prefix, byte[] pixels, int width, int height, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, $"{prefix}_{width}x{height}.png");
        string temp = path + ".tmp";

        using (var stream = new InMemoryRandomAccessStream())
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
            await encoder.FlushAsync();

            stream.Seek(0);
            using var input = stream.AsStreamForRead();
            await using var output = File.Create(temp);
            await input.CopyToAsync(output, ct);
        }

        // The list may have been cleared while this page was rendering.
        if (ct.IsCancellationRequested)
        {
            File.Delete(temp);
            return null;
        }

        // Covers of earlier versions of this document are stale now.
        foreach (var old in Directory.EnumerateFiles(Folder, pathKey + "-*.png"))
            if (!old.StartsWith(Path.Combine(Folder, prefix + "_"), StringComparison.OrdinalIgnoreCase)) File.Delete(old);

        File.Move(temp, path, overwrite: true);
        Prune();
        return new Cover(path, width, height);
    }

    private static void Prune()
    {
        try
        {
            var files = new DirectoryInfo(Folder).GetFiles("*.png");
            if (files.Length <= MaxFiles) return;
            Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (int i = MaxFiles; i < files.Length; i++) files[i].Delete();
        }
        catch (Exception)
        {
            // Best effort.
        }
    }
}
