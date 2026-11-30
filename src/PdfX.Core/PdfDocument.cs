using System.Security.Cryptography;
using System.Text;
using PdfX.Core.Engine;
using PdfX.Core.Search;
using PdfX.Core.SmartJump;

namespace PdfX.Core;

/// <summary>
/// An open PDF. All PDFium work is marshalled to the single process-wide PDFium owner thread;
/// every member here is safe to call from the UI thread and never blocks it.
/// Instances are reference counted so tabs, split panes and portals can share one.
/// </summary>
public sealed class PdfDocument
{
    private const int TextCacheSize = 32;
    private const int LinkCacheSize = 128;
    private const int MaxTileSide = 16_384;
    /// <summary>Metadata, text and links run just behind visible tiles and ahead of prefetch.</summary>
    private const int MetadataPriority = (int)RenderPriority.Visible;

    private static readonly Lock RegistryGate = new();
    private static readonly Dictionary<string, PdfDocument> Registry = new(StringComparer.OrdinalIgnoreCase);

    private readonly CancellationTokenSource _lifetime = new();
    private readonly LruCache<int, PageText> _texts = new(TextCacheSize);
    private readonly LruCache<int, IReadOnlyList<PageLink>> _links = new(LinkCacheSize);
    private readonly Lock _indexGate = new();
    private Task<PdfDocument> _opened = null!;
    private Task<ReferenceIndex>? _referenceIndex;
    private NativeDocument? _native; // PDFium thread only
    private volatile IReadOnlyList<OutlineNode>? _outline;
    private PdfSize[] _sizes = [];
    private IReadOnlyList<PdfSize> _sizesView = [];
    private int _refs; // guarded by RegistryGate

    private PdfDocument(string path)
    {
        FilePath = path;
        FileName = Path.GetFileName(path);
    }

    /// <summary>
    /// Opens (or returns the already-open shared instance of) a file and adds a reference.
    /// Throws <see cref="PdfPasswordRequiredException"/> or <see cref="PdfLoadException"/>.
    /// </summary>
    public static Task<PdfDocument> OpenAsync(string path, string? password = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);

        PdfDocument document;
        lock (RegistryGate)
        {
            if (!Registry.TryGetValue(fullPath, out document!))
            {
                document = new PdfDocument(fullPath);
                Registry[fullPath] = document;
                document._opened = document.LoadAsync(password);
            }
            document._refs++;
        }
        return document.WaitOpenedAsync(ct);
    }

    public string FilePath { get; }
    public string FileName { get; }
    /// <summary>Stable id for sidecar data: hash of normalized path + length + last write time.</summary>
    public string DocumentId { get; private set; } = string.Empty;
    /// <summary>Metadata title, or null when absent/blank.</summary>
    public string? Title { get; private set; }
    public string? Author { get; private set; }
    /// <summary>
    /// True when a password was supplied to open the file. Callers that persist page content
    /// outside the document (thumbnail caches) must not do so for such a document.
    /// </summary>
    public bool IsPasswordProtected { get; private set; }
    public int PageCount => _sizes.Length;
    /// <summary>Rotation-applied size of every page in points. Available synchronously after open.</summary>
    public IReadOnlyList<PdfSize> PageSizes => _sizesView;

    public Task<IReadOnlyList<OutlineNode>> GetOutlineAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<IReadOnlyList<OutlineNode>>(ct);
        if (_outline is { } cached)
            return Task.FromResult(cached);
        return RunAsync(native => _outline ??= native.ReadOutline(), MetadataPriority, ct);
    }

    /// <summary>Text layer, cached in a bounded LRU.</summary>
    public Task<PageText> GetPageTextAsync(int pageIndex, CancellationToken ct = default) =>
        GetPageTextAsync(pageIndex, MetadataPriority, cache: true, ct);

    /// <summary>
    /// <paramref name="cache"/> = false serves cached text but does not insert, so bulk scans
    /// (Smart Jump indexing) do not flush the pages the user is looking at.
    /// </summary>
    internal Task<PageText> GetPageTextAsync(int pageIndex, int priority, bool cache, CancellationToken ct)
    {
        ValidatePage(pageIndex);
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<PageText>(ct);
        if (_texts.TryGet(pageIndex, out var cached))
            return Task.FromResult(cached);
        return RunAsync(native =>
        {
            if (_texts.TryGet(pageIndex, out var text))
                return text;
            text = native.ExtractText(pageIndex);
            if (cache)
                _texts.Add(pageIndex, text);
            return text;
        }, priority, ct);
    }

    /// <summary>Link annotations of a page (internal destinations and URIs), cached.</summary>
    public Task<IReadOnlyList<PageLink>> GetLinksAsync(int pageIndex, CancellationToken ct = default)
    {
        ValidatePage(pageIndex);
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<IReadOnlyList<PageLink>>(ct);
        if (_links.TryGet(pageIndex, out var cached))
            return Task.FromResult(cached);
        return RunAsync(native =>
        {
            if (!_links.TryGet(pageIndex, out var links))
            {
                links = native.ReadLinks(pageIndex);
                _links.Add(pageIndex, links);
            }
            return links;
        }, MetadataPriority, ct);
    }

    /// <summary>
    /// Rasterizes one tile. Returns null when the token was cancelled before work began.
    /// The caller owns and must dispose the result.
    /// </summary>
    public Task<RenderedTile?> RenderAsync(TileRequest request, RenderPriority priority, CancellationToken ct = default)
    {
        ValidatePage(request.PageIndex);
        if (request.Width <= 0 || request.Height <= 0 || request.Width > MaxTileSide || request.Height > MaxTileSide
            || (long)request.Width * request.Height * 4 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(request), "Tile size is out of range.");
        if (!float.IsFinite(request.Scale) || request.Scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(request), "Scale must be positive.");

        return PdfiumRequest<RenderedTile?>.Run(() => Native.Render(request), (int)priority, lifo: true,
            ct, _lifetime.Token, defaultOnCancel: true);
    }

    /// <summary>
    /// Streams matches in page order beginning at <paramref name="startPage"/> and wrapping around.
    /// Throws <see cref="ArgumentException"/> for an invalid regex before yielding anything.
    /// </summary>
    public IAsyncEnumerable<SearchHit> SearchAsync(SearchQuery query, int startPage = 0, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var matcher = TextMatcher.Create(query); // validates eagerly
        return TextSearch.RunAsync(this, matcher, startPage, ct);
    }

    /// <summary>
    /// Smart Jump. Finds textual references on a page ("Fig. 2", "Table 3", "Eq. (4)", "[12]",
    /// "Section 3.1") that are not covered by a real PDF link and resolves each to its target.
    /// </summary>
    public Task<IReadOnlyList<ReferenceTarget>> FindReferencesAsync(int pageIndex, CancellationToken ct = default)
    {
        ValidatePage(pageIndex);
        return ReferenceResolver.FindAsync(this, pageIndex, ct);
    }

    /// <summary>Adds a reference for another holder of this same instance.</summary>
    public PdfDocument AddRef()
    {
        lock (RegistryGate)
        {
            ObjectDisposedException.ThrowIf(_refs <= 0, this);
            _refs++;
        }
        return this;
    }

    /// <summary>Drops one reference; the file closes on the PDFium thread when the last one goes.</summary>
    public void Release()
    {
        lock (RegistryGate)
        {
            if (_refs <= 0 || --_refs > 0)
                return;
            if (Registry.TryGetValue(FilePath, out var registered) && registered == this)
                Registry.Remove(FilePath);
        }

        // Cancelling the lifetime completes every queued request for this document at once; the
        // owner thread then skips their stale entries, so the close below runs after them.
        _lifetime.Cancel();
        _ = PdfiumRequest<bool>.Run(() =>
        {
            _native?.Dispose();
            _native = null;
            return true;
        }, PdfiumThread.ControlPriority, lifo: false, CancellationToken.None, CancellationToken.None);
        _texts.Clear();
        _links.Clear();
    }

    /// <summary>Lazily built, per-document index of Smart Jump targets.</summary>
    internal Task<ReferenceIndex> GetReferenceIndexAsync()
    {
        lock (_indexGate)
        {
            if (_referenceIndex is null || _referenceIndex.IsFaulted)
                _referenceIndex = ReferenceIndex.BuildAsync(this, _lifetime.Token);
            return _referenceIndex;
        }
    }

    private NativeDocument Native => _native ?? throw new ObjectDisposedException(nameof(PdfDocument));

    private Task<T> RunAsync<T>(Func<NativeDocument, T> work, int priority, CancellationToken ct) =>
        PdfiumRequest<T>.Run(() => work(Native), priority, lifo: false, ct, _lifetime.Token);

    private void ValidatePage(int pageIndex) =>
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)pageIndex, (uint)PageCount, nameof(pageIndex));

    private async Task<PdfDocument> LoadAsync(string? password)
    {
        try
        {
            await PdfiumRequest<bool>.Run(() =>
            {
                var native = NativeDocument.Open(FilePath, password);
                _native = native;
                IsPasswordProtected = !string.IsNullOrEmpty(password);
                _sizes = native.ReadPageSizes();
                Title = native.GetMetaText("Title");
                Author = native.GetMetaText("Author");
                DocumentId = ComputeDocumentId(FilePath, native.FileLength, File.GetLastWriteTimeUtc(FilePath).Ticks);
                return true;
            }, PdfiumThread.ControlPriority, lifo: false, CancellationToken.None, CancellationToken.None).ConfigureAwait(false);
            _sizesView = Array.AsReadOnly(_sizes);
            return this;
        }
        catch (Exception ex)
        {
            lock (RegistryGate)
            {
                if (Registry.TryGetValue(FilePath, out var registered) && registered == this)
                    Registry.Remove(FilePath);
                _refs = 0;
            }
            if (ex is PdfLoadException)
                throw;
            throw new PdfLoadException($"The document could not be opened: {ex.Message}", ex);
        }
    }

    private async Task<PdfDocument> WaitOpenedAsync(CancellationToken ct)
    {
        try
        {
            return await _opened.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The load continues for other holders; drop this caller's reference once it settles.
            _ = _opened.ContinueWith(static (_, state) => ((PdfDocument)state!).Release(), this,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private static string ComputeDocumentId(string path, long length, long lastWriteTicks)
    {
        string key = $"{path.ToLowerInvariant()}|{length}|{lastWriteTicks}";
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(key), hash);
        return Convert.ToHexStringLower(hash[..16]);
    }
}
