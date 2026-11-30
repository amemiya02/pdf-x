using System.Globalization;

namespace PdfX.Workspace.Commands;

/// <summary>Interpretation of the palette text box.</summary>
public enum PaletteQueryKind
{
    /// <summary>Nothing typed: show recent files / frequent commands.</summary>
    Empty,
    /// <summary>Absolute page jump; <see cref="PaletteQuery.Number"/> is the 1-based page number.</summary>
    Page,
    /// <summary>Relative jump; <see cref="PaletteQuery.Number"/> is the signed page delta.</summary>
    RelativePage,
    /// <summary><c>&gt;</c> prefix: commands only.</summary>
    Command,
    /// <summary><c>@</c> prefix: outline entries only.</summary>
    Outline,
    /// <summary><c>#</c> prefix: full-text search in the current document.</summary>
    DocumentSearch,
    /// <summary>Anything else: commands, outline and files mixed.</summary>
    Mixed,
}

/// <summary>Parsed palette input.</summary>
/// <param name="Kind">Kind.</param>
/// <param name="Text">Search text without the prefix, trimmed (empty for page jumps).</param>
/// <param name="Number">1-based page for <see cref="PaletteQueryKind.Page"/>, delta for <see cref="PaletteQueryKind.RelativePage"/>, else 0.</param>
public readonly record struct PaletteQuery(PaletteQueryKind Kind, string Text, int Number)
{
    /// <summary>
    /// Parses palette input. Recognised forms: empty; <c>12</c>, <c>p12</c>, <c>P 12</c>, <c>:12</c> (page 12, must be ≥ 1);
    /// <c>+5</c> / <c>-3</c> (relative); <c>&gt;text</c> (commands); <c>@text</c> (outline); <c>#text</c> (document search);
    /// a leading <c>:</c> followed by non-digits is treated like <c>&gt;</c> (Vim habit). Everything else is <see cref="PaletteQueryKind.Mixed"/>.
    /// </summary>
    public static PaletteQuery Parse(string? input)
    {
        var s = (input ?? "").AsSpan().Trim();
        if (s.IsEmpty) return new(PaletteQueryKind.Empty, "", 0);

        switch (s[0])
        {
            case '>': return new(PaletteQueryKind.Command, s[1..].Trim().ToString(), 0);
            case '@': return new(PaletteQueryKind.Outline, s[1..].Trim().ToString(), 0);
            case '#': return new(PaletteQueryKind.DocumentSearch, s[1..].Trim().ToString(), 0);
            case '+' or '-' when s.Length > 1 && TryParseCount(s[1..], out int delta):
                return new(PaletteQueryKind.RelativePage, "", s[0] == '-' ? -delta : delta);
            case ':':
                if (TryParsePage(s[1..], out int p1)) return new(PaletteQueryKind.Page, "", p1);
                return new(PaletteQueryKind.Command, s[1..].Trim().ToString(), 0);
            case 'p' or 'P' when s.Length > 1 && TryParsePage(s[1..], out int p2):
                return new(PaletteQueryKind.Page, "", p2);
        }
        if (TryParsePage(s, out int page)) return new(PaletteQueryKind.Page, "", page);
        return new(PaletteQueryKind.Mixed, s.ToString(), 0);
    }

    private static bool TryParsePage(ReadOnlySpan<char> s, out int page) =>
        TryParseCount(s, out page) && page >= 1;

    private static bool TryParseCount(ReadOnlySpan<char> s, out int value)
    {
        s = s.Trim();
        value = 0;
        if (s.IsEmpty) return false;
        foreach (char ch in s)
            if (!char.IsAsciiDigit(ch)) return false;
        return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
