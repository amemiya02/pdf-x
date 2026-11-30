namespace PdfX.Workspace.Commands;

/// <summary>A ranked palette entry.</summary>
/// <typeparam name="T">Item type.</typeparam>
/// <param name="Item">The item.</param>
/// <param name="Score">Match score (higher first); 0 for an empty query.</param>
/// <param name="TitleMatches">Indices of matched characters in the title (empty when the match came from a keyword).</param>
/// <param name="MatchedKeyword">The keyword that produced the match, or null when the title matched.</param>
public sealed record PaletteMatch<T>(T Item, int Score, IReadOnlyList<int> TitleMatches, string? MatchedKeyword);

/// <summary>Ranks palette items with <see cref="FuzzyMatcher"/>.</summary>
public static class PaletteRanker
{
    /// <summary>Score deducted from keyword (alias) matches so an equally good title match wins.</summary>
    public const int KeywordPenalty = 250;

    /// <summary>
    /// Returns up to <paramref name="take"/> matching items, best first. Ties keep the input order (stable).
    /// An empty query returns the first <paramref name="take"/> items in input order with score 0.
    /// </summary>
    public static IReadOnlyList<PaletteMatch<T>> Rank<T>(string? query, IReadOnlyList<T> items, Func<T, string> title,
        Func<T, IEnumerable<string>?>? keywords, int take)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(title);
        if (take <= 0) return [];

        ReadOnlySpan<char> q = (query ?? "").AsSpan().Trim();
        if (q.IsEmpty)
        {
            var all = new List<PaletteMatch<T>>(Math.Min(take, items.Count));
            for (int i = 0; i < items.Count && all.Count < take; i++)
                all.Add(new PaletteMatch<T>(items[i], 0, [], null));
            return all;
        }

        var scratch = new List<int>();
        var hits = new List<(PaletteMatch<T> Match, int Order)>();
        for (int i = 0; i < items.Count; i++)
        {
            T item = items[i];
            int best = int.MinValue;
            int[]? titleIdx = null;
            string? keyword = null;

            if (FuzzyMatcher.TryMatch(q, title(item) ?? "", out int ts, scratch))
            {
                best = ts;
                titleIdx = scratch.ToArray();
            }
            if (keywords?.Invoke(item) is { } kws)
            {
                foreach (var kw in kws)
                {
                    if (string.IsNullOrEmpty(kw)) continue;
                    if (FuzzyMatcher.TryMatch(q, kw, out int ks, null) && ks - KeywordPenalty > best)
                    {
                        best = ks - KeywordPenalty;
                        keyword = kw;
                        titleIdx = null;
                    }
                }
            }
            if (best != int.MinValue)
                hits.Add((new PaletteMatch<T>(item, best, titleIdx ?? [], keyword), i));
        }

        hits.Sort(static (a, b) => a.Match.Score != b.Match.Score ? b.Match.Score.CompareTo(a.Match.Score) : a.Order.CompareTo(b.Order));
        var result = new List<PaletteMatch<T>>(Math.Min(take, hits.Count));
        for (int i = 0; i < hits.Count && i < take; i++) result.Add(hits[i].Match);
        return result;
    }
}
