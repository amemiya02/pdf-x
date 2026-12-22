using System.Globalization;
using PdfX.Core;

namespace PdfX.Viewer.Accessibility;

/// <summary>The steps in which a screen reader moves through text. The numbers are UI Automation's.</summary>
internal enum TextUnit { Character, Format, Word, Line, Paragraph, Page, Document }

/// <summary>
/// The text of one page as it is read aloud: that of the page, ended by a line break, or a sentence that
/// says there is none. Never empty, so every page can be stopped at. Indices into the page's own text stay
/// the same.
/// </summary>
internal sealed class AccessiblePage
{
    private readonly int[]?[] _starts = new int[]?[(int)TextUnit.Document];
    private TextLine[]? _lines;

    /// <param name="source">Null when the text could not be read.</param>
    /// <param name="noText">What to say about a page without text.</param>
    public AccessiblePage(PageText? source, string noText)
    {
        Source = string.IsNullOrWhiteSpace(source?.Text) ? null : source;
        string text = Source?.Text ?? noText;
        Text = text.EndsWith('\n') ? text : text + "\r\n";
    }

    /// <summary>The page's own text; null when <see cref="Text"/> only says that there is none.</summary>
    public PageText? Source { get; }
    public string Text { get; }

    private TextLine[] Lines => _lines ??= JoinTurned(Source?.Lines ?? []);

    /// <summary>
    /// Text that runs up or down a page, as in its margin or on a sheet that lies sideways, has each
    /// character on a line of its own. Read aloud, these are one line.
    /// </summary>
    private TextLine[] JoinTurned(TextLine[] lines)
    {
        var joined = new List<TextLine>(lines.Length);
        bool wasSingle = false;
        PdfRect last = default;
        foreach (var line in lines)
        {
            var b = line.Bounds;
            var text = Text.AsSpan(line.Start, line.Length).Trim();
            bool single = text.Length <= 1 || text.Length == 2 && char.IsHighSurrogate(text[0]);
            float size = Math.Max(last.Width, b.Width); // of the letters, which lie on their side
            if (single && wasSingle && Text[line.Start - 1] != '\n'
                && Math.Min(last.Right, b.Right) - Math.Max(last.X, b.X) >= Math.Min(last.Width, b.Width) * 0.5f
                && Math.Max(last.Y, b.Y) - Math.Min(last.Bottom, b.Bottom) <= size * 1.5f)
                joined[^1] = new TextLine(joined[^1].Start, line.Start + line.Length - joined[^1].Start, PdfRect.Union(joined[^1].Bounds, b));
            else joined.Add(line);
            (wasSingle, last) = (single, b);
        }
        return [.. joined];
    }

    /// <summary>Where the units on this page begin, in order. The first is always 0.</summary>
    public int[] Starts(TextUnit unit) => _starts[(int)unit] ??= unit switch
    {
        TextUnit.Character => StringInfo.ParseCombiningCharacters(Text), // CR LF and surrogate pairs are one
        TextUnit.Word => WordStarts(Text),
        TextUnit.Line => LineStarts(),
        TextUnit.Paragraph => ParagraphStarts(),
        // PDF text has no formatting that is known here: all of a page is one run.
        _ => [0],
    };

    /// <summary>A word goes up to the next one, so it includes the space, line break or punctuation after it.</summary>
    private static int[] WordStarts(string s)
    {
        var starts = new List<int> { 0 };
        for (int i = 1; i < s.Length; i++)
        {
            if (char.IsWhiteSpace(s[i]) || char.IsLowSurrogate(s[i])) continue;
            int previous = char.IsLowSurrogate(s[i - 1]) && i > 1 ? i - 2 : i - 1;
            // Scripts without spaces go character by character, as they are selected.
            if (char.IsWhiteSpace(s[i - 1]) || PageText.IsCjk(s, i) || PageText.IsCjk(s, previous)) starts.Add(i);
        }
        return [.. starts];
    }

    private int[] LineStarts()
    {
        var starts = new List<int> { 0 };
        foreach (var line in Lines)
            if (line.Start > starts[^1] && line.Start < Text.Length) starts.Add(line.Start);
        return [.. starts];
    }

    /// <summary>
    /// A PDF does not say where paragraphs begin. Taken as one: a line further below the last one than lines
    /// usually are, of another size, or, after the end of a sentence, one that is indented or in another column.
    /// </summary>
    private int[] ParagraphStarts()
    {
        var lines = Lines;
        var steps = new List<float>();
        for (int i = 1; i < lines.Length; i++)
        {
            float step = lines[i].Bounds.Y - lines[i - 1].Bounds.Y, height = lines[i].Bounds.Height;
            if (step > height * 0.5f && step < height * 3) steps.Add(step);
        }
        steps.Sort();
        float usual = steps.Count > 0 ? steps[steps.Count / 2] : 0;

        var starts = new List<int> { 0 };
        for (int i = 1; i < lines.Length; i++)
        {
            PdfRect above = lines[i - 1].Bounds, below = lines[i].Bounds;
            if (above.IsEmpty || below.IsEmpty) continue;
            float step = below.Y - above.Y;
            bool begins = step > usual * 1.35f
                || Math.Min(above.Height, below.Height) < Math.Max(above.Height, below.Height) * 0.75f
                || EndsSentence(lines[i - 1]) && (step < 0 || below.X - above.X > below.Height * 0.8f);
            if (begins && lines[i].Start > starts[^1]) starts.Add(lines[i].Start);
        }
        return [.. starts];
    }

    private bool EndsSentence(TextLine line)
    {
        var text = Text.AsSpan(line.Start, line.Length).TrimEnd();
        return text.IsEmpty || ".!?:;。！？：；…\"”)".Contains(text[^1]);
    }

    /// <summary>The runs of whole lines that lie in <paramref name="region"/>, in reading order.</summary>
    public List<(int Start, int End)> LinesWithin(PdfRect region)
    {
        if (Source is null) return [(0, Text.Length)];
        var runs = new List<(int Start, int End)>();
        foreach (var line in Lines)
        {
            var b = line.Bounds;
            float across = Math.Min(b.Right, region.Right) - Math.Max(b.X, region.X);
            float down = Math.Min(b.Bottom, region.Bottom) - Math.Max(b.Y, region.Y);
            if (across <= 0 || down < Math.Min(b.Height, region.Height) * 0.5f) continue;
            int end = line.Start + line.Length;
            if (end == Source.Text.Length) end = Text.Length; // with the line break it was given here
            if (runs.Count > 0 && runs[^1].End == line.Start) runs[^1] = (runs[^1].Start, end);
            else runs.Add((line.Start, end));
        }
        return runs;
    }

    /// <summary>Where the line begins that is nearest to <paramref name="region"/>.</summary>
    public int NearestLine(PdfRect region)
    {
        int nearest = 0;
        float least = float.MaxValue;
        foreach (var line in Lines)
        {
            float across = Math.Max(0, Math.Max(line.Bounds.X - region.Right, region.X - line.Bounds.Right));
            float down = Math.Max(0, Math.Max(line.Bounds.Y - region.Bottom, region.Y - line.Bounds.Bottom));
            float distance = across * across + down * down;
            if (distance < least) (nearest, least) = (line.Start, distance);
        }
        return nearest;
    }

    /// <summary>Where some of the text is, as one rectangle for each line. None on a page without text.</summary>
    public List<PdfRect> Rects(int start, int end)
    {
        var rects = new List<PdfRect>();
        foreach (var line in Lines)
        {
            PdfRect all = default;
            for (int i = Math.Max(start, line.Start); i < Math.Min(end, line.Start + line.Length); i++) all = PdfRect.Union(all, Source!.CharBounds[i]);
            if (!all.IsEmpty) rects.Add(all);
        }
        return rects;
    }

    /// <summary>The text under some rectangles, such as those of a link; empty when there is none.</summary>
    public (int Start, int End) TextUnder(IReadOnlyList<PdfRect> rects)
    {
        int start = -1, end = -1;
        for (int i = 0; i < Source?.CharBounds.Length; i++)
        {
            var c = Source.CharBounds[i];
            if (c.IsEmpty) continue;
            var middle = new PdfPoint(c.X + c.Width / 2, c.Y + c.Height / 2);
            foreach (var r in rects)
            {
                if (!r.Contains(middle)) continue;
                if (start < 0) start = i;
                end = i + 1;
                break;
            }
        }
        return start < 0 ? (0, 0) : (start, end);
    }
}
