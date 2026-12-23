using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using PdfX.Core;
using PdfX.Viewer.Accessibility;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace PdfX.Viewer;

public sealed partial class PdfViewport
{
    // ───────────────────────────── per-page text / link cache ─────────────────────────────

    private sealed class PageInfo
    {
        public PageText? Text;
        public bool TextRequested;
        /// <summary>Something of the page could not be read. Nothing more is asked for until <see cref="AskAgainLater"/> says so.</summary>
        public bool IsOutOfReach;
        public IReadOnlyList<PageLink>? Links;
        public IReadOnlyList<ReferenceTarget>? Refs;
        public bool LinksRequested;
        public IReadOnlyList<FormField>? Fields;
        public bool FieldsRequested;
        public List<Action<PageText>>? TextWaiters;
    }

    private readonly Dictionary<int, PageInfo> _pages = [];
    private readonly List<int> _trimScratch = [];

    private PageInfo GetInfo(int page)
    {
        if (!_pages.TryGetValue(page, out var info)) _pages[page] = info = new PageInfo();
        return info;
    }

    private void EnsurePageInfo(int page)
    {
        var info = GetInfo(page);
        if (info.IsOutOfReach) return;
        EnsureText(page, info);
        EnsureFields(page, info);
        if (!info.LinksRequested && _doc != null)
        {
            info.LinksRequested = true;
            _ = LoadLinksAsync(_doc, page, info, _gen);
        }
    }

    private void EnsureText(int page, PageInfo info)
    {
        if (info.TextRequested || _doc == null) return;
        info.TextRequested = true;
        _ = LoadTextAsync(_doc, page, info, _gen);
    }

    /// <summary>Runs <paramref name="then"/> on the UI thread once the page's text is available; without any if it cannot be read.</summary>
    private void WithText(int page, Action<PageText> then)
    {
        if (_doc == null || page < 0 || page >= _layout.Count) return;
        var info = GetInfo(page);
        if (info.Text != null || info.IsOutOfReach && !info.TextRequested) { then(info.Text ?? new PageText(page, "", [], [])); return; }
        (info.TextWaiters ??= []).Add(then);
        EnsureText(page, info);
    }

    private async Task LoadTextAsync(PdfDocument doc, int page, PageInfo info, int gen)
    {
        var text = new PageText(page, "", [], []);
        bool outOfReach = false;
        try { text = await doc.GetPageTextAsync(page).ConfigureAwait(false); }
        catch (Exception ex) { outOfReach = IsOutOfReach(ex); }
        _dq.TryEnqueue(() =>
        {
            if (_closed || gen != _gen) return;
            var waiters = info.TextWaiters;
            info.TextWaiters = null;
            if (outOfReach)
            {
                info.TextRequested = false;
                AskAgainLater(info);
                if (waiters != null) foreach (var w in waiters) w(text);
                return;
            }
            info.Text = text;
            if (IsPageInSelection(page)) { _selRectCache.Remove(page); InvalidatePage(page); }
            else if (_hitsByPage.ContainsKey(page)) InvalidatePage(page);
            if (_rulerEnabled && _rulerPage == page && _rulerLine < 0 && _rulerWaitingText) ApplyRulerText(page, info.Text);
            if (waiters != null) foreach (var w in waiters) w(info.Text);
        });
    }

    private async Task LoadLinksAsync(PdfDocument doc, int page, PageInfo info, int gen)
    {
        IReadOnlyList<PageLink> links = Array.Empty<PageLink>();
        bool outOfReach = false;
        try { links = await doc.GetLinksAsync(page).ConfigureAwait(false); }
        catch (Exception ex) { outOfReach = IsOutOfReach(ex); }
        if (!outOfReach) _dq.TryEnqueue(() => { if (!_closed && gen == _gen) info.Links = links; });

        // The first of these waits until the whole document has been looked through for what they refer to.
        IReadOnlyList<ReferenceTarget> refs = Array.Empty<ReferenceTarget>();
        bool isAll = true;
        try { (refs, isAll) = await doc.FindReferencesSoFarAsync(page).ConfigureAwait(false); }
        catch (Exception ex) { outOfReach |= IsOutOfReach(ex); }
        _dq.TryEnqueue(() =>
        {
            if (_closed || gen != _gen) return;
            if (!outOfReach)
            {
                bool isMore = refs.Count > (info.Refs?.Count ?? 0);
                info.Refs = refs;
                if (isMore) TellReaderOfReferences(page);
                if (isAll) return;
            }
            info.LinksRequested = false;
            AskAgainLater(info);
        });
    }

    private void TrimPageInfos()
    {
        if (_pages.Count <= 96) return;
        int center = CurrentPage;
        _trimScratch.Clear();
        foreach (var kv in _pages)
            if (Math.Abs(kv.Key - center) > 40 && kv.Value.TextWaiters == null && (kv.Value.Text != null || !kv.Value.TextRequested))
                _trimScratch.Add(kv.Key);
        foreach (int k in _trimScratch) _pages.Remove(k);
    }

    // ───────────────────────────── input hookup ─────────────────────────────

    private InputSystemCursor? _cursorArrow, _cursorIBeam, _cursorHand, _cursorPan;
    private InputSystemCursorShape _cursorShape = InputSystemCursorShape.Arrow;

    private void HookInput()
    {
        _canvas.PointerPressed += OnCanvasPointerPressed;
        _canvas.PointerMoved += OnCanvasPointerMoved;
        _canvas.PointerReleased += OnCanvasPointerReleased;
        _canvas.PointerCaptureLost += OnCanvasPointerCaptureLost;
        _canvas.PointerExited += OnCanvasPointerExited;
        _canvas.PointerWheelChanged += OnCanvasWheel;
        _canvas.Tapped += OnCanvasTapped;
    }

    private void UnhookInput()
    {
        _canvas.PointerPressed -= OnCanvasPointerPressed;
        _canvas.PointerMoved -= OnCanvasPointerMoved;
        _canvas.PointerReleased -= OnCanvasPointerReleased;
        _canvas.PointerCaptureLost -= OnCanvasPointerCaptureLost;
        _canvas.PointerExited -= OnCanvasPointerExited;
        _canvas.PointerWheelChanged -= OnCanvasWheel;
        _canvas.Tapped -= OnCanvasTapped;
    }

    private void SetCursor(InputSystemCursorShape shape)
    {
        if (shape == _cursorShape && ProtectedCursor != null) return;
        _cursorShape = shape;
        ProtectedCursor = shape switch
        {
            InputSystemCursorShape.IBeam => _cursorIBeam ??= InputSystemCursor.Create(InputSystemCursorShape.IBeam),
            InputSystemCursorShape.Hand => _cursorHand ??= InputSystemCursor.Create(InputSystemCursorShape.Hand),
            InputSystemCursorShape.SizeAll => _cursorPan ??= InputSystemCursor.Create(InputSystemCursorShape.SizeAll),
            _ => _cursorArrow ??= InputSystemCursor.Create(InputSystemCursorShape.Arrow),
        };
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();

    private static readonly long DoubleClickTicks = (long)(Math.Clamp(SafeDoubleClickTime(), 200u, 900u) / 1000.0 * Stopwatch.Frequency);

    private static uint SafeDoubleClickTime()
    {
        try { return GetDoubleClickTime(); } catch { return 500; }
    }

    // ───────────────────────────── selection state ─────────────────────────────

    private TextPos _selAnchor, _selFocus;
    private bool _hasSel;
    private readonly Dictionary<int, IReadOnlyList<PdfRect>> _selRectCache = [];
    private bool _selDragging;
    private bool _selGestureChanged;
    private Point _lastDragViewportPoint;
    private double _autoScrollX, _autoScrollY; // DIPs per second

    // click / link press tracking
    private long _lastClickTicks;
    private Point _lastClickPoint;
    private int _clickCount;
    private LinkTarget? _pressLink;
    private Point _pressContent;
    private bool _pressPending;
    private Pointer? _capturedPointer;

    public bool HasSelection => _hasSel && _selAnchor != _selFocus;

    /// <summary>Raised whenever the selection changes.</summary>
    public event TypedEventHandler<PdfViewport, object?>? SelectionChanged;

    /// <summary>Raised once when a selection gesture ends with a non-empty selection (drag release, double/triple-click, shift+click).</summary>
    public event TypedEventHandler<PdfViewport, object?>? SelectionCompleted;

    private (TextPos Start, TextPos End) OrderedSelection()
        => _selAnchor.CompareTo(_selFocus) <= 0 ? (_selAnchor, _selFocus) : (_selFocus, _selAnchor);

    private bool IsPageInSelection(int page)
    {
        if (!HasSelection) return false;
        var (s, e) = OrderedSelection();
        return page >= s.Page && page <= e.Page;
    }

    /// <summary>Selected [start, start+len) on a page; false if there is nothing selected on it.</summary>
    private bool SelectionRangeOnPage(int page, int textLength, out int start, out int length)
    {
        start = length = 0;
        if (!IsPageInSelection(page)) return false;
        var (s, e) = OrderedSelection();
        (start, int end) = RangeOn(page, textLength, s, e);
        length = end - start;
        return length > 0;
    }

    private void SetSelection(TextPos anchor, TextPos focus, bool fromGesture)
    {
        var oldRange = HasSelection ? OrderedSelection() : default;
        bool had = HasSelection;
        _selAnchor = anchor; _selFocus = focus; _hasSel = true;
        _selRectCache.Clear();
        if (had) InvalidatePages(oldRange.Start.Page, oldRange.End.Page);
        if (HasSelection)
        {
            var (s, e) = OrderedSelection();
            InvalidatePages(s.Page, e.Page);
        }
        if (fromGesture) _selGestureChanged = true;
        SelectionChanged?.Invoke(this, null);
    }

    /// <summary>
    /// What is selected on the pages near the view. The rest, which can be a thousand pages, is only read when it is
    /// wanted: see <see cref="ReadSelectionAsync"/> and <see cref="ReadSelectedTextAsync"/>.
    /// </summary>
    public IReadOnlyList<TextSelectionSpan> GetSelection()
    {
        var list = new List<TextSelectionSpan>();
        if (!HasSelection) return list;
        var (s, e) = OrderedSelection();
        for (int p = s.Page; p <= e.Page; p++)
            if (_pages.TryGetValue(p, out var info) && info.Text is { } text && SpanOn(p, text, s, e) is { } span) list.Add(span);
        return list;
    }

    /// <summary>The text of <see cref="GetSelection"/>.</summary>
    public string GetSelectedText() => string.Join('\n', GetSelection().Select(span => span.Text));

    /// <summary>All of the selection, with its place on its pages and the text of the whole page. Pages that are damaged are left out.</summary>
    /// <exception cref="PdfLoadException">The file is out of reach.</exception>
    public async Task<IReadOnlyList<(TextSelectionSpan Span, string PageText)>> ReadSelectionAsync()
    {
        var list = new List<(TextSelectionSpan, string)>();
        if (!HasSelection || _doc is not { } doc) return list;
        var (s, e) = OrderedSelection();
        for (int p = s.Page; p <= e.Page; p++)
        {
            try
            {
                var text = await doc.GetPageTextAsync(p, RenderPriority.Secondary, cache: false, CancellationToken.None);
                if (SpanOn(p, text, s, e) is { } span) list.Add((span, text.Text));
            }
            catch (PdfLoadException ex) when (!IsOutOfReach(ex)) { }
        }
        return list;
    }

    /// <summary>The text of all of the selection, a line for each page. Pages that are damaged are left out.</summary>
    /// <exception cref="PdfLoadException">The file is out of reach.</exception>
    public async Task<string> ReadSelectedTextAsync()
    {
        if (!HasSelection || _doc is not { } doc) return "";
        var (s, e) = OrderedSelection();
        var all = new StringBuilder();
        for (int p = s.Page; p <= e.Page; p++)
        {
            try
            {
                string text = (await doc.Text.GetAsync(p, RenderPriority.Secondary, CancellationToken.None)).Text;
                var (start, end) = RangeOn(p, text.Length, s, e);
                if (end == start) continue;
                if (all.Length > 0) all.Append('\n');
                all.Append(text, start, end - start);
            }
            catch (PdfLoadException ex) when (!IsOutOfReach(ex)) { }
        }
        return all.ToString();
    }

    private static TextSelectionSpan? SpanOn(int page, PageText text, TextPos from, TextPos to)
    {
        var (start, end) = RangeOn(page, text.Text.Length, from, to);
        return end > start ? new TextSelectionSpan(page, start, end - start, text.Text[start..end], text.GetRangeRects(start, end - start)) : null;
    }

    /// <summary>The part of a page that lies between two places, one of which may be past the end of its text.</summary>
    private static (int Start, int End) RangeOn(int page, int length, TextPos from, TextPos to)
    {
        int start = page == from.Page ? Math.Clamp(from.Index, 0, length) : 0;
        return (start, page == to.Page ? Math.Clamp(to.Index, start, length) : length);
    }

    public void SelectAll()
    {
        if (_layout.Count == 0) return;
        int last = _layout.Count - 1;
        SetSelection(new TextPos(0, 0), new TextPos(last, int.MaxValue / 2), fromGesture: false);
        _canvas.Invalidate();
    }

    public void ClearSelection()
    {
        if (!_hasSel) return;
        bool had = HasSelection;
        var (s, e) = OrderedSelection();
        _hasSel = false;
        _selRectCache.Clear();
        if (had)
        {
            InvalidatePages(s.Page, e.Page);
            SelectionChanged?.Invoke(this, null);
        }
    }

    // ───────────────────────────── links ─────────────────────────────

    private LinkTarget? HitLink(Point content)
    {
        if (_layout.Count == 0) return null;
        int p = _layout.PageAt(content);
        if (p < 0 || content.Y > _layout.Bottom(p)) return null;
        if (!_pages.TryGetValue(p, out var info)) return null;
        var pt = _layout.ToPage(p, content);
        if (info.Links != null)
        {
            foreach (var l in info.Links)
            {
                if (!Expand(l.Bounds, 1).Contains(pt)) continue;
                if (l.Target is null && string.IsNullOrEmpty(l.Uri)) continue;
                return new LinkTarget { Page = p, Bounds = l.Bounds, Target = l.Target, Uri = l.Uri };
            }
        }
        if (info.Refs != null)
        {
            foreach (var r in info.Refs)
            {
                if (!Expand(r.SourceBounds, 1).Contains(pt)) continue;
                return new LinkTarget
                {
                    Page = p, Bounds = r.SourceBounds, Destination = r.Destination,
                    Label = r.Label, Focus = r.FocusRect, Smart = true,
                };
            }
        }
        return null;
    }

    private static PdfRect Expand(PdfRect r, float d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);

    private LinkEventArgs MakeLinkArgs(LinkTarget t, PdfDestination destination)
    {
        var src = ContentToViewport(_layout.ToContent(t.Page, t.Bounds));
        return new LinkEventArgs(destination, src, t.Label, t.Focus, t.Smart);
    }

    /// <summary>Where on its page a link leads. Null when that is out of the document, or this one has been closed or replaced meanwhile.</summary>
    private async Task<PdfDestination?> WhereAsync(LinkTarget t) =>
        t.Destination ?? (t.Target is { } target ? await WhereAsync(target) : null);

    private async Task<PdfDestination?> WhereAsync(PageTarget target)
    {
        if (_doc is not { } doc || _layout.Count == 0) return null;
        // The table of contents is still that of the version before for a moment, which may have had more pages.
        if (target.PageIndex >= _layout.Count) target = new PageTarget(_layout.Count - 1);
        int gen = _gen;
        try
        {
            var found = await doc.ResolveAsync(target);
            return _closed || gen != _gen ? null : found;
        }
        catch (OperationCanceledException) { return null; } // closed
    }

    /// <summary>Counts whatever moves the view, by the reader's hand or on request: a place still being looked up is no longer wanted after that.</summary>
    private int _moves;

    private async void ActivateLink(LinkTarget t)
    {
        if (t.TargetPage is not null)
        {
            int move = ++_moves;
            if (await WhereAsync(t) is not { } dest || move != _moves) return;
            Navigating?.Invoke(this, GetAnchor());
            NavigateTo(dest.PageIndex, dest.X, dest.Y, true, t.Focus);
            if (t.Focus is { } f) Flash(dest.PageIndex, f);
            else if (dest.Y is { } y) Flash(dest.PageIndex, new PdfRect(0, Math.Max(0, y - 2), _layout.PageWidthPt(Math.Clamp(dest.PageIndex, 0, _layout.Count - 1)), 18));
        }
        else if (!string.IsNullOrEmpty(t.Uri) && Uri.TryCreate(t.Uri, UriKind.Absolute, out var uri))
        {
            ExternalLinkRequested?.Invoke(this, uri);
        }
    }

    public event TypedEventHandler<PdfViewport, LinkEventArgs>? LinkHoverStarted;
    public event TypedEventHandler<PdfViewport, object?>? LinkHoverEnded;
    public event TypedEventHandler<PdfViewport, ViewAnchor>? Navigating;
    public event TypedEventHandler<PdfViewport, Uri>? ExternalLinkRequested;
    public event TypedEventHandler<PdfViewport, LinkEventArgs>? PreviewRequested;
    public event TypedEventHandler<PdfViewport, (int PageIndex, PdfPoint Point)>? InverseSearchRequested;

    private LinkTarget? _hoverLink;
    private bool _hoverRaised;

    private void UpdateHover(LinkTarget? link)
    {
        if (link is { TargetPage: null }) link = null; // only internal links / references
        if (link != null && link.SameAs(_hoverLink)) return;
        EndHover();
        if (link == null) return;
        _hoverLink = link;
        _hoverTimer.Start();
    }

    private void EndHover()
    {
        _hoverTimer?.Stop();
        bool raised = _hoverRaised;
        _hoverLink = null;
        _hoverRaised = false;
        if (raised) LinkHoverEnded?.Invoke(this, null);
    }

    private async void OnHoverTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_closed || _hoverLink is not { } link || await WhereAsync(link) is not { } destination) return;
        if (_hoverLink != link || _hoverRaised || _selDragging) return;
        _hoverRaised = true;
        LinkHoverStarted?.Invoke(this, MakeLinkArgs(link, destination));
    }

    // ───────────────────────────── pointer handlers ─────────────────────────────

    private void OnCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_closed) return;
        Focus(FocusState.Pointer);
        var pp = e.GetCurrentPoint(_canvas);
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return; // touch & pen pan/zoom
        if (!pp.Properties.IsLeftButtonPressed) return;
        if (IsShowingLinkHints) CancelLinkHints();

        var content = pp.Position;
        if (_presenting)
        {
            // A click follows a link or turns the page; nothing is selected while presenting.
            _pressLink = HitLink(content);
            _pressPending = true;
            Capture(e.Pointer);
            e.Handled = true;
            return;
        }
        if (BeginFieldPress(content, e)) return;
        long now = Stopwatch.GetTimestamp();
        var vpPoint = e.GetCurrentPoint(this).Position;
        if (now - _lastClickTicks <= DoubleClickTicks && Math.Abs(vpPoint.X - _lastClickPoint.X) <= 4 && Math.Abs(vpPoint.Y - _lastClickPoint.Y) <= 4)
            _clickCount = _clickCount >= 3 ? 1 : _clickCount + 1;
        else _clickCount = 1;
        _lastClickTicks = now;
        _lastClickPoint = vpPoint;

        var mods = e.KeyModifiers;
        bool ctrl = (mods & VirtualKeyModifiers.Control) != 0, shift = (mods & VirtualKeyModifiers.Shift) != 0;

        if (ctrl && _clickCount == 2)
        {
            if (HitPage(content, clampToPage: false) is { } hit)
                InverseSearchRequested?.Invoke(this, (hit.Page, hit.Point));
            e.Handled = true;
            return;
        }

        if (!shift && _clickCount == 1 && HitLink(content) is { } link)
        {
            _pressLink = link;
            _pressPending = true;
            _pressContent = content;
            Capture(e.Pointer);
            e.Handled = true;
            return;
        }

        e.Handled = true;
        if (HitPage(content, clampToPage: true) is not { } h) { ClearSelection(); return; }
        if (!_pages.TryGetValue(h.Page, out var info) || info.Text == null)
        {
            EnsurePageInfo(h.Page);
            ClearSelection();
            return;
        }
        var text = info.Text;
        if (text.IsEmpty) { ClearSelection(); return; }
        int idx = SafeNearest(text, h.Point);
        _selGestureChanged = false;

        if (shift && _hasSel)
        {
            SetSelection(_selAnchor, new TextPos(h.Page, idx), fromGesture: true);
        }
        else if (_clickCount == 2)
        {
            var (ws, wl) = SafeWord(text, idx, h.Point);
            SetSelection(new TextPos(h.Page, ws), new TextPos(h.Page, ws + wl), fromGesture: true);
        }
        else if (_clickCount == 3)
        {
            int li = SafeLineIndex(text, h.Point.Y);
            if (li >= 0)
            {
                var line = text.Lines[li];
                SetSelection(new TextPos(h.Page, line.Start), new TextPos(h.Page, line.Start + line.Length), fromGesture: true);
            }
        }
        else
        {
            if (HasSelection) ClearSelection();
            _selAnchor = _selFocus = new TextPos(h.Page, idx);
            _hasSel = true;
        }
        _selDragging = true;
        _lastDragViewportPoint = vpPoint;
        Capture(e.Pointer);
    }

    private void Capture(Pointer p)
    {
        if (_canvas.CapturePointer(p)) _capturedPointer = p;
    }

    private void ReleaseCapture()
    {
        if (_capturedPointer != null)
        {
            try { _canvas.ReleasePointerCapture(_capturedPointer); } catch { }
            _capturedPointer = null;
        }
    }

    private void OnCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_closed) return;
        var content = e.GetCurrentPoint(_canvas).Position;
        bool isMouse = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        if (_pressField is not null) return;

        if (_pressPending)
        {
            if (_presenting) return;
            double z = ViewZoom;
            if (Math.Abs(content.X - _pressContent.X) * z > 4 || Math.Abs(content.Y - _pressContent.Y) * z > 4)
            {
                // Drag started on a link: turn it into a text selection from the press point.
                _pressPending = false;
                _pressLink = null;
                if (HitPage(_pressContent, true) is { } h && _pages.TryGetValue(h.Page, out var info) && info.Text is { IsEmpty: false } t)
                {
                    int idx = SafeNearest(t, h.Point);
                    if (HasSelection) ClearSelection();
                    _selAnchor = _selFocus = new TextPos(h.Page, idx);
                    _hasSel = true;
                    _selGestureChanged = false;
                    _selDragging = true;
                }
            }
            else return;
        }

        if (_selDragging)
        {
            _lastDragViewportPoint = e.GetCurrentPoint(this).Position;
            UpdateDragFocus(content);
            UpdateAutoScroll();
            return;
        }

        if (!isMouse) return;
        var link = HitLink(content);
        UpdateHover(link);
        if (HitField(content) is { } field) SetCursor(CursorFor(field));
        else if (link != null) SetCursor(InputSystemCursorShape.Hand);
        else if (!_presenting && IsOverText(content)) SetCursor(InputSystemCursorShape.IBeam);
        else SetCursor(InputSystemCursorShape.Arrow);
    }

    private void UpdateDragFromLastPointer()
    {
        if (!_selDragging) return;
        UpdateDragFocus(ViewportToContent(_lastDragViewportPoint));
    }

    private void UpdateDragFocus(Point content)
    {
        if (HitPage(content, clampToPage: true) is not { } h) return;
        if (!_pages.TryGetValue(h.Page, out var info) || info.Text == null) { EnsurePageInfo(h.Page); return; }
        if (info.Text.IsEmpty) return;
        int idx = SafeNearest(info.Text, h.Point);
        var focus = new TextPos(h.Page, idx);
        if (focus == _selFocus) return;
        SetSelection(_selAnchor, focus, fromGesture: true);
    }

    private void UpdateAutoScroll()
    {
        _autoScrollY = AutoScrollSpeed(_lastDragViewportPoint.Y, ViewportHeight);
        // On pages lying on their side the next line of text is to the left or right, not below.
        _autoScrollX = _layout.IsSideways && CanScrollHorizontally ? AutoScrollSpeed(_lastDragViewportPoint.X, ViewportWidth) : 0;
        if (_autoScrollX != 0 || _autoScrollY != 0) EnsureRendering();
    }

    private static double AutoScrollSpeed(double at, double length)
        => at < 0 ? -(Math.Min(-at, 200) + 10) * 12 : at > length ? (Math.Min(at - length, 200) + 10) * 12 : 0;

    private void OnCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_closed || EndFieldPress(e)) return;
        if (_pressPending)
        {
            _pressPending = false;
            var link = _pressLink;
            _pressLink = null;
            ReleaseCapture();
            if (_presenting)
            {
                var over = HitLink(e.GetCurrentPoint(_canvas).Position);
                if (link is null && over is null) NextPage();
                if (link is null || !link.SameAs(over)) link = null;
            }
            if (link != null)
            {
                EndHover();
                ActivateLink(link);
            }
            e.Handled = true;
            return;
        }
        if (_selDragging) FinishDrag();
        ReleaseCapture();
    }

    private void FinishDrag()
    {
        _selDragging = false;
        _autoScrollX = _autoScrollY = 0;
        if (!HasSelection) { _hasSel = false; }
        if (_selGestureChanged && HasSelection) SelectionCompleted?.Invoke(this, null);
        _selGestureChanged = false;
    }

    private void OnCanvasPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _capturedPointer = null;
        _pressPending = false;
        _pressLink = null;
        _pressField = null;
        if (_selDragging) FinishDrag();
    }

    private void OnCanvasPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_selDragging) EndHover();
    }

    private bool _zoomedByCanvas; // the wheel message that is on its way to the ScrollViewer

    private void OnCanvasWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_closed) return;
        var pp = e.GetCurrentPoint(this);
        int delta = pp.Properties.MouseWheelDelta;
        bool ctrl = (e.KeyModifiers & VirtualKeyModifiers.Control) != 0;
        if (_presenting)
        {
            e.Handled = true;
            // Ctrl+wheel is also how a touchpad reports a pinch.
            if (!ctrl && !pp.Properties.IsHorizontalMouseWheel) TurnByWheel(delta, pp.Timestamp / 1000.0);
            return;
        }
        if (!ctrl)
        {
            if (!ScrollsSideways(e.KeyModifiers) || pp.Properties.IsHorizontalMouseWheel) return;
            e.Handled = true;
            ScrollHorizontallyByLines(-3 * delta / 120.0);
            return;
        }
        if (delta == 0) return;
        e.Handled = true;
        _zoomedByCanvas = true;
        double baseZoom = _zoomAnim ? _targetZoom : Zoom;
        double factor = Math.Pow(1.2, delta / 120.0);
        _zoomMode = ZoomMode.Custom;
        ZoomAround(baseZoom * factor, pp.Position, animate: true);
        QueueViewChanged();
    }

    /// <summary>Shift turns the wheel sideways, when there is anything to see there.</summary>
    private bool ScrollsSideways(VirtualKeyModifiers modifiers)
        => (modifiers & (VirtualKeyModifiers.Shift | VirtualKeyModifiers.Control)) == VirtualKeyModifiers.Shift && CanScrollHorizontally;

    private void OnCanvasTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_closed || e.PointerDeviceType == PointerDeviceType.Mouse) return;
        if (HitField(e.GetPosition(_canvas)) is { } field)
        {
            e.Handled = true;
            ClickField(field, e.GetPosition(_canvas));
        }
        else if (HitLink(e.GetPosition(_canvas)) is { } link)
        {
            e.Handled = true;
            ActivateLink(link);
        }
        else if (_presenting)
        {
            e.Handled = true;
            NextPage();
        }
    }

    // ───────────────────────────── panning with the middle button ─────────────────────────────
    //
    // Handled on the whole control rather than the canvas, which is narrower than the view when zoomed out.
    // The press itself is left alone, so that a middle click still means whatever it means to others.

    private bool _panArmed, _panning;
    private Point _panFrom;
    private double _panX, _panY;

    private void ArmPan(PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        var pp = e.GetCurrentPoint(this);
        if (pp.Properties.IsMiddleButtonPressed) BeginPan(pp.Position);
    }

    private void OnAnyPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_panArmed || _closed) return;
        var pp = e.GetCurrentPoint(this);
        if (!pp.Properties.IsMiddleButtonPressed) { EndPan(); return; }
        bool was = _panning;
        PanTo(pp.Position);
        if (_panning && !was) CapturePointer(e.Pointer);
        if (_panning) e.Handled = true;
    }

    private void OnAnyPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_panning) e.Handled = true; // the end of a drag is not a click
        EndPan();
    }

    internal void BeginPan(Point at)
    {
        if (!IsReady || _presenting) return;
        _panArmed = true;
        _panFrom = at;
    }

    internal void PanTo(Point at)
    {
        if (!_panArmed) return;
        if (!_panning)
        {
            if (Math.Abs(at.X - _panFrom.X) <= 4 && Math.Abs(at.Y - _panFrom.Y) <= 4) return;
            _moves++;
            StopAnimations();
            EndHover();
            _panArmed = _panning = true;
            _panFrom = at;
            _panX = ViewX; _panY = ViewY;
            SetCursor(InputSystemCursorShape.SizeAll);
        }
        var (x, y) = WithinLayout(_panX + _panFrom.X - at.X, _panY + _panFrom.Y - at.Y, ViewZoom);
        _sv.ChangeView(x, y, null, true);
    }

    internal void EndPan()
    {
        bool was = _panning;
        _panArmed = _panning = false;
        if (!was) return;
        ReleasePointerCaptures();
        SetCursor(InputSystemCursorShape.Arrow);
    }

    private (int Page, PdfPoint Point)? HitPage(Point content, bool clampToPage)
    {
        if (_layout.Count == 0) return null;
        int p = clampToPage ? _layout.NearestPageAt(content) : _layout.PageAt(content);
        if (p < 0) return null;
        var r = _layout.PageRect(p);
        if (!clampToPage && !(content.X >= r.X && content.X <= r.Right && content.Y >= r.Y && content.Y <= r.Bottom)) return null;
        if (clampToPage)
            content = new Point(Math.Clamp(content.X, r.X, r.Right), Math.Clamp(content.Y, r.Y, r.Bottom));
        return (p, _layout.ToPage(p, content));
    }

    private bool IsOverText(Point content)
    {
        if (HitPage(content, false) is not { } h) return false;
        if (!_pages.TryGetValue(h.Page, out var info) || info.Text == null || info.Text.IsEmpty) return false;
        try
        {
            if (info.Text.HitTest(h.Point, 3f) >= 0) return true;
            foreach (var l in info.Text.Lines)
                if (l.Bounds.Contains(h.Point)) return true;
        }
        catch { }
        return false;
    }

    private static int SafeNearest(PageText t, PdfPoint p)
    {
        try { return Math.Clamp(t.NearestIndex(p), 0, t.Text.Length); } catch { return 0; }
    }

    private static (int, int) SafeWord(PageText t, int idx, PdfPoint p)
    {
        try
        {
            int hit = t.HitTest(p, 3f);
            var (s, l) = t.GetWordAt(hit >= 0 ? hit : Math.Min(idx, Math.Max(0, t.Text.Length - 1)));
            s = Math.Clamp(s, 0, t.Text.Length);
            return (s, Math.Clamp(l, 0, t.Text.Length - s));
        }
        catch { return (idx, 0); }
    }

    private static int SafeLineIndex(PageText t, float y)
    {
        try
        {
            int i = t.LineIndexAt(y);
            return i >= 0 && i < t.Lines.Length ? i : -1;
        }
        catch { return -1; }
    }

    // ───────────────────────────── keyboard ─────────────────────────────

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (_closed) { base.OnKeyDown(e); return; }
        bool ctrl = IsDown(VirtualKey.Control), shift = IsDown(VirtualKey.Shift), alt = IsDown(VirtualKey.Menu);
        if (IsFillingIn ? HandleFormKey(e.Key, ctrl, shift, alt) : HandleKey(e.Key, ctrl, shift, alt)) e.Handled = true;
        else base.OnKeyDown(e);
    }

    internal bool HandleKey(VirtualKey key, bool ctrl, bool shift, bool alt)
    {
        if (IsShowingLinkHints)
        {
            if (key == VirtualKey.Escape) { CancelLinkHints(); return true; }
            if (!ctrl && !alt && key >= VirtualKey.A && key <= VirtualKey.Z)
                return FeedLinkHintKey((char)('a' + (key - VirtualKey.A)));
        }
        if (_presenting) return !alt && HandlePresentationKey(key, ctrl, shift);

        bool handled = true;
        if (ctrl && !alt)
        {
            switch (key)
            {
                case VirtualKey.A: SelectAll(); break;
                case VirtualKey.Home: ScrollToStart(); break;
                case VirtualKey.End: ScrollToEnd(); break;
                case VirtualKey.Right: NextPage(); break;
                case VirtualKey.Left: PreviousPage(); break;
                default: handled = false; break;
            }
        }
        else if (!alt)
        {
            switch (key)
            {
                case VirtualKey.Down: ScrollByLines(3); break;
                case VirtualKey.Up: ScrollByLines(-3); break;
                case VirtualKey.PageDown: ScrollByViewport(0.9); break;
                case VirtualKey.PageUp: ScrollByViewport(-0.9); break;
                case VirtualKey.Space: ScrollByViewport(shift ? -0.9 : 0.9); break;
                case VirtualKey.Home: ScrollToStart(); break;
                case VirtualKey.End: ScrollToEnd(); break;
                case VirtualKey.Right: if (!TryScrollHorizontally(1)) NextPage(); break;
                case VirtualKey.Left: if (!TryScrollHorizontally(-1)) PreviousPage(); break;
                case VirtualKey.Tab: handled = EnterForm(shift ? -1 : 1); break;
                case VirtualKey.Escape:
                    if (HasSelection) ClearSelection(); else handled = false;
                    break;
                default: handled = false; break;
            }
        }
        else handled = false;
        return handled;
    }

    /// <summary>One key press to the right (1) or left (-1); false when there is no more to see of the page being read that way.</summary>
    private bool TryScrollHorizontally(int direction)
    {
        if (!CanScrollHorizontally) return false;
        // The widest page of the document may be another one, and leave room to scroll beside this one.
        var (x, _, z) = Rest;
        int page = PageInMiddle(), last = _layout.RowLast(page);
        double beyond = direction > 0 ? (_layout.Left(last) + _layout.PageWidth(last)) * z - x - ViewportWidth : x - _layout.Left(page) * z;
        if (beyond <= 1) return false;
        ScrollHorizontallyByLines(3 * direction);
        return true;
    }

    internal static bool IsDown(VirtualKey key)
        => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    // ───────────────────────────── link hints ─────────────────────────────

    private readonly List<(LinkTarget Target, string Label)> _hints = [];
    private string _hintTyped = "";
    private LinkHintAction _hintAction;
    private const string HintAlphabet = "asdfghjkl";

    public bool IsShowingLinkHints => _hints.Count > 0;

    public bool BeginLinkHints(LinkHintAction action)
    {
        CancelLinkHints();
        if (!IsReady || _doc == null) return false;
        var vis = VisibleContentRect();
        var found = new List<LinkTarget>();
        int first = Math.Max(0, _layout.PageAt(vis.Y));
        for (int p = first; p < _layout.Count && _layout.Top(p) < vis.Bottom; p++)
        {
            if (!_pages.TryGetValue(p, out var info)) continue;
            if (info.Links != null)
                foreach (var l in info.Links)
                {
                    if (l.Target == null && (action == LinkHintAction.Preview || string.IsNullOrEmpty(l.Uri))) continue;
                    if (!Overlaps(vis, _layout.ToContent(p, l.Bounds))) continue;
                    found.Add(new LinkTarget { Page = p, Bounds = l.Bounds, Target = l.Target, Uri = l.Uri });
                }
            if (info.Refs != null)
                foreach (var r in info.Refs)
                {
                    if (!Overlaps(vis, _layout.ToContent(p, r.SourceBounds))) continue;
                    found.Add(new LinkTarget { Page = p, Bounds = r.SourceBounds, Destination = r.Destination, Label = r.Label, Focus = r.FocusRect, Smart = true });
                }
        }
        if (found.Count == 0) return false;
        found.Sort(static (a, b) =>
        {
            int c = a.Page.CompareTo(b.Page);
            if (c != 0) return c;
            c = a.Bounds.Y.CompareTo(b.Bounds.Y);
            return c != 0 ? c : a.Bounds.X.CompareTo(b.Bounds.X);
        });
        int n = HintAlphabet.Length;
        bool twoLetters = found.Count > n;
        int max = twoLetters ? n * n : n;
        for (int i = 0; i < found.Count && i < max; i++)
        {
            string label = twoLetters ? new string([HintAlphabet[i / n], HintAlphabet[i % n]]) : HintAlphabet[i].ToString();
            _hints.Add((found[i], label));
        }
        _hintAction = action;
        _hintTyped = "";
        InvalidateHints();
        return true;
    }

    public bool FeedLinkHintKey(char key)
    {
        if (!IsShowingLinkHints) return false;
        key = char.ToLowerInvariant(key);
        string typed = _hintTyped + key;
        LinkTarget? exact = null;
        int matches = 0;
        foreach (var (t, label) in _hints)
        {
            if (!label.StartsWith(typed, StringComparison.Ordinal)) continue;
            matches++;
            if (label.Length == typed.Length) exact = t;
        }
        if (matches == 0) { CancelLinkHints(); return true; }
        if (exact != null && matches == 1)
        {
            var action = _hintAction;
            CancelLinkHints();
            if (action == LinkHintAction.Preview && exact.TargetPage != null) Preview(exact);
            else ActivateLink(exact);
            return true;
        }
        _hintTyped = typed;
        InvalidateHints();
        return true;
    }

    private async void Preview(LinkTarget link)
    {
        if (await WhereAsync(link) is { } destination) PreviewRequested?.Invoke(this, MakeLinkArgs(link, destination));
    }

    public void CancelLinkHints()
    {
        if (_hints.Count == 0) return;
        InvalidateHints();
        _hints.Clear();
        _hintTyped = "";
    }

    private void InvalidateHints()
    {
        double z = RasterZoom;
        foreach (var (t, label) in _hints) InvalidateContent(Inflate(HintBox(t, label, z), 2 / z, 2 / z, 2 / z, 2 / z));
    }

    private static bool Overlaps(Rect a, Rect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    // ───────────────────────────── coordinate API ─────────────────────────────

    public (int PageIndex, PdfPoint Point)? PointToPage(Point viewportPoint)
    {
        if (!IsReady) return null;
        return HitPage(ViewportToContent(viewportPoint), clampToPage: false);
    }

    /// <summary>Maps a page-space rect to DIPs relative to this control at the current scroll/zoom; null when not laid out.</summary>
    public Rect? PageToViewport(int pageIndex, PdfRect rect)
    {
        if (!IsReady || pageIndex < 0 || pageIndex >= _layout.Count) return null;
        return ContentToViewport(_layout.ToContent(pageIndex, rect));
    }
}
