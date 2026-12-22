using System.Globalization;

namespace PdfX.Workspace.Commands;

/// <summary>Reads page selections as people type them into a print dialog: <c>1-5, 8, 11-</c>.</summary>
public static class PageRanges
{
    /// <summary>
    /// Parses 1-based page numbers and ranges separated by commas, semicolons or spaces into 0-based
    /// page indexes, in the order given. <c>8-3</c> counts down; <c>-4</c> starts at the first page and
    /// <c>11-</c> runs to the last. Returns false for anything else and for pages that do not exist.
    /// </summary>
    public static bool TryParse(string? text, int pageCount, out IReadOnlyList<int> pages)
    {
        var result = new List<int>();
        pages = result;
        if (string.IsNullOrWhiteSpace(text) || pageCount <= 0) return false;

        // Full-width punctuation and typographic dashes arrive from input methods and pasted text.
        var normalized = text.Replace('，', ',').Replace('、', ',').Replace('；', ',').Replace(';', ',')
            .Replace('–', '-').Replace('—', '-').Replace('－', '-').Replace('～', '-').Replace('~', '-');
        // Spaces separate too, except around a dash: "1 - 5" is one range.
        while (normalized.Contains(" -")) normalized = normalized.Replace(" -", "-");
        while (normalized.Contains("- ")) normalized = normalized.Replace("- ", "-");

        foreach (var part in normalized.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            int dash = part.IndexOf('-');
            if (dash < 0)
            {
                if (!TryPage(part, pageCount, out int page)) return false;
                result.Add(page - 1);
                continue;
            }

            int first = 1, last = pageCount;
            var left = part.AsSpan(0, dash);
            var right = part.AsSpan(dash + 1);
            if (left.IsEmpty && right.IsEmpty) return false;
            if (!left.IsEmpty && !TryPage(left, pageCount, out first)) return false;
            if (!right.IsEmpty && !TryPage(right, pageCount, out last)) return false;
            int step = last >= first ? 1 : -1;
            for (int page = first; page != last + step; page += step) result.Add(page - 1);
        }
        return result.Count > 0;
    }

    private static bool TryPage(ReadOnlySpan<char> text, int pageCount, out int page) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out page) && page >= 1 && page <= pageCount;
}
