using System.Text;

namespace PdfX.Workspace.Notes;

/// <summary>Exports highlights and notes as UTF-8-friendly Markdown.</summary>
public static class MarkdownExporter
{
    /// <summary>
    /// Produces deterministic Markdown (LF line endings):
    /// <c># title</c>, then one <c>## Page N</c> section per page (1-based, ascending). Each highlight is a
    /// <c>&gt;</c> blockquote of its text with whitespace collapsed and end-of-line hyphenation joined; non-yellow
    /// colours add a trailing <c>#colour</c> tag to the quote. The note follows verbatim (so <c>$...$</c> survives).
    /// Within a page highlights are ordered by character index, then position, then creation time, then id.
    /// Detached highlights (<see cref="Highlight.Detached"/>) come last, in a section of their own.
    /// </summary>
    public static string Export(DocumentNotes notes, string documentTitle)
    {
        ArgumentNullException.ThrowIfNull(notes);
        string title = CollapseText(documentTitle ?? "");
        if (title.Length == 0)
            title = string.IsNullOrEmpty(notes.FilePath) ? "Untitled" : Path.GetFileNameWithoutExtension(notes.FilePath);

        var sb = new StringBuilder();
        sb.Append("# ").Append(title).Append('\n');

        var ordered = (notes.Highlights ?? [])
            .OrderBy(h => h.Detached)
            .ThenBy(h => h.PageIndex)
            .ThenBy(h => h.CharIndex)
            .ThenBy(h => h.Rects.Count > 0 ? h.Rects[0].Y : 0f)
            .ThenBy(h => h.Rects.Count > 0 ? h.Rects[0].X : 0f)
            .ThenBy(h => h.CreatedUtc)
            .ThenBy(h => h.Id, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count == 0)
        {
            sb.Append("\n_No highlights._\n");
            return sb.ToString();
        }

        string currentHeading = "";
        foreach (var h in ordered)
        {
            // The page of a detached highlight belongs to an earlier revision, so it is not given.
            string heading = h.Detached ? "No longer in the document" : $"Page {h.PageIndex + 1}";
            if (heading != currentHeading)
            {
                currentHeading = heading;
                sb.Append("\n## ").Append(heading).Append('\n');
            }
            sb.Append('\n');

            string quote = CollapseText(h.Text);
            string tag = h.Color == HighlightColor.Yellow ? "" : " #" + h.Color.ToString().ToLowerInvariant();
            if (quote.Length > 0)
                sb.Append("> ").Append(quote).Append(tag).Append('\n');
            else if (tag.Length > 0)
                sb.Append('>').Append(tag).Append('\n');

            string note = NormalizeNote(h.Note);
            if (note.Length > 0)
            {
                if (quote.Length > 0 || tag.Length > 0) sb.Append('\n');
                sb.Append(note).Append('\n');
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Joins PDF-extracted text into one line: removes soft hyphens; at a hyphen followed by a line break, joins
    /// "exam-\nple" → "example" when the next line starts lowercase and keeps the hyphen otherwise
    /// ("Self-\nAttention" → "Self-Attention"); turns other line breaks into spaces and collapses whitespace.
    /// </summary>
    public static string CollapseText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        bool pendingSpace = false, lineBreak = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '­') continue; // soft hyphen

            if (c is '-' or '‐' && i > 0 && char.IsLetter(text[i - 1]))
            {
                // Look ahead for an end-of-line hyphenation: '-' [spaces] newline [spaces] lowercase.
                int j = i + 1;
                while (j < text.Length && text[j] is ' ' or '\t') j++;
                if (j < text.Length && text[j] is '\r' or '\n')
                {
                    while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                    if (j < text.Length && char.IsLetterOrDigit(text[j]))
                    {
                        // "exam-\nple" → "example" (hyphenation); "Self-\nAttention" → "Self-Attention" (real hyphen).
                        if (!char.IsLower(text[j])) sb.Append(c);
                        pendingSpace = false;
                        i = j - 1;
                        continue;
                    }
                }
            }

            if (char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
                lineBreak |= c is '\r' or '\n';
                continue;
            }
            if (pendingSpace)
            {
                if (!lineBreak || !JoinsWithoutSpace(LastCodePoint(sb), CodePointAt(text, i))) sb.Append(' ');
                pendingSpace = false;
            }
            lineBreak = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Chinese and Japanese put no space where a line wraps; Korean does.</summary>
    private static bool JoinsWithoutSpace(int before, int after) =>
        IsWide(before) && IsWide(after) || IsWidePunctuation(before) || IsWidePunctuation(after);

    // Beyond the basic plane only two planes are ideographs; mathematical letters and emoji are there as well.
    private static bool IsWide(int c) =>
        c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF'
            or >= 0x20000 and <= 0x3FFFF;

    private static int CodePointAt(string s, int i) => i + 1 < s.Length && char.IsSurrogatePair(s[i], s[i + 1]) ? char.ConvertToUtf32(s[i], s[i + 1]) : s[i];

    private static int LastCodePoint(StringBuilder sb) =>
        sb.Length > 1 && char.IsSurrogatePair(sb[^2], sb[^1]) ? char.ConvertToUtf32(sb[^2], sb[^1]) : sb[^1];

    private static bool IsWidePunctuation(int c) => c is >= '\u3001' and <= '\u303F' or >= '\uFF01' and <= '\uFF0F' or '\uFF1A' or '\uFF1B' or '\uFF1F';

    private static string NormalizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return "";
        return note.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n').TrimEnd();
    }
}
