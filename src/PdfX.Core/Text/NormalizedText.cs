using System.Text;

namespace PdfX.Core.Text;

/// <summary>
/// A search-friendly copy of page text: whitespace runs and line breaks collapse to one space,
/// soft hyphens (PDFium's marker for an already joined line-end hyphen) disappear, and a hyphen
/// before a line break re-joins the split word ("experi-\r\nment" → "experiment").
/// <see cref="ToOriginal"/> maps ranges back onto the page text.
/// </summary>
internal sealed class NormalizedText
{
    private const char SoftHyphen = (char)0x00AD;

    private readonly int[] _map; // normalized index → original index

    private NormalizedText(string text, int[] map)
    {
        Text = text;
        _map = map;
    }

    public string Text { get; }

    public static NormalizedText Create(string original)
    {
        var sb = new StringBuilder(original.Length);
        var map = new List<int>(original.Length);
        int i = 0;
        while (i < original.Length)
        {
            char c = original[i];
            if (c is '\r' or '\n')
            {
                int next = i;
                while (next < original.Length && original[next] is '\r' or '\n')
                    next++;
                int last = sb.Length - 1;
                if (last > 0 && IsHyphen(sb[last]) && char.IsLetter(sb[last - 1])
                    && next < original.Length && char.IsLetter(original[next]))
                {
                    sb.Length = last;
                    map.RemoveAt(last);
                }
                else
                {
                    AppendSpace(sb, map, i);
                }
                i = next;
                continue;
            }
            if (char.IsWhiteSpace(c))
                AppendSpace(sb, map, i);
            else if (c != SoftHyphen)
            {
                sb.Append(c);
                map.Add(i);
            }
            i++;
        }
        return new NormalizedText(sb.ToString(), [.. map]);
    }

    /// <summary>Maps a non-empty normalized range to the covering range of the original text.</summary>
    public (int Start, int Length) ToOriginal(int start, int length)
    {
        int first = _map[start];
        int last = _map[start + length - 1];
        return (first, last - first + 1);
    }

    /// <summary>Collapses whitespace the same way <see cref="Create"/> does, for literal patterns.</summary>
    public static string CollapseWhitespace(string s) => Create(s).Text.Trim();

    private static void AppendSpace(StringBuilder sb, List<int> map, int index)
    {
        if (sb.Length > 0 && sb[^1] != ' ')
        {
            sb.Append(' ');
            map.Add(index);
        }
    }

    private static bool IsHyphen(char c) => c is '-' or (char)0x2010 or (char)0x2011;
}
