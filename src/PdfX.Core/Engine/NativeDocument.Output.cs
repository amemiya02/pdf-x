using System.Globalization;
using System.Runtime.InteropServices;
using PdfX.Core.Interop;

namespace PdfX.Core.Engine;

// Writing and printing. Both change the document in memory (added annotations, flattened forms), so
// they only ever run on a private instance, never on the one being shown.
internal sealed unsafe partial class NativeDocument
{
    /// <summary>Adds standard highlight annotations, with appearances so every reader draws them alike.</summary>
    public void AddHighlights(IEnumerable<HighlightAnnotation> highlights, CancellationToken ct)
    {
        foreach (var onPage in highlights.GroupBy(h => h.PageIndex))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var highlight in onPage)
                AddHighlight(highlight);
            GenerateAppearances(onPage.Key);
        }
    }

    /// <summary>
    /// PDFium gives a highlight its appearance (tinted with Multiply, so the text stays readable) when
    /// it first draws it, and keeps it in the document. The API to set one by hand cannot ask for a
    /// blend mode, so draw the page once, into a single pixel.
    /// </summary>
    private void GenerateAppearances(int pageIndex)
    {
        if ((uint)pageIndex >= (uint)PageCount)
            return;
        uint pixel = 0;
        nint bitmap = Pdfium.FPDFBitmap_CreateEx(1, 1, Pdfium.FPDFBitmap_BGRA, &pixel, sizeof(uint));
        if (bitmap == 0)
            return;
        var matrix = new Pdfium.FS_MATRIX { a = 1, d = 1 };
        var clip = new Pdfium.FS_RECTF { right = 1, bottom = 1 };
        Pdfium.FPDF_RenderPageBitmapWithMatrix(bitmap, GetPage(pageIndex).Handle, &matrix, &clip, Pdfium.FPDF_ANNOT);
        Pdfium.FPDFBitmap_Destroy(bitmap);
    }

    private void AddHighlight(HighlightAnnotation highlight)
    {
        var rects = highlight.Rects.Where(r => !r.IsEmpty).ToList();
        if (rects.Count == 0 || (uint)highlight.PageIndex >= (uint)PageCount)
            return;

        LoadedPage page = GetPage(highlight.PageIndex);
        nint annot = Pdfium.FPDFPage_CreateAnnot(page.Handle, Pdfium.FPDF_ANNOT_HIGHLIGHT);
        if (annot == 0)
            throw new InvalidOperationException("PDFium could not create the annotation.");
        try
        {
            uint r = highlight.Rgb >> 16 & 0xFF, g = highlight.Rgb >> 8 & 0xFF, b = highlight.Rgb & 0xFF;
            Pdfium.FPDFAnnot_SetColor(annot, Pdfium.FPDFANNOT_COLORTYPE_Color, r, g, b, 255);
            Pdfium.FPDFAnnot_SetFlags(annot, Pdfium.FPDF_ANNOT_FLAG_PRINT);

            float left = float.MaxValue, bottom = float.MaxValue, right = float.MinValue, top = float.MinValue;
            foreach (var rect in rects)
            {
                var tl = page.Geometry.ToUserSpace(rect.X, rect.Y);
                var tr = page.Geometry.ToUserSpace(rect.Right, rect.Y);
                var bl = page.Geometry.ToUserSpace(rect.X, rect.Bottom);
                var br = page.Geometry.ToUserSpace(rect.Right, rect.Bottom);
                var quad = new Pdfium.FS_QUADPOINTSF
                {
                    x1 = tl.X, y1 = tl.Y, x2 = tr.X, y2 = tr.Y, x3 = bl.X, y3 = bl.Y, x4 = br.X, y4 = br.Y,
                };
                Pdfium.FPDFAnnot_AppendAttachmentPoints(annot, &quad);
                left = Math.Min(left, Math.Min(Math.Min(tl.X, tr.X), Math.Min(bl.X, br.X)));
                right = Math.Max(right, Math.Max(Math.Max(tl.X, tr.X), Math.Max(bl.X, br.X)));
                bottom = Math.Min(bottom, Math.Min(Math.Min(tl.Y, tr.Y), Math.Min(bl.Y, br.Y)));
                top = Math.Max(top, Math.Max(Math.Max(tl.Y, tr.Y), Math.Max(bl.Y, br.Y)));
            }
            var bounds = new Pdfium.FS_RECTF { left = left, top = top, right = right, bottom = bottom };
            Pdfium.FPDFAnnot_SetRect(annot, &bounds);

            if (!string.IsNullOrWhiteSpace(highlight.Note))
                Pdfium.FPDFAnnot_SetStringValue(annot, "Contents", highlight.Note);
            Pdfium.FPDFAnnot_SetStringValue(annot, "NM", Guid.NewGuid().ToString("D"));
            Pdfium.FPDFAnnot_SetStringValue(annot, "M", DateTime.UtcNow.ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture));
        }
        finally
        {
            Pdfium.FPDFPage_CloseAnnot(annot);
        }
    }

    /// <summary>Writes the whole document, including anything added to it. Cancelling stops at the next block.</summary>
    public void Save(Stream output, CancellationToken ct)
    {
        var sink = new SaveTarget(output, ct);
        GCHandle self = GCHandle.Alloc(sink);
        try
        {
            var write = new Pdfium.FPDF_FILEWRITE { version = 1, WriteBlock = &WriteBlock, Target = GCHandle.ToIntPtr(self) };
            // Not incremental: PDFium's incremental mode leaves out changed objects that already existed,
            // which includes the pages the annotations were added to.
            bool ok = Pdfium.FPDF_SaveAsCopy(_handle, &write, Pdfium.FPDF_NO_INCREMENTAL) != 0;
            ct.ThrowIfCancellationRequested();
            if (sink.Error is { } error)
                throw new IOException(error.Message, error);
            if (!ok)
                throw new IOException("PDFium could not write the document.");
        }
        finally
        {
            self.Free();
        }
    }

    private sealed class SaveTarget(Stream stream, CancellationToken ct)
    {
        public Stream Stream { get; } = stream;
        public CancellationToken Cancelled { get; } = ct;
        public Exception? Error { get; set; }
    }

    [UnmanagedCallersOnly]
    private static int WriteBlock(Pdfium.FPDF_FILEWRITE* self, void* data, uint size)
    {
        var target = (SaveTarget)GCHandle.FromIntPtr(self->Target).Target!;
        if (target.Cancelled.IsCancellationRequested)
            return 0;
        try
        {
            target.Stream.Write(new ReadOnlySpan<byte>(data, checked((int)size)));
            return 1;
        }
        catch (Exception ex)
        {
            // An exception must never unwind into native code; Save rethrows it.
            target.Error = ex;
            return 0;
        }
    }

    /// <summary>Size of a page as shown, available without keeping it loaded.</summary>
    public PdfSize SizeOf(int pageIndex)
    {
        Pdfium.FS_SIZEF size;
        return Pdfium.FPDF_GetPageSizeByIndexF(_handle, pageIndex, &size) != 0 && size.width > 0 && size.height > 0
            ? new PdfSize(size.width, size.height)
            : new PdfSize(612, 792);
    }

    /// <summary>Draws a page into a GDI device context. Form fields are first merged into the page.</summary>
    public void Print(nint hdc, int pageIndex, int x, int y, int width, int height, int quarterTurns)
    {
        // The form module only draws into bitmaps, so on paper the fields have to be page content.
        // Flattening rewrites the page, which takes effect the next time it is loaded.
        LoadedPage page = GetPage(pageIndex);
        if (_form != 0 && Pdfium.FPDFPage_Flatten(page.Handle, Pdfium.FLAT_PRINT) == FlattenSuccess)
        {
            _pages.Clear();
            page = GetPage(pageIndex);
        }
        if (Pdfium.FPDF_RenderPage(hdc, page.Handle, x, y, width, height, quarterTurns, Pdfium.FPDF_ANNOT | Pdfium.FPDF_PRINTING) == 0)
            throw new InvalidOperationException($"Page {pageIndex + 1} could not be printed.");
    }

    private const int FlattenSuccess = 1;
}
