using PdfX.Core.Interop;

namespace PdfX.Core.Engine;

/// <summary>
/// Affine map between PDF user space of one page and the public top-left, rotation-applied point
/// space. Derived from <c>FPDF_PageToDevice</c> so crop-box offsets and /Rotate are handled
/// exactly the way PDFium renders them.
/// </summary>
internal readonly struct PageGeometry
{
    // top-left = (a*x + c*y + e, b*x + d*y + f) for user-space (x, y).
    private readonly double _a, _b, _c, _d, _e, _f;

    public float Width { get; }
    public float Height { get; }
    /// <summary>Page /Rotate in quarter turns clockwise (0..3).</summary>
    public int Rotation { get; }
    public bool IsValid => Width > 0 && Height > 0;

    private PageGeometry(float width, float height, int rotation,
        double a, double b, double c, double d, double e, double f)
    {
        Width = width; Height = height; Rotation = rotation;
        _a = a; _b = b; _c = c; _d = d; _e = e; _f = f;
    }

    public static unsafe PageGeometry FromPage(nint page)
    {
        float width = Pdfium.FPDF_GetPageWidthF(page);
        float height = Pdfium.FPDF_GetPageHeightF(page);
        int rotation = Pdfium.FPDFPage_GetRotation(page) & 3;
        if (!(width > 0) || !(height > 0))
            return new PageGeometry(Math.Max(width, 1), Math.Max(height, 1), rotation, 1, 0, 0, -1, 0, Math.Max(height, 1));

        // FPDF_PageToDevice returns integers: sample on a 64x oversampled device so the derived
        // matrix is accurate to ~1/128 pt.
        const int Oversample = 64;
        const double Probe = 1000;
        int sizeX = (int)Math.Round(width * Oversample), sizeY = (int)Math.Round(height * Oversample);
        int x0, y0, x1, y1, x2, y2;
        Pdfium.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, 0, 0, &x0, &y0);
        Pdfium.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, Probe, 0, &x1, &y1);
        Pdfium.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, 0, Probe, &x2, &y2);

        double scaleX = (double)width / sizeX, scaleY = (double)height / sizeY;
        double a = Snap((x1 - x0) * scaleX / Probe), b = Snap((y1 - y0) * scaleY / Probe);
        double c = Snap((x2 - x0) * scaleX / Probe), d = Snap((y2 - y0) * scaleY / Probe);
        return new PageGeometry(width, height, rotation, a, b, c, d, x0 * scaleX, y0 * scaleY);
    }

    // Page rotations are quarter turns, so coefficients are exactly -1, 0 or 1 barring rounding.
    private static double Snap(double v)
    {
        double r = Math.Round(v);
        return Math.Abs(v - r) < 1e-3 ? r : v;
    }

    public PdfPoint ToTopLeft(double x, double y) =>
        new((float)(_a * x + _c * y + _e), (float)(_b * x + _d * y + _f));

    /// <summary>The inverse of <see cref="ToTopLeft(double, double)"/>, for writing back into the file.</summary>
    public (float X, float Y) ToUserSpace(double x, double y)
    {
        double det = _a * _d - _b * _c;
        double dx = x - _e, dy = y - _f;
        return ((float)((_d * dx - _c * dy) / det), (float)((_a * dy - _b * dx) / det));
    }

    /// <summary>Converts a user-space rectangle given by two opposite corners.</summary>
    public PdfRect ToTopLeft(double left, double top, double right, double bottom)
    {
        PdfPoint p1 = ToTopLeft(left, top), p2 = ToTopLeft(right, bottom);
        float x = MathF.Min(p1.X, p2.X), y = MathF.Min(p1.Y, p2.Y);
        return new PdfRect(x, y, MathF.Abs(p1.X - p2.X), MathF.Abs(p1.Y - p2.Y));
    }
}
