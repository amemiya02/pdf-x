using System.Globalization;

namespace PdfX.Core;

/// <summary>
/// Immutable text layer of one page. <see cref="CharBounds"/> has exactly one entry per UTF-16
/// code unit of <see cref="Text"/> (empty rect for synthesized characters such as line breaks).
/// </summary>
public sealed class PageText
{
    public PageText(int pageIndex, string text, PdfRect[] charBounds, TextLine[] lines)
    {
        PageIndex = pageIndex; Text = text; CharBounds = charBounds; Lines = lines;
    }

    public int PageIndex { get; }
    public string Text { get; }
    public PdfRect[] CharBounds { get; }
    public TextLine[] Lines { get; }
    public bool IsEmpty => Text.Length == 0;

    /// <summary>Index of the character under <paramref name="p"/>, or -1.</summary>
    public int HitTest(PdfPoint p, float tolerance = 2f)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        foreach (var line in Lines)
        {
            if (!Inflate(line.Bounds, tolerance).Contains(p))
                continue;
            for (int i = line.Start; i < line.Start + line.Length; i++)
            {
                PdfRect r = CharBounds[i];
                if (r.IsEmpty || !Inflate(r, tolerance).Contains(p))
                    continue;
                if (r.Contains(p))
                    return i;
                float d = DistanceSquared(r, p);
                if (d < bestDistance)
                    (best, bestDistance) = (i, d);
            }
        }
        return best;
    }

    /// <summary>
    /// Nearest character index for caret-style selection: always returns a valid index
    /// (0..Text.Length) when the page has text, picking the closest line then the closest glyph.
    /// </summary>
    public int NearestIndex(PdfPoint p)
    {
        if (Lines.Length == 0)
            return 0;

        TextLine line = Lines[NearestLine(p)];
        int end = line.Start + line.Length;
        int lastGlyph = -1;
        int best = line.Start;
        float bestDistance = float.MaxValue;
        for (int i = line.Start; i < end; i++)
        {
            PdfRect r = CharBounds[i];
            if (r.IsEmpty)
                continue;
            lastGlyph = i;
            // Caret goes before the glyph when p is left of its centre, after it otherwise.
            float centre = r.X + r.Width / 2;
            float d = MathF.Abs(p.X - centre);
            if (d < bestDistance)
                (best, bestDistance) = (p.X < centre ? i : i + 1, d);
        }
        if (lastGlyph >= 0 && best > lastGlyph)
            best = lastGlyph + 1;
        return Math.Clamp(best, 0, Text.Length);
    }

    /// <summary>Rectangles covering [start, start+length), merged to one rect per visual line.</summary>
    public IReadOnlyList<PdfRect> GetRangeRects(int start, int length)
    {
        int from = Math.Max(0, start);
        int to = (int)Math.Min((long)start + Math.Max(0, length), Text.Length);
        var rects = new List<PdfRect>();
        if (from >= to)
            return rects;

        foreach (var line in Lines)
        {
            int a = Math.Max(from, line.Start), b = Math.Min(to, line.Start + line.Length);
            if (a >= b)
                continue;
            PdfRect merged = default;
            for (int i = a; i < b; i++)
                if (!CharBounds[i].IsEmpty)
                    merged = PdfRect.Union(merged, CharBounds[i]);
            if (!merged.IsEmpty)
                rects.Add(merged);
        }
        return rects;
    }

    /// <summary>Word boundaries around <paramref name="index"/> (for double-click selection).</summary>
    public (int Start, int Length) GetWordAt(int index)
    {
        if (Text.Length == 0)
            return (0, 0);
        index = Math.Clamp(index, 0, Text.Length - 1);
        if (IsCjk(Text, index))
            return char.IsHighSurrogate(Text[index]) && index + 1 < Text.Length ? (index, 2) : (index, 1);
        if (!IsWordChar(Text, index))
            return (index, 1);

        int start = index, end = index + 1;
        while (start > 0 && IsWordChar(Text, start - 1) && !IsCjk(Text, start - 1))
            start--;
        while (end < Text.Length && IsWordChar(Text, end) && !IsCjk(Text, end))
            end++;
        return (start, end - start);
    }

    /// <summary>Index into <see cref="Lines"/> of the line containing or nearest to Y, or -1.</summary>
    public int LineIndexAt(float y)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < Lines.Length; i++)
        {
            PdfRect b = Lines[i].Bounds;
            float d = y < b.Y ? b.Y - y : y > b.Bottom ? y - b.Bottom : 0;
            if (d == 0)
                return i;
            if (d < bestDistance)
                (best, bestDistance) = (i, d);
        }
        return best;
    }

    private int NearestLine(PdfPoint p)
    {
        int best = 0;
        float bestVertical = float.MaxValue, bestHorizontal = float.MaxValue;
        for (int i = 0; i < Lines.Length; i++)
        {
            PdfRect b = Lines[i].Bounds;
            float dy = p.Y < b.Y ? b.Y - p.Y : p.Y > b.Bottom ? p.Y - b.Bottom : 0;
            float dx = p.X < b.X ? b.X - p.X : p.X > b.Right ? p.X - b.Right : 0;
            // Vertical distance decides; horizontal breaks ties between columns.
            if (dy < bestVertical || (dy == bestVertical && dx < bestHorizontal))
                (best, bestVertical, bestHorizontal) = (i, dy, dx);
        }
        return best;
    }

    private static PdfRect Inflate(PdfRect r, float d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);

    private static float DistanceSquared(PdfRect r, PdfPoint p)
    {
        float dx = p.X < r.X ? r.X - p.X : p.X > r.Right ? p.X - r.Right : 0;
        float dy = p.Y < r.Y ? r.Y - p.Y : p.Y > r.Bottom ? p.Y - r.Bottom : 0;
        return dx * dx + dy * dy;
    }

    internal static bool IsWordChar(string s, int i)
    {
        char c = s[i];
        if (char.IsLetterOrDigit(c) || c is '_' or (char)0x00AD || char.IsSurrogate(c))
            return true;
        var category = char.GetUnicodeCategory(c);
        return category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>Scripts written without spaces: each character is selected as a word on its own.</summary>
    internal static bool IsCjk(string s, int i)
    {
        int cp = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])
            ? char.ConvertToUtf32(s[i], s[i + 1])
            : s[i];
        return cp is >= 0x2E80 and <= 0x9FFF       // CJK radicals, kana, CJK unified ideographs
            or >= 0xAC00 and <= 0xD7AF             // Hangul syllables
            or >= 0xF900 and <= 0xFAFF             // CJK compatibility ideographs
            or >= 0xFF66 and <= 0xFF9F             // half-width katakana
            or >= 0x20000 and <= 0x3FFFF;          // CJK extensions B+
    }
}
