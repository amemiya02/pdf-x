using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using PdfX.Core.Text;

namespace PdfX.Core.Search;

internal static class TextSearch
{
    private const int SnippetBefore = 30;
    private const int SnippetAfter = 50;
    /// <summary>Pages that are at hand are looked through together for this long before their hits are handed on.</summary>
    private static readonly TimeSpan Batch = TimeSpan.FromMilliseconds(8);

    /// <summary>
    /// Pages come from <see cref="DocumentText"/>, which reads them on the PDFium thread the first time; matching runs
    /// on the thread pool. A page that cannot be read must not cost the hits on all the others: it is passed over, and
    /// <see cref="PdfSearchIncompleteException"/> ends the search.
    /// </summary>
    public static async IAsyncEnumerable<SearchHit> RunAsync(PdfDocument document, TextMatcher matcher, int startPage,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        int count = document.PageCount;
        if (count == 0)
            yield break;
        startPage = ((startPage % count) + count) % count;
        int unread = 0;
        PdfLoadException? damage = null;

        for (int k = 0; k < count;)
        {
            ct.ThrowIfCancellationRequested();
            PageProse page;
            try
            {
                page = await document.Text.GetAsync((startPage + k) % count, RenderPriority.Visible, ct).ConfigureAwait(false);
            }
            catch (PdfLoadException ex)
            {
                (damage, unread) = (ex, unread + 1);
                k++;
                continue;
            }

            var (hits, pages) = await Task.Run(() => FindHits(document, page, count - k, matcher, ct), ct).ConfigureAwait(false);
            k += pages;
            foreach (var hit in hits)
            {
                ct.ThrowIfCancellationRequested();
                yield return hit;
            }
        }
        if (damage is not null) throw new PdfSearchIncompleteException(unread, count, damage);
    }

    /// <summary>
    /// Looks through a page and those after it that have been read already, at most <paramref name="left"/> together.
    /// A slow expression may take its full time on every one of them, so there is a chance to stop after each.
    /// </summary>
    private static (List<SearchHit> Hits, int Pages) FindHits(PdfDocument document, PageProse page, int left, TextMatcher matcher, CancellationToken ct)
    {
        var hits = new List<SearchHit>();
        long begun = Stopwatch.GetTimestamp();
        for (int pages = 1; ; pages++)
        {
            ct.ThrowIfCancellationRequested();
            if (page.Text.Length > 0)
            {
                foreach (var (start, length) in matcher.Matches(page.Normalized.Text, ct))
                {
                    var (charIndex, charLength) = page.Normalized.ToOriginal(start, length);
                    var (snippet, snippetStart) = MakeSnippet(page.Normalized.Text, start, length);
                    hits.Add(new SearchHit(page.PageIndex, charIndex, charLength, snippet, snippetStart, length));
                }
            }
            if (pages == left || Stopwatch.GetElapsedTime(begun) > Batch
                || document.Text.TryGet((page.PageIndex + 1) % document.PageCount) is not { } next)
                return (hits, pages);
            page = next;
        }
    }

    /// <summary>
    /// Normalized text is already whitespace-collapsed, so a substring is a clean one-liner. It begins with a whole word where
    /// there are words; writing without spaces is cut anywhere.
    /// </summary>
    private static (string Snippet, int MatchStart) MakeSnippet(string text, int start, int length)
    {
        int from = Math.Max(0, start - SnippetBefore);
        int to = Math.Min(text.Length, start + length + SnippetAfter);
        if (from > 0 && text[from - 1] != ' ' && text.IndexOf(' ', from, start - from) is >= 0 and var space)
            from = space;
        if (from > 0 && char.IsLowSurrogate(text[from]))
            from++;
        if (to < text.Length && char.IsLowSurrogate(text[to]))
            to++;
        while (from < start && (text[from] == ' ' || char.GetUnicodeCategory(text[from]) == UnicodeCategory.PrivateUse)) // symbol-font bullets
            from++;
        while (to > start + length && text[to - 1] == ' ')
            to--;
        return (text[from..to], start - from);
    }
}
