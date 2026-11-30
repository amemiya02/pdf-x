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
            .OrderBy(h => h.PageIndex)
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

        int currentPage = int.MinValue;
        foreach (var h in ordered)
        {
            if (h.PageIndex != currentPage)
            {
                currentPage = h.PageIndex;
                sb.Append("\n## Page ").Append(currentPage + 1).Append('\n');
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
        bool pendingSpace = false;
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
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string NormalizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return "";
        return note.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n').TrimEnd();
    }
}
