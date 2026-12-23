namespace PdfX.Core.SmartJump;

internal static class ReferenceResolver
{
    /// <summary>Lands the target line a little below the top of the viewport.</summary>
    private const float DestinationMargin = 12f;

    public static async Task<(IReadOnlyList<ReferenceTarget> Found, bool IsAll)> FindAsync(PdfDocument document, int pageIndex, CancellationToken ct)
    {
        Task<PageText> textTask = document.GetPageTextAsync(pageIndex, ct);
        Task<IReadOnlyList<PageLink>> linksTask = document.GetLinksAsync(pageIndex, ct);
        PageText text = await textTask.ConfigureAwait(false);
        IReadOnlyList<PageLink> links = await linksTask.ConfigureAwait(false);
        if (text.IsEmpty)
            return ([], true);

        List<Mention> mentions = await Task.Run(() => ReferencePatterns.FindMentions(text.Text), ct).ConfigureAwait(false);
        if (mentions.Count == 0)
            return ([], true);

        ReferenceIndex index = await document.GetReferenceIndexAsync().WaitAsync(ct).ConfigureAwait(false);

        var results = new List<ReferenceTarget>();
        foreach (var mention in mentions)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<PdfRect> rects = text.GetRangeRects(mention.Start, mention.Length);
            if (rects.Count == 0)
                continue;
            PdfRect source = rects[0];
            var centre = new PdfPoint(source.X + source.Width / 2, source.Y + source.Height / 2);
            if (links.Any(l => l.Bounds.Contains(centre)))
                continue; // the author already linked it

            if (Resolve(index, mention, pageIndex) is { } resolved)
            {
                var (site, confidence) = resolved;
                var destination = new PdfDestination(site.PageIndex, null, MathF.Max(0, site.Bounds.Y - DestinationMargin));
                results.Add(new ReferenceTarget(mention.Label, mention.Kind, source, destination, site.Bounds, confidence));
            }
        }
        return (results, index.IncompleteSince is null);
    }

    private static (DefinitionSite Site, float Confidence)? Resolve(ReferenceIndex index, Mention mention, int sourcePage)
    {
        bool OnOwnLine(DefinitionSite s) =>
            s.PageIndex == sourcePage && mention.Start >= s.LineStart && mention.Start < s.LineStart + s.LineLength;

        var sites = index.Lookup(mention.Kind, mention.Key);
        // A mention on a strong definition line is the caption/heading itself, not a reference.
        // A weak one ("Figure 2 shows…" at a line start) is body text that still deserves a target.
        if (sites.Any(s => s.Strong && OnOwnLine(s)))
            return null;
        var candidates = sites.Where(s => !OnOwnLine(s)).ToList();
        // With pages missing, a weak one may only be left because the caption is on one of them.
        if (index.IncompleteSince is not null || candidates.Any(s => s.Strong))
            candidates.RemoveAll(s => !s.Strong);
        if (candidates.Count == 0)
            return null;

        DefinitionSite best = mention.Kind == ReferenceKind.Citation
            // Bibliographies sit at the end; an earlier "[3]" line is more likely a quoted list.
            ? candidates.MaxBy(s => (s.PageIndex, s.Bounds.Y))
            // Figures and tables usually float after their first mention, so prefer later pages on ties.
            : candidates.OrderBy(s => Math.Abs(s.PageIndex - sourcePage))
                .ThenBy(s => s.PageIndex < sourcePage ? 1 : 0)
                .ThenBy(s => s.Bounds.Y)
                .First();

        float confidence = (best.Strong ? 0.9f : 0.6f) * candidates.Count switch
        {
            1 => 1f,
            2 => 0.75f,
            _ => 0.6f,
        };
        return (best, confidence);
    }
}
