using PdfX.Core;
using Windows.Foundation;

namespace PdfX.Viewer;

/// <summary>
/// Continuous vertical layout of all pages at 100 % zoom, in DIPs. Pages are horizontally centred.
/// Page tops are a prefix-sum array so lookups are a binary search.
/// </summary>
internal sealed class PageLayout
{
    public const double DipPerPt = 96.0 / 72.0;
    public const double PtPerDip = 72.0 / 96.0;

    public static readonly PageLayout Empty = new(Array.Empty<PdfSize>(), 16, 12);

    private readonly double[] _tops;
    private readonly double[] _widths;
    private readonly double[] _heights;
    private readonly float[] _ptWidths;
    private readonly float[] _ptHeights;

    public PageLayout(IReadOnlyList<PdfSize> sizes, double padding, double gap)
    {
        int n = sizes.Count;
        Count = n; Padding = padding; Gap = gap;
        _tops = new double[n]; _widths = new double[n]; _heights = new double[n];
        _ptWidths = new float[n]; _ptHeights = new float[n];
        double y = padding, maxW = 0, maxH = 0;
        for (int i = 0; i < n; i++)
        {
            float pw = sizes[i].Width > 0 ? sizes[i].Width : 612f;
            float ph = sizes[i].Height > 0 ? sizes[i].Height : 792f;
            _ptWidths[i] = pw; _ptHeights[i] = ph;
            double w = pw * DipPerPt, h = ph * DipPerPt;
            _tops[i] = y; _widths[i] = w; _heights[i] = h;
            if (w > maxW) maxW = w;
            if (h > maxH) maxH = h;
            y += h + (i < n - 1 ? gap : 0);
        }
        MaxPageWidth = maxW; MaxPageHeight = maxH;
        Width = n == 0 ? 0 : maxW + 2 * padding;
        Height = n == 0 ? 0 : y + padding;
    }

    public int Count { get; }
    public double Padding { get; }
    public double Gap { get; }
    public double Width { get; }
    public double Height { get; }
    public double MaxPageWidth { get; }
    public double MaxPageHeight { get; }

    public double Top(int i) => _tops[i];
    public double Bottom(int i) => _tops[i] + _heights[i];
    public double Left(int i) => (Width - _widths[i]) * 0.5;
    public double PageWidth(int i) => _widths[i];
    public double PageHeight(int i) => _heights[i];
    public float PageWidthPt(int i) => _ptWidths[i];
    public float PageHeightPt(int i) => _ptHeights[i];

    public Rect PageRect(int i) => new(Left(i), _tops[i], _widths[i], _heights[i]);

    /// <summary>Last page whose top is at or above <paramref name="y"/> (clamped to valid pages).</summary>
    public int PageAt(double y)
    {
        int lo = 0, hi = Count - 1;
        if (hi < 0) return -1;
        if (y <= _tops[0]) return 0;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_tops[mid] <= y) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>Page whose vertical span (extended to the middle of the gaps) contains y.</summary>
    public int NearestPageAt(double y)
    {
        int i = PageAt(y);
        if (i < 0) return -1;
        if (i < Count - 1 && y > Bottom(i) + Gap * 0.5) return i + 1;
        return i;
    }

    public PdfPoint ToPage(int i, Point content)
        => new((float)((content.X - Left(i)) * PtPerDip), (float)((content.Y - _tops[i]) * PtPerDip));

    public Point ToContent(int i, float x, float y)
        => new(Left(i) + x * DipPerPt, _tops[i] + y * DipPerPt);

    public Rect ToContent(int i, PdfRect r)
        => new(Left(i) + r.X * DipPerPt, _tops[i] + r.Y * DipPerPt,
               Math.Max(0, r.Width * DipPerPt), Math.Max(0, r.Height * DipPerPt));
}
