namespace PdfX.Core.Text;

internal static class TextLayout
{
    /// <summary>
    /// Groups characters into visual lines. Lines partition the text: a line owns everything from
    /// its first glyph up to the next line's first glyph (trailing spaces and breaks included).
    /// A new line starts after a line-break character, when the vertical extent stops overlapping,
    /// or on a large jump backwards (e.g. from the end of one column to the start of the next).
    /// </summary>
    public static TextLine[] BuildLines(string text, ReadOnlySpan<PdfRect> bounds, ReadOnlySpan<PdfRect> groupBounds)
    {
        var lines = new List<TextLine>();
        int lineStart = 0;
        bool hasGlyph = false, pendingBreak = false;
        PdfRect band = default, lineBounds = default, previous = default;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch is '\r' or '\n')
            {
                pendingBreak = hasGlyph;
                continue;
            }
            PdfRect g = groupBounds[i];
            if (g.IsEmpty)
                continue;

            if (hasGlyph && (pendingBreak || !OverlapsVertically(band, g) || JumpsBack(previous, g)))
            {
                lines.Add(new TextLine(lineStart, i - lineStart, lineBounds));
                lineStart = i;
                band = default;
                lineBounds = default;
            }

            band = PdfRect.Union(band, g);
            lineBounds = PdfRect.Union(lineBounds, bounds[i].IsEmpty ? g : bounds[i]);
            previous = g;
            hasGlyph = true;
            pendingBreak = false;
        }

        if (hasGlyph)
            lines.Add(new TextLine(lineStart, text.Length - lineStart, lineBounds));
        return [.. lines];
    }

    private static bool OverlapsVertically(PdfRect band, PdfRect g)
    {
        float overlap = MathF.Min(band.Bottom, g.Bottom) - MathF.Max(band.Y, g.Y);
        return overlap >= 0.5f * MathF.Min(band.Height, g.Height);
    }

    private static bool JumpsBack(PdfRect previous, PdfRect g) =>
        g.Right < previous.X - 2f * MathF.Max(previous.Height, g.Height);
}
