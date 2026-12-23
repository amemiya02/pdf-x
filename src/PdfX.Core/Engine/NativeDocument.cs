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
    private nint _handle;

    private sealed class LoadedPage(nint handle, PageGeometry geometry, nint form)
    {
        public nint Handle { get; } = handle;
        public PageGeometry Geometry { get; } = geometry;
        public nint TextPage { get; set; }

        public void Close()
        {
            if (TextPage != 0)
                Pdfium.FPDFText_ClosePage(TextPage);
            if (form != 0)
                Pdfium.FORM_OnBeforeClosePage(Handle, form);
            Pdfium.FPDF_ClosePage(Handle);
        }
    }

    private NativeDocument(FileSource file, nint handle)
    {
        _file = file;
        _handle = handle;
        PageCount = Math.Max(0, Pdfium.FPDF_GetPageCount(handle));
        _pages = new LruCache<int, LoadedPage>(PageCacheSize, static p => p.Close());
        InitializeForm();
    }

    private readonly long _openedAt = Environment.TickCount64;
    /// <summary>Milliseconds until a page that was <see cref="LeftOut"/> is worth another attempt.</summary>
    internal static int OpenedAgainAfter { get; set; } = 2000;

    public int PageCount { get; }
    public long FileLength => _file.Length;
    /// <summary>The file it is read from.</summary>
    public FileSource Source => _file;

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
        return Open(file, password);
    }

    /// <summary>
    /// A second instance of this document, as it is in the file, read through the same open file.
    /// </summary>
    public NativeDocument OpenAgain(string? password) => Open(new FileSource(_file), password);

    private static NativeDocument Open(FileSource file, string? password)
    {
        nint handle = Pdfium.FPDF_LoadCustomDocument(file.Access, string.IsNullOrEmpty(password) ? null : password);
        if (handle == 0)
        {
            uint error = Pdfium.FPDF_GetLastError();
            bool unread = file.FailedReads > 0;
            file.Dispose();
            throw error switch
            {
                _ when unread => new PdfLoadException("The file could not be read."), // whatever PDFium made of that
                Pdfium.FPDF_ERR_PASSWORD => new PdfPasswordRequiredException(wrongPassword: !string.IsNullOrEmpty(password)),
                Pdfium.FPDF_ERR_FILE => new PdfLoadException("The file could not be read."),
                Pdfium.FPDF_ERR_FORMAT => new PdfLoadException("The file is not a PDF or is damaged.") { Problem = PdfLoadProblem.Damaged },
                Pdfium.FPDF_ERR_SECURITY => new PdfLoadException("The document uses an unsupported security handler.") { Problem = PdfLoadProblem.UnsupportedProtection },
                Pdfium.FPDF_ERR_PAGE => new PdfLoadException("The document's page tree is damaged.") { Problem = PdfLoadProblem.Damaged },
                _ => new PdfLoadException($"The document could not be loaded (PDFium error {error}).") { Problem = PdfLoadProblem.Damaged },
            };
        }
        var document = new NativeDocument(file, handle);
        if (file.FailedReads == 0) return document;
        document.Dispose(); // opened after a fashion, with who knows how many pages missing
        throw new PdfLoadException("The file could not be read.");
    }

    /// <summary>
    /// Something could not be read. PDFium keeps what it has made of that, a font without its letters or a form without some
    /// of its fields, for as long as the document is open: it has to be opened anew.
    /// </summary>
    public bool IsSpoilt { get; private set; }

    /// <summary>Its handle to the file has gone bad, say.</summary>
    public void GiveUp() => IsSpoilt = true;

    /// <summary>
    /// Asks something of the document. PDFium takes what it cannot read for empty: a drive that is gone for a moment would
    /// leave a page without its text or its pictures. That is an error here, whatever was asked for.
    /// </summary>
    /// <exception cref="PdfLoadException">With <see cref="PdfLoadProblem.Unreadable"/>: ask again later.</exception>
    public T Read<T>(Func<NativeDocument, T> work)
    {
        int failed = _file.FailedReads;
        T result;
        try { result = work(this); }
        catch (Exception ex) when (_file.FailedReads != failed && ex is not OperationCanceledException) { throw Unread(ex); }
        if (_file.FailedReads == failed) return result;
        (result as IDisposable)?.Dispose();
        throw Unread(null);

        PdfLoadException Unread(Exception? cause)
        {
            IsSpoilt = true;
            _pages.Clear();
            _formSupport = null;
            return new PdfLoadException("A part of the file could not be read.", cause);
        }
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

    /// <summary>
    /// Fills in the names of some pages, starting at <paramref name="first"/>. True when any of them is
    /// more than the page's number.
    /// </summary>
    public bool ReadPageLabels(string[] labels, int first, int count)
    {
        bool custom = false;
        Span<byte> buffer = stackalloc byte[128];
        for (int i = first; i < first + count; i++)
        {
            string number = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            uint bytes;
            fixed (byte* p = buffer)
                bytes = Pdfium.FPDF_GetPageLabel(_handle, i, p, (uint)buffer.Length);
            // A longer label than the buffer is left unwritten; nobody types one of those either.
            string label = bytes > 2 && bytes <= buffer.Length ? DecodeUtf16(buffer[..(int)bytes]).Trim() : "";
            labels[i] = label.Length > 0 ? label : number;
            custom |= labels[i] != number;
        }
        return custom;
    }

    public DocumentProperties ReadProperties()
    {
        int version = 0;
        Pdfium.FPDF_GetFileVersion(_handle, &version);
        return new DocumentProperties
        {
            Title = GetMetaText("Title"),
            Author = GetMetaText("Author"),
            Subject = GetMetaText("Subject"),
            Keywords = GetMetaText("Keywords"),
            Creator = GetMetaText("Creator"),
            Producer = GetMetaText("Producer"),
            Created = PdfDate.Parse(GetMetaText("CreationDate")),
            Modified = PdfDate.Parse(GetMetaText("ModDate")),
            PdfVersion = version > 0 ? $"{version / 10}.{version % 10}" : null,
            FileLength = FileLength,
            IsEncrypted = Pdfium.FPDF_GetSecurityHandlerRevision(_handle) >= 0,
            CanPrint = CanPrint,
        };
    }

    /// <summary>Bit 3 of the permission flags; every bit is set for an unprotected document.</summary>
    public bool CanPrint => (Pdfium.FPDF_GetDocPermissions(_handle) & 0x4) != 0;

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
                var matrix = ViewMatrix(request, page.Geometry);
                var clip = new Pdfium.FS_RECTF { left = 0, top = 0, right = request.Width, bottom = request.Height };
                Pdfium.FPDF_RenderPageBitmapWithMatrix(bitmap, page.Handle, &matrix, &clip, Pdfium.FPDF_ANNOT | Pdfium.FPDF_LCD_TEXT);
                if (_form != 0)
                {
                    bool sideways = ((int)request.Rotation & 1) != 0;
                    float w = sideways ? page.Geometry.Height : page.Geometry.Width, h = sideways ? page.Geometry.Width : page.Geometry.Height;
                    Pdfium.FPDF_FFLDraw(_form, bitmap, page.Handle, -request.X, -request.Y,
                        (int)MathF.Round(w * request.Scale), (int)MathF.Round(h * request.Scale), (int)request.Rotation, Pdfium.FPDF_LCD_TEXT);
                }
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

    /// <summary>
    /// PDFium pre-multiplies its own page→top-left display transform, so this matrix only turns,
    /// scales and scrolls the page as it is normally shown.
    /// </summary>
    private static Pdfium.FS_MATRIX ViewMatrix(TileRequest r, PageGeometry page)
    {
        float s = r.Scale, w = page.Width * s, h = page.Height * s;
        return r.Rotation switch
        {
            PageRotation.Quarter => new() { b = s, c = -s, e = h - r.X, f = -r.Y },
            PageRotation.Half => new() { a = -s, d = -s, e = w - r.X, f = h - r.Y },
            PageRotation.ThreeQuarter => new() { b = -s, c = s, e = -r.X, f = w - r.Y },
            _ => new() { a = s, d = s, e = -r.X, f = -r.Y },
        };
    }

    private LoadedPage GetPage(int index)
    {
        if ((uint)index >= (uint)PageCount)
            throw new ArgumentOutOfRangeException(nameof(index));
        if (_pages.TryGet(index, out var cached))
            return cached;
        if (_leftOut.Contains(index))
        {
            // Opening the document anew may well help, but not many times a second.
            if (Environment.TickCount64 - _openedAt > OpenedAgainAfter) IsSpoilt = true;
            throw new PdfLoadException("The page could not be read when a field on it was filled in.");
        }
        var page = LoadPage(index);
        _pages.Add(index, page);
        return page;
    }

    private LoadedPage LoadPage(int index)
    {
        nint handle = Pdfium.FPDF_LoadPage(_handle, index);
        if (handle == 0)
            throw new PdfLoadException($"Page {index + 1} could not be loaded.") { Problem = PdfLoadProblem.Damaged };
        if (_form != 0)
            Pdfium.FORM_OnAfterLoadPage(handle, _form);
        return new LoadedPage(handle, PageGeometry.FromPage(handle), _form);
    }

    private nint GetTextPage(LoadedPage page)
    {
        if (page.TextPage == 0)
        {
            page.TextPage = Pdfium.FPDFText_LoadPage(page.Handle);
            if (page.TextPage == 0)
                throw new PdfLoadException("The page text could not be loaded.") { Problem = PdfLoadProblem.Damaged };
        }
        return page.TextPage;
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
        CloseForm();
        Pdfium.FPDF_CloseDocument(_handle);
        FreeFormHost();
        _handle = 0;
        _file.Dispose();
    }
}
