using System.Text.RegularExpressions;
using PdfX.Core.Text;

namespace PdfX.Core.Search;

/// <summary>Finds query matches in normalized page text. Immutable and thread-safe.</summary>
internal sealed class TextMatcher
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private readonly string _literal = string.Empty;
    private readonly StringComparison _comparison;
    private readonly bool _wholeWord;
    private readonly Regex? _regex;

    private TextMatcher(string literal, StringComparison comparison, bool wholeWord)
    {
        _literal = literal;
        _comparison = comparison;
        _wholeWord = wholeWord;
    }

    private TextMatcher(Regex regex) => _regex = regex;

    /// <summary>Throws <see cref="ArgumentException"/> carrying the parser's message for a bad regex.</summary>
    public static TextMatcher Create(SearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(query.Pattern, nameof(query));
        if (!query.UseRegex)
        {
            return new TextMatcher(NormalizedText.CollapseWhitespace(query.Pattern),
                query.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase, query.WholeWord);
        }

        var options = RegexOptions.CultureInvariant | (query.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            // Validate the user's pattern on its own: wrapping it first could make a broken one parse.
            _ = new Regex(query.Pattern, options);
            string pattern = query.WholeWord ? $@"\b(?:{query.Pattern})\b" : query.Pattern;
            try
            {
                return new TextMatcher(new Regex(pattern, options | RegexOptions.NonBacktracking, RegexTimeout));
            }
            catch (NotSupportedException)
            {
                // Backreferences, lookarounds etc.: fall back to the backtracking interpreter.
                return new TextMatcher(new Regex(pattern, options, RegexTimeout));
            }
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException(ex.Message, nameof(query), ex);
        }
    }

    public List<(int Start, int Length)> Matches(string text, CancellationToken ct)
    {
        var results = new List<(int, int)>();
        if (_regex is not null)
        {
            try
            {
                for (Match m = _regex.Match(text); m.Success; m = m.NextMatch())
                {
                    ct.ThrowIfCancellationRequested();
                    if (m.Length > 0)
                        results.Add((m.Index, m.Length));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Pathological pattern on this page: keep what was found and move on.
            }
            return results;
        }

        if (_literal.Length == 0)
            return results;
        int index = 0;
        while (index <= text.Length - _literal.Length)
        {
            ct.ThrowIfCancellationRequested();
            int found = text.IndexOf(_literal, index, _comparison);
            if (found < 0)
                break;
            int end = found + _literal.Length;
            if (!_wholeWord || IsWordBoundary(text, found, end))
            {
                results.Add((found, _literal.Length));
                index = end;
            }
            else
            {
                index = found + 1;
            }
        }
        return results;
    }

    private static bool IsWordBoundary(string text, int start, int end) =>
        (start == 0 || !PageText.IsWordChar(text, start - 1)) && (end == text.Length || !PageText.IsWordChar(text, end));
}
