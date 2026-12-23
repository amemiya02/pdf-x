using System.Security.Cryptography;
using System.Text;
using PdfX.Core.Engine;
using PdfX.Core.Interop;
using PdfX.Core.Printing;
using PdfX.Core.Search;
using PdfX.Core.SmartJump;
using PdfX.Core.Text;

namespace PdfX.Core;

/// <summary>
/// An open PDF. All PDFium work is marshalled to the single process-wide PDFium owner thread;
/// every member here is safe to call from the UI thread and never blocks it.
/// Instances are reference counted so tabs, split panes and portals can share one.
/// </summary>
public sealed partial class PdfDocument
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
    private Task<IReadOnlyList<string>?>? _pageLabels;
    private string? _password;
    private (long Length, DateTime WriteTimeUtc) _stamp;       // of what the path leads to
    private (long Length, DateTime WriteTimeUtc) _openedStamp; // of the open file, which a path need not lead to for ever
    private PdfSize[] _sizes = [];
    private IReadOnlyList<PdfSize> _sizesView = [];
    private DocumentText _text = null!; // from the moment it is open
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
    /// <summary>
    /// Stable id for sidecar data, taken from the content alone: it survives moving, copying or
    /// re-syncing the file and changes when the document itself does.
    /// </summary>
    public string DocumentId { get; private set; } = string.Empty;
    /// <summary>The id versions before 0.2 gave this file (path + length + last write time), to find their notes.</summary>
    public string LegacyDocumentId { get; private set; } = string.Empty;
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

    public Task<IReadOnlyList<OutlineNode>> GetOutlineAsync(CancellationToken ct = default) =>
        OnceAsync(() => _outline, native => native.ReadOutline(), outline => _outline = outline, MetadataPriority, ct);

    /// <summary>
    /// The document's own page names ("iv", "A-3"), one per page, or null when they are simply 1, 2, 3….
    /// </summary>
    public Task<IReadOnlyList<string>?> GetPageLabelsAsync()
    {
        lock (_indexGate)
            return _pageLabels is null or { IsFaulted: true } ? _pageLabels = ReadPageLabelsAsync() : _pageLabels;
    }

    private async Task<IReadOnlyList<string>?> ReadPageLabelsAsync()
    {
        const int Batch = 256; // a few ms, so that pages on screen never wait for a long list
        var labels = new string[PageCount];
        bool custom = false;
        for (int first = 0; first < labels.Length; first += Batch)
        {
            int from = first, count = Math.Min(Batch, labels.Length - first);
            custom |= await RunAsync(native => native.ReadPageLabels(labels, from, count), (int)RenderPriority.Secondary, CancellationToken.None).ConfigureAwait(false);
        }
        return custom ? labels : null;
    }

    public Task<DocumentProperties> GetPropertiesAsync(CancellationToken ct = default) =>
        RunAsync(native => native.ReadProperties(), MetadataPriority, ct);

    /// <summary>
    /// Finds passages of an earlier revision in this one. The result has one entry per anchor, null
    /// where the passage is gone.
    /// </summary>
    public Task<IReadOnlyList<TextLocation?>> LocateAsync(IReadOnlyList<TextAnchor> anchors, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        return Task.Run(() => AnchorFinder.LocateAsync(this, anchors, ct), ct);
    }

    /// <summary>True when <paramref name="path"/> leads to this document's file, however it is written, and the file exists. Touches the disk.</summary>
    public bool IsFile(string path) => File.Exists(path) && FileIdentity.AreSame(path, FilePath);

    /// <summary>True when the file on disk is no longer the one that was opened. Touches the disk.</summary>
    public bool HasChangedOnDisk()
    {
        try
        {
            return ReadStamp(FilePath) is { } now && now != _stamp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Length and time of the file a path leads to, through a symbolic link if need be. Null when there is none.</summary>
    private static (long Length, DateTime WriteTimeUtc)? ReadStamp(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is FileInfo target)
            info = target;
        return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
    }

    /// <summary>
    /// Opens the file again as it is now, with the same password, and returns the new instance with one
    /// reference for the caller. This instance keeps working until its own holders release it. Throws
    /// <see cref="PdfLoadException"/>, changing nothing, while the file is not a readable PDF.
    /// </summary>
    public async Task<PdfDocument> ReopenAsync()
    {
        var fresh = new PdfDocument(FilePath) { _refs = 1 };
        fresh._opened = fresh.LoadAsync(_password);
        await fresh._opened.ConfigureAwait(false);
        lock (RegistryGate)
            Registry[FilePath] = fresh; // from here on, opening the path gives the new revision
        return fresh;
    }

    /// <summary>
    /// Writes a copy of the file with everything filled in, optionally with highlights as standard
    /// annotations other readers show and can edit. Without either the copy is byte for byte the
    /// original. It is made from the open file, so it also works after the original was moved, deleted or replaced. Throws
    /// <see cref="PdfFileChangedException"/> when the original was rewritten in place.
    /// </summary>
    public async Task SaveCopyAsync(string destination, IReadOnlyList<HighlightAnnotation> highlights, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(highlights);
        string target = Path.GetFullPath(destination);
        // Written beside the target and moved into place, so a failure never leaves half a PDF there.
        string temporary = target + $".{Guid.NewGuid():N}.tmp";
        int entered = 0;
        AddRef();
        try
        {
            if (await Task.Run(() => IsFile(target), CancellationToken.None).ConfigureAwait(false))
                throw new IOException("A copy cannot replace the file it is made from.");
            if (highlights.Count == 0 && await OnPdfiumAsync(() => _entries.Count).ConfigureAwait(false) == 0)
            {
                using var source = await OnPdfiumAsync(() => { EnsureUnchanged(); return new FileSource(Native.Source); }).ConfigureAwait(false);
                await Task.Run(() =>
                {
                    using var copy = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0);
                    source.CopyTo(copy, ct);
                }, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await OnPdfiumAsync(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    entered = _entered;
                    using var native = OpenPrivate();
                    using var copy = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                    return native.Read(n =>
                    {
                        n.AddHighlights(highlights, ct);
                        n.Save(copy, ct);
                        return true;
                    });
                }).ConfigureAwait(false);
            }
            await OnPdfiumAsync(() => { EnsureUnchanged(); return true; }).ConfigureAwait(false); // while it was being read, too
            ct.ThrowIfCancellationRequested();
            await Task.Run(() => File.Move(temporary, target, overwrite: true), CancellationToken.None).ConfigureAwait(false);
            _saved = entered;
        }
        catch
        {
            try { File.Delete(temporary); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        finally { Release(); }

        // Not cancellable from outside: the caller would go on while PDFium still writes the file.
        static Task<T> OnPdfiumAsync<T>(Func<T> work) =>
            PdfiumRequest<T>.Run(work, (int)RenderPriority.Secondary, lifo: false, CancellationToken.None, CancellationToken.None);
    }

    /// <summary>
    /// Prints pages of the file. <paramref name="progress"/> receives the number of pages sent so far;
    /// cancelling withdraws the whole job. Closing the document does not interrupt it. Throws
    /// <see cref="PdfFileChangedException"/> when the file was rewritten in place, before or meanwhile.
    /// </summary>
    public async Task PrintAsync(PrintJob job, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        foreach (int page in job.Pages)
            if (page != PrintJob.BlankPage) ValidatePage(page);
        AddRef();
        try { await Printer.RunAsync(OpenPrivate, EnsureUnchanged, job, progress, ct).ConfigureAwait(false); }
        finally { Release(); }
    }

    /// <summary>A second instance to change and throw away, filled in like this one. PDFium thread only.</summary>
    private NativeDocument OpenPrivate()
    {
        EnsureUnchanged();
        var native = Native.OpenAgain(_password);
        try
        {
            native.Read(n =>
            {
                FillIn(n);
                return true;
            });
            return native;
        }
        catch
        {
            native.Dispose();
            throw;
        }
    }

    /// <summary>Fills in what has been filled in here.</summary>
    private void FillIn(NativeDocument other)
    {
        foreach (var entry in _entries) other.Fill(entry);
    }

    private void EnsureUnchanged()
    {
        var native = _native ?? throw new ObjectDisposedException(nameof(PdfDocument));
        try
        {
            if (native.Source.Stamp != _openedStamp)
                throw new PdfFileChangedException();
        }
        catch (IOException) { native.GiveUp(); } // the handle has not outlived a drive that was gone; it is opened anew
    }

    /// <summary>Text layer with the place of every character, cached for the pages used last.</summary>
    public Task<PageText> GetPageTextAsync(int pageIndex, CancellationToken ct = default) =>
        GetPageTextAsync(pageIndex, RenderPriority.Visible, cache: true, ct);

    /// <param name="cache">False for one of many pages, so that those being looked at stay in the cache.</param>
    internal Task<PageText> GetPageTextAsync(int pageIndex, RenderPriority priority, bool cache, CancellationToken ct)
    {
        ValidatePage(pageIndex);
        return OnceAsync(() => _texts.TryGet(pageIndex, out var known) ? known : null, native => native.ExtractText(pageIndex), text =>
        {
            if (cache)
                _texts.Add(pageIndex, text);
            _text.Add(new PageProse(pageIndex, text.Text, text.Lines));
        }, (int)priority, ct);
    }

    /// <summary>The text of the whole document, for what goes through all of it.</summary>
    internal DocumentText Text => _text;

    /// <summary>Reads a page for <see cref="Text"/>, leaving alone the cache of the pages being looked at.</summary>
    internal Task<PageProse> ReadProseAsync(int pageIndex, int priority, CancellationToken ct) =>
        OnceAsync(() => _text.TryGet(pageIndex), native => native.ExtractProse(pageIndex), _text.Add, priority, ct);

    /// <summary>True once every page has been read, by a search for example, and none has any text: a scan.</summary>
    public bool IsKnownToHaveNoText => _text.IsKnownToBeEmpty;

    /// <summary>Link annotations of a page (internal destinations and URIs), cached.</summary>
    public Task<IReadOnlyList<PageLink>> GetLinksAsync(int pageIndex, CancellationToken ct = default)
    {
        ValidatePage(pageIndex);
        return OnceAsync(() => _links.TryGet(pageIndex, out var known) ? known : null, native => native.ReadLinks(pageIndex),
            links => _links.Add(pageIndex, links), MetadataPriority, ct);
    }

    /// <summary>The place on its page a link or an outline entry leads to; just the page if that cannot be loaded.</summary>
    public async Task<PdfDestination> ResolveAsync(PageTarget target, CancellationToken ct = default)
    {
        ValidatePage(target.PageIndex);
        if (target is { UserX: null, UserY: null })
            return new PdfDestination(target.PageIndex, Zoom: target.Zoom);
        try { return await RunAsync(native => native.Resolve(target), (int)RenderPriority.Urgent, ct).ConfigureAwait(false); }
        catch (PdfLoadException) { return new PdfDestination(target.PageIndex); }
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

        return PdfiumRequest<RenderedTile?>.Run(() => Native.Read(native => native.Render(request)), (int)priority, lifo: true,
            ct, _lifetime.Token, defaultOnCancel: true);
    }

    /// <summary>
    /// Streams matches in page order beginning at <paramref name="startPage"/> and wrapping around.
    /// Throws <see cref="ArgumentException"/> for an invalid regex before yielding anything, and
    /// <see cref="PdfSearchIncompleteException"/> after everything else when pages could not be read.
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
    public async Task<IReadOnlyList<ReferenceTarget>> FindReferencesAsync(int pageIndex, CancellationToken ct = default) =>
        (await FindReferencesSoFarAsync(pageIndex, ct).ConfigureAwait(false)).Found;

    /// <summary>The same, and whether that is all: with pages out of reach there may be more to be found later.</summary>
    internal Task<(IReadOnlyList<ReferenceTarget> Found, bool IsAll)> FindReferencesSoFarAsync(int pageIndex, CancellationToken ct = default)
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
        _fields.Clear();
    }

    /// <summary>Lazily built, per-document index of Smart Jump targets.</summary>
    internal Task<ReferenceIndex> GetReferenceIndexAsync()
    {
        lock (_indexGate)
        {
            if (_referenceIndex is { IsCompletedSuccessfully: true, Result.IncompleteSince: { } since } && Environment.TickCount64 - since >= ReferencesAgainAfter)
            {
                _referenceIndex = null;
                ReferencesAgainAfter = Math.Min(ReferencesAgainAfter * 2, 600_000);
            }
            if (_referenceIndex is null or { IsFaulted: true })
                _referenceIndex = ReferenceIndex.BuildAsync(this, _lifetime.Token);
            return _referenceIndex;
        }
    }

    /// <summary>Milliseconds until an index with pages missing is built again. Longer each time: a bad spot on a disk may be there for good, and takes long to fail.</summary>
    internal int ReferencesAgainAfter { get; set; } = 5_000;

    /// <summary>
    /// What everything is asked of. After a failed read that is another instance: the one before may have kept what it
    /// made of the missing part, and must not answer any more.
    /// </summary>
    /// <exception cref="PdfLoadException">The file is still out of reach.</exception>
    private NativeDocument Native
    {
        get
        {
            var native = _native ?? throw new ObjectDisposedException(nameof(PdfDocument));
            if (!native.IsSpoilt)
                return native;
            long begun = Environment.TickCount64;
            // By its name first: an open handle does not outlive a drive that was gone. By the handle if there is another
            // version under its name by now, or none.
            if (begun >= _reopenAt && (Reopen(() => NativeDocument.Open(FilePath, _password)) ?? Reopen(() => native.OpenAgain(_password))) is { } fresh)
            {
                native.Dispose();
                return _native = fresh;
            }
            // A share that is gone may take many seconds to say so, and all documents wait on this thread.
            long now = Environment.TickCount64, took = now - begun;
            if (took > SlowAttempt) _reopenAt = now + Math.Min(10 * took, 30_000);
            throw new PdfLoadException("The file cannot be read at the moment.");
        }
    }

    private long _reopenAt; // Environment.TickCount64

    /// <summary>Milliseconds. After an attempt that fails and took longer there is a pause before the next.</summary>
    internal static int SlowAttempt { get; set; } = 250;

    /// <summary>The same version of the file with the same entries, or null if this way does not lead to it.</summary>
    private NativeDocument? Reopen(Func<NativeDocument> open)
    {
        IReadOnlyCollection<int> without = [];
        long begun = Environment.TickCount64;
        while (true)
        {
            int known = without.Count;
            NativeDocument? fresh = null;
            try
            {
                fresh = open();
                if (fresh.Source.Stamp == _openedStamp)
                {
                    fresh.LeaveOut(without);
                    foreach (int page in _entries.Select(e => e.PageIndex).Distinct())
                        fresh.Read(n => n.ReadFormFields(page));
                    FillIn(fresh);
                    if (!fresh.IsSpoilt)
                        return fresh;
                    // Another page that shows a field may have a bad spot for good. That is not to cost all the others.
                    // Pages that share something bad come up one by one. If each takes long, do without any of them for now.
                    without = Environment.TickCount64 - begun > SlowAttempt ? [.. fresh.LeftOut.Union(fresh.Lent)] : fresh.LeftOut;
                }
            }
            catch (Exception ex) when (ex is PdfLoadException or IOException or UnauthorizedAccessException) { }
            fresh?.Dispose();
            if (without.Count == known)
                return null; // it is not for want of such a page
        }
    }

    private Task<T> RunAsync<T>(Func<NativeDocument, T> work, int priority, CancellationToken ct) =>
        PdfiumRequest<T>.Run(() => Native.Read(work), priority, lifo: false, ct, _lifetime.Token);

    /// <summary>Reads something that is kept from then on. A request before this one may have read it by the time it is its turn.</summary>
    private Task<T> OnceAsync<T>(Func<T?> known, Func<NativeDocument, T> read, Action<T> keep, int priority, CancellationToken ct) where T : class
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<T>(ct);
        if (known() is { } there)
            return Task.FromResult(there);
        return PdfiumRequest<T>.Run(() =>
        {
            if (known() is { } meanwhile)
                return meanwhile;
            T result = Native.Read(read);
            keep(result);
            return result;
        }, priority, lifo: false, ct, _lifetime.Token);
    }

    private void ValidatePage(int pageIndex) =>
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)pageIndex, (uint)PageCount, nameof(pageIndex));

    private async Task<PdfDocument> LoadAsync(string? password)
    {
        try
        {
            await PdfiumRequest<bool>.Run(() =>
            {
                // Taken before opening: if the file changes in between, the stamp is out of date and
                // the change is noticed, rather than the other way round.
                _stamp = ReadStamp(FilePath) ?? default;
                var native = NativeDocument.Open(FilePath, password);
                try
                {
                    _openedStamp = native.Source.Stamp;
                    _password = password;
                    IsPasswordProtected = !string.IsNullOrEmpty(password);
                    (_sizes, Title, Author) = native.Read(n => (n.ReadPageSizes(), n.GetMetaText("Title"), n.GetMetaText("Author")));
                    LegacyDocumentId = ComputeLegacyId(FilePath, native.FileLength, _stamp.WriteTimeUtc.Ticks);
                    try { DocumentId = native.Source.ComputeContentId(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DocumentId = LegacyDocumentId; } // partly locked, still readable
                    _native = native;
                }
                catch
                {
                    native.Dispose();
                    throw;
                }
                return true;
            }, PdfiumThread.ControlPriority, lifo: false, CancellationToken.None, CancellationToken.None).ConfigureAwait(false);
            _sizesView = Array.AsReadOnly(_sizes);
            _text = new DocumentText(this);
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

    private static string ComputeLegacyId(string path, long length, long lastWriteTicks)
    {
        string key = $"{path.ToLowerInvariant()}|{length}|{lastWriteTicks}";
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(key), hash);
        return Convert.ToHexStringLower(hash[..16]);
    }
}
