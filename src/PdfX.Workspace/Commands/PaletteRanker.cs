namespace PdfX.Workspace.Commands;

/// <summary>Ranks palette items with <see cref="FuzzyMatcher"/>.</summary>
public static class PaletteRanker
{
    /// <summary>Score deducted from keyword (alias) matches so an equally good title match wins.</summary>
    public const int KeywordPenalty = 250;

    /// <summary>
    /// Returns up to <paramref name="take"/> matching items, best first. Ties keep the input order (stable).
    /// An empty query returns the first <paramref name="take"/> items in input order.
    /// </summary>
    /// <param name="query">What was typed.</param>
    /// <param name="items">What to choose from.</param>
    /// <param name="title">The name of an item.</param>
    /// <param name="keywords">Other words an item is found by.</param>
    /// <param name="take">The most to return.</param>
    /// <param name="minimum">
    /// Leaves out weaker matches than this. A few commands may well be found by scattered letters ("fw" → Fit width), but
    /// against hundreds of headings almost any query matches something that way.
    /// </param>
    public static IReadOnlyList<T> Rank<T>(string? query, IReadOnlyList<T> items, Func<T, string> title,
        Func<T, IReadOnlyList<string>>? keywords, int take, int minimum = int.MinValue)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(title);
        if (take <= 0) return [];

        ReadOnlySpan<char> q = (query ?? "").AsSpan().Trim();
        if (q.IsEmpty) return [.. items.Take(take)];

        var hits = new List<(T Item, int Score, int Order)>();
        for (int i = 0; i < items.Count; i++)
        {
            int best = FuzzyMatcher.TryMatch(q, title(items[i]) ?? "", out int score) ? score : int.MinValue;
            if (keywords is not null)
                foreach (string keyword in keywords(items[i]))
                    if (keyword.Length > 0 && FuzzyMatcher.TryMatch(q, keyword, out score)) best = Math.Max(best, score - KeywordPenalty);
            if (best > int.MinValue && best >= minimum) hits.Add((items[i], best, i));
        }
        hits.Sort(static (a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Order.CompareTo(b.Order));
        return [.. hits.Take(take).Select(h => h.Item)];
    }
}
