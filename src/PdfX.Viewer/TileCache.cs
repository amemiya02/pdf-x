using Microsoft.Graphics.Canvas;
using PdfX.Core;

namespace PdfX.Viewer;

/// <summary>
/// Cache key. <see cref="Scale"/> is device pixels per DIP × 1000 for tiles, or
/// <see cref="TileCache.PreviewScale"/> for the low-resolution whole-page preview.
/// </summary>
internal readonly record struct TileKey(PdfDocument Doc, int Page, PageRotation Rotation, int Scale, int X, int Y);

/// <summary>
/// Process-wide LRU of GPU bitmaps shared by every viewport and document, bounded by a byte budget.
/// All bitmaps live on the Win2D shared device; when that device changes everything is dropped.
/// </summary>
internal static class TileCache
{
    public const int PreviewScale = -1;

    private sealed class Entry
    {
        public TileKey Key;
        public CanvasBitmap Bitmap = null!;
        public long Bytes;
    }

    private static readonly Lock Gate = new();
    private static readonly Dictionary<TileKey, LinkedListNode<Entry>> Map = [];
    private static readonly LinkedList<Entry> Lru = new();
    private static readonly Dictionary<PdfDocument, int> ViewerCounts = [];
    private static long _bytes;
    private static CanvasDevice? _device;

    public static long BudgetBytes { get; set; } = 192L * 1024 * 1024;
    public static long UsedBytes { get { lock (Gate) return _bytes; } }
    public static int Count { get { lock (Gate) return Map.Count; } }

    public static CanvasBitmap? TryGet(in TileKey key)
    {
        lock (Gate)
        {
            if (!Map.TryGetValue(key, out var node)) return null;
            if (node != Lru.First) { Lru.Remove(node); Lru.AddFirst(node); }
            return node.Value.Bitmap;
        }
    }

    public static bool Contains(in TileKey key)
    {
        lock (Gate) return Map.ContainsKey(key);
    }

    /// <summary>Adds a bitmap (ownership transfers to the cache). Returns false if it was rejected.</summary>
    public static bool Add(in TileKey key, CanvasBitmap bitmap)
    {
        List<CanvasBitmap>? toDispose = null;
        lock (Gate)
        {
            if (_device != null && !ReferenceEquals(bitmap.Device, _device))
            {
                toDispose = [bitmap];
                goto done;
            }
            _device ??= bitmap.Device;
            var size = bitmap.SizeInPixels;
            long bytes = (long)size.Width * size.Height * 4;
            if (Map.TryGetValue(key, out var existing))
            {
                Lru.Remove(existing);
                Map.Remove(key);
                _bytes -= existing.Value.Bytes;
                (toDispose ??= []).Add(existing.Value.Bitmap);
            }
            var node = Lru.AddFirst(new Entry { Key = key, Bitmap = bitmap, Bytes = bytes });
            Map[key] = node;
            _bytes += bytes;
            while (_bytes > BudgetBytes && Lru.Last is { } last && last != node)
            {
                Lru.RemoveLast();
                Map.Remove(last.Value.Key);
                _bytes -= last.Value.Bytes;
                (toDispose ??= []).Add(last.Value.Bitmap);
            }
        }
    done:
        if (toDispose != null)
            foreach (var b in toDispose) SafeDispose(b);
        return toDispose == null || !toDispose.Contains(bitmap);
    }

    /// <summary>Called when a control gets its (possibly new) device. Drops everything if the device changed.</summary>
    public static void OnDevice(CanvasDevice device)
    {
        if (ReferenceEquals(_device, device)) return;
        Clear();
        lock (Gate) _device = device;
    }

    public static void Clear()
    {
        List<CanvasBitmap> all;
        lock (Gate)
        {
            all = new List<CanvasBitmap>(Map.Count);
            foreach (var e in Lru) all.Add(e.Bitmap);
            Map.Clear(); Lru.Clear(); _bytes = 0; _device = null;
        }
        foreach (var b in all) SafeDispose(b);
    }

    public static void RemoveDocument(PdfDocument doc) => Remove(doc, 0, -1);

    /// <summary>Drops the bitmaps of all other pages of a document, unless another viewer shows it as well.</summary>
    public static void KeepPages(PdfDocument doc, int first, int last)
    {
        lock (Gate) if (ViewerCounts.GetValueOrDefault(doc) > 1) return;
        Remove(doc, first, last);
    }

    private static void Remove(PdfDocument doc, int keepFirst, int keepLast)
    {
        List<CanvasBitmap> gone = [];
        lock (Gate)
        {
            var node = Lru.First;
            while (node != null)
            {
                var next = node.Next;
                if (ReferenceEquals(node.Value.Key.Doc, doc) && (node.Value.Key.Page < keepFirst || node.Value.Key.Page > keepLast))
                {
                    Lru.Remove(node);
                    Map.Remove(node.Value.Key);
                    _bytes -= node.Value.Bytes;
                    gone.Add(node.Value.Bitmap);
                }
                node = next;
            }
        }
        foreach (var b in gone) SafeDispose(b);
    }

    public static void RegisterViewer(PdfDocument doc)
    {
        lock (Gate) ViewerCounts[doc] = ViewerCounts.TryGetValue(doc, out int n) ? n + 1 : 1;
    }

    /// <summary>Unregisters one viewer; drops the document's bitmaps when no viewer shows it any more.</summary>
    public static void UnregisterViewer(PdfDocument doc)
    {
        bool last;
        lock (Gate)
        {
            ViewerCounts.TryGetValue(doc, out int n);
            last = n <= 1;
            if (last) ViewerCounts.Remove(doc); else ViewerCounts[doc] = n - 1;
        }
        if (last) RemoveDocument(doc);
    }

    private static void SafeDispose(CanvasBitmap b)
    {
        try { b.Dispose(); } catch { }
    }
}
