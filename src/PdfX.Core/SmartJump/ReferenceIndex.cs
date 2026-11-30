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

    private readonly Dictionary<(ReferenceKind, string), List<DefinitionSite>> _sites = new();

    public IReadOnlyList<DefinitionSite> Lookup(ReferenceKind kind, string key) =>
        _sites.TryGetValue((kind, key), out var list) ? list : [];

    public static Task<ReferenceIndex> BuildAsync(PdfDocument document, CancellationToken lifetime) =>
        Task.Run(async () =>
        {
            var index = new ReferenceIndex();
            bool inReferences = false;
            int pages = Math.Min(document.PageCount, MaxPages);
            for (int page = 0; page < pages; page++)
            {
                // Continuations resume on the thread pool, so matching never occupies the PDFium thread.
                PageText text;
                try
                {
                    text = await document.GetPageTextAsync(page, (int)RenderPriority.Secondary, cache: false, lifetime)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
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
