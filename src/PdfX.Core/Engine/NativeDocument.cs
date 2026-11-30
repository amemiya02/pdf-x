using System.Text;
using PdfX.Core.Interop;

namespace PdfX.Core.Engine;

/// <summary>
/// Native state of one open document. Owned by, and only ever touched on, the PDFium thread.
/// </summary>
internal sealed unsafe partial class NativeDocument : IDisposable
{
    private const int PageCacheSize = 8;

    private readonly FileSource _file;
    private readonly LruCache<int, LoadedPage> _pages;
    private readonly PageGeometry[] _geometry;
    private nint _handle;

    private sealed class LoadedPage(nint handle, PageGeometry geometry)
    {
        public nint Handle { get; } = handle;
        public PageGeometry Geometry { get; } = geometry;
        public nint TextPage { get; set; }

        public void Close()
        {
            if (TextPage != 0)
                Pdfium.FPDFText_ClosePage(TextPage);
            Pdfium.FPDF_ClosePage(Handle);
        }
    }

    private NativeDocument(FileSource file, nint handle)
    {
        _file = file;
        _handle = handle;
        PageCount = Math.Max(0, Pdfium.FPDF_GetPageCount(handle));
        _geometry = new PageGeometry[PageCount];
        _pages = new LruCache<int, LoadedPage>(PageCacheSize, static p => p.Close());
    }

    public int PageCount { get; }
    public long FileLength => _file.Length;

    public static NativeDocument Open(string path, string? password)
    {
        FileSource file;
        try
        {
            file = new FileSource(path);
        }
        catch (PdfLoadException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PdfLoadException($"The file could not be opened: {ex.Message}", ex);
        }

        nint handle = Pdfium.FPDF_LoadCustomDocument(file.Access, string.IsNullOrEmpty(password) ? null : password);
        if (handle == 0)
        {
            uint error = Pdfium.FPDF_GetLastError();
            file.Dispose();
            throw error switch
            {
                Pdfium.FPDF_ERR_PASSWORD => new PdfPasswordRequiredException(wrongPassword: !string.IsNullOrEmpty(password)),
                Pdfium.FPDF_ERR_FILE => new PdfLoadException("The file could not be read."),
                Pdfium.FPDF_ERR_FORMAT => new PdfLoadException("The file is not a PDF or is damaged."),
                Pdfium.FPDF_ERR_SECURITY => new PdfLoadException("The document uses an unsupported security handler."),
                Pdfium.FPDF_ERR_PAGE => new PdfLoadException("The document's page tree is damaged."),
                _ => new PdfLoadException($"The document could not be loaded (PDFium error {error})."),
            };
        }
        return new NativeDocument(file, handle);
    }

    public PdfSize[] ReadPageSizes()
    {
        var sizes = new PdfSize[PageCount];
        for (int i = 0; i < sizes.Length; i++)
        {
            Pdfium.FS_SIZEF size;
            // Width/height come back with /Rotate already applied.
            sizes[i] = Pdfium.FPDF_GetPageSizeByIndexF(_handle, i, &size) != 0 && size.width > 0 && size.height > 0
                ? new PdfSize(size.width, size.height)
                : new PdfSize(612, 792);
        }
        return sizes;
    }

    public string? GetMetaText(string tag)
    {
        uint bytes = Pdfium.FPDF_GetMetaText(_handle, tag, null, 0);
        if (bytes <= 2)
            return null;
        var buffer = new byte[bytes];
        fixed (byte* p = buffer)
            Pdfium.FPDF_GetMetaText(_handle, tag, p, bytes);
        string value = DecodeUtf16(buffer).Trim();
        return value.Length == 0 ? null : value;
    }

    public RenderedTile Render(TileRequest request)
    {
        LoadedPage page = GetPage(request.PageIndex);
        int stride = request.Width * 4;
        long bytes = (long)stride * request.Height;
        nint pixels = PixelPool.Rent(bytes);
        try
        {
            nint bitmap = Pdfium.FPDFBitmap_CreateEx(request.Width, request.Height, Pdfium.FPDFBitmap_BGRA, (void*)pixels, stride);
            if (bitmap == 0)
                throw new InvalidOperationException("PDFium could not create the bitmap.");
            try
            {
                Pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, request.Width, request.Height, 0xFFFFFFFF);
                // PDFium pre-multiplies its own page→top-left display transform, so this matrix only
                // scales and scrolls within the rotated page.
                var matrix = new Pdfium.FS_MATRIX { a = request.Scale, d = request.Scale, e = -request.X, f = -request.Y };
                var clip = new Pdfium.FS_RECTF { left = 0, top = 0, right = request.Width, bottom = request.Height };
                Pdfium.FPDF_RenderPageBitmapWithMatrix(bitmap, page.Handle, &matrix, &clip, Pdfium.FPDF_ANNOT | Pdfium.FPDF_LCD_TEXT);
            }
            finally
            {
                Pdfium.FPDFBitmap_Destroy(bitmap);
            }
            return new RenderedTile(request, pixels, request.Width, request.Height, stride);
        }
        catch
        {
            PixelPool.Return(pixels, bytes);
            throw;
        }
    }

    private LoadedPage GetPage(int index)
    {
        if ((uint)index >= (uint)PageCount)
            throw new ArgumentOutOfRangeException(nameof(index));
        if (_pages.TryGet(index, out var cached))
            return cached;

        nint handle = Pdfium.FPDF_LoadPage(_handle, index);
        if (handle == 0)
            throw new PdfLoadException($"Page {index + 1} could not be loaded.");
        var page = new LoadedPage(handle, GeometryOf(index, handle));
        _pages.Add(index, page);
        return page;
    }

    private nint GetTextPage(LoadedPage page)
    {
        if (page.TextPage == 0)
        {
            page.TextPage = Pdfium.FPDFText_LoadPage(page.Handle);
            if (page.TextPage == 0)
                throw new PdfLoadException("The page text could not be loaded.");
        }
        return page.TextPage;
    }

    private PageGeometry GeometryOf(int index, nint handle)
    {
        ref PageGeometry slot = ref _geometry[index];
        if (!slot.IsValid)
            slot = PageGeometry.FromPage(handle);
        return slot;
    }

    /// <summary>
    /// Geometry of any page without disturbing the page LRU: callers may still be using a cached
    /// page handle, so a lookup must never evict it.
    /// </summary>
    private PageGeometry GetGeometry(int index)
    {
        if (_geometry[index].IsValid)
            return _geometry[index];
        if (_pages.TryGet(index, out var cached))
            return cached.Geometry;
        nint handle = Pdfium.FPDF_LoadPage(_handle, index);
        if (handle == 0)
            return default;
        try
        {
            return GeometryOf(index, handle);
        }
        finally
        {
            Pdfium.FPDF_ClosePage(handle);
        }
    }

    private static string DecodeUtf16(ReadOnlySpan<byte> bytes)
    {
        int length = bytes.Length & ~1;
        string s = Encoding.Unicode.GetString(bytes[..length]);
        int nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }

    public void Dispose()
    {
        if (_handle == 0)
            return;
        _pages.Clear();
        Pdfium.FPDF_CloseDocument(_handle);
        _handle = 0;
        _file.Dispose();
    }
}
