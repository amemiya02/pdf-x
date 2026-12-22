using System.Text;
using System.Text.RegularExpressions;

namespace PdfX.Viewer.Accessibility;

/// <summary>A place in the text of a document, before the character at <see cref="Index"/> of a page.</summary>
internal readonly record struct TextPos(int Page, int Index) : IComparable<TextPos>
{
    public int CompareTo(TextPos o) => Page != o.Page ? Page.CompareTo(o.Page) : Index.CompareTo(o.Index);
}

/// <summary>
/// The pages of a document as one long text, of which only the pages a request comes across are read.
/// Every place has one position only: the end of a page is the start of the next, and the end of the
/// document is the start of the page after the last. Pages may take a while: not for the UI thread.
/// </summary>
/// <param name="page">Reads a page. True as the second argument: one of many, which nobody will come back to soon.</param>
internal sealed class AccessibleText(int pageCount, Func<int, bool, AccessiblePage> page)
{
    private const int FewPages = 4;

    public TextPos Start => default;
    public TextPos End => new(pageCount, 0);

    /// <summary>Turns a position such as the end of a selection, possibly past the end of its page, into one of here.</summary>
    public TextPos Normalize(TextPos p)
    {
        if (p.Page < 0) return Start;
        if (p.Page >= pageCount) return End;
        if (p.Index <= 0) return p with { Index = 0 };
        return p.Index < page(p.Page, false).Text.Length ? p : new TextPos(p.Page + 1, 0);
    }

    /// <summary>The whole unit around a position. At the end of the document that is the last one.</summary>
    public (TextPos Start, TextPos End) UnitAt(TextPos p, TextUnit unit)
    {
        if (unit == TextUnit.Document || pageCount == 0) return (Start, End);
        if (p == End) p = Move(p, unit, -1, out _);
        int[] starts = unit == TextUnit.Page ? [0] : page(p.Page, false).Starts(unit);
        int i = Array.BinarySearch(starts, p.Index);
        if (i < 0) i = ~i - 1;
        return (p with { Index = starts[i] }, i + 1 < starts.Length ? p with { Index = starts[i + 1] } : new TextPos(p.Page + 1, 0));
    }

    /// <summary>Goes over <paramref name="count"/> starts of units, back if it is negative, or as many as there are.</summary>
    public TextPos Move(TextPos at, TextUnit unit, int count, out int moved)
    {
        moved = 0;
        count = Math.Max(count, -int.MaxValue);
        if (count == 0 || pageCount == 0) return at;
        if (unit == TextUnit.Document)
        {
            var to = count > 0 ? End : Start;
            moved = Math.Sign(to.CompareTo(at));
            return to;
        }
        if (unit == TextUnit.Page)
        {
            int first = count < 0 && at.Index > 0 ? at.Page + 1 : at.Page;
            int target = (int)Math.Clamp((long)first + count, 0, pageCount);
            moved = target - first;
            return moved == 0 ? at : new TextPos(target, 0);
        }

        int left = Math.Abs(count), seen = 0;
        bool back = count < 0;
        while (left > 0)
        {
            if (back && at.Index == 0)
            {
                if (at.Page == 0) break;
                at = new TextPos(at.Page - 1, int.MaxValue); // the same place, seen from the page before
            }
            if (at.Page >= pageCount) break;

            int[] starts = page(at.Page, seen++ >= FewPages).Starts(unit);
            int i = Array.BinarySearch(starts, at.Index);
            if (back)
            {
                int before = i < 0 ? ~i : i; // how many there are before the position; at least one
                int steps = Math.Min(left, before);
                at = at with { Index = starts[before - steps] };
                left -= steps;
            }
            else
            {
                int next = i < 0 ? ~i : i + 1;
                int steps = Math.Min(left, starts.Length - next + 1); // the last one leads to the next page
                at = next + steps - 1 < starts.Length ? at with { Index = starts[next + steps - 1] } : new TextPos(at.Page + 1, 0);
                left -= steps;
            }
        }
        moved = count < 0 ? left - Math.Abs(count) : Math.Abs(count) - left;
        return at;
    }

    /// <summary>The text between two positions, at most <paramref name="limit"/> characters unless that is negative.</summary>
    public string Read(TextPos start, TextPos end, int limit)
    {
        var text = new StringBuilder();
        foreach (var (_, p, begin, stop) in Pieces(start, end))
        {
            int length = stop - begin;
            if (limit >= 0) length = Math.Min(length, limit - text.Length);
            text.Append(p.Text, begin, length);
            if (limit >= 0 && text.Length >= limit) break;
        }
        return text.ToString();
    }

    /// <summary>
    /// The first, or last, passage with this text, on one page. Any space in it also stands for a line
    /// break, as nobody can know where the lines of the document end.
    /// </summary>
    public (TextPos Start, TextPos End)? Find(TextPos start, TextPos end, string text, bool last, bool ignoreCase)
    {
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var options = RegexOptions.CultureInvariant;
        if (ignoreCase) options |= RegexOptions.IgnoreCase;
        if (last) options |= RegexOptions.RightToLeft;
        var pattern = new Regex(string.Join(@"\s+", words.Select(Regex.Escape)), options);

        foreach (var (number, p, begin, stop) in Pieces(start, end, last))
            if (pattern.Match(p.Text, begin, stop - begin) is { Success: true } m)
                return (new TextPos(number, m.Index), Normalize(new TextPos(number, m.Index + m.Length)));
        return null;
    }

    /// <summary>What lies between two positions, page by page. Each page is read when its turn comes.</summary>
    private IEnumerable<(int Number, AccessiblePage Page, int Begin, int Stop)> Pieces(TextPos start, TextPos end, bool lastFirst = false)
    {
        int first = start.Page, last = Math.Min(end.Index > 0 ? end.Page : end.Page - 1, pageCount - 1);
        for (int i = 0; i <= last - first; i++)
        {
            int number = lastFirst ? last - i : first + i;
            var p = page(number, i >= FewPages);
            int begin = number == start.Page ? start.Index : 0, stop = number == end.Page ? end.Index : p.Text.Length;
            if (begin < stop) yield return (number, p, begin, stop);
        }
    }
}
