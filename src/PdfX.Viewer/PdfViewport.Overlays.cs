using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using PdfX.Core;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace PdfX.Viewer;

public sealed partial class PdfViewport
{
    private static readonly Color HitColor = Color.FromArgb((byte)(0.35 * 255), 0xFF, 0xD5, 0x4A);
    private static readonly Color ActiveHitColor = Color.FromArgb((byte)(0.55 * 255), 0xFF, 0x9F, 0x0A);
    private static readonly Color ActiveHitOutline = Color.FromArgb(255, 0xE0, 0x80, 0x00);
    private static readonly Color HintBack = Color.FromArgb(255, 0xFF, 0xD5, 0x4A);
    private static readonly Color HintText = Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
    private static readonly Color HintDim = Color.FromArgb(110, 0x1A, 0x1A, 0x1A);

    private readonly Dictionary<int, List<ViewportHighlight>> _highlightsByPage = [];
    private readonly Dictionary<int, List<SearchHit>> _hitsByPage = [];
    private readonly Dictionary<int, IReadOnlyList<PdfRect>[]> _hitRects = []; // where on the page those of a page are, from its text
    private SearchHit? _activeHit;
    private CanvasTextFormat? _hintFormat;

    private struct FlashItem
    {
        public int Page;
        public PdfRect Rect;
        public long Start;
    }

    private readonly List<FlashItem> _flashes = [];
    private const double FlashSeconds = 0.9;

    public void SetHighlights(IReadOnlyList<ViewportHighlight> highlights)
    {
        _highlightsByPage.Clear();
        if (highlights != null)
            foreach (var h in highlights)
            {
                if (!_highlightsByPage.TryGetValue(h.PageIndex, out var list)) _highlightsByPage[h.PageIndex] = list = [];
                list.Add(h);
            }
        TellReaderOfHighlights();
        _canvas.Invalidate();
    }

    public void SetSearchHits(IReadOnlyList<SearchHit> hits, int activeIndex)
    {
        _hitsByPage.Clear();
        _hitRects.Clear();
        _activeHit = null;
        if (hits != null)
        {
            for (int i = 0; i < hits.Count; i++)
            {
                var h = hits[i];
                if (!_hitsByPage.TryGetValue(h.PageIndex, out var list)) _hitsByPage[h.PageIndex] = list = [];
                list.Add(h);
            }
            if (activeIndex >= 0 && activeIndex < hits.Count) _activeHit = hits[activeIndex];
        }
        _canvas.Invalidate();
    }

    /// <summary>Where the hits of a page are. Null until its text is there; it is on its way for every page in view.</summary>
    private IReadOnlyList<PdfRect>[]? RectsOf(int page, List<SearchHit> hits)
    {
        if (_hitRects.TryGetValue(page, out var known)) return known;
        if (!_pages.TryGetValue(page, out var info) || info.Text is not { } text) return null;
        return _hitRects[page] = [.. hits.Select(h => text.GetRangeRects(h.CharIndex, h.Length))];
    }

    public void Flash(int pageIndex, PdfRect rect)
    {
        if (_closed || pageIndex < 0 || pageIndex >= _layout.Count) return;
        _flashes.Add(new FlashItem { Page = pageIndex, Rect = rect, Start = Stopwatch.GetTimestamp() });
        InvalidateContent(FlashDirty(pageIndex, rect));
        EnsureRendering();
    }

    public string? HitTestHighlight(Point viewportPoint)
    {
        if (PointToPage(viewportPoint) is not { } hit) return null;
        if (!_highlightsByPage.TryGetValue(hit.PageIndex, out var list)) return null;
        for (int i = list.Count - 1; i >= 0; i--)
            foreach (var r in list[i].Rects)
                if (r.Contains(hit.Point)) return list[i].Id;
        return null;
    }

    /// <summary>Redraws part of the pages. Win2D throws for a rectangle that reaches outside the canvas as it is now.</summary>
    private void InvalidateContent(Rect r)
    {
        r = Intersect(r, new Rect(0, 0, _canvas.ActualWidth, _canvas.ActualHeight));
        if (r.Width <= 0 || r.Height <= 0) return;
        try { _canvas.Invalidate(r); }
        catch (ArgumentException) { _canvas.Invalidate(); } // the surface is a rounded size, or about to be another one
    }

    private Rect FlashDirty(int page, PdfRect rect)
    {
        var r = _layout.ToContent(page, rect);
        double pad = 6 / Math.Max(0.05, ViewZoom);
        return new Rect(r.X - pad, r.Y - pad, r.Width + 2 * pad, r.Height + 2 * pad);
    }

    /// <summary>Advances flash pulses; returns true while any is still running.</summary>
    private bool TickFlashes()
    {
        if (_flashes.Count == 0) return false;
        long now = Stopwatch.GetTimestamp();
        for (int i = _flashes.Count - 1; i >= 0; i--)
        {
            var f = _flashes[i];
            InvalidateContent(FlashDirty(f.Page, f.Rect));
            if ((now - f.Start) / (double)Stopwatch.Frequency >= FlashSeconds) _flashes.RemoveAt(i);
        }
        return _flashes.Count > 0;
    }

    private void InvalidatePage(int page)
    {
        if (page < 0 || page >= _layout.Count) return;
        var r = _layout.PageRect(page);
        InvalidateContent(new Rect(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4));
    }

    private void InvalidatePages(int first, int last)
    {
        if (_layout.Count == 0) return;
        first = Math.Max(0, first); last = Math.Min(_layout.Count - 1, last);
        if (first > last) return;
        if (IsReady)
        {
            // Only the visible part matters; the rest is redrawn when it scrolls in.
            var vis = VisibleContentRect();
            first = Math.Max(first, Math.Max(0, _layout.PageAt(vis.Y)));
            last = Math.Min(last, Math.Max(0, _layout.LastPageAt(vis.Bottom)));
            if (first > last) return;
        }
        var top = _layout.PageRect(first);
        var bottom = _layout.PageRect(last);
        InvalidateContent(new Rect(0, top.Y - 2, _layout.Width, bottom.Bottom - top.Y + 4));
    }

    private Color SelectionColor()
    {
        Color accent;
        try { accent = _uiSettings.GetColorValue(UIColorType.Accent); }
        catch { accent = Color.FromArgb(255, 0, 120, 212); }
        return Color.FromArgb((byte)(0.30 * 255), accent.R, accent.G, accent.B);
    }

    private Color AccentColor(byte alpha)
    {
        Color accent;
        try { accent = _uiSettings.GetColorValue(UIColorType.Accent); }
        catch { accent = Color.FromArgb(255, 0, 120, 212); }
        return Color.FromArgb(alpha, accent.R, accent.G, accent.B);
    }

    private Rect PageRectToContent(int p, in PdfRect r) => _layout.ToContent(p, r);

    private void DrawPageOverlays(CanvasDrawingSession ds, int p, double z)
    {
        DrawFormFields(ds, p);

        // User highlights.
        if (_highlightsByPage.TryGetValue(p, out var hl))
        {
            foreach (var h in hl)
            {
                var c = Color.FromArgb((byte)(0.35 * 255), h.Color.R, h.Color.G, h.Color.B);
                foreach (var r in h.Rects) ds.FillRectangle(PageRectToContent(p, r), c);
            }
        }

        // Search hits.
        if (_hitsByPage.TryGetValue(p, out var hits) && RectsOf(p, hits) is { } places)
        {
            for (int i = 0; i < places.Length; i++)
            {
                bool active = ReferenceEquals(hits[i], _activeHit);
                foreach (var r in places[i])
                {
                    var cr = PageRectToContent(p, r);
                    ds.FillRectangle(cr, active ? ActiveHitColor : HitColor);
                    if (active) ds.DrawRectangle(cr, ActiveHitOutline, (float)(1 / z));
                }
            }
        }

        // Text selection.
        if (HasSelection && IsPageInSelection(p) && _pages.TryGetValue(p, out var info) && info.Text != null)
        {
            if (!_selRectCache.TryGetValue(p, out var rects))
            {
                rects = Array.Empty<PdfRect>();
                if (SelectionRangeOnPage(p, info.Text.Text.Length, out int s, out int len))
                {
                    try { rects = info.Text.GetRangeRects(s, len); } catch { rects = Array.Empty<PdfRect>(); }
                }
                _selRectCache[p] = rects;
            }
            if (rects.Count > 0)
            {
                var sc = SelectionColor();
                foreach (var r in rects) ds.FillRectangle(PageRectToContent(p, r), sc);
            }
        }

        // Flash pulses.
        if (_flashes.Count > 0)
        {
            long now = Stopwatch.GetTimestamp();
            bool anim = AnimationsEnabled;
            foreach (var f in _flashes)
            {
                if (f.Page != p) continue;
                double t = Math.Clamp((now - f.Start) / (double)Stopwatch.Frequency / FlashSeconds, 0, 1);
                double a = anim ? (1 - t) * (1 - t) : 1;
                var cr = PageRectToContent(p, f.Rect);
                double pad = 2 / z;
                cr = new Rect(cr.X - pad, cr.Y - pad, cr.Width + 2 * pad, cr.Height + 2 * pad);
                ds.FillRectangle(cr, AccentColor((byte)(0.28 * 255 * a)));
                ds.DrawRectangle(cr, AccentColor((byte)(255 * a)), (float)(2 / z));
            }
        }

        // Link-hint labels.
        if (_hints.Count > 0)
        {
            var fmt = _hintFormat ??= new CanvasTextFormat
            {
                FontFamily = "Segoe UI",
                FontWeight = new Windows.UI.Text.FontWeight(700),
                WordWrapping = CanvasWordWrapping.NoWrap,
                VerticalAlignment = CanvasVerticalAlignment.Center,
                HorizontalAlignment = CanvasHorizontalAlignment.Left,
            };
            float fs = (float)(11 / z);
            fmt.FontSize = fs;
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            foreach (var (t, label) in _hints)
            {
                if (t.Page != p) continue;
                if (_hintTyped.Length > 0 && !label.StartsWith(_hintTyped, StringComparison.Ordinal)) continue;
                var box = HintBox(t, label, z);
                double w = box.Width, h = box.Height;
                ds.FillRoundedRectangle(box, (float)(3 / z), (float)(3 / z), HintBack);
                ds.DrawRoundedRectangle(box, (float)(3 / z), (float)(3 / z), Color.FromArgb(90, 0, 0, 0), (float)(1 / z));
                double x = box.X + 4 / z;
                int typed = _hintTyped.Length;
                if (typed > 0)
                {
                    ds.DrawText(label[..typed], new Rect(x, box.Y, w, h), HintDim, fmt);
                    x += typed * 7.5 / z;
                }
                ds.DrawText(label[typed..], new Rect(x, box.Y, w, h), HintText, fmt);
            }
            ds.Antialiasing = CanvasAntialiasing.Aliased;
        }
    }

    /// <summary>Where a link's label goes. The letters stay upright however the pages are turned.</summary>
    private Rect HintBox(LinkTarget t, string label, double z)
    {
        var at = _layout.ToContent(t.Page, t.Bounds);
        double w = (label.Length * 7.5 + 8) / z, h = 16 / z;
        // A wide link keeps its label over its first letters; a narrow one (a page number, a
        // citation) would be hidden entirely, so its label sits just before it instead.
        bool narrow = _layout.IsSideways ? at.Height < h * 2.5 : at.Width < w * 2.5;
        var (x, y) = _rotation switch
        {
            PageRotation.Quarter => (at.X + (at.Width - w) * 0.5, narrow ? at.Y - h - 3 / z : at.Y - 2 / z),
            PageRotation.ThreeQuarter => (at.X + (at.Width - w) * 0.5, narrow ? at.Bottom + 3 / z : at.Bottom - h + 2 / z),
            PageRotation.Half => narrow
                ? (at.Right + 3 / z, at.Y + (at.Height - h) * 0.5)
                : (at.Right - w + 2 / z, at.Bottom - h * 0.4),
            _ => narrow
                ? (at.X - w - 3 / z, at.Y + (at.Height - h) * 0.5)
                : (at.X - 2 / z, at.Y - h * 0.6),
        };
        return new Rect(Math.Clamp(x, 0, Math.Max(0, _layout.Width - w)), Math.Clamp(y, 0, Math.Max(0, _layout.Height - h)), w, h);
    }

    // ───────────────────────────── ruler ─────────────────────────────
    //
    // The ruler is a horizontal band over a line of text. On pages lying on their side the lines run up
    // or down, so there it is not shown; on pages upside down it still moves down the screen.

    private bool _rulerEnabled;
    private int _rulerPage = -1;
    private int _rulerLine = -1;          // index into PageText.Lines, or -1 for a fixed-step band
    private PdfRect _rulerRect;           // band in page points (only Y/Height matter)
    private bool _rulerWaitingText;
    private double _rulerAnimTop, _rulerAnimHeight;   // content DIPs currently displayed
    private double _rulerFromTop, _rulerFromHeight;
    private double _rulerAnimT = 1;
    private const double RulerFixedStepDip = 26;

    private bool RulerShown => _rulerEnabled && !_presenting && !_layout.IsSideways;

    /// <summary>A step down the screen (1) or up (-1) as a step through the lines of the page.</summary>
    private int AlongPage(int dir) => _rotation == PageRotation.Half ? -dir : dir;

    public bool RulerEnabled
    {
        get => _rulerEnabled;
        set
        {
            if (_rulerEnabled == value) return;
            _rulerEnabled = value;
            _rulerCanvas.Visibility = value ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
            if (value)
            {
                _rulerPage = -1;
                PlaceRulerInitial();
            }
            _rulerCanvas.Invalidate();
        }
    }

    /// <summary>Moves the ruler by lines of text. Where it is not shown the view scrolls instead.</summary>
    public void MoveRuler(int lines)
    {
        if (!RulerShown) { ScrollByLines(lines * 2.0); return; }
        if (lines == 0 || !IsReady) return;
        if (_rulerPage < 0) PlaceRulerInitial();
        int step = Math.Sign(lines);
        for (int i = 0; i < Math.Abs(lines); i++) StepRuler(step);
        EnsureRulerVisible(step);
    }

    /// <summary>Puts the ruler back on the nearest line of a new revision of the document.</summary>
    private void ReplaceRuler()
    {
        int p = _rulerPage = Math.Min(_rulerPage, _layout.Count - 1);
        if (p < 0) return;
        _rulerLine = -1;
        _rulerWaitingText = true;
        SnapRulerDisplay();
        WithText(p, t => { if (_rulerPage == p && _rulerWaitingText) ApplyRulerText(p, t); });
    }

    private void PlaceRulerInitial()
    {
        if (!IsReady || !RulerShown) return;
        var c = ViewportToContent(new Point(0, ViewportHeight * 0.25));
        int p = Math.Clamp(_layout.NearestPageAt(c), 0, _layout.Count - 1);
        var pt = _layout.ToPage(p, c);
        _rulerPage = p;
        _rulerLine = -1;
        float h = (float)(RulerFixedStepDip / ViewZoom * PageLayout.PtPerDip);
        float y = _rotation == PageRotation.Half ? pt.Y - h : pt.Y;
        _rulerRect = new PdfRect(0, Math.Clamp(y, 0, Math.Max(0, _layout.PageHeightPt(p) - h)), _layout.PageWidthPt(p), h);
        _rulerWaitingText = true;
        SnapRulerDisplay();
        WithText(p, t => { if (_rulerPage == p && _rulerWaitingText) ApplyRulerText(p, t); });
    }

    private void ApplyRulerText(int page, PageText text)
    {
        _rulerWaitingText = false;
        if (text.Lines.Length == 0) return;
        float y = _rulerRect.Y + _rulerRect.Height * 0.5f;
        int li = SafeLineIndex(text, y);
        if (li < 0) return;
        // Prefer the first line at or below the band's top.
        while (li < text.Lines.Length - 1 && text.Lines[li].Bounds.Bottom < _rulerRect.Y) li++;
        // Only snap when that line is close; over a figure the band stays put and steps to the next line.
        var b = text.Lines[li].Bounds;
        if (b.IsEmpty || Math.Abs(b.Y + b.Height * 0.5f - y) > Math.Max(_rulerRect.Height * 2, b.Height * 3)) return;
        SetRulerLine(page, li, text, animate: false);
    }

    private void SetRulerLine(int page, int line, PageText text, bool animate)
    {
        _rulerPage = page;
        _rulerLine = line;
        var b = text.Lines[line].Bounds;
        float pad = Math.Max(1.5f, b.Height * 0.18f);
        _rulerRect = new PdfRect(0, b.Y - pad, _layout.PageWidthPt(page), b.Height + 2 * pad);
        if (animate) StartRulerAnimation(); else SnapRulerDisplay();
    }

    private void StepRuler(int dir)
    {
        int p = _rulerPage;
        if (p < 0) return;
        int along = AlongPage(dir);
        PageText? text = _pages.TryGetValue(p, out var info) ? info.Text : null;
        if (text != null && _rulerLine >= 0 && text.Lines.Length > 0)
        {
            int next = NextNonEmptyLine(text, _rulerLine, along);
            if (next >= 0) { SetRulerLine(p, next, text, true); return; }
            MoveRulerToPage(p + dir, dir);
            return;
        }
        if (text != null && text.Lines.Length > 0)
        {
            // Fixed band on a page that has text (e.g. over a figure): go to the next real line in that direction.
            float edge = along > 0 ? _rulerRect.Bottom - 0.5f : _rulerRect.Y + 0.5f;
            int found = -1;
            for (int i = 0; i < text.Lines.Length; i++)
            {
                var lb = text.Lines[i].Bounds;
                if (lb.IsEmpty) continue;
                if (along > 0 && lb.Y + lb.Height * 0.5f > edge && (found < 0 || lb.Y < text.Lines[found].Bounds.Y)) found = i;
                if (along < 0 && lb.Y + lb.Height * 0.5f < edge && (found < 0 || lb.Y > text.Lines[found].Bounds.Y)) found = i;
            }
            if (found >= 0) { SetRulerLine(p, found, text, true); return; }
            MoveRulerToPage(p + dir, dir);
            return;
        }
        // Fixed step (no text layer, or text still loading).
        float stepPt = (float)(RulerFixedStepDip / ViewZoom * PageLayout.PtPerDip);
        float y = _rulerRect.Y + along * stepPt;
        if (y < 0 || y + _rulerRect.Height > _layout.PageHeightPt(p))
        {
            MoveRulerToPage(p + dir, dir);
            return;
        }
        _rulerRect = _rulerRect with { Y = y, Height = stepPt };
        StartRulerAnimation();
    }

    private static int NextNonEmptyLine(PageText text, int from, int dir)
    {
        for (int i = from + dir; i >= 0 && i < text.Lines.Length; i += dir)
            if (!text.Lines[i].Bounds.IsEmpty) return i;
        return -1;
    }

    private void MoveRulerToPage(int page, int dir)
    {
        if (page < 0 || page >= _layout.Count) return;
        _rulerPage = page;
        _rulerLine = -1;
        float stepPt = (float)(RulerFixedStepDip / ViewZoom * PageLayout.PtPerDip);
        float ph = _layout.PageHeightPt(page);
        int along = AlongPage(dir);
        _rulerRect = new PdfRect(0, along > 0 ? 0 : Math.Max(0, ph - stepPt), _layout.PageWidthPt(page), stepPt);
        StartRulerAnimation();
        WithText(page, t =>
        {
            if (_rulerPage != page || _rulerLine >= 0 || t.Lines.Length == 0) return;
            int li = along > 0 ? NextNonEmptyLine(t, -1, 1) : NextNonEmptyLine(t, t.Lines.Length, -1);
            if (li >= 0) { SetRulerLine(page, li, t, true); EnsureRulerVisible(dir); }
        });
    }

    private void EnsureRulerVisible(int dir)
    {
        if (!IsReady || _rulerPage < 0) return;
        var (x, y, z) = Rest;
        var band = _layout.ToContent(_rulerPage, _rulerRect);
        double top = band.Y * z - y;
        double bottom = top + band.Height * z;
        double vh = ViewportHeight;
        if (dir > 0 && bottom > vh * 0.75 || top < 0 && dir > 0)
            SmoothScrollTo(x, band.Y * z - vh * 0.25);
        else if (dir < 0 && top < vh * 0.25 || bottom > vh && dir < 0)
            SmoothScrollTo(x, band.Bottom * z - vh * 0.75);
    }

    private void RulerTargetContent(out double top, out double height)
    {
        var r = _layout.ToContent(_rulerPage, _rulerRect);
        top = r.Y; height = r.Height;
    }

    private void SnapRulerDisplay()
    {
        if (_rulerPage < 0) return;
        RulerTargetContent(out _rulerAnimTop, out _rulerAnimHeight);
        _rulerAnimT = 1;
        InvalidateRuler();
    }

    private void StartRulerAnimation()
    {
        if (!AnimationsEnabled || _rulerPage < 0) { SnapRulerDisplay(); return; }
        _rulerFromTop = _rulerAnimTop;
        _rulerFromHeight = _rulerAnimHeight;
        if (_rulerFromHeight <= 0) { SnapRulerDisplay(); return; }
        _rulerAnimT = 0;
        EnsureRendering();
    }

    private bool TickRulerAnimation(double dt)
    {
        if (_rulerAnimT >= 1 || _rulerPage < 0) return false;
        _rulerAnimT = Math.Min(1, _rulerAnimT + dt / 0.09);
        double e = 1 - Math.Pow(1 - _rulerAnimT, 3);
        RulerTargetContent(out double tt, out double th);
        _rulerAnimTop = _rulerFromTop + (tt - _rulerFromTop) * e;
        _rulerAnimHeight = _rulerFromHeight + (th - _rulerFromHeight) * e;
        InvalidateRuler();
        return _rulerAnimT < 1;
    }

    private void InvalidateRuler()
    {
        if (_rulerEnabled) _rulerCanvas.Invalidate();
    }

    private void OnRulerDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_closed || !RulerShown || !IsReady || _rulerPage < 0 || _rulerPage >= _layout.Count) return;
        var ds = args.DrawingSession;
        double z = ViewZoom;
        double w = sender.ActualWidth, h = sender.ActualHeight;
        double top = _rulerAnimTop * z - ViewY;
        double bottom = top + _rulerAnimHeight * z;
        bool night = _painter.Appearance == PageAppearance.Night;
        var mask = night ? Color.FromArgb(0x59, 0, 0, 0) : Color.FromArgb(0x30, 0, 0, 0);
        if (top > 0) ds.FillRectangle(new Rect(0, 0, w, Math.Min(h, top)), mask);
        if (bottom < h) ds.FillRectangle(new Rect(0, Math.Max(0, bottom), w, h - Math.Max(0, bottom)), mask);
        var line = AccentColor(128);
        float px = (float)(1 / Math.Max(0.5, XamlRoot?.RasterizationScale ?? 1));
        if (top >= 0 && top <= h) ds.DrawLine(0, (float)top, (float)w, (float)top, line, px);
        if (bottom >= 0 && bottom <= h) ds.DrawLine(0, (float)bottom, (float)w, (float)bottom, line, px);
    }
}
