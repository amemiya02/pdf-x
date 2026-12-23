using System.Text.RegularExpressions;
using PdfX.Core.Text;

namespace PdfX.Core.SmartJump;

/// <summary>A reference found in body text, as a range of the page's original text.</summary>
internal readonly record struct Mention(ReferenceKind Kind, string Key, string Label, int Start, int Length);

/// <summary>A place a reference can resolve to: a caption, numbered equation, heading or bibliography entry.</summary>
internal readonly record struct DefinitionSite(int PageIndex, int LineStart, int LineLength, PdfRect Bounds, bool Strong);

/// <summary>Regexes for academic cross-references (English and Chinese). All instances are thread-safe.</summary>
internal static class ReferencePatterns
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;
    private const int MaxRangeExpansion = 50;
    private static readonly char[] Letters = [.. "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ"];

    private static readonly Regex NumberToken = new(@"\d+(?:\.\d+)*[a-z]?", Options);

    // Mentions in running text. Group "list" holds one or more numbers.
    private static readonly (ReferenceKind Kind, Regex Regex)[] MentionPatterns =
    [
        (ReferenceKind.Figure, new(@"\b(?<word>figures?|figs?\.?)\s?(?<list>\d+[a-z]?(?:\s?(?:,|and|&)\s?\d+[a-z]?)*)", Options)),
        (ReferenceKind.Table, new(@"\b(?<word>tables?|tabs?\.)\s?(?<list>\d+(?:\s?(?:,|and|&)\s?\d+)*)", Options)),
        (ReferenceKind.Equation, new(@"\b(?<word>equations?|eqns?\.?|eqs?\.?)\s?(?<list>\(?\d+(?:\.\d+)?[a-z]?\)?(?:\s?(?:,|and|&|–|-)\s?\(?\d+(?:\.\d+)?[a-z]?\)?)*)", Options)),
        (ReferenceKind.Section, new(@"(?:\b(?<word>sections?|secs?\.?)|(?<word>§§?))\s?(?<list>\d+(?:\.\d+)*(?:\s?(?:,|and|&)\s?\d+(?:\.\d+)*)*)", Options)),
        (ReferenceKind.Citation, new(@"\[(?<list>\d+(?:\s?[,–—-]\s?\d+)*)\]", Options)),
        (ReferenceKind.Figure, new(@"(?<word>图)\s?(?<list>\d+)", Options)),
        (ReferenceKind.Table, new(@"(?<word>表)\s?(?<list>\d+)", Options)),
        (ReferenceKind.Equation, new(@"(?<word>公式|式)\s?(?<list>[(（]?\d+[)）]?)", Options)),
        (ReferenceKind.Section, new(@"(?<word>第)\s?(?<list>\d+(?:\.\d+)*)\s?[节章]", Options)),
    ];

    // Definition sites, matched against one whitespace-collapsed line.
    private static readonly Regex FigureCaption = new(@"^(?:figure|fig\.?)\s?(?<n>\d+)(?<p>\s?[.:|—–-])?", Options);
    private static readonly Regex TableCaption = new(@"^(?:table|tab\.)\s?(?<n>\d+)(?<p>\s?[.:|—–-])?", Options);
    private static readonly Regex ChineseCaption = new(@"^(?<k>[图表])\s?(?<n>\d+)", Options);
    private static readonly Regex EquationNumber = new(@"[(（](?<n>\d+(?:\.\d+)?[a-z]?)[)）]$", Options);
    private static readonly Regex SectionHeading = new(@"^(?<n>\d{1,2}(?:\.\d{1,2}){0,4})\.?\s(?<t>\p{Lu}|\p{Lo})", RegexOptions.CultureInvariant);
    private static readonly Regex ChineseSection = new(@"^第\s?(?<n>\d+(?:\.\d+)*)\s?[节章]", Options);
    private static readonly Regex BracketEntry = new(@"^\[(?<n>\d+)\]", Options);
    private static readonly Regex NumberedEntry = new(@"^(?<n>\d+)\.\s\S", Options);
    private static readonly Regex ReferencesHeading = new(@"^(?:\d+\.?\s?)?(?:references|bibliography|works cited|参考文献)$", Options);

    public static List<Mention> FindMentions(string text)
    {
        var normalized = NormalizedText.Create(text);
        string s = normalized.Text;
        var mentions = new List<Mention>();
        foreach (var (kind, regex) in MentionPatterns)
        {
            foreach (Match m in regex.Matches(s))
            {
                Group list = m.Groups["list"];
                string word = m.Groups["word"].Value;
                var numbers = NumberToken.Matches(list.Value);
                Match? previous = null;
                for (int i = 0; i < numbers.Count; i++)
                {
                    Match number = numbers[i];
                    int start = list.Index + number.Index;
                    int end = start + number.Length;
                    if (i == 0 && kind != ReferenceKind.Citation)
                        start = m.Index; // the first number carries the label word: "Fig. 2"
                    if (kind == ReferenceKind.Equation && end < s.Length && s[end] is ')' or '）')
                        end++;

                    if (kind == ReferenceKind.Citation && previous is not null && IsRange(list.Value, previous, number))
                        AddRange(mentions, normalized, list.Index + previous.Index, end, previous.Value, number.Value);

                    string key = KeyOf(kind, number.Value);
                    var (os, ol) = normalized.ToOriginal(start, end - start);
                    mentions.Add(new Mention(kind, key, LabelOf(kind, word, key), os, ol));
                    previous = number;
                }
            }
        }
        return mentions;
    }

    /// <summary>
    /// Scans one page's lines for definition sites. <paramref name="inReferences"/> carries the
    /// "inside the bibliography" state across pages; the updated state is returned.
    /// </summary>
    public static bool CollectDefinitions(PageProse page, bool inReferences, Action<ReferenceKind, string, DefinitionSite> add)
    {
        foreach (var line in page.Lines)
        {
            string s = NormalizedText.CollapseWhitespace(page.Text.Substring(line.Start, line.Length));
            if (s.Length == 0)
                continue;
            var site = new DefinitionSite(page.PageIndex, line.Start, line.Length, line.Bounds, Strong: true);

            if (ReferencesHeading.IsMatch(s))
            {
                inReferences = true;
                continue;
            }

            Match m;
            if ((m = BracketEntry.Match(s)).Success)
            {
                add(ReferenceKind.Citation, m.Groups["n"].Value, site);
                continue;
            }
            if (inReferences)
            {
                if ((m = NumberedEntry.Match(s)).Success)
                    add(ReferenceKind.Citation, m.Groups["n"].Value, site);
                continue; // bibliography lines are never captions, equations or headings
            }

            if ((m = FigureCaption.Match(s)).Success)
                add(ReferenceKind.Figure, m.Groups["n"].Value, site with { Strong = m.Groups["p"].Success });
            else if ((m = TableCaption.Match(s)).Success)
                add(ReferenceKind.Table, m.Groups["n"].Value, site with { Strong = m.Groups["p"].Success });
            else if ((m = ChineseCaption.Match(s)).Success)
                add(m.Groups["k"].Value == "图" ? ReferenceKind.Figure : ReferenceKind.Table, m.Groups["n"].Value, site);
            else if ((m = ChineseSection.Match(s)).Success)
                add(ReferenceKind.Section, m.Groups["n"].Value, site);
            else if ((m = SectionHeading.Match(s)).Success && s.Length <= 90 && !s.EndsWith('.'))
                add(ReferenceKind.Section, m.Groups["n"].Value, site);

            if ((m = EquationNumber.Match(s)).Success)
                add(ReferenceKind.Equation, m.Groups["n"].Value.ToLowerInvariant(), site with { Strong = s.Length <= 160 });
        }
        return inReferences;
    }

    private static bool IsRange(string list, Match previous, Match current)
    {
        ReadOnlySpan<char> between = list.AsSpan(previous.Index + previous.Length, current.Index - previous.Index - previous.Length);
        return between.IndexOfAny("-–—") >= 0;
    }

    /// <summary>Numbers strictly inside "[4–6]" have no glyphs of their own: they point at the whole range.</summary>
    private static void AddRange(List<Mention> mentions, NormalizedText normalized, int start, int end, string from, string to)
    {
        if (!int.TryParse(from, out int a) || !int.TryParse(to, out int b) || b - a < 2 || b - a > MaxRangeExpansion)
            return;
        var (os, ol) = normalized.ToOriginal(start, end - start);
        for (int n = a + 1; n < b; n++)
            mentions.Add(new Mention(ReferenceKind.Citation, n.ToString(), $"[{n}]", os, ol));
    }

    private static string KeyOf(ReferenceKind kind, string number) => kind switch
    {
        // Sub-figures ("Fig. 2b") resolve to the figure's caption.
        ReferenceKind.Figure or ReferenceKind.Table => number.TrimEnd(Letters),
        ReferenceKind.Equation => number.ToLowerInvariant(),
        _ => number,
    };

    private static string LabelOf(ReferenceKind kind, string word, string key) => kind switch
    {
        ReferenceKind.Citation => $"[{key}]",
        ReferenceKind.Equation => $"{word} ({key})",
        _ when word == "第" => $"第 {key} 节",
        _ when word.Length > 0 && PageText.IsCjk(word, 0) => word + " " + key,
        _ => $"{word} {key}",
    };
}
