using System.Diagnostics;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfX.Core;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace PdfX.Viewer;

/// <summary>
/// GPU document viewport: a <see cref="CanvasVirtualControl"/> laid out at 100 % zoom inside a zooming
/// <see cref="ScrollViewer"/>. The ScrollViewer's ZoomFactor is the real zoom (compositor-driven pinch /
/// pan); once a view change settles the surface is re-rasterised at the exact device scale.
/// </summary>
public sealed partial class PdfViewport : UserControl
{
    private static readonly double[] ZoomSteps =
        [0.10, 0.25, 0.33, 0.50, 0.67, 0.75, 0.90, 1.00, 1.10, 1.25, 1.50, 1.75, 2.00, 2.50, 3.00, 4.00, 5.00, 6.00, 8.00];

    private const double LineDip = 40;
    private const double DefaultZoomCap = 1.25;
    private const double MaxSurfacePixels = 14_000_000;

    private readonly Grid _root;
    private readonly ScrollViewer _sv;
    private readonly CanvasVirtualControl _canvas;
    private readonly CanvasControl _rulerCanvas;
    private readonly DispatcherQueue _dq;
    private readonly DispatcherQueueTimer _rasterTimer;
    private readonly DispatcherQueueTimer _hoverTimer;
    private readonly UISettings _uiSettings = new();
    private readonly AppearancePainter _painter = new();

    private PdfDocument? _doc;
    private PageLayout _layout = PageLayout.Empty;
    private int _gen;
    private bool _closed;
    private bool _loaded;
    private bool _isCompact;
    private ZoomMode _zoomMode = ZoomMode.FitWidth;
    // A freshly opened document fits its width but never blows small pages up past 125 %. The cap
    // is lifted the moment the user explicitly asks for Fit Width.
    private double _fitWidthCap = DefaultZoomCap;
    private double _minZoom = 0.1, _maxZoom = 8.0;
    private ViewAnchor? _pendingAnchor;
    private bool _needsInitialView;
    private double _lastProgZoom = 1.0;
    private XamlRoot? _xamlRoot;
    private double _rasterizationScale = 1.0;

    // Public-state change tracking for the coalesced ViewChanged event.
    private int _reportedPage = -1;
    private double _reportedZoom = double.NaN;
    private ZoomMode _reportedMode = (ZoomMode)(-1);
    private bool _viewChangedQueued;

    // Smooth scroll / zoom animator.
    private bool _renderingHooked;
    private long _lastFrameTicks;
    private bool _scrollAnim;
    private double _animX, _animY, _targetX, _targetY;
    private bool _zoomAnim;
    private double _animZoom, _targetZoom;
    private Point _zoomAnchorContent, _zoomAnchorViewport;

    public PdfViewport()
    {
        _dq = DispatcherQueue.GetForCurrentThread();
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        TabFocusNavigation = KeyboardNavigationMode.Once;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        _canvas = new CanvasVirtualControl
        {
            ClearColor = Colors.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Width = 1, Height = 1,
        };
        _sv = new ScrollViewer
        {
            Content = _canvas,
            ZoomMode = Microsoft.UI.Xaml.Controls.ZoomMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Top,
            IsTabStop = false,
            MinZoomFactor = (float)_minZoom,
            MaxZoomFactor = (float)_maxZoom,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _rulerCanvas = new CanvasControl
        {
            ClearColor = Colors.Transparent,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _root = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        _root.Children.Add(_sv);
        _root.Children.Add(_rulerCanvas);
        Content = _root;

        _rasterTimer = _dq.CreateTimer();
        _rasterTimer.Interval = TimeSpan.FromMilliseconds(80);
        _rasterTimer.IsRepeating = false;
        _rasterTimer.Tick += OnRasterTimerTick;

        _hoverTimer = _dq.CreateTimer();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(350);
        _hoverTimer.IsRepeating = false;
        _hoverTimer.Tick += OnHoverTimerTick;

        _canvas.RegionsInvalidated += OnRegionsInvalidated;
        _canvas.CreateResources += OnCreateResources;
        _rulerCanvas.Draw += OnRulerDraw;
        _sv.ViewChanged += OnScrollViewerViewChanged;
        _sv.SizeChanged += OnScrollViewerSizeChanged;
        _sv.DirectManipulationStarted += OnDirectManipulationStarted;
        _sv.DirectManipulationCompleted += OnDirectManipulationCompleted;
        _sv.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnScrollViewerWheel), true);
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnAnyPointerPressed), true);

        HookInput();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // ───────────────────────────── public surface ─────────────────────────────

    public PdfDocument? Document
    {
        get => _doc;
        set
        {
            if (_closed || ReferenceEquals(value, _doc)) return;
            var old = _doc;
            ResetDocumentState();
            _doc = value?.AddRef();
            if (_doc != null) TileCache.RegisterViewer(_doc);
            if (old != null)
            {
                TileCache.UnregisterViewer(old);
                try { old.Release(); } catch { }
            }
            IReadOnlyList<PdfSize> sizes = Array.Empty<PdfSize>();
            if (_doc != null)
            {
                try { sizes = _doc.PageSizes; } catch { sizes = Array.Empty<PdfSize>(); }
            }
            _layout = new PageLayout(sizes, OuterPadding, Gap, _spread);
            ApplyCanvasSize();
            _needsInitialView = _doc != null;
            TryApplyInitialView();
            _canvas.Invalidate();
            QueueViewChanged();
        }
    }

    public int PageCount => _layout.Count;

    public int CurrentPage
    {
        get
        {
            if (_layout.Count == 0) return 0;
            if (!IsReady) return _pendingAnchor?.PageIndex ?? 0;
            double z = _sv.ZoomFactor;
            double y = (_sv.VerticalOffset + ViewportHeight * 0.5) / z;
            return Math.Clamp(_layout.NearestPageAt(y), 0, _layout.Count - 1);
        }
    }

    /// <summary>Last page of the row holding <see cref="CurrentPage"/>: the right-hand page of a spread, otherwise CurrentPage.</summary>
    public int CurrentRowLastPage
    {
        get
        {
            if (_layout.Count == 0) return 0;
            int page = CurrentPage;
            return IsReady ? _layout.RowLast(page) : page;
        }
    }

    public double Zoom => IsReady ? _sv.ZoomFactor : (_pendingAnchor?.Zoom ?? 1.0);

    public ZoomMode ZoomMode => _zoomMode;

    public double MinZoom
    {
        get => _minZoom;
        set { _minZoom = Math.Clamp(value, 0.01, _maxZoom); _sv.MinZoomFactor = (float)_minZoom; }
    }

    public double MaxZoom
    {
        get => _maxZoom;
        set { _maxZoom = Math.Max(value, _minZoom); _sv.MaxZoomFactor = (float)_maxZoom; }
    }

    /// <summary>CurrentPage / Zoom / ZoomMode changed (coalesced to at most once per frame, UI thread).</summary>
    public event TypedEventHandler<PdfViewport, object?>? ViewChanged;

    /// <summary>Pointer press or wheel inside this viewport.</summary>
    public event TypedEventHandler<PdfViewport, object?>? UserInteracted;

    public PageAppearance Appearance
    {
        get => _painter.Appearance;
        set
        {
            if (_painter.Appearance == value) return;
            _painter.Appearance = value;
            _canvas.Invalidate();
            if (_rulerEnabled) _rulerCanvas.Invalidate();
        }
    }

    public bool IsCompact
    {
        get => _isCompact;
        set
        {
            if (_isCompact == value) return;
            RebuildLayout(() => _isCompact = value);
        }
    }

    private PageSpread _spread;

    /// <summary>One page per row, or facing pages. Changing it keeps the page being read in view.</summary>
    public PageSpread Spread
    {
        get => _spread;
        set
        {
            if (_spread == value) return;
            RebuildLayout(() => _spread = value);
        }
    }

    private void RebuildLayout(Action change)
    {
        // Keep the reader's place: a spread holds two pages, so the anchor is taken by page,
        // and a zoom that was fitted is fitted again to the new arrangement.
        // While the first view is still settling, the offset on screen is not the reader's place.
        bool wasSettling = _settling is not null;
        ViewAnchor? anchor = _settling ?? (IsReady ? GetAnchor() : _pendingAnchor);
        change();
        if (_doc != null)
        {
            // Floating things positioned in viewport coordinates belong to the old arrangement.
            EndHover();
            CancelLinkHints();

            IReadOnlyList<PdfSize> sizes;
            try { sizes = _doc.PageSizes; } catch { sizes = Array.Empty<PdfSize>(); }
            _layout = new PageLayout(sizes, OuterPadding, Gap, _spread);
            ApplyCanvasSize();
            if (anchor is { } a)
            {
                RestoreAnchor(a);
                if (wasSettling && IsReady) BeginSettling(a);
            }
            if (_rulerEnabled) SnapRulerDisplay(); // its band is cached in content coordinates
        }
        _reportedPage = -1; // the page range shown ("4–5") can change while the first page does not
        _canvas.Invalidate();
        QueueViewChanged();
    }

    public ViewAnchor GetAnchor()
    {
        if (_layout.Count == 0) return new ViewAnchor(0, 0, 0, Zoom, _zoomMode);
        if (!IsReady) return _pendingAnchor ?? new ViewAnchor(0, 0, 0, 1.0, _zoomMode);
        double z = _sv.ZoomFactor;
        // A fitted page is centred with slack above it, so the top-left corner usually lies on
        // the page before. What is being read is the page in the middle of the view.
        if (_zoomMode == ZoomMode.FitPage) return new ViewAnchor(CurrentPage, 0, 0, z, _zoomMode);
        var tl = ViewportToContent(new Point(0, 0));
        int page = Math.Clamp(_layout.PageAt(tl), 0, _layout.Count - 1);
        if (tl.Y > _layout.RowBottom(page)) // in the gap: anchor to the next row
        {
            int next = _layout.NextRowFirst(page);
            if (next != _layout.RowFirst(page)) page = _layout.PageAt(new Point(tl.X, _layout.Top(next)));
        }
        // Below the shorter page of a spread: anchor to the row's tallest page, which is still there.
        if (tl.Y > _layout.Bottom(page))
            for (int i = _layout.RowFirst(page); i <= _layout.RowLast(page); i++)
                if (_layout.Bottom(i) > _layout.Bottom(page)) page = i;
        var pt = _layout.ToPage(page, tl);
        pt = new PdfPoint(pt.X, Math.Clamp(pt.Y, 0, _layout.PageHeightPt(page)));
        return new ViewAnchor(page, pt.X, pt.Y, z, _zoomMode);
    }

    public void RestoreAnchor(ViewAnchor anchor)
    {
        if (_closed) return;
        StopAnimations();
        if (!IsReady || _needsInitialView)
        {
            _pendingAnchor = anchor;
            _needsInitialView = _doc != null;
            TryApplyInitialView();
            return;
        }
        ApplyAnchor(anchor);
    }

    public void GoTo(PdfDestination destination, bool animate = true)
        => NavigateTo(destination.PageIndex, destination.X, destination.Y, animate, null);

    public void GoToPage(int pageIndex, bool animate = true) => NavigateTo(pageIndex, null, null, animate, null);

    public void ScrollByLines(double lines) => SmoothScrollBy(lines * LineDip);

    public void ScrollByViewport(double fraction) => SmoothScrollBy(fraction * ViewportHeight);

    public void ScrollToStart() => SmoothScrollTo(_sv.HorizontalOffset, 0);

    public void ScrollToEnd() => SmoothScrollTo(_sv.HorizontalOffset, _sv.ScrollableHeight);

    public void NextPage()
    {
        if (!IsReady || _layout.Count == 0) return;
        int top = TopPage(out double intoPage);
        int target = _layout.NextRowFirst(top);
        if (target == top && intoPage <= 1) return;
        NavigateTo(target, null, null, true, null);
    }

    public void PreviousPage()
    {
        if (!IsReady || _layout.Count == 0) return;
        int top = TopPage(out double intoPage);
        int target = intoPage > 4 / _sv.ZoomFactor + _layout.Gap ? top : _layout.PreviousRowFirst(top);
        NavigateTo(target, null, null, true, null);
    }

    public void SetZoom(double zoom, bool animate = true)
    {
        if (_settling is { } restoring)
        {
            // The restored place has not arrived yet: change what is being restored.
            _settling = restoring with { Zoom = Math.Clamp(zoom, _minZoom, _maxZoom), Mode = ZoomMode.Custom };
            ApplyAnchor(_settling.Value);
            return;
        }
        _zoomMode = ZoomMode.Custom;
        var center = new Point(ViewportWidth * 0.5, ViewportHeight * 0.5);
        ZoomAround(zoom, center, animate);
        QueueViewChanged();
    }

    public void ZoomIn()
    {
        double z = _zoomAnim ? _targetZoom : Zoom;
        foreach (double s in ZoomSteps)
            if (s > z * 1.001) { SetZoom(Math.Min(s, _maxZoom)); return; }
        SetZoom(_maxZoom);
    }

    public void ZoomOut()
    {
        double z = _zoomAnim ? _targetZoom : Zoom;
        for (int i = ZoomSteps.Length - 1; i >= 0; i--)
            if (ZoomSteps[i] < z * 0.999) { SetZoom(Math.Max(ZoomSteps[i], _minZoom)); return; }
        SetZoom(_minZoom);
    }

    public void FitWidth()
    {
        _zoomMode = ZoomMode.FitWidth;
        _fitWidthCap = double.MaxValue;
        if (!IsReady) { QueueViewChanged(); return; }
        var a = (_settling ?? GetAnchor()) with { Mode = ZoomMode.FitWidth };
        if (_settling is not null) _settling = a;
        ApplyAnchor(a);
    }

    public void FitPage()
    {
        _zoomMode = ZoomMode.FitPage;
        if (!IsReady) { QueueViewChanged(); return; }
        var a = new ViewAnchor(_settling?.PageIndex ?? CurrentPage, 0, 0, Zoom, ZoomMode.FitPage);
        if (_settling is not null) _settling = a;
        ApplyAnchor(a);
    }

    public new void ActualSize() => SetZoom(1.0);

    /// <summary>Releases the document and every GPU resource. The control is dead afterwards.</summary>
    public void Close()
    {
        if (_closed) return;
        StopAnimations();
        Document = null;
        _closed = true;
        _gen++;
        _rasterTimer.Stop();
        _hoverTimer.Stop();
        _flashes.Clear();
        UnhookRendering();
        UnhookXamlRoot();
        _canvas.RegionsInvalidated -= OnRegionsInvalidated;
        _canvas.CreateResources -= OnCreateResources;
        _rulerCanvas.Draw -= OnRulerDraw;
        _sv.ViewChanged -= OnScrollViewerViewChanged;
        _sv.SizeChanged -= OnScrollViewerSizeChanged;
        _sv.DirectManipulationStarted -= OnDirectManipulationStarted;
        _sv.DirectManipulationCompleted -= OnDirectManipulationCompleted;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        UnhookInput();
        _painter.Dispose();
        _hintFormat?.Dispose(); _hintFormat = null;
        try { _canvas.RemoveFromVisualTree(); } catch { }
        try { _rulerCanvas.RemoveFromVisualTree(); } catch { }
        _sv.Content = null;
        Content = null;
    }

    // ───────────────────────────── layout & state ─────────────────────────────

    private double OuterPadding => _isCompact ? 8 : 16;
    private double Gap => _isCompact ? 6 : 12;

    private double ViewportWidth => _sv.ViewportWidth > 0 ? _sv.ViewportWidth : _sv.ActualWidth;
    private double ViewportHeight => _sv.ViewportHeight > 0 ? _sv.ViewportHeight : _sv.ActualHeight;

    private bool IsReady => _loaded && !_closed && _sv.ActualWidth > 0 && _sv.ActualHeight > 0 && _layout.Count > 0;

    private void ApplyCanvasSize()
    {
        _canvas.Width = Math.Max(1, _layout.Width);
        _canvas.Height = Math.Max(1, _layout.Height);
    }

    private void ResetDocumentState()
    {
        _gen++;
        StopAnimations();
        CancelAllRequests();
        _failed.Clear();
        _recentScales.Clear();
        _pages.Clear();
        _selText.Clear();
        _selAnchor = _selFocus = default;
        _hasSel = false;
        _selRectCache.Clear();
        _highlightsByPage.Clear();
        _hitsByPage.Clear();
        _activeHit = null;
        _flashes.Clear();
        EndHover();
        CancelLinkHints();
        _rulerPage = -1;
        _pendingAnchor = null;
        _needsInitialView = false;
    }

    /// <summary>Viewport (DIPs relative to this control) → canvas content (100 % layout DIPs).</summary>
    private Point ViewportToContent(Point p)
    {
        double z = _sv.ZoomFactor;
        double shiftX = Math.Max(0, (ViewportWidth - _layout.Width * z) * 0.5);
        return new Point((p.X - shiftX + _sv.HorizontalOffset) / z, (p.Y + _sv.VerticalOffset) / z);
    }

    private Point ContentToViewport(Point c)
    {
        double z = _sv.ZoomFactor;
        double shiftX = Math.Max(0, (ViewportWidth - _layout.Width * z) * 0.5);
        return new Point(c.X * z - _sv.HorizontalOffset + shiftX, c.Y * z - _sv.VerticalOffset);
    }

    private Rect ContentToViewport(Rect r)
    {
        double z = _sv.ZoomFactor;
        var tl = ContentToViewport(new Point(r.X, r.Y));
        return new Rect(tl.X, tl.Y, r.Width * z, r.Height * z);
    }

    /// <summary>Visible content rectangle in layout DIPs.</summary>
    private Rect VisibleContentRect()
    {
        double z = _sv.ZoomFactor;
        double x = _sv.HorizontalOffset / z, y = _sv.VerticalOffset / z;
        double w = ViewportWidth / z, h = ViewportHeight / z;
        if (_layout.Width * z <= ViewportWidth) { x = 0; w = _layout.Width; }
        return new Rect(x, y, Math.Max(0, w), Math.Max(0, h));
    }

    private int TopPage(out double intoPageDip)
    {
        double z = _sv.ZoomFactor;
        double y = (_animatingScrollTargetY ?? _sv.VerticalOffset) / z + 0.5;
        int p = Math.Clamp(_layout.PageAt(y), 0, _layout.Count - 1);
        intoPageDip = y - _layout.Top(p);
        return p;
    }

    private double? _animatingScrollTargetY => _scrollAnim ? _targetY : null;

    private double FitWidthZoom()
    {
        if (_layout.Width <= 0) return 1;
        return Math.Clamp(Math.Min(ViewportWidth / _layout.Width, _fitWidthCap), _minZoom, _maxZoom);
    }

    private double FitPageZoom(int page)
    {
        if (_layout.Count == 0) return 1;
        page = Math.Clamp(page, 0, _layout.Count - 1);
        // A spread is fitted as a whole, at the same zoom on every row (the cover row of a book included).
        double content = _layout.Spread == PageSpread.Single ? _layout.PageWidth(page) : _layout.Width - 2 * _layout.Padding;
        double w = content + 2 * OuterPadding, h = _layout.RowHeight(page) + 2 * OuterPadding;
        return Math.Clamp(Math.Min(ViewportWidth / w, ViewportHeight / h), _minZoom, _maxZoom);
    }

    private void TryApplyInitialView()
    {
        if (!_needsInitialView || !IsReady) return;
        _needsInitialView = false;
        _sv.UpdateLayout();
        if (_pendingAnchor is { } a)
        {
            _pendingAnchor = null;
            ApplyAnchor(a);
            BeginSettling(a);
        }
        else
        {
            _zoomMode = ZoomMode.FitWidth;
            SetViewImmediate(FitWidthZoom(), 0, 0);
        }
        ApplyRasterScale(force: true);
        QueueViewChanged();
    }

    // ───────────────────────── settling the first view ─────────────────────────
    //
    // The first ChangeView can land before the ScrollViewer has measured a very tall document:
    // the offset is then clamped to an extent that is still short, and the view opens on page 1
    // instead of where the reader left off. Until the ScrollViewer reports the offset that was
    // asked for, the anchor is kept and re-applied.

    private ViewAnchor? _settling;
    private double _settleTargetY;
    private int _settleTries;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _settleTimer;

    private void BeginSettling(ViewAnchor anchor)
    {
        _settling = anchor;
        _settleTries = 0;
        if (_settleTimer is null)
        {
            _settleTimer = DispatcherQueue.CreateTimer();
            _settleTimer.Interval = TimeSpan.FromMilliseconds(30);
            _settleTimer.Tick += (_, _) => CheckSettled();
        }
        _settleTimer.Start();
    }

    private void EndSettling()
    {
        _settling = null;
        _settleTimer?.Stop();
    }

    private void CheckSettled()
    {
        if (_closed || _settling is not { } anchor || !IsReady) { EndSettling(); return; }

        double reachable = Math.Min(_settleTargetY, _sv.ScrollableHeight);
        bool arrived = Math.Abs(_sv.VerticalOffset - reachable) <= 2;
        // An extent that cannot hold the target yet is the symptom; give layout a few ticks
        // before believing that the target really is past the end of the document.
        bool extentReady = _sv.ScrollableHeight >= _settleTargetY - 2 || _settleTries >= 4;
        if ((arrived && extentReady) || ++_settleTries > 20) { EndSettling(); return; }

        ApplyAnchor(anchor);
    }

    private void ApplyAnchor(ViewAnchor a)
    {
        if (_layout.Count == 0) return;
        int page = Math.Clamp(a.PageIndex, 0, _layout.Count - 1);
        _zoomMode = a.Mode;
        // A restored fit-width view that was wider than the default cap was an explicit choice.
        if (a.Mode == ZoomMode.FitWidth && a.Zoom > DefaultZoomCap * 1.01) _fitWidthCap = double.MaxValue;
        double z = a.Mode switch
        {
            ZoomMode.FitWidth => FitWidthZoom(),
            ZoomMode.FitPage => FitPageZoom(page),
            _ => Math.Clamp(a.Zoom, _minZoom, _maxZoom),
        };
        if (a.Mode == ZoomMode.FitPage)
        {
            // Centre the whole page vertically.
            double vh = ViewportHeight / z;
            double top = _layout.Top(page) - Math.Max(0, (vh - _layout.RowHeight(page)) * 0.5);
            SetViewImmediate(z, 0, top);
        }
        else
        {
            var c = _layout.ToContent(page, a.X, a.Y);
            SetViewImmediate(z, c.X, c.Y);
        }
        QueueViewChanged();
    }

    /// <summary>Places content point (cx, cy) at the viewport's top-left at zoom z, without animation.</summary>
    private void SetViewImmediate(double z, double cx, double cy)
    {
        z = Math.Clamp(z, _minZoom, _maxZoom);
        _lastProgZoom = z;
        double hx = _layout.Width * z <= ViewportWidth ? 0 : Math.Max(0, cx * z);
        double vy = Math.Max(0, cy * z);
        _settleTargetY = vy;
        _sv.ChangeView(hx, vy, (float)z, true);
    }

    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_closed) return;
        if (_needsInitialView) { TryApplyInitialView(); return; }
        if (!IsReady) return;
        if (_zoomMode is ZoomMode.FitWidth or ZoomMode.FitPage && !_zoomAnim)
        {
            // While the first view is still settling, the offset on screen is not the reader's place.
            var a = _settling ?? GetAnchor();
            ApplyAnchor(a with { Mode = _zoomMode });
        }
        UpdateTiles();
        InvalidateRuler();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        _loaded = true;
        HookXamlRoot();
        TryApplyInitialView();
        ApplyRasterScale(force: true);
        UpdateTiles();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        StopAnimations();
        UnhookRendering();
        UnhookXamlRoot();
        EndHover();
    }

    private void HookXamlRoot()
    {
        var root = XamlRoot;
        if (ReferenceEquals(root, _xamlRoot)) return;
        UnhookXamlRoot();
        _xamlRoot = root;
        if (root != null)
        {
            root.Changed += OnXamlRootChanged;
            _rasterizationScale = root.RasterizationScale;
        }
    }

    private void UnhookXamlRoot()
    {
        if (_xamlRoot != null) _xamlRoot.Changed -= OnXamlRootChanged;
        _xamlRoot = null;
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_closed) return;
        double s = sender.RasterizationScale;
        if (Math.Abs(s - _rasterizationScale) > 1e-6)
        {
            _rasterizationScale = s;
            ApplyRasterScale(force: true);
        }
    }

    private void OnScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_closed) return;
        double z = _sv.ZoomFactor;
        if (_userManipulating && !_zoomAnim && Math.Abs(z - _lastProgZoom) > 0.002 * _lastProgZoom)
        {
            // Pinch / native ctrl+wheel zoom (only user manipulations; programmatic relayouts never flip the mode).
            _lastProgZoom = z;
            if (_zoomMode != ZoomMode.Custom) _zoomMode = ZoomMode.Custom;
        }
        if (_manipulationEnding && !e.IsIntermediate) _userManipulating = _manipulationEnding = false;
        if (!(Math.Abs(z - _rasterZoom) <= 1e-4))
        {
            // Zoom moved away from the rasterised scale: re-rasterise ~80 ms after it stops changing.
            _rasterTimer.Stop();
            _rasterTimer.Start();
        }
        UpdateTiles();
        InvalidateRuler();
        if (_selDragging) UpdateDragFromLastPointer();
        QueueViewChanged();
    }

    private void OnRasterTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_closed) return;
        if (_zoomAnim) { sender.Start(); return; }
        ApplyRasterScale(force: false);
    }

    private bool _userManipulating, _manipulationEnding;

    private void OnDirectManipulationStarted(object? sender, object e)
    {
        StopAnimations();
        _userManipulating = true;
        _manipulationEnding = false;
    }

    private void OnDirectManipulationCompleted(object? sender, object e) => _manipulationEnding = true;

    private void OnScrollViewerWheel(object sender, PointerRoutedEventArgs e)
    {
        EndSettling();
        UserInteracted?.Invoke(this, null);
        if ((e.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) == 0) StopScrollAnimation();
        else if (!_zoomAnim)
        {
            // Ctrl+wheel outside the page column: the ScrollViewer zooms natively.
            _userManipulating = true;
            _manipulationEnding = true;
        }
    }

    private void OnAnyPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        EndSettling();
        UserInteracted?.Invoke(this, null);
        StopScrollAnimation();
    }

    private void QueueViewChanged()
    {
        if (_viewChangedQueued || _closed) return;
        _viewChangedQueued = true;
        // Low priority: runs after the current frame's input/layout work, i.e. at most once per frame.
        _dq.TryEnqueue(DispatcherQueuePriority.Low, RaiseViewChangedIfNeeded);
    }

    private void RaiseViewChangedIfNeeded()
    {
        _viewChangedQueued = false;
        if (_closed) return;
        int page = CurrentPage;
        double zoom = Zoom;
        if (page == _reportedPage && Math.Abs(zoom - _reportedZoom) < 1e-6 && _zoomMode == _reportedMode) return;
        _reportedPage = page; _reportedZoom = zoom; _reportedMode = _zoomMode;
        ViewChanged?.Invoke(this, null);
    }

    // ───────────────────────────── navigation ─────────────────────────────

    private void NavigateTo(int pageIndex, float? x, float? y, bool animate, PdfRect? focus)
    {
        if (_layout.Count == 0) return;
        int page = Math.Clamp(pageIndex, 0, _layout.Count - 1);
        if (!IsReady)
        {
            _pendingAnchor = new ViewAnchor(page, x ?? 0, y ?? 0, Zoom, _zoomMode);
            _needsInitialView = true;
            return;
        }
        double z = _sv.ZoomFactor;
        double contentY;
        if (focus is { } f)
        {
            // Put the focus region about a third down the viewport (or its top at the top when it is tall).
            double fTop = _layout.Top(page) + f.Y * PageLayout.DipPerPt;
            double fh = f.Height * PageLayout.DipPerPt;
            double vh = ViewportHeight / z;
            contentY = fh > vh * 0.66 ? fTop - 8 / z : fTop - Math.Max(8 / z, (vh - fh) / 3);
        }
        else if (y is { } yy) contentY = _layout.Top(page) + yy * PageLayout.DipPerPt - 8 / z;
        else contentY = _layout.Top(page) - Math.Min(_layout.Gap, OuterPadding) * 0.5;

        double targetX = _sv.HorizontalOffset;
        if (_layout.Width * z > ViewportWidth)
        {
            if (x is { } xx)
            {
                double cx = _layout.Left(page) + xx * PageLayout.DipPerPt;
                double vx = cx * z;
                if (vx < _sv.HorizontalOffset || vx > _sv.HorizontalOffset + ViewportWidth * 0.8) targetX = vx - 16;
            }
            else
            {
                // Zoomed into a spread: bring the target page into view when it is off to one side.
                double left = _layout.Left(page) * z, right = left + _layout.PageWidth(page) * z;
                if (right < _sv.HorizontalOffset + 16 || left > _sv.HorizontalOffset + ViewportWidth - 16) targetX = left - 16;
            }
        }
        double targetY = Math.Clamp(contentY * z, 0, Math.Max(0, _sv.ScrollableHeight));
        targetX = Math.Clamp(targetX, 0, Math.Max(0, _sv.ScrollableWidth));
        if (!animate || !AnimationsEnabled || Math.Abs(targetY - _sv.VerticalOffset) > 3 * ViewportHeight)
        {
            StopAnimations();
            _sv.ChangeView(targetX, targetY, null, true);
        }
        else SmoothScrollTo(targetX, targetY);
    }

    private bool AnimationsEnabled
    {
        get { try { return _uiSettings.AnimationsEnabled; } catch { return true; } }
    }

    private void SmoothScrollBy(double dy)
    {
        if (!IsReady) return;
        double baseY = _scrollAnim ? _targetY : _sv.VerticalOffset;
        double baseX = _scrollAnim ? _targetX : _sv.HorizontalOffset;
        SmoothScrollTo(baseX, baseY + dy);
    }

    private void SmoothScrollTo(double x, double y)
    {
        if (!IsReady) return;
        EndSettling();
        x = Math.Clamp(x, 0, Math.Max(0, _sv.ScrollableWidth));
        y = Math.Clamp(y, 0, Math.Max(0, _sv.ScrollableHeight));
        if (_zoomAnim) StopAnimations();
        if (!AnimationsEnabled)
        {
            _sv.ChangeView(x, y, null, true);
            return;
        }
        if (!_scrollAnim)
        {
            _animX = _sv.HorizontalOffset; _animY = _sv.VerticalOffset;
            _scrollAnim = true;
        }
        _targetX = x; _targetY = y;
        EnsureRendering();
    }

    private void ZoomAround(double zoom, Point viewportPoint, bool animate)
    {
        zoom = Math.Clamp(zoom, _minZoom, _maxZoom);
        if (!IsReady) { _pendingAnchor = GetAnchor() with { Zoom = zoom, Mode = ZoomMode.Custom }; return; }
        EndSettling();
        StopScrollAnimation();
        if (!_zoomAnim)
        {
            _zoomAnchorViewport = viewportPoint;
            _zoomAnchorContent = ViewportToContent(viewportPoint);
            _animZoom = _sv.ZoomFactor;
        }
        else if (viewportPoint != _zoomAnchorViewport)
        {
            // Re-anchor on the point under the new cursor position using the animated (current) state.
            _zoomAnchorContent = AnimatedViewportToContent(viewportPoint);
            _zoomAnchorViewport = viewportPoint;
        }
        _targetZoom = zoom;
        _lastProgZoom = zoom;
        if (!animate || !AnimationsEnabled)
        {
            _zoomAnim = false;
            ApplyZoomFrame(zoom);
            return;
        }
        _zoomAnim = true;
        EnsureRendering();
    }

    private Point AnimatedViewportToContent(Point vp)
    {
        // During a zoom animation the anchor content point sits exactly at the anchor viewport point.
        double z = _animZoom;
        return new Point(_zoomAnchorContent.X + (vp.X - _zoomAnchorViewport.X) / z,
                         _zoomAnchorContent.Y + (vp.Y - _zoomAnchorViewport.Y) / z);
    }

    private void ApplyZoomFrame(double z)
    {
        _lastProgZoom = z;
        double contentW = _layout.Width * z;
        double hx = contentW <= ViewportWidth ? 0 : _zoomAnchorContent.X * z - _zoomAnchorViewport.X;
        double vy = _zoomAnchorContent.Y * z - _zoomAnchorViewport.Y;
        hx = Math.Clamp(hx, 0, Math.Max(0, contentW - ViewportWidth));
        vy = Math.Clamp(vy, 0, Math.Max(0, _layout.Height * z - ViewportHeight));
        _sv.ChangeView(hx, vy, (float)z, true);
    }

    private void StopScrollAnimation() => _scrollAnim = false;

    private void StopAnimations()
    {
        EndSettling(); // any explicit move supersedes the view that was still being restored
        _scrollAnim = false;
        _zoomAnim = false;
    }

    // ───────────────────────────── per-frame driver ─────────────────────────────

    private void EnsureRendering()
    {
        if (_renderingHooked || _closed) return;
        _renderingHooked = true;
        _lastFrameTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private void UnhookRendering()
    {
        if (!_renderingHooked) return;
        _renderingHooked = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        if (_closed) { UnhookRendering(); return; }
        long now = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((now - _lastFrameTicks) / (double)Stopwatch.Frequency, 0.001, 0.05);
        _lastFrameTicks = now;
        bool active = false;

        if (_zoomAnim)
        {
            double k = 1 - Math.Exp(-dt / 0.045);
            _animZoom += (_targetZoom - _animZoom) * k;
            if (Math.Abs(_targetZoom - _animZoom) < 0.0005 * _targetZoom)
            {
                _animZoom = _targetZoom;
                _zoomAnim = false;
            }
            else active = true;
            ApplyZoomFrame(_animZoom);
            QueueViewChanged();
        }
        else if (_scrollAnim)
        {
            double k = 1 - Math.Exp(-dt / 0.055);
            _animX += (_targetX - _animX) * k;
            _animY += (_targetY - _animY) * k;
            if (Math.Abs(_targetY - _animY) < 0.5 && Math.Abs(_targetX - _animX) < 0.5)
            {
                _animX = _targetX; _animY = _targetY;
                _scrollAnim = false;
            }
            else active = true;
            _sv.ChangeView(_animX, _animY, null, true);
        }

        if (_autoScrollVelocity != 0 && _selDragging)
        {
            active = true;
            double y = Math.Clamp(_sv.VerticalOffset + _autoScrollVelocity * dt, 0, _sv.ScrollableHeight);
            _sv.ChangeView(null, y, null, true);
        }

        if (TickFlashes()) active = true;
        if (TickRulerAnimation(dt)) active = true;

        if (!active) UnhookRendering();
    }

    // ───────────────────────────── raster scale ─────────────────────────────

    /// <summary>Device pixels per layout DIP × 1000 of the current raster (0 = not yet known).</summary>
    private int _scaleKey;
    /// <summary>Zoom the current raster scale was derived from.</summary>
    private double _rasterZoom = double.NaN;

    private float PxPerDip => _scaleKey / 1000f;

    private void ApplyRasterScale(bool force)
    {
        if (_closed || !_loaded) return;
        if (XamlRoot is { } root) _rasterizationScale = root.RasterizationScale;
        double z = _sv.ZoomFactor;
        double dpiScale = z;
        double maxAxis = Math.Max(_layout.Width, _layout.Height);
        if (maxAxis > 0) dpiScale = Math.Min(dpiScale, MaxSurfacePixels / (maxAxis * _rasterizationScale));
        double pxPerDip = Math.Max(0.02, _rasterizationScale * dpiScale);
        int key = (int)Math.Round(pxPerDip * 1000);
        if (!force && key == _scaleKey) { _rasterZoom = z; return; }
        _rasterZoom = z;
        if (key != _scaleKey)
        {
            if (_scaleKey != 0)
            {
                _recentScales.Remove(_scaleKey);
                _recentScales.Insert(0, _scaleKey);
                if (_recentScales.Count > 3) _recentScales.RemoveAt(_recentScales.Count - 1);
            }
            _recentScales.Remove(key);
            _scaleKey = key;
            _failed.Clear();
        }
        float newDpiScale = (float)(key / 1000.0 / _rasterizationScale);
        if (Math.Abs(_canvas.DpiScale - newDpiScale) > 1e-6) _canvas.DpiScale = newDpiScale;
        UpdateTiles();
    }
}
