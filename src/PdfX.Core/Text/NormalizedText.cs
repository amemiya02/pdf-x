using System.Buffers;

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

    // Text between two places where something was left out is moved as a whole, so only those places are kept.
    private readonly int[] _starts;  // normalized index from which…
    private readonly int[] _offsets; // …this has to be added to get the original one

    private NormalizedText(string text, int[] starts, int[] offsets)
    {
        Text = text;
        _starts = starts;
        _offsets = offsets;
    }

    public string Text { get; }

    public static NormalizedText Create(string original)
    {
        char[] buffer = ArrayPool<char>.Shared.Rent(original.Length);
        var starts = new List<int>();
        var offsets = new List<int>();
        int length = 0;
        for (int i = 0; i < original.Length;)
        {
            char c = original[i];
            if (c is '\r' or '\n')
            {
                int next = i;
                while (next < original.Length && original[next] is '\r' or '\n')
                    next++;
                if (length > 1 && IsHyphen(buffer[length - 1]) && char.IsLetter(buffer[length - 2])
                    && next < original.Length && char.IsLetter(original[next]))
                    length--;
                else
                    AppendSpace(i);
                i = next;
                continue;
            }
            if (char.IsWhiteSpace(c))
                AppendSpace(i);
            else if (c != SoftHyphen)
                Append(c, i);
            i++;
        }
        string text = new(buffer, 0, length);
        ArrayPool<char>.Shared.Return(buffer);
        return new NormalizedText(text, [.. starts], [.. offsets]);

        void AppendSpace(int index)
        {
            if (length > 0 && buffer[length - 1] != ' ') Append(' ', index);
        }

        void Append(char c, int index)
        {
            int offset = index - length;
            if (offsets.Count == 0 ? offset != 0 : offsets[^1] != offset)
            {
                if (starts.Count > 0 && starts[^1] == length) offsets[^1] = offset; // the one character it was for has been taken back
                else { starts.Add(length); offsets.Add(offset); }
            }
            buffer[length++] = c;
        }
    }

    /// <summary>Maps a non-empty normalized range to the covering range of the original text.</summary>
    public (int Start, int Length) ToOriginal(int start, int length)
    {
        int first = ToOriginal(start);
        return (first, ToOriginal(start + length - 1) - first + 1);
    }

    private int ToOriginal(int index)
    {
        int at = Array.BinarySearch(_starts, index);
        if (at < 0) at = ~at - 1;
        return at < 0 ? index : index + _offsets[at];
    }

    /// <summary>Collapses whitespace the same way <see cref="Create"/> does, for literal patterns.</summary>
    public static string CollapseWhitespace(string s) => Create(s).Text.Trim();

    private static bool IsHyphen(char c) => c is '-' or (char)0x2010 or (char)0x2011;
}
