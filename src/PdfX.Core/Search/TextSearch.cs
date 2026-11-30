using System.Runtime.CompilerServices;
using PdfX.Core.Text;

namespace PdfX.Core.Search;

internal static class TextSearch
{
    private const int SnippetBefore = 30;
    private const int SnippetAfter = 50;

    /// <summary>
    /// Page text is extracted on the PDFium thread (without polluting the viewer's text cache);
    /// matching runs on the thread pool.
    /// </summary>
    public static async IAsyncEnumerable<SearchHit> RunAsync(PdfDocument document, TextMatcher matcher, int startPage,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        int count = document.PageCount;
        if (count == 0)
            yield break;
        startPage = ((startPage % count) + count) % count;

        for (int k = 0; k < count; k++)
        {
            ct.ThrowIfCancellationRequested();
            int pageIndex = (startPage + k) % count;
            PageText text = await document.GetPageTextAsync(pageIndex, (int)RenderPriority.Visible, cache: false, ct)
                .ConfigureAwait(false);
            if (text.IsEmpty)
                continue;

            List<SearchHit> hits = await Task.Run(() => FindHits(text, matcher, ct), ct).ConfigureAwait(false);
            foreach (var hit in hits)
            {
                ct.ThrowIfCancellationRequested();
                yield return hit;
            }
        }
    }

    private static List<SearchHit> FindHits(PageText text, TextMatcher matcher, CancellationToken ct)
    {
        var normalized = NormalizedText.Create(text.Text);
        var hits = new List<SearchHit>();
        foreach (var (start, length) in matcher.Matches(normalized.Text, ct))
        {
            var (charIndex, charLength) = normalized.ToOriginal(start, length);
            var (snippet, snippetStart) = MakeSnippet(normalized.Text, start, length);
            hits.Add(new SearchHit(text.PageIndex, charIndex, charLength, snippet, snippetStart, length,
                text.GetRangeRects(charIndex, charLength)));
        }
        return hits;
    }

    /// <summary>Normalized text is already whitespace-collapsed, so a substring is a clean one-liner.</summary>
    private static (string Snippet, int MatchStart) MakeSnippet(string text, int start, int length)
    {
        int from = Math.Max(0, start - SnippetBefore);
        int to = Math.Min(text.Length, start + length + SnippetAfter);
        if (from > 0 && char.IsLowSurrogate(text[from]))
            from++;
        if (to < text.Length && char.IsLowSurrogate(text[to]))
            to++;
        while (from < start && text[from] == ' ')
            from++;
        while (to > start + length && text[to - 1] == ' ')
            to--;
        return (text[from..to], start - from);
    }
}
