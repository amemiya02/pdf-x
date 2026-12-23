using System.Text;

namespace PdfX.Core.Text;

/// <summary>
/// Finds remembered passages again after a document was rebuilt or edited. Text is compared without
/// spaces and hyphens, because those move whenever a paragraph re-flows.
/// </summary>
internal static class AnchorFinder
{
    /// <summary>Pages on either side of the old one that are searched before the whole document.</summary>
    private const int NearbyPages = 8;
    /// <summary>A passage this long (squeezed) is taken to be unique without looking at its surroundings.</summary>
    private const int DistinctiveLength = 40;
    private const int ContextLength = 32;
    private const int StrongContext = 12;
    /// <summary>How much of each end has to survive for an edited passage to be recognised.</summary>
    private const int EndLength = 20;
    private const int PageCache = 40;

    private readonly record struct Squeezed(string Text, int[] Map);
    private readonly record struct Candidate(int PageIndex, int Start, int End, double Score, bool HasContext);

    /// <summary>What to look for, squeezed once and not again for every page.</summary>
    private readonly record struct Key(string Text, string Before, string After)
    {
        public bool IsDistinctive => Text.Length >= DistinctiveLength;
        /// <summary>How many characters around the passage must agree; none if nothing is known about them.</summary>
        public int RequiredContext => Math.Min(StrongContext, Before.Length + After.Length);
    }

    private sealed class Pages(PdfDocument document, CancellationToken ct)
    {
        private readonly Engine.LruCache<int, Squeezed> _cache = new(PageCache);
        private bool _anyRead;
        private PdfLoadException? _damage;

        public async ValueTask<Squeezed> GetAsync(int index)
        {
            if (_cache.TryGet(index, out var cached))
                return cached;
            string text = "";
            try
            {
                text = (await document.Text.GetAsync(index, RenderPriority.Secondary, ct).ConfigureAwait(false)).Text;
                _anyRead = true;
            }
            // One damaged page must not cost the passages on all the others. One out of reach says nothing about them.
            catch (PdfLoadException ex) when (ex.Problem == PdfLoadProblem.Damaged)
            {
                _damage = ex;
            }
            var squeezed = Squeeze(text);
            _cache.Add(index, squeezed);
            return squeezed;
        }

        /// <summary>Not a single page could be read, which does not mean that the passages are gone.</summary>
        public void ThrowIfUnreadable()
        {
            if (!_anyRead && _damage is not null) throw _damage;
        }
    }

    public static async Task<IReadOnlyList<TextLocation?>> LocateAsync(PdfDocument document, IReadOnlyList<TextAnchor> anchors, CancellationToken ct)
    {
        var result = new TextLocation?[anchors.Count];
        if (document.PageCount == 0)
            return result;
        var pages = new Pages(document, ct);
        var best = new Candidate?[anchors.Count];
        var edited = new Candidate?[anchors.Count];
        var keys = anchors.Select(a => new Key(Squeeze(a.Text).Text, Squeeze(a.Before ?? "").Text, Squeeze(a.After ?? "").Text)).ToArray();
        var unsettled = new List<int>();

        // In page order, so neighbouring anchors share the page cache.
        foreach (int i in Enumerable.Range(0, anchors.Count).OrderBy(i => anchors[i].PageIndex))
        {
            ct.ThrowIfCancellationRequested();
            if (keys[i].Text.Length == 0)
                continue;
            foreach (int page in Around(anchors[i].PageIndex, NearbyPages, document.PageCount))
            {
                var key = await pages.GetAsync(page).ConfigureAwait(false);
                best[i] = Better(best[i], FindExact(key, page, keys[i], anchors[i]));
                if (best[i] is null) // looked for now, while the page is at hand; counts only if the passage is nowhere as it was
                    edited[i] ??= FindEdited(key, page, keys[i].Text);
            }
            if (!IsCertain(best[i], keys[i]))
                unsettled.Add(i);
        }

        // Not nearby, or nearby only in different surroundings: one pass over everything. Passages lost earlier
        // join in but do not cause one, or a single lost sentence would mean reading the whole document at every change.
        if (unsettled.Exists(i => !anchors[i].NearbyOnly))
        {
            for (int page = 0; page < document.PageCount; page++)
            {
                ct.ThrowIfCancellationRequested();
                var key = await pages.GetAsync(page).ConfigureAwait(false);
                foreach (int i in unsettled)
                    best[i] = Better(best[i], FindExact(key, page, keys[i], anchors[i]));
            }
        }
        pages.ThrowIfUnreadable();

        for (int i = 0; i < anchors.Count; i++)
        {
            // A common word in other surroundings is a different place, or a different document.
            if ((IsCertain(best[i], keys[i]) ? best[i] : edited[i]) is not { } found)
                continue;
            var squeezed = await pages.GetAsync(found.PageIndex).ConfigureAwait(false);
            var text = await document.GetPageTextAsync(found.PageIndex, RenderPriority.Secondary, cache: false, ct).ConfigureAwait(false);
            int start = squeezed.Map[found.Start], length = squeezed.Map[found.End - 1] + 1 - start;
            result[i] = new TextLocation(found.PageIndex, start, length, text.Text.Substring(start, length), text.GetRangeRects(start, length));
        }
        return result;
    }

    private static bool IsCertain(Candidate? found, Key key) => found is { } c && (c.HasContext || key.IsDistinctive);

    private static Candidate? Better(Candidate? a, Candidate? b) =>
        a is not { } x ? b : b is not { } y ? a : x.HasContext != y.HasContext ? (x.HasContext ? a : b) : x.Score >= y.Score ? a : b;

    private static IEnumerable<int> Around(int centre, int distance, int count)
    {
        centre = Math.Clamp(centre, 0, count - 1);
        yield return centre;
        for (int d = 1; d <= distance; d++)
        {
            if (centre + d < count) yield return centre + d;
            if (centre - d >= 0) yield return centre - d;
        }
    }

    /// <summary>The best occurrence on a page: same surroundings first, then closest to where it was.</summary>
    private static Candidate? FindExact(Squeezed page, int pageIndex, Key key, TextAnchor anchor)
    {
        Candidate? best = null;
        var (text, before, after) = key;
        for (int at = page.Text.IndexOf(text, StringComparison.Ordinal); at >= 0; at = page.Text.IndexOf(text, at + 1, StringComparison.Ordinal))
        {
            int end = at + text.Length, left = 0, right = 0;
            while (left < before.Length && left < at && left < ContextLength && page.Text[at - 1 - left] == before[^(left + 1)])
                left++;
            while (right < after.Length && end + right < page.Text.Length && right < ContextLength && page.Text[end + right] == after[right])
                right++;
            double score = left + right
                - Math.Min(20, Math.Abs(pageIndex - anchor.PageIndex))
                - Math.Min(0.9, Math.Abs(page.Map[at] - anchor.CharIndex) / 20_000.0);
            best = Better(best, new Candidate(pageIndex, at, end, score, left + right >= key.RequiredContext));
        }
        return best;
    }

    /// <summary>A passage whose middle was edited: both ends are still there, about as far apart as before.</summary>
    private static Candidate? FindEdited(Squeezed page, int pageIndex, string key)
    {
        if (key.Length < 2 * EndLength)
            return null;
        string head = key[..EndLength], tail = key[^EndLength..];
        Candidate? best = null;
        int smallest = int.MaxValue; // difference in length: other passages may begin or end with the same words
        for (int start = page.Text.IndexOf(head, StringComparison.Ordinal); start >= 0; start = page.Text.IndexOf(head, start + 1, StringComparison.Ordinal))
        {
            int limit = Math.Min(page.Text.Length, start + key.Length * 2);
            for (int from = start + EndLength; from < limit;)
            {
                int at = page.Text.IndexOf(tail, from, limit - from, StringComparison.Ordinal);
                if (at < 0) break;
                int length = at + EndLength - start, difference = Math.Abs(length - key.Length);
                if (length * 2 >= key.Length && difference < smallest)
                    (best, smallest) = (new Candidate(pageIndex, start, at + EndLength, 0, false), difference);
                from = at + 1;
            }
        }
        return best;
    }

    private static Squeezed Squeeze(string s)
    {
        var text = new StringBuilder(s.Length);
        var map = new List<int>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '-' or (char)0x00AD or (char)0x2010 or (char)0x2011)
                continue;
            text.Append(c);
            map.Add(i);
        }
        return new Squeezed(text.ToString(), [.. map]);
    }
}
