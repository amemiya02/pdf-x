using System.Buffers;
using PdfX.Core.Interop;
using PdfX.Core.Text;

namespace PdfX.Core.Engine;

internal sealed unsafe partial class NativeDocument
{
    /// <summary>The text of a page with the place of every character.</summary>
    public PageText ExtractText(int pageIndex) =>
        Extract(GetPage(pageIndex), pageIndex, static (page, text, places, lines) => new PageText(page, text, places.ToArray(), lines));

    /// <summary>The text of a page and its lines alone, which leaves nothing large behind for each of a thousand pages.</summary>
    public PageProse ExtractProse(int pageIndex) =>
        Extract(GetPage(pageIndex), pageIndex, static (page, text, _, lines) => new PageProse(page, text, lines));

    private delegate T Finish<T>(int pageIndex, string text, ReadOnlySpan<PdfRect> places, TextLine[] lines);

    private T Extract<T>(LoadedPage page, int pageIndex, Finish<T> finish)
    {
        nint textPage = GetTextPage(page);
        PageGeometry geometry = page.Geometry;

        int count = Pdfium.FPDFText_CountChars(textPage);
        if (count <= 0)
            return finish(pageIndex, string.Empty, [], []);

        // A character outside the Basic Multilingual Plane takes two places.
        char[] text = ArrayPool<char>.Shared.Rent(count * 2);
        PdfRect[] places = ArrayPool<PdfRect>.Shared.Rent(count * 2);
        // Tight glyph boxes group lines more reliably than loose ones, which may follow tall font
        // bounding boxes into the neighbouring line; loose boxes give nicer selection height.
        PdfRect[] tightPlaces = ArrayPool<PdfRect>.Shared.Rent(count * 2);
        try
        {
            int length = 0;
            for (int i = 0; i < count; i++)
            {
                uint unicode = Pdfium.FPDFText_GetUnicode(textPage, i);
                PdfRect loose = default, tight = default;
                if (Pdfium.FPDFText_IsGenerated(textPage, i) != 1)
                {
                    double l, r, b, t;
                    if (Pdfium.FPDFText_GetCharBox(textPage, i, &l, &r, &b, &t) != 0)
                        tight = geometry.ToTopLeft(l, t, r, b);
                    Pdfium.FS_RECTF box;
                    if (Pdfium.FPDFText_GetLooseCharBox(textPage, i, &box) != 0)
                        loose = geometry.ToTopLeft(box.left, box.top, box.right, box.bottom);
                    if (loose.IsEmpty)
                        loose = tight;
                    if (tight.IsEmpty || tight.Height < loose.Height * 0.05f)
                        tight = loose;
                }

                for (int end = length + Encode(unicode, text.AsSpan(length)); length < end; length++)
                {
                    places[length] = loose;
                    tightPlaces[length] = tight;
                }
            }

            string s = new(text, 0, length);
            var all = places.AsSpan(0, length);
            return finish(pageIndex, s, all, TextLayout.BuildLines(s, all, tightPlaces.AsSpan(0, length)));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(text);
            ArrayPool<PdfRect>.Shared.Return(places);
            ArrayPool<PdfRect>.Shared.Return(tightPlaces);
        }
    }

    private const char ReplacementChar = (char)0xFFFD;
    private const char SoftHyphen = (char)0x00AD;

    /// <summary>Writes one character and returns how many places it takes.</summary>
    private static int Encode(uint value, Span<char> target)
    {
        if (value is > 0xFFFF and <= 0x10FFFF)
            return new System.Text.Rune(value).EncodeToUtf16(target);
        target[0] = value switch
        {
            0 or > 0x10FFFF => ReplacementChar,
            2 => SoftHyphen, // PDFium's marker for a line-end hyphen it has already joined across the break
            _ => (char)value,
        };
        return 1;
    }
}
