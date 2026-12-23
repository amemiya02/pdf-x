using System.Diagnostics;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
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
    private PdfDestination? _pendingTarget; // where to go from there, as soon as there is a view to work it out for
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
            HorizontalAlignment = HorizontalAlignment.Left, // the grid around it is centred: twice would round twice
            VerticalAlignment = VerticalAlignment.Top,
            Width = 1, Height = 1,
        };
        // The field being filled in lies over the pages, in the same units.
        var pages = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        pages.Children.Add(new PageLayer(this) { Children = { _canvas } });
        pages.Children.Add(_formLayer = new FormLayer(this));
        _sv = new ScrollViewer
        {
            Content = pages,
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
        // The document scrolls for screen readers. This would only stand between it and the form field.
        AutomationProperties.SetAccessibilityView(_sv, AccessibilityView.Raw);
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
        _canvas.SizeChanged += OnCanvasSizeChanged;
        _rulerCanvas.Draw += OnRulerDraw;
        _sv.ViewChanged += OnScrollViewerViewChanged;
        _sv.SizeChanged += OnScrollViewerSizeChanged;
        _sv.DirectManipulationStarted += OnDirectManipulationStarted;
        _sv.DirectManipulationCompleted += OnDirectManipulationCompleted;
        _sv.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnScrollViewerWheel), true);
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnAnyPointerPressed), true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(OnAnyPointerMoved), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnAnyPointerReleased), true);
        AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndPan()), true);

        HookInput();
        HookForms();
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
            if (_doc != null) { TileCache.RegisterViewer(_doc); AttachForm(_doc); }
            if (old != null)
            {
                TileCache.UnregisterViewer(old);
                try { old.Release(); } catch { }
            }
            BuildLayout();
            _needsInitialView = _doc != null;
            TryApplyInitialView();
            _canvas.Invalidate();
            QueueViewChanged();
        }
    }

    /// <summary>
    /// Carries on with <paramref name="document"/>, the same file as it is after being rewritten on disk:
    /// place, zoom and arrangement stay, and the old pages stay on screen until the new ones are drawn.
    /// Takes a reference of its own, like <see cref="Document"/>. Highlights and search hits belong to the
    /// caller, who replaces them.
    /// </summary>
    public void ReplaceDocument(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_closed || ReferenceEquals(document, _doc)) return;
        if (_doc is not { } old) { Document = document; return; }

        document.AddRef();
        TileCache.RegisterViewer(document);
        ViewAnchor? place = IsReady ? GetAnchor() : _pendingAnchor;
        bool sameLayout = old.PageSizes.SequenceEqual(document.PageSizes);
        ResetRevisionState();
        HoldTiles(old);
        _doc = document;
        AttachForm(document);
        try { old.Release(); } catch { }

        // With the same pages the view does not have to move at all, not even by a rounding error.
        if (!sameLayout)
        {
            BuildLayout();
            if (_presenting) _presentPage = Math.Clamp(_presentPage, 0, Math.Max(0, _layout.Count - 1));
            ShowOnNewLayout(place);
            ApplyRasterScale(force: true);
        }
        if (_rulerEnabled && _rulerPage >= 0) ReplaceRuler();
        UpdateTiles();
        _reportedPage = -1; // the page count may be another one
        _canvas.Invalidate();
        QueueViewChanged();
    }

    public int PageCount => _layout.Count;

    public int CurrentPage
    {
        get
        {
            if (_layout.Count == 0) return 0;
            if (_presenting && _pendingAnchor is null) return _layout.RowFirst(_presentPage);
            if (!IsReady) return _pendingAnchor?.PageIndex ?? 0;
            double y = (ViewY + ViewportHeight * 0.5) / ViewZoom;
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

    public double Zoom => IsReady ? ViewZoom : PendingView.Zoom;

    public ZoomMode ZoomMode => _presenting ? ZoomMode.FitPage : _zoomMode;

    /// <summary>Glide when scrolling and zooming by key, button or wheel. Off, or with Windows animations off, the view jumps.</summary>
    internal bool SmoothScrolling { get; set; } = true;

    public double MinZoom
    {
        get => _minZoom;
        set { _minZoom = Math.Clamp(value, 0.01, _maxZoom); if (!_presenting) _sv.MinZoomFactor = (float)_minZoom; }
    }

    public double MaxZoom
    {
        get => _maxZoom;
        set { _maxZoom = Math.Max(value, _minZoom); if (!_presenting) _sv.MaxZoomFactor = (float)_maxZoom; }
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
            if (_editor is { } editor) ColourEditor(editor);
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
            if (!IsReady || _presenting) { RebuildLayout(() => _spread = value); return; }

            // The corner of the view may show no more than the last of another page, which can end up in
            // a row far from the page being read.
            FinishGlide();
            var corner = GetAnchor();
            int reading = CurrentPage;
            bool sameRow = _layout.RowFirst(Math.Clamp(corner.PageIndex, 0, _layout.Count - 1)) == reading;
            RebuildLayout(() => _spread = value, sameRow ? null : () => TopOf(reading, corner));
        }
    }

    private PageRotation _rotation;

    /// <summary>
    /// How far every page is turned, clockwise, on top of the page's own /Rotate. Changing it keeps what
    /// is in the middle of the view there. Every position this control takes or gives stays in points of
    /// the page as stored.
    /// </summary>
    public new PageRotation Rotation
    {
        get => _rotation;
        set
        {
            if (_rotation == value) return;
            FinishGlide();
            // A place that is still being restored was recorded with the rotation about to be set.
            if (!IsReady || _presenting || _restoring is not null && !IsAsTurned) { RebuildLayout(() => _rotation = value); return; }

            // Turning on from an untouched turn starts from the original place again, so going all the
            // way round ends exactly where it began instead of drifting with every fitted zoom.
            if (!IsAsTurned) _turned = new TurnedView(GetAnchor(), _rotation, MiddleOfView());
            var t = _turned!;
            RebuildLayout(() => _rotation = value,
                () => value == t.Rotation || t.Anchor.Mode == ZoomMode.FitPage ? t.Anchor : AnchorAround(t.Middle.Page, t.Middle.Point, t.Anchor));
            _turned = t with { X = ViewX, Y = ViewY, Zoom = ViewZoom };
        }
    }

    /// <summary>The view before the pages were turned, and where turning them has put it.</summary>
    private sealed record TurnedView(ViewAnchor Anchor, PageRotation Rotation, (int Page, PdfPoint Point) Middle,
        double X = double.NaN, double Y = double.NaN, double Zoom = double.NaN);

    private TurnedView? _turned; // forgotten with the layout it belongs to

    /// <summary>The view has not moved since the pages were last turned.</summary>
    private bool IsAsTurned => _turned is { } t && Math.Abs(ViewX - t.X) <= 1 && Math.Abs(ViewY - t.Y) <= 1 && Math.Abs(ViewZoom - t.Zoom) <= 1e-4;

    private (int Page, PdfPoint Point) MiddleOfView()
        => HitPage(ViewportToContent(new Point(ViewportWidth * 0.5, ViewportHeight * 0.5)), clampToPage: true)!.Value;

    /// <summary>The view that has a page point in its middle, as far as the ends of the document allow.</summary>
    private ViewAnchor AnchorAround(int page, PdfPoint point, ViewAnchor like)
    {
        double z = ZoomFor(like, page);
        double w = ViewportWidth / z, h = ViewportHeight / z;
        var c = _layout.ToContent(page, point.X, point.Y);
        double x = _layout.Width <= w ? (_layout.Width - w) * 0.5 : Math.Clamp(c.X - w * 0.5, 0, _layout.Width - w);
        double y = Math.Clamp(c.Y - h * 0.5, 0, Math.Max(0, _layout.Height - h));
        return AnchorAt(new Point(x, y), like.Zoom, like.Mode);
    }

    /// <summary>The view that starts at the top left of a page.</summary>
    private ViewAnchor TopOf(int page, ViewAnchor like)
    {
        var corner = _layout.ToPage(page, new Point(_layout.Left(page), _layout.Top(page)));
        return like with { PageIndex = page, X = corner.X, Y = corner.Y };
    }

    private void RebuildLayout(Action change, Func<ViewAnchor>? place = null)
    {
        // Keep the reader's place: a spread holds two pages, so the anchor is taken by page,
        // and a zoom that was fitted is fitted again to the new arrangement.
        ViewAnchor? anchor = IsReady ? GetAnchor() : _presenting ? PendingView : _pendingAnchor;
        change();
        if (_doc != null)
        {
            // Floating things positioned in viewport coordinates belong to the old arrangement.
            EndHover();
            CancelLinkHints();

            BuildLayout();
            ShowOnNewLayout(anchor is null ? null : place?.Invoke() ?? anchor);
            ApplyRasterScale(force: true);
            if (_rulerEnabled && _rulerPage >= 0) SnapRulerDisplay(); // its band is cached in content coordinates
            else if (_rulerEnabled) PlaceRulerInitial();
        }
        _reportedPage = -1; // the page range shown ("4–5") can change while the first page does not
        _canvas.Invalidate();
        QueueViewChanged();
    }

    /// <summary>Shows a place, or what is being presented, on the layout just built: now, or as soon as the view is ready.</summary>
    private void ShowOnNewLayout(ViewAnchor? place)
    {
        if (!_presenting)
        {
            if (place is { } a) Restore(a);
            return;
        }
        if (IsReady && !_needsInitialView) { ShowPresentation(); return; }
        _needsInitialView = _doc != null;
        TryApplyInitialView();
    }

    /// <summary>The place in view, or that the view is on its way to.</summary>
    public ViewAnchor GetAnchor()
    {
        var view = _layout.Count == 0 ? new ViewAnchor(0, 0, 0, Zoom, _zoomMode)
            : !IsReady ? PendingView
            : _presenting ? AnchorAfterPresentation()
            : PlaceAtRest();
        return view with { Rotation = _rotation };
    }

    /// <summary>The view to come while there is none.</summary>
    private ViewAnchor PendingView
        => _pendingAnchor ?? (_presenting && _layout.Count > 0 ? AnchorAfterPresentation() : new ViewAnchor(0, 0, 0, 1.0, _zoomMode));

    private ViewAnchor PlaceAtRest()
    {
        if (_restoring is { } place) return place with { Zoom = ViewZoom };
        var (x, y, z) = Rest;
        // A fitted page is centred with slack above it, so the top-left corner usually lies on
        // the page before. What is being read is the page in the middle of the view.
        if (_zoomMode == ZoomMode.FitPage) return new ViewAnchor(PageInMiddle(), 0, 0, z, _zoomMode);
        double slack = Math.Max(0, (ViewportWidth - _layout.Width * z) * 0.5);
        return AnchorAt(new Point((x - slack) / z, y / z), z, _zoomMode);
    }

    /// <summary>The anchor for a view whose top-left corner shows the content point <paramref name="tl"/>.</summary>
    private ViewAnchor AnchorAt(Point tl, double zoom, ZoomMode mode)
    {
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
        // The point may lie a little beside the page: that is what brings the view back to exactly here.
        var pt = _layout.ToPage(page, tl);
        return new ViewAnchor(page, pt.X, pt.Y, zoom, mode);
    }

    /// <summary>
    /// The content point an anchor puts at the top left of the view. Page point (0, 0) is the end of a page
    /// upside down; here it stands for the top left of the page whichever way it is turned.
    /// </summary>
    private Point CornerOf(ViewAnchor a, int page)
        => a is { X: 0, Y: 0 } ? new Point(_layout.Left(page), _layout.Top(page)) : _layout.ToContent(page, a.X, a.Y);

    public void RestoreAnchor(ViewAnchor anchor)
    {
        if (_closed) return;
        _pendingTarget = null;
        Restore(anchor);
    }

    private void Restore(ViewAnchor anchor)
    {
        _moves++;
        StopAnimations();
        if (!IsReady || _needsInitialView)
        {
            _pendingAnchor = anchor;
            _needsInitialView = _doc != null;
            TryApplyInitialView();
            return;
        }
        if (_presenting)
        {
            RememberForAfterPresentation(anchor);
            PresentPage(anchor.PageIndex);
            return;
        }
        ApplyAnchor(anchor);
        _restoring = anchor;
    }

    /// <summary>
    /// Goes back to an earlier view, as <see cref="GetAnchor"/> gave it: whatever was in its top left corner
    /// is there again. If the pages have been turned since, that point is brought into view instead: what
    /// followed it no longer lies below and to the right of it. The zoom stays as it is now.
    /// </summary>
    public void ReturnTo(ViewAnchor view, bool animate = true)
    {
        if (_layout.Count == 0) return;
        int page = Math.Clamp(view.PageIndex, 0, _layout.Count - 1);
        bool pageTop = view is { X: 0, Y: 0 };
        if (view.Rotation != _rotation && !pageTop) NavigateTo(page, view.X, view.Y, animate, null);
        else if (!IsReady)
        {
            _moves++;
            _pendingAnchor = PendingView with { PageIndex = page, X = view.X, Y = view.Y };
            _pendingTarget = null;
            _needsInitialView = true;
        }
        // A fitted page was in the middle of the view, not at the top.
        else if (_presenting || _zoomMode == ZoomMode.FitPage && pageTop) NavigateTo(page, null, null, animate, null);
        else
        {
            var corner = CornerOf(view, page);
            double z = Rest.Zoom;
            MoveTo(corner.X * z, corner.Y * z, animate);
        }
    }

    public void GoTo(PdfDestination destination, bool animate = true)
        => NavigateTo(destination.PageIndex, destination.X, destination.Y, animate, null);

    /// <summary>Follows an entry of the table of contents. Like a link, it first tells through <see cref="Navigating"/> where it leaves from.</summary>
    public async void GoTo(PageTarget target)
    {
        int move = ++_moves;
        if (await WhereAsync(target) is not { } destination || move != _moves) return;
        Navigating?.Invoke(this, GetAnchor());
        GoTo(destination);
    }

    /// <summary>Goes to something on a page, which ends up a little below the top of the view.</summary>
    public void GoToPassage(int pageIndex, PdfRect passage, bool animate = true) =>
        NavigateTo(pageIndex, null, MathF.Max(0, passage.Y - RoomAbove), animate, null);

    /// <summary>The same for part of a page's text.</summary>
    public async void GoToText(int pageIndex, int charIndex, int length, bool animate = true)
    {
        int move = ++_moves, gen = _gen;
        if (_doc is not { } doc || pageIndex < 0 || pageIndex >= _layout.Count) return;
        PdfRect? passage = null;
        try
        {
            var text = await doc.GetPageTextAsync(pageIndex, RenderPriority.Urgent, cache: true, CancellationToken.None);
            if (text.GetRangeRects(charIndex, length) is [var first, ..]) passage = first;
        }
        catch (PdfLoadException) { } // its page will have to do
        catch (OperationCanceledException) { return; } // closed
        if (_closed || gen != _gen || move != _moves) return;
        if (passage is { } place) GoToPassage(pageIndex, place, animate); else GoToPage(pageIndex, animate);
    }

    /// <summary>Points left above what is gone to, to see what leads up to it.</summary>
    private const float RoomAbove = 140;

    public void GoToPage(int pageIndex, bool animate = true) => NavigateTo(pageIndex, null, null, animate, null);

    public void ScrollByLines(double lines) => SmoothScrollBy(0, lines * LineDip);

    /// <summary>Like <see cref="ScrollByLines"/>, to the right (or left for a negative count).</summary>
    public void ScrollHorizontallyByLines(double lines) => SmoothScrollBy(lines * LineDip, 0);

    /// <summary>The pages are wider than the viewport.</summary>
    public bool CanScrollHorizontally => IsReady && !_presenting && _layout.Width * Rest.Zoom - ViewportWidth > 0.5;

    public void ScrollByViewport(double fraction) => SmoothScrollBy(0, fraction * ViewportHeight);

    public void ScrollToStart()
    {
        if (_presenting) PresentPage(0); else SmoothScrollTo(Rest.X, 0);
    }

    public void ScrollToEnd()
    {
        if (_presenting) PresentPage(_layout.Count - 1); else SmoothScrollTo(Rest.X, _layout.Height * Rest.Zoom);
    }

    public void NextPage()
    {
        if (!IsReady || _layout.Count == 0) return;
        if (_presenting) { PresentPage(_layout.NextRowFirst(_presentPage)); return; }
        int top = PageToTurn(out double intoPage);
        int target = _layout.NextRowFirst(top);
        if (target == top && intoPage <= 1) return;
        NavigateTo(target, null, null, true, null);
    }

    public void PreviousPage()
    {
        if (!IsReady || _layout.Count == 0) return;
        if (_presenting) { PresentPage(_layout.PreviousRowFirst(_presentPage)); return; }
        int top = PageToTurn(out double intoPage);
        int target = intoPage > 4 / Rest.Zoom + _layout.Gap ? top : _layout.PreviousRowFirst(top);
        NavigateTo(target, null, null, true, null);
    }

    /// <summary>Zooming, like fitting, has no effect while <see cref="IsPresenting"/>.</summary>
    public void SetZoom(double zoom, bool animate = true)
    {
        if (_presenting) return;
        if (_restoring is { } place)
        {
            // The restored place has not arrived yet: change what is being restored.
            _restoring = place with { Zoom = Math.Clamp(zoom, _minZoom, _maxZoom), Mode = ZoomMode.Custom };
            ApplyAnchor(_restoring.Value);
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
        if (_presenting) return;
        _zoomMode = ZoomMode.FitWidth;
        _fitWidthCap = double.MaxValue;
        if (!IsReady)
        {
            if (_pendingAnchor is { } pending) _pendingAnchor = pending with { Mode = ZoomMode.FitWidth };
            QueueViewChanged();
            return;
        }
        var a = GetAnchor() with { Mode = ZoomMode.FitWidth };
        if (_restoring is not null) _restoring = a;
        ApplyAnchor(a);
    }

    public void FitPage()
    {
        if (_presenting) return;
        _zoomMode = ZoomMode.FitPage;
        if (!IsReady)
        {
            // Without a place to go to, the first view would be the default one, at fit width.
            _pendingAnchor = (_pendingAnchor ?? new ViewAnchor(0, 0, 0, 1.0, ZoomMode.FitPage)) with { Mode = ZoomMode.FitPage };
            QueueViewChanged();
            return;
        }
        // At an end of the document a fitted page need not be the one in the middle.
        int page = _restoring is { Mode: ZoomMode.FitPage } fitted ? fitted.PageIndex : PageInMiddle();
        var a = new ViewAnchor(page, 0, 0, Zoom, ZoomMode.FitPage);
        if (_restoring is not null) _restoring = a;
        ApplyAnchor(a);
    }

    public new void ActualSize() => SetZoom(1.0);

    /// <summary>Releases the document and every GPU resource. The control is dead afterwards.</summary>
    public void Close()
    {
        if (_closed) return;
        StopAnimations();
        Document = null;
        CloseReader();
        _closed = true;
        _gen++;
        _rasterTimer.Stop();
        _hoverTimer.Stop();
        _settleTimer?.Stop();
        _reachTimer?.Stop();
        _flashes.Clear();
        UnhookRendering();
        UnhookXamlRoot();
        _canvas.RegionsInvalidated -= OnRegionsInvalidated;
        _canvas.CreateResources -= OnCreateResources;
        _canvas.SizeChanged -= OnCanvasSizeChanged;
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

    // Where the view is. A view that has been asked for counts as being there already (see "settling").
    private double ViewZoom => _presenting ? _layout.FittedZoom : _settling ? _lastProgZoom : _sv.ZoomFactor;
    private double ViewX => _presenting ? 0 : _settling ? _settleX : _sv.HorizontalOffset;
    private double ViewY => _presenting ? 0 : _settling ? _settleY : _sv.VerticalOffset;

    /// <summary>
    /// Where the view will be once the glide under way, if there is one, has ended. Whatever moves the view
    /// on starts from here, or a key pressed during a glide would undo part of the one before.
    /// </summary>
    private (double X, double Y, double Zoom) Rest
    {
        get
        {
            if (_zoomAnim) { var (x, y) = ZoomedOffset(_targetZoom); return (x, y, _targetZoom); }
            return _scrollAnim ? (_targetX, _targetY, _targetZoom) : (ViewX, ViewY, ViewZoom);
        }
    }

    /// <summary>An offset, kept within what there is to scroll. The ScrollViewer's own extent is one layout pass behind a change.</summary>
    private (double X, double Y) WithinLayout(double x, double y, double zoom)
        => (Math.Clamp(x, 0, Math.Max(0, _layout.Width * zoom - ViewportWidth)), Math.Clamp(y, 0, Math.Max(0, _layout.Height * zoom - ViewportHeight)));

    private bool IsReady => _loaded && !_closed && _sv.ActualWidth > 0 && _sv.ActualHeight > 0 && _layout.Count > 0;

    private void BuildLayout()
    {
        IReadOnlyList<PdfSize> sizes = Array.Empty<PdfSize>();
        if (_doc != null)
        {
            try { sizes = _doc.PageSizes; } catch { sizes = Array.Empty<PdfSize>(); }
        }
        _layout = new PageLayout(sizes, OuterPadding, Gap, _spread, _rotation);
        _turned = null;
        ApplyCanvasSize();
        ClearLeaving(); // no longer where their fields are
        PlaceEditor();
    }

    private void ApplyCanvasSize()
    {
        // The surface takes on the new size before the scale can follow. Too large a surface throws, or
        // ends the process, so a scale that would make it one has to go first.
        double limit = MaxSurfacePixels / (Math.Max(_layout.Width, _layout.Height) * _rasterizationScale);
        if (_canvas.DpiScale > limit) _canvas.DpiScale = (float)limit;
        _canvas.Width = Math.Max(1, _layout.Width);
        _canvas.Height = Math.Max(1, _layout.Height);
    }

    private void ResetDocumentState()
    {
        StopAnimations();
        ResetRevisionState();
        DropHeldTiles();
        _recentScales.Clear();
        _highlightsByPage.Clear();
        _hitsByPage.Clear();
        _hitRects.Clear();
        _activeHit = null;
        _rulerPage = -1;
        _presentPage = 0;
        RememberForAfterPresentation(new ViewAnchor(0, 0, 0, 1.0, ZoomMode.FitWidth));
        _pendingAnchor = null;
        _pendingTarget = null;
        _needsInitialView = false;
    }

    /// <summary>Drops everything that was read from the file or points into its text.</summary>
    private void ResetRevisionState()
    {
        if (_doc is { } doc) DetachForm(doc);
        _gen++;
        ForgetReaderDocument();
        CancelAllRequests();
        _failed.Clear();
        _reachTimer?.Stop();
        _reachAskedLast = 0;
        _pages.Clear();
        _pressPending = _selDragging = false;
        _pressLink = null;
        ReleaseCapture();
        ClearSelection();
        _selAnchor = _selFocus = default;
        _flashes.Clear();
        EndHover();
        CancelLinkHints();
    }

    /// <summary>Viewport (DIPs relative to this control) → canvas content (100 % layout DIPs).</summary>
    private Point ViewportToContent(Point p)
    {
        double z = ViewZoom;
        double shiftX = Math.Max(0, (ViewportWidth - _layout.Width * z) * 0.5);
        return new Point((p.X - shiftX + ViewX) / z, (p.Y + ViewY) / z);
    }

    private Point ContentToViewport(Point c)
    {
        double z = ViewZoom;
        double shiftX = Math.Max(0, (ViewportWidth - _layout.Width * z) * 0.5);
        return new Point(c.X * z - ViewX + shiftX, c.Y * z - ViewY);
    }

    private Rect ContentToViewport(Rect r)
    {
        double z = ViewZoom;
        var tl = ContentToViewport(new Point(r.X, r.Y));
        return new Rect(tl.X, tl.Y, r.Width * z, r.Height * z);
    }

    /// <summary>Visible content rectangle in layout DIPs.</summary>
    private Rect VisibleContentRect()
    {
        double z = ViewZoom;
        double x = ViewX / z, y = ViewY / z;
        double w = ViewportWidth / z, h = ViewportHeight / z;
        if (_layout.Width * z <= ViewportWidth) { x = 0; w = _layout.Width; }
        return new Rect(x, y, Math.Max(0, w), Math.Max(0, h));
    }

    /// <summary>First page of the row in the middle of the view.</summary>
    private int PageInMiddle()
    {
        var (_, y, z) = Rest;
        return Math.Clamp(_layout.NearestPageAt((y + ViewportHeight * 0.5) / z), 0, _layout.Count - 1);
    }

    /// <summary>The page that turning the page starts from, and how far into it the view begins.</summary>
    private int PageToTurn(out double intoPageDip)
    {
        // A fitted page is in the middle of the view; at the top of a tall one is still the page before.
        if (_zoomMode == ZoomMode.FitPage) { intoPageDip = 0; return PageInMiddle(); }
        var rest = Rest;
        double y = rest.Y / rest.Zoom + 0.5;
        // Going to a page leaves part of the gap above it in view: that is this page, not the one before.
        int p = Math.Clamp(_layout.PageAt(y + _layout.Gap * 0.5), 0, _layout.Count - 1);
        intoPageDip = y - _layout.Top(p);
        return p;
    }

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
        var (place, target) = (_pendingAnchor, _pendingTarget);
        _pendingAnchor = null;
        _pendingTarget = null;
        if (_presenting)
        {
            // Unless another place has been asked for, a presentation goes on as it was before it left the tree.
            if (place is { } from)
            {
                RememberForAfterPresentation(from);
                _presentPage = Math.Clamp(from.PageIndex, 0, _layout.Count - 1);
            }
            ShowPresentation();
        }
        else
        {
            if (place is { } a) Restore(a);
            else
            {
                _zoomMode = ZoomMode.FitWidth;
                SetViewImmediate(FitWidthZoom(), 0, 0);
            }
            if (target is { } t) NavigateTo(t.PageIndex, t.X, t.Y, animate: false, null);
        }
        ApplyRasterScale(force: true);
        QueueViewChanged();
    }

    // ───────────────────────── settling ─────────────────────────
    //
    // ChangeView only takes effect with the next layout pass (for a hidden view, once it is shown), and
    // only as far as the ScrollViewer has measured the document by then. A very tall one, or one that has
    // just been laid out anew, is still too short: the view would open on page 1 instead of where the
    // reader left off. So the view asked for is kept, and asked for again, until the ScrollViewer reports it.

    private bool _settling;
    private double _settleX, _settleY;  // the offset asked for; the zoom is _lastProgZoom
    private ViewAnchor? _restoring;     // the place it came from, if it was one to be restored
    private int _settleTries;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _settleTimer;

    /// <summary>Moves the view, without a glide, and sees to it that it gets there.</summary>
    private void Jump(double x, double y, double zoom)
    {
        _userManipulating = _manipulationEnding = false;
        _lastProgZoom = zoom;
        (_settleX, _settleY) = WithinLayout(x, y, zoom);
        _settling = true;
        _sv.ChangeView(_settleX, _settleY, (float)zoom, true);
        StartSettleTimer();
        QueueViewChanged();
    }

    private void StartSettleTimer()
    {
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
        _settling = false;
        _restoring = null;
        _settleTimer?.Stop();
    }

    private void CheckSettled()
    {
        if (_presenting && IsReady && !_closed)
        {
            if (IsPresentationInPlace || ++_settleTries > 20) _settleTimer!.Stop();
            else ApplyPresentationView();
            return;
        }
        if (_closed || !_settling || !IsReady) { EndSettling(); return; }

        double tolerance = 2 + _settleY * 1e-7; // the ScrollViewer counts in floats
        bool arrived = Math.Abs(_sv.VerticalOffset - Math.Min(_settleY, _sv.ScrollableHeight)) <= tolerance
            && Math.Abs(_sv.HorizontalOffset - Math.Min(_settleX, _sv.ScrollableWidth)) <= tolerance
            && Math.Abs(_sv.ZoomFactor - _lastProgZoom) <= 1e-3;
        // An extent that cannot hold the target yet is the symptom; give layout a few ticks
        // before believing that the target really is past the end of the document.
        bool measured = _canvas.Height - _canvas.ActualHeight <= 1 + _canvas.Height * 1e-6;
        bool extentReady = _sv.ScrollableHeight >= _settleY - tolerance && _sv.ScrollableWidth >= _settleX - tolerance || measured && _settleTries >= 4;
        if (arrived && extentReady) { EndSettling(); return; }
        // A hidden view takes no ChangeView at all. Keep the place; showing the view raises ViewChanged.
        if (++_settleTries > 20) { _settleTimer!.Stop(); return; }

        _sv.ChangeView(_settleX, _settleY, (float)_lastProgZoom, true);
    }

    private void ApplyAnchor(ViewAnchor a)
    {
        if (_layout.Count == 0) return;
        int page = Math.Clamp(a.PageIndex, 0, _layout.Count - 1);
        _scrollAnim = _zoomAnim = false;
        _zoomMode = a.Mode;
        // A restored fit-width view that was wider than the default cap was an explicit choice.
        if (a.Mode == ZoomMode.FitWidth && a.Zoom > DefaultZoomCap * 1.01) _fitWidthCap = double.MaxValue;
        double z = ZoomFor(a, page);
        var corner = a.Mode == ZoomMode.FitPage ? CornerAroundPage(page, z) : CornerOf(a, page);
        SetViewImmediate(z, corner.X, corner.Y);
    }

    /// <summary>The corner of a view that has a whole page, or spread, in its middle.</summary>
    private Point CornerAroundPage(int page, double zoom) => new(
        (_layout.Width - ViewportWidth / zoom) * 0.5,
        _layout.Top(page) - Math.Max(0, (ViewportHeight / zoom - _layout.RowHeight(page)) * 0.5));

    private double ZoomFor(ViewAnchor a, int page) => a.Mode switch
    {
        ZoomMode.FitWidth => FitWidthZoom(),
        ZoomMode.FitPage => FitPageZoom(page),
        _ => Math.Clamp(a.Zoom, _minZoom, _maxZoom),
    };

    /// <summary>Places content point (cx, cy) at the viewport's top-left at zoom z, without animation.</summary>
    private void SetViewImmediate(double z, double cx, double cy)
    {
        z = Math.Clamp(z, _minZoom, _maxZoom);
        Jump(cx * z, cy * z, z);
    }

    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_closed) return;
        if (_needsInitialView) { TryApplyInitialView(); return; }
        if (!IsReady) return;
        if (_presenting) ShowPresentation();
        else if (_settling || _zoomMode != ZoomMode.Custom) ApplyAnchor(GetAnchor() with { Mode = _zoomMode });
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
        if (_loaded && !_needsInitialView && _layout.Count > 0)
        {
            // Out of the tree nothing can be scrolled: carry the place along until the view is back.
            _pendingAnchor = _presenting ? null : PlaceAtRest();
            _needsInitialView = true;
        }
        CloseEditor();
        ClearLeaving();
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
        if ((_settling || _presenting && !IsPresentationInPlace) && _settleTimer is not { IsRunning: true }) StartSettleTimer();
        if (_userManipulating && !_settling && !_presenting && !_zoomAnim && Math.Abs(z - _lastProgZoom) > 0.002 * _lastProgZoom)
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
        // Now and then the ScrollViewer announces a view that was asked for here like this too, so the jump
        // goes on, and the zoom counts as the user's only once it has arrived.
        if (!_settling)
        {
            _moves++;
            StopAnimations();
        }
        _userManipulating = true;
        _manipulationEnding = false;
    }

    private void OnDirectManipulationCompleted(object? sender, object e) => _manipulationEnding = true;

    private void OnScrollViewerWheel(object sender, PointerRoutedEventArgs e)
    {
        UserInteracted?.Invoke(this, null);
        _moves++;
        if (_presenting || ScrollsSideways(e.KeyModifiers)) return; // dealt with by OnCanvasWheel
        if (_zoomedByCanvas) { _zoomedByCanvas = false; return; }   // so is this, and it may not have taken effect yet
        EndSettling();
        StopScrollAnimation();
        if ((e.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) != 0 && !_zoomAnim)
        {
            // Ctrl+wheel outside the page column: the ScrollViewer zooms natively.
            _userManipulating = true;
            _manipulationEnding = true;
        }
    }

    private void OnAnyPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _moves++; // also on the scroll bar
        EndSettling();
        UserInteracted?.Invoke(this, null);
        StopScrollAnimation();
        ArmPan(e);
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
        TellReaderWhenSettled();
        int page = CurrentPage;
        double zoom = Zoom;
        var mode = ZoomMode;
        if (page == _reportedPage && Math.Abs(zoom - _reportedZoom) < 1e-6 && mode == _reportedMode) return;
        _reportedPage = page; _reportedZoom = zoom; _reportedMode = mode;
        ViewChanged?.Invoke(this, null);
    }

    // ───────────────────────────── navigation ─────────────────────────────

    private void NavigateTo(int pageIndex, float? x, float? y, bool animate, PdfRect? focus)
    {
        _moves++;
        if (_layout.Count == 0) return;
        int page = Math.Clamp(pageIndex, 0, _layout.Count - 1);
        if (!IsReady)
        {
            _pendingAnchor = PendingView with { PageIndex = page, X = x ?? 0, Y = y ?? 0 };
            _pendingTarget = new PdfDestination(page, x, y);
            _needsInitialView = true;
            return;
        }
        if (_presenting) { PresentPage(page); return; }
        var (targetX, _, z) = Rest;
        double vw = ViewportWidth, vh = ViewportHeight / z;
        // Page x runs along the screen's vertical when the pages lie on their side. A line of text then
        // starts at x = 0, so a target that only names its y (an outline entry, usually) is that point.
        bool sideways = _layout.IsSideways;
        var at = _layout.ToContent(page, x ?? 0, y ?? 0);
        double pageTop = _layout.Top(page) - Math.Min(_layout.Gap, OuterPadding) * 0.5;
        double contentY;
        if (focus is { } f)
        {
            // Put the focus region about a third down the viewport (or its top at the top when it is tall).
            var region = _layout.ToContent(page, f);
            contentY = region.Height > vh * 0.66 ? region.Y - 8 / z : region.Y - Math.Max(8 / z, (vh - region.Height) / 3);
        }
        else if (sideways ? (x ?? y) is null : y is null)
        {
            if (_zoomMode == ZoomMode.FitPage)
            {
                var corner = CornerAroundPage(page, z);
                MoveTo(corner.X * z, corner.Y * z, animate);
                return;
            }
            contentY = pageTop;
        }
        else
        {
            // Turned like this, what follows a target lies above it: the target goes to the bottom of the
            // view then, unless there is not that much of its page left above.
            contentY = _rotation is PageRotation.Half or PageRotation.ThreeQuarter
                ? Math.Max(pageTop, at.Y + 8 / z - vh)
                : at.Y - 8 / z;
        }

        if (_layout.Width * z > vw)
        {
            double vx = at.X * z - targetX;
            if ((sideways ? y : x) is null)
            {
                // Zoomed into a spread: bring the target page into view when it is off to one side.
                double left = _layout.Left(page) * z, right = left + _layout.PageWidth(page) * z;
                if (right < targetX + 16 || left > targetX + vw - 16) targetX = left - 16;
            }
            else if (_rotation == PageRotation.None)
            {
                if (vx < 0 || vx > vw * 0.8) targetX = at.X * z - 16;
            }
            // Turned, the text goes on to either side of the target: centre it.
            else if (vx < vw * 0.1 || vx > vw * 0.9) targetX = at.X * z - vw * 0.5;
        }
        MoveTo(targetX, contentY * z, animate);
    }

    /// <summary>Goes to an offset at the zoom the view comes to rest at, in a glide unless that would be a long one.</summary>
    private void MoveTo(double x, double y, bool animate)
    {
        if (_zoomAnim) FinishGlide();
        SmoothScrollTo(x, y, animate && Math.Abs(y - ViewY) <= 3 * ViewportHeight);
    }

    private bool AnimationsEnabled
    {
        get { try { return _uiSettings.AnimationsEnabled; } catch { return true; } }
    }

    private bool GlidesEnabled => SmoothScrolling && AnimationsEnabled;

    private void SmoothScrollBy(double dx, double dy)
    {
        if (!IsReady) return;
        if (_presenting)
        {
            // However far: a presentation only moves by whole rows.
            if (dx + dy > 0) NextPage(); else if (dx + dy < 0) PreviousPage();
            return;
        }
        var (x, y, _) = Rest;
        SmoothScrollTo(x + dx, y + dy);
    }

    private void SmoothScrollTo(double x, double y, bool glide = true)
    {
        _moves++;
        if (!IsReady || _presenting) return;
        if (_zoomAnim) FinishGlide(); // the offset is one at the zoom that ends at
        double z = Rest.Zoom;
        (x, y) = WithinLayout(x, y, z);
        double fromX = ViewX, fromY = ViewY;
        EndSettling();
        EndPan();
        if (!glide || !GlidesEnabled)
        {
            _scrollAnim = false;
            Jump(x, y, z);
            return;
        }
        if (!_scrollAnim)
        {
            _animX = fromX; _animY = fromY;
            _scrollAnim = true;
        }
        _targetX = x; _targetY = y;
        _lastProgZoom = _targetZoom = z;
        EnsureRendering();
    }

    private void ZoomAround(double zoom, Point viewportPoint, bool animate)
    {
        zoom = Math.Clamp(zoom, _minZoom, _maxZoom);
        if (!IsReady) { _pendingAnchor = GetAnchor() with { Zoom = zoom, Mode = ZoomMode.Custom }; return; }
        StopScrollAnimation();
        EndPan();
        if (!_zoomAnim)
        {
            _zoomAnchorViewport = viewportPoint;
            _zoomAnchorContent = ViewportToContent(viewportPoint);
            _animZoom = ViewZoom;
        }
        else if (viewportPoint != _zoomAnchorViewport)
        {
            // Re-anchor on the point under the new cursor position using the animated (current) state.
            _zoomAnchorContent = AnimatedViewportToContent(viewportPoint);
            _zoomAnchorViewport = viewportPoint;
        }
        EndSettling();
        _targetZoom = zoom;
        _zoomAnim = true;
        if (!animate || !GlidesEnabled) FinishGlide(); else EnsureRendering();
    }

    private Point AnimatedViewportToContent(Point vp)
    {
        // During a zoom animation the anchor content point sits exactly at the anchor viewport point.
        double z = _animZoom;
        return new Point(_zoomAnchorContent.X + (vp.X - _zoomAnchorViewport.X) / z,
                         _zoomAnchorContent.Y + (vp.Y - _zoomAnchorViewport.Y) / z);
    }

    /// <summary>The offset at a zoom that leaves the point being zoomed on where it is.</summary>
    private (double X, double Y) ZoomedOffset(double z)
        => WithinLayout(_zoomAnchorContent.X * z - _zoomAnchorViewport.X, _zoomAnchorContent.Y * z - _zoomAnchorViewport.Y, z);

    /// <summary>Takes a glide to its end at once.</summary>
    private void FinishGlide()
    {
        if (!_zoomAnim && !_scrollAnim) return;
        var (x, y, z) = Rest;
        _zoomAnim = _scrollAnim = false;
        Jump(x, y, z);
    }

    private void StopScrollAnimation() => _scrollAnim = false;

    private void StopAnimations()
    {
        EndSettling(); // any explicit move supersedes the view that was still being restored
        EndPan();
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
            if (Math.Abs(_targetZoom - _animZoom) < 0.0005 * _targetZoom) FinishGlide();
            else
            {
                active = true;
                _lastProgZoom = _animZoom;
                var (x, y) = ZoomedOffset(_animZoom);
                _sv.ChangeView(x, y, (float)_animZoom, true);
                QueueViewChanged();
            }
        }
        else if (_scrollAnim)
        {
            double k = 1 - Math.Exp(-dt / 0.055);
            _animX += (_targetX - _animX) * k;
            _animY += (_targetY - _animY) * k;
            if (Math.Abs(_targetY - _animY) < 0.5 && Math.Abs(_targetX - _animX) < 0.5) FinishGlide();
            else
            {
                active = true;
                // Always with the zoom: one asked for just before has not taken effect yet, and would be dropped.
                _sv.ChangeView(_animX, _animY, (float)_targetZoom, true);
            }
        }

        if ((_autoScrollX != 0 || _autoScrollY != 0) && _selDragging)
        {
            active = true;
            _moves++;
            var (x, y) = WithinLayout(_sv.HorizontalOffset + _autoScrollX * dt, _sv.VerticalOffset + _autoScrollY * dt, ViewZoom);
            _sv.ChangeView(x, y, null, true);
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

    private int ScaleKeyFor(double dpiScale) => (int)Math.Round(Math.Max(0.02, _rasterizationScale * dpiScale) * 1000);

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e) => _rasterTimer.Start();

    private void ApplyRasterScale(bool force)
    {
        if (_closed || !_loaded) return;
        if (XamlRoot is { } root) _rasterizationScale = root.RasterizationScale;
        double z = ViewZoom;
        // Until the next layout pass the canvas still has its old size, which must not become too large
        // either. OnCanvasSizeChanged sees to the rest.
        double maxAxis = Math.Max(Math.Max(_layout.Width, _layout.Height), Math.Max(_canvas.ActualWidth, _canvas.ActualHeight));
        int key = ScaleKeyFor(maxAxis > 0 ? Math.Min(z, MaxSurfacePixels / (maxAxis * _rasterizationScale)) : z);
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
