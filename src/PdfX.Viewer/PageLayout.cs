using PdfX.Core;
using Windows.Foundation;

namespace PdfX.Viewer;

/// <summary>
/// Continuous vertical layout of all pages at 100 % zoom, in DIPs, arranged in rows of one page
/// (<see cref="PageSpread.Single"/>) or two facing pages. In a spread the pages of a row meet at a
/// spine down the middle of the layout, so left-hand and right-hand pages line up from row to row
/// even when their sizes differ; a row's pages share its top edge. Row tops are a prefix-sum
/// array, so lookups are a binary search. This is the only place that knows about
/// <see cref="Rotation"/>: positions on a page go in and out in points of the page as it is stored.
/// </summary>
internal sealed class PageLayout
{
    public const double DipPerPt = 96.0 / 72.0;
    public const double PtPerDip = 72.0 / 96.0;

    public static readonly PageLayout Empty = new(Array.Empty<PdfSize>(), 16, 12, PageSpread.Single);

    private readonly double[] _lefts;
    private readonly double[] _widths;
    private readonly double[] _heights;
    private readonly float[] _ptWidths;   // of the page as stored; _widths/_heights are as turned
    private readonly float[] _ptHeights;
    private readonly int[] _rowOf;        // page → row
    private readonly int[] _rowStart;     // row → first page
    private readonly double[] _rowTops;   // row → top
    private readonly double[] _rowHeights;

    public PageLayout(IReadOnlyList<PdfSize> sizes, double padding, double gap, PageSpread spread, PageRotation rotation = PageRotation.None)
    {
        int n = sizes.Count;
        Count = n; Padding = padding; Gap = gap; Spread = n < 2 ? PageSpread.Single : spread; Rotation = rotation;
        _lefts = new double[n]; _widths = new double[n]; _heights = new double[n];
        _ptWidths = new float[n]; _ptHeights = new float[n]; _rowOf = new int[n];

        double maxW = 0, maxH = 0, maxLeftW = 0, maxRightW = 0;
        for (int i = 0; i < n; i++)
        {
            float pw = sizes[i].Width > 0 ? sizes[i].Width : 612f;
            float ph = sizes[i].Height > 0 ? sizes[i].Height : 792f;
            _ptWidths[i] = pw; _ptHeights[i] = ph;
            double w = TurnedWidthPt(i) * DipPerPt, h = TurnedHeightPt(i) * DipPerPt;
            _widths[i] = w; _heights[i] = h;
            maxW = Math.Max(maxW, w); maxH = Math.Max(maxH, h);
            if (IsRightHand(i)) maxRightW = Math.Max(maxRightW, w); else maxLeftW = Math.Max(maxLeftW, w);
        }
        MaxPageWidth = maxW; MaxPageHeight = maxH;

        // Rows: a page starts a new row unless it is the right-hand partner of the page before.
        var rowStart = new List<int>(Spread == PageSpread.Single ? n : n / 2 + 1);
        for (int i = 0; i < n; i++)
        {
            bool joinsPrevious = Spread != PageSpread.Single && i > 0 && IsRightHand(i) && !IsRightHand(i - 1);
            if (!joinsPrevious) rowStart.Add(i);
            _rowOf[i] = rowStart.Count - 1;
        }
        _rowStart = [.. rowStart];
        _rowTops = new double[_rowStart.Length];
        _rowHeights = new double[_rowStart.Length];

        double y = padding;
        for (int r = 0; r < _rowStart.Length; r++)
        {
            double h = 0;
            for (int i = _rowStart[r]; i < RowEnd(r); i++) h = Math.Max(h, _heights[i]);
            _rowTops[r] = y; _rowHeights[r] = h;
            y += h + (r < _rowStart.Length - 1 ? gap : 0);
        }

        if (Spread == PageSpread.Single)
        {
            Width = n == 0 ? 0 : maxW + 2 * padding;
            for (int i = 0; i < n; i++) _lefts[i] = (Width - _widths[i]) * 0.5;
        }
        else
        {
            // Symmetric about the spine, so a spread sits centred in the window.
            double half = Math.Max(maxLeftW, maxRightW);
            double spineGap = gap * 0.5;
            Width = 2 * (half + padding) + spineGap;
            double spine = Width * 0.5;
            for (int i = 0; i < n; i++)
                _lefts[i] = IsRightHand(i) ? spine + spineGap * 0.5 : spine - spineGap * 0.5 - _widths[i];
        }
        Height = n == 0 ? 0 : y + padding;
    }

    /// <summary>
    /// The rows for a presentation: the one holding <paramref name="page"/> centred on a surface that
    /// fills the viewport at <see cref="FittedZoom"/>, its pages touching. The other rows lie outside
    /// the surface, in order, so lookups by height keep working and no neighbour can ever show.
    /// </summary>
    private PageLayout(PageLayout rows, int page, double viewportWidth, double viewportHeight)
    {
        Count = rows.Count; Spread = rows.Spread; Rotation = rows.Rotation;
        MaxPageWidth = rows.MaxPageWidth; MaxPageHeight = rows.MaxPageHeight;
        _widths = rows._widths; _heights = rows._heights; _ptWidths = rows._ptWidths; _ptHeights = rows._ptHeights;
        _rowOf = rows._rowOf; _rowStart = rows._rowStart; _rowHeights = rows._rowHeights;

        FittedZoom = rows.RowZoom(page, viewportWidth, viewportHeight);
        Width = viewportWidth / FittedZoom; Height = viewportHeight / FittedZoom;
        Gap = Height;
        _lefts = new double[Count];
        for (int r = 0; r < _rowStart.Length; r++)
        {
            double x = (Width - RowWidth(r)) * 0.5;
            for (int i = _rowStart[r]; i < RowEnd(r); i++) { _lefts[i] = x; x += _widths[i]; }
        }
        int shown = _rowOf[page];
        _rowTops = new double[_rowStart.Length];
        _rowTops[shown] = (Height - _rowHeights[shown]) * 0.5;
        for (int r = shown - 1; r >= 0; r--) _rowTops[r] = _rowTops[r + 1] - Gap - _rowHeights[r];
        for (int r = shown + 1; r < _rowTops.Length; r++) _rowTops[r] = _rowTops[r - 1] + _rowHeights[r - 1] + Gap;
    }

    public PageLayout Present(int page, double viewportWidth, double viewportHeight) => new(this, page, viewportWidth, viewportHeight);

    public int Count { get; }
    public double Padding { get; }
    public double Gap { get; }
    public PageSpread Spread { get; }
    public PageRotation Rotation { get; }
    /// <summary>The pages lie on their side: page x runs down or up the screen.</summary>
    public bool IsSideways => Rotation is PageRotation.Quarter or PageRotation.ThreeQuarter;
    /// <summary>Zoom at which a presentation layout fills the viewport.</summary>
    public double FittedZoom { get; } = 1;
    public double Width { get; }
    public double Height { get; }
    public double MaxPageWidth { get; }
    public double MaxPageHeight { get; }

    /// <summary>Right-hand page of a spread: odd pages in two-page view, even pages (the cover first) in book view.</summary>
    private bool IsRightHand(int i) => Spread switch
    {
        PageSpread.TwoPage => i % 2 == 1,
        PageSpread.Book => i % 2 == 0,
        _ => false,
    };

    private int RowEnd(int r) => r + 1 < _rowStart.Length ? _rowStart[r + 1] : Count;

    private double RowWidth(int r)
    {
        double w = 0;
        for (int i = _rowStart[r]; i < RowEnd(r); i++) w += _widths[i];
        return w;
    }

    /// <summary>Zoom at which the row holding page <paramref name="i"/> just fits, its pages touching. A ScrollViewer goes no lower than 0.1.</summary>
    public double RowZoom(int i, double viewportWidth, double viewportHeight)
        => Math.Max(0.1, Math.Min(viewportWidth / RowWidth(_rowOf[i]), viewportHeight / RowHeight(i)));

    public double Top(int i) => _rowTops[_rowOf[i]];
    public double Bottom(int i) => Top(i) + _heights[i];
    public double Left(int i) => _lefts[i];
    public double PageWidth(int i) => _widths[i];
    public double PageHeight(int i) => _heights[i];
    /// <summary>Size of the page as stored, which page coordinates refer to. For the size on screen see <see cref="TurnedWidthPt"/>.</summary>
    public float PageWidthPt(int i) => _ptWidths[i];
    public float PageHeightPt(int i) => _ptHeights[i];
    public float TurnedWidthPt(int i) => IsSideways ? _ptHeights[i] : _ptWidths[i];
    public float TurnedHeightPt(int i) => IsSideways ? _ptWidths[i] : _ptHeights[i];

    public Rect PageRect(int i) => new(_lefts[i], Top(i), _widths[i], _heights[i]);

    /// <summary>Height of the row holding page <paramref name="i"/> (its tallest page).</summary>
    public double RowHeight(int i) => _rowHeights[_rowOf[i]];
    public double RowBottom(int i) => Top(i) + RowHeight(i);
    /// <summary>First page of the row holding page <paramref name="i"/>.</summary>
    public int RowFirst(int i) => _rowStart[_rowOf[i]];
    /// <summary>Last page of the row holding page <paramref name="i"/>.</summary>
    public int RowLast(int i) => RowEnd(_rowOf[i]) - 1;
    /// <summary>First page of the next row, or <paramref name="i"/>'s row start when it is the last row.</summary>
    public int NextRowFirst(int i) { int r = _rowOf[i]; return r + 1 < _rowStart.Length ? _rowStart[r + 1] : _rowStart[r]; }
    /// <summary>First page of the previous row, or 0.</summary>
    public int PreviousRowFirst(int i) { int r = _rowOf[i]; return r > 0 ? _rowStart[r - 1] : 0; }

    private int RowAt(double y)
    {
        int lo = 0, hi = _rowStart.Length - 1;
        if (hi < 0) return -1;
        if (y <= _rowTops[0]) return 0;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_rowTops[mid] <= y) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    private int NearestRowAt(double y)
    {
        int r = RowAt(y);
        if (r < 0) return -1;
        if (r < _rowStart.Length - 1 && y > _rowTops[r] + _rowHeights[r] + Gap * 0.5) return r + 1;
        return r;
    }

    /// <summary>First page of the last row whose top is at or above <paramref name="y"/>. Iterating from here visits every page from that height down.</summary>
    public int PageAt(double y) { int r = RowAt(y); return r < 0 ? -1 : _rowStart[r]; }

    /// <summary>Last page of the last row whose top is at or above <paramref name="y"/>.</summary>
    public int LastPageAt(double y) { int r = RowAt(y); return r < 0 ? -1 : RowEnd(r) - 1; }

    /// <summary>First page of the row whose vertical span (extended to the middle of the gaps) contains y.</summary>
    public int NearestPageAt(double y) { int r = NearestRowAt(y); return r < 0 ? -1 : _rowStart[r]; }

    /// <summary>The page under or beside a content point: the row by height, then the page by horizontal distance.</summary>
    public int PageAt(Point content) { int r = RowAt(content.Y); return r < 0 ? -1 : ClosestInRow(r, content.X); }

    /// <summary>Like <see cref="PageAt(Point)"/>, with rows extended to the middle of the gaps.</summary>
    public int NearestPageAt(Point content) { int r = NearestRowAt(content.Y); return r < 0 ? -1 : ClosestInRow(r, content.X); }

    private int ClosestInRow(int r, double x)
    {
        int best = _rowStart[r];
        double bestDistance = double.MaxValue;
        for (int i = _rowStart[r]; i < RowEnd(r); i++)
        {
            double d = x < _lefts[i] ? _lefts[i] - x : x > _lefts[i] + _widths[i] ? x - _lefts[i] - _widths[i] : 0;
            if (d < bestDistance) { bestDistance = d; best = i; }
        }
        return best;
    }

    public PdfPoint ToPage(int i, Point content)
    {
        double x = (content.X - Left(i)) * PtPerDip, y = (content.Y - Top(i)) * PtPerDip;
        (x, y) = Rotation switch
        {
            PageRotation.Quarter => (y, _ptHeights[i] - x),
            PageRotation.Half => (_ptWidths[i] - x, _ptHeights[i] - y),
            PageRotation.ThreeQuarter => (_ptWidths[i] - y, x),
            _ => (x, y),
        };
        return new((float)x, (float)y);
    }

    public Point ToContent(int i, float x, float y)
    {
        (double tx, double ty) = Rotation switch
        {
            PageRotation.Quarter => ((double)_ptHeights[i] - y, x),
            PageRotation.Half => ((double)_ptWidths[i] - x, (double)_ptHeights[i] - y),
            PageRotation.ThreeQuarter => (y, (double)_ptWidths[i] - x),
            _ => (x, y),
        };
        return new(Left(i) + tx * DipPerPt, Top(i) + ty * DipPerPt);
    }

    public Rect ToContent(int i, PdfRect r)
    {
        Point a = ToContent(i, r.X, r.Y), b = ToContent(i, r.X + Math.Max(0, r.Width), r.Y + Math.Max(0, r.Height));
        return new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }
}
