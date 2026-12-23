using PdfX.Core.Text;

namespace PdfX.Core.SmartJump;

/// <summary>
/// Per-document map from (kind, number) to every place that number is defined. Built once, page
/// by page: extraction is queued on the PDFium thread behind visible work, matching runs on the
/// thread pool. Immutable once built.
/// </summary>
internal sealed class ReferenceIndex
{
    /// <summary>Indexing cost is bounded for huge documents; targets beyond this are not found.</summary>
    private const int MaxPages = 3000;
    private const int MaxSitesPerKey = 64;
    /// <summary>With so many pages out of reach one after the other it is the whole file, not a bad spot in it.</summary>
    private const int MaxUnread = 8;

    private readonly Dictionary<(ReferenceKind, string), List<DefinitionSite>> _sites = new();

    /// <summary>When it was built (<see cref="Environment.TickCount64"/>), if pages are missing that were out of reach then.</summary>
    public long? IncompleteSince { get; private set; }

    public IReadOnlyList<DefinitionSite> Lookup(ReferenceKind kind, string key) =>
        _sites.TryGetValue((kind, key), out var list) ? list : [];

    public static Task<ReferenceIndex> BuildAsync(PdfDocument document, CancellationToken lifetime) =>
        Task.Run(async () =>
        {
            var index = new ReferenceIndex();
            bool inReferences = false;
            int unread = 0;
            int pages = Math.Min(document.PageCount, MaxPages);
            for (int page = 0; page < pages; page++)
            {
                // Continuations resume on the thread pool, so matching never occupies the PDFium thread.
                PageProse text;
                try
                {
                    text = await document.Text.GetAsync(page, RenderPriority.Secondary, lifetime).ConfigureAwait(false);
                    unread = 0;
                }
                catch (PdfLoadException ex) when (ex.Problem == PdfLoadProblem.Unreadable && ++unread < Math.Min(MaxUnread, pages))
                {
                    index.IncompleteSince = Environment.TickCount64;
                    continue;
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or PdfLoadException { Problem: PdfLoadProblem.Unreadable }))
                {
                    continue; // one damaged page must not disable Smart Jump for the whole document
                }
                inReferences = ReferencePatterns.CollectDefinitions(text, inReferences, index.Add);
            }
            return index;
        }, lifetime);

    private void Add(ReferenceKind kind, string key, DefinitionSite site)
    {
        if (!_sites.TryGetValue((kind, key), out var list))
            _sites[(kind, key)] = list = [];
        if (list.Count < MaxSitesPerKey)
            list.Add(site);
    }
}
