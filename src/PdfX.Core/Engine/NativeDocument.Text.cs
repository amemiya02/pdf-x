using System.Text;
using PdfX.Core.Interop;
using PdfX.Core.Text;

namespace PdfX.Core.Engine;

internal sealed unsafe partial class NativeDocument
{
    public PageText ExtractText(int pageIndex)
    {
        LoadedPage page = GetPage(pageIndex);
        nint textPage = GetTextPage(page);
        PageGeometry geometry = page.Geometry;

        int count = Pdfium.FPDFText_CountChars(textPage);
        if (count <= 0)
            return new PageText(pageIndex, string.Empty, [], []);

        var text = new StringBuilder(count);
        var bounds = new List<PdfRect>(count);
        // Tight glyph boxes group lines more reliably than loose ones, which may follow tall font
        // bounding boxes into the neighbouring line; loose boxes give nicer selection height.
        var groupBounds = new List<PdfRect>(count);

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

            int units = AppendCodePoint(text, unicode);
            for (int u = 0; u < units; u++)
            {
                bounds.Add(loose);
                groupBounds.Add(tight);
            }
        }

        string s = text.ToString();
        PdfRect[] charBounds = [.. bounds];
        return new PageText(pageIndex, s, charBounds, TextLayout.BuildLines(s, charBounds, [.. groupBounds]));
    }

    private const char ReplacementChar = (char)0xFFFD;
    private const char SoftHyphen = (char)0x00AD;

    private static int AppendCodePoint(StringBuilder sb, uint value)
    {
        if (value == 0)
        {
            sb.Append(ReplacementChar);
            return 1;
        }
        if (value == 2)
        {
            // PDFium's marker for a line-end hyphen it has already joined across the break.
            sb.Append(SoftHyphen);
            return 1;
        }
        if (value <= 0xFFFF)
        {
            sb.Append((char)value);
            return 1;
        }
        if (value <= 0x10FFFF)
        {
            sb.Append(char.ConvertFromUtf32((int)value));
            return 2;
        }
        sb.Append(ReplacementChar);
        return 1;
    }
}
