using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfX.Core;
using PdfX.Viewer.Accessibility;
using Windows.Foundation;

namespace PdfX.Viewer;

// The pages are drawn, so nothing of them reaches a screen reader by itself. Below the peer that XAML has
// for this control stands a UiaDocument, which answers for the text, the links and the highlights on
// threads of UI Automation's. This is what it asks of the UI thread, and what it has to be told from here.
public sealed partial class PdfViewport
{
    private static int s_readerDocuments;

    private PdfViewportAutomationPeer? _peer;
    private XamlFragment? _readerParent; // the peer, from the first time that UI Automation asked it for something
    private UiaDocument? _readerDocument; // null until somebody asks
    private bool _readerDocumentGone;     // there was one, for what the control showed before
    private TextPos? _readerCaret;
    private bool _selectingForReader, _movedByReader;
    private DispatcherQueueTimer? _readerTimer;
    private (int First, int Last)? _saidPages;
    private (int First, int Last) _toldNear;
    private Task _readerEvents = Task.CompletedTask;

    /// <summary>What screen readers are told in words. To be set before the document.</summary>
    public AccessibilityStrings AccessibilityStrings { get; set; } = new();

    // XAML can ask again. What a screen reader holds hangs on the first.
    protected override AutomationPeer OnCreateAutomationPeer() => _peer ??= new PdfViewportAutomationPeer(this);

    /// <summary>
    /// The document as UI Automation sees it, made when it is first asked for. Null before UI Automation has
    /// been here: XAML has nothing yet that it could stand below.
    /// </summary>
    internal UiaDocument? ReaderDocument
    {
        get
        {
            if (_readerDocument is not null || _closed || _doc is null || _peer is null) return _readerDocument;
            if ((_readerParent ??= XamlFragment.Of(_peer)) is not { } parent) return null;
            _toldNear = PagesNearView();
            SelectionChanged -= OnSelectionChangedForReader;
            SelectionChanged += OnSelectionChangedForReader;
            return _readerDocument = new UiaDocument(this, ++s_readerDocuments, _doc, parent, AllHighlights());
        }
    }

    private ViewportHighlight[] AllHighlights() => [.. _highlightsByPage.Values.SelectMany(h => h)];

    private void ForgetReaderDocument()
    {
        _readerCaret = null;
        _saidPages = null;
        _movedByReader = false;
        if (_readerDocument is not { } document) return;
        RaiseForReader(p => Uia.UiaDisconnectProvider(p));
        document.Close();
        _readerDocument = null;
        _readerDocumentGone = true;
    }

    private void CloseReader()
    {
        ForgetReaderDocument();
        _readerTimer?.Stop();
        _readerParent?.Dispose();
        _readerParent = null;
    }

    // ───────────────────────────── telling ─────────────────────────────

    /// <summary>Raises an event for the document, one after the other and off the UI thread: UI Automation asks back.</summary>
    private void RaiseForReader(Func<nint, int> raise)
    {
        if (_readerDocument is not { } document) return;
        _readerEvents = _readerEvents.ContinueWith(_ =>
        {
            nint provider = 0;
            try { raise(provider = Uia.Pointer<IRawElementProviderSimple>(document)); }
            catch { } // nobody to tell, then
            finally { if (provider != 0) System.Runtime.InteropServices.Marshal.Release(provider); }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>To be called for every step the view takes. What it came to is told once, when it has stayed there.</summary>
    private void TellReaderWhenSettled()
    {
        if (_isCompact) return;
        if (_readerTimer is null)
        {
            _readerTimer = _dq.CreateTimer();
            _readerTimer.Interval = TimeSpan.FromMilliseconds(300);
            _readerTimer.IsRepeating = false;
            _readerTimer.Tick += (_, _) =>
            {
                try { TellReaderOfView(); }
                catch (Exception) { } // XAML's peers fail in several states of theirs. No announcement is worth the application.
            };
        }
        _readerTimer.Stop();
        _readerTimer.Start();
    }

    private void TellReaderOfView()
    {
        if (!IsReady || _doc is null) return;
        // A hidden view cannot be moved, and stops trying. Showing it changes the view, which leads here again.
        if (_settling && _settleTimer is not { IsRunning: true }) return;
        if (_scrollAnim || _zoomAnim || _settling) { _readerTimer!.Start(); return; }

        var pages = (CurrentPage, CurrentRowLastPage);
        bool turned = _saidPages is { } said && said != pages;
        // Behind another tab there is nothing to say. When it comes to the front, OnGotFocus leads here again.
        if ((turned || _readerDocumentGone) && IsHidden()) return;

        if (_readerDocumentGone && ReaderDocument is not null)
        {
            _readerDocumentGone = false;
            _peer!.RaiseStructureChangedEvent(AutomationStructureChangeType.ChildrenInvalidated, null);
            TellReaderOfFocus();
        }

        // A screen reader that has the view follow it is reading aloud: a word from here would interrupt it.
        if (turned && !_movedByReader && Uia.UiaClientsAreListening()) Announce(PositionText(), "PdfX.Page");
        _saidPages = pages;
        _movedByReader = false;

        if (_readerDocument is null || PagesNearView() is var near && near == _toldNear) return;
        _toldNear = near;
        RaiseForReader(p => Uia.UiaRaiseStructureChangedEvent(p, UiaId.ChildrenInvalidated, 0, 0));
    }

    [WinRT.DynamicWindowsRuntimeCast(typeof(UIElement))]
    private bool IsHidden()
    {
        for (DependencyObject? e = this; e is not null; e = VisualTreeHelper.GetParent(e))
            if (e is UIElement { Visibility: Visibility.Collapsed }) return true;
        return false;
    }

    private void Announce(string text, string activity)
    {
        if (ReaderDocument is not null)
            RaiseForReader(p => Uia.UiaRaiseNotificationEvent(p, UiaId.NotificationOther, UiaId.NotificationCurrentThenMostRecent, text, activity));
        else // pages can be turned with the buttons around this before a screen reader has come here
            FrameworkElementAutomationPeer.CreatePeerForElement(this)?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.CurrentThenMostRecent, text, activity);
    }

    private void TellReaderOfHighlights()
    {
        if (_readerDocument is not { } document) return;
        document.SetHighlights(AllHighlights());
        RaiseForReader(p => Uia.UiaRaiseStructureChangedEvent(p, UiaId.ChildrenInvalidated, 0, 0));
    }

    private void TellReaderOfReferences(int page)
    {
        if (_readerDocument is not { } document) return;
        document.ForgetMarks();
        if (page >= _toldNear.First && page <= _toldNear.Last)
            RaiseForReader(p => Uia.UiaRaiseStructureChangedEvent(p, UiaId.ChildrenInvalidated, 0, 0));
    }

    private bool _focusEventQueued;

    private void TellReaderOfFocus()
    {
        if (_focusEventQueued || !HasFocus || _readerDocument is not { } document) return;
        // A click on a form field has the focus here only until the field is there, which then speaks for itself.
        // Said at once, this could be heard after that.
        _focusEventQueued = true;
        _ = Task.Delay(100).ContinueWith(_ => _dq.TryEnqueue(() =>
        {
            _focusEventQueued = false;
            // Asked when it is its turn: other events can be before it.
            RaiseForReader(p => document.OnUi(v => v.HasFocus) ? Uia.UiaRaiseAutomationEvent(p, UiaId.FocusChanged) : 0);
        }), TaskScheduler.Default);
    }

    private bool _selectionEventQueued;

    private void OnSelectionChangedForReader(PdfViewport sender, object? args)
    {
        if (!_selectingForReader) _readerCaret = null;
        if (_selectionEventQueued || _readerDocument is null) return;
        // A drag changes it with every move of the mouse.
        _selectionEventQueued = true;
        _ = Task.Delay(100).ContinueWith(_ => _dq.TryEnqueue(() =>
        {
            _selectionEventQueued = false;
            RaiseForReader(p => Uia.UiaRaiseAutomationEvent(p, UiaId.SelectionChanged));
        }), TaskScheduler.Default);
    }

    protected override void OnGotFocus(RoutedEventArgs e)
    {
        base.OnGotFocus(e);
        // XAML announces its own peer, which knows nothing of the text. A form field on the page brings this
        // here as well, and speaks for itself.
        TellReaderOfFocus();
        TellReaderWhenSettled(); // a tab that has come to the front may have something left to say
    }

    // ───────────────────────────── answering ─────────────────────────────

    internal bool IsUiThread => _dq.HasThreadAccess;
    /// <summary>On the pages, not on a form field that lies on one.</summary>
    internal bool HasFocus => FocusState != FocusState.Unfocused;

    /// <summary>The form field being filled in, which comes after the document. Null if there is none.</summary>
    internal AutomationPeer? ReaderForm => _editor is null ? null : FrameworkElementAutomationPeer.CreatePeerForElement(_formLayer);

    /// <summary>Has the UI thread answer a question that takes no time, and waits for that.</summary>
    internal T OnUi<T>(Func<PdfViewport, T> ask)
    {
        T Ask() => _closed ? throw Uia.NotAvailable() : ask(this);
        if (_dq.HasThreadAccess) return Ask();
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = _dq.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            try { answer.SetResult(Ask()); }
            catch (Exception e) { answer.SetException(e); }
        });
        if (!queued) throw Uia.NotAvailable();
        // The time limit is for a UI thread that is itself waiting for UI Automation.
        if (Task.WaitAny([answer.Task], TimeSpan.FromSeconds(5)) < 0) throw Uia.TookTooLong();
        return answer.Task.GetAwaiter().GetResult();
    }

    internal string PositionText() =>
        _layout.Count == 0 ? "" : AccessibilityStrings.Position(CurrentPage, CurrentRowLastPage, _layout.Count);

    /// <summary>The pages in view, each with the part of it that can be seen.</summary>
    internal List<(int Page, PdfRect Region)> PagesInView()
    {
        var pages = new List<(int, PdfRect)>();
        if (!IsReady) return pages;
        var view = VisibleContentRect();
        for (int p = Math.Max(0, _layout.PageAt(view.Y)); p < _layout.Count && _layout.Top(p) < view.Bottom; p++)
        {
            var part = Intersect(_layout.PageRect(p), view);
            if (part.Width <= 0 || part.Height <= 0) continue;
            PdfPoint a = _layout.ToPage(p, new Point(part.X, part.Y)), b = _layout.ToPage(p, new Point(part.Right, part.Bottom));
            pages.Add((p, new PdfRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y))));
        }
        return pages;
    }

    /// <summary>The rows in view and the one on either side.</summary>
    internal (int First, int Last) PagesNearView()
    {
        if (_layout.Count == 0) return (0, -1);
        var view = PagesInView();
        int first = view.Count > 0 ? view[0].Page : Math.Clamp(CurrentPage, 0, _layout.Count - 1), last = view.Count > 0 ? view[^1].Page : first;
        return (_layout.PreviousRowFirst(first), _layout.RowLast(_layout.NextRowFirst(last)));
    }

    /// <summary>References recognised in a page's text; null while that is still going on, for which this is the start.</summary>
    internal IReadOnlyList<ReferenceTarget>? ReferencesOn(int page)
    {
        if (page >= _layout.Count) return [];
        EnsurePageInfo(page);
        return GetInfo(page).Refs;
    }

    internal UiaRect BoundsOnScreen() => ToScreen(new Rect(0, 0, ActualWidth, ActualHeight));

    /// <summary>What can be seen of some rectangles; without any given for a page, of the page.</summary>
    internal UiaRect[] ToScreen(IReadOnlyList<(int Page, IReadOnlyList<PdfRect>? Rects)> parts)
    {
        var seen = new List<UiaRect>();
        foreach (var (page, rects) in parts)
        {
            for (int i = 0; i < (rects?.Count ?? 1); i++)
                if (ToScreen(page, rects?[i]) is { IsEmpty: false } r) seen.Add(r);
        }
        return [.. seen];
    }

    /// <summary>What can be seen of a rectangle on a page, or of the page.</summary>
    internal UiaRect ToScreen(int page, PdfRect? rect)
    {
        if (!IsReady || page >= _layout.Count) return default;
        var content = rect is { } r ? _layout.ToContent(page, r) : _layout.PageRect(page);
        var seen = Intersect(ContentToViewport(content), new Rect(0, 0, ViewportWidth, ViewportHeight));
        return seen.Width > 0 && seen.Height > 0 ? ToScreen(seen) : default;
    }

    private UiaRect ToScreen(Rect r)
    {
        if (!_loaded || XamlRoot is not { } root) return default;
        var s = root.CoordinateConverter.ConvertLocalToScreen(TransformToVisual(null).TransformBounds(r));
        return new UiaRect(s.X, s.Y, s.Width, s.Height);
    }

    internal (int Page, PdfPoint Point)? PageAtScreen(UiaPoint point)
    {
        if (!IsReady || XamlRoot is not { } root) return null;
        var local = root.CoordinateConverter.ConvertScreenToLocal(new Windows.Graphics.PointInt32((int)Math.Round(point.X), (int)Math.Round(point.Y)));
        return HitPage(ViewportToContent(root.Content.TransformToVisual(this).TransformPoint(local)), clampToPage: true);
    }

    /// <summary>The element at a point in physical pixels from the corner of the window's content: a provider, or the peer of a control.</summary>
    internal object? ReaderElementAt(Point client)
    {
        if (ReaderDocument is not { } document) return null;
        if (!IsReady || XamlRoot is not { } root) return document;
        var local = new Point(client.X / root.RasterizationScale, client.Y / root.RasterizationScale);
        if (HitPage(ViewportToContent(root.Content.TransformToVisual(this).TransformPoint(local)), clampToPage: false) is not { } hit) return document;
        // The control of a check box lets clicks through to the page, and so this question too.
        if (_editor is { } editor && editor.Field.PageIndex == hit.Page && editor.Field.Bounds.Contains(hit.Point))
            return FrameworkElementAutomationPeer.CreatePeerForElement(editor.Input);
        return document.At(hit.Page, hit.Point);
    }

    internal ((TextPos Start, TextPos End)? Selection, TextPos? Caret) ReaderSelection() =>
        HasSelection ? (OrderedSelection(), _selFocus) : (null, _readerCaret);

    /// <summary>Selects text, or remembers an empty selection as the place where the screen reader is.</summary>
    /// <param name="caret">That place as the reader counts, which can be in what is only read, not on the page.</param>
    internal void SelectForReader(TextPos start, TextPos end, TextPos caret)
    {
        _selectingForReader = true;
        try
        {
            if (start == end) ClearSelection(); else SetSelection(start, end, fromGesture: false);
            _readerCaret = start == end ? caret : null;
        }
        finally { _selectingForReader = false; }
    }

    /// <summary>Moves the view as little as it takes to show a line, or a page if there is none.</summary>
    internal void ShowForReader(int page, PdfRect? line, bool alignToTop)
    {
        if (page >= _layout.Count) return;
        if (!IsReady || _presenting)
        {
            int before = CurrentPage;
            NavigateTo(page, null, null, false, null);
            _movedByReader |= CurrentPage != before;
            return;
        }
        var (x, y, z) = Rest;
        var target = line is { } l ? _layout.ToContent(page, l) : _layout.PageRect(page);
        double top = target.Y * z, bottom = target.Bottom * z, left = target.X * z, right = target.Right * z;
        const double margin = 8;
        double width = ViewportWidth, height = ViewportHeight, toX = x, toY = y;
        bool seen = line is null ? bottom > y + height * 0.5 && top < y + height * 0.5 : top >= y && bottom <= y + height;
        if (!seen) toY = alignToTop || bottom - top > height ? top - margin : bottom + margin - height;
        if (_layout.Width * z > width && line is not null && (left < x || right > x + width))
            toX = right - left > width || left < x ? left - margin : right + margin - width;
        if (toX == x && toY == y) return;
        MoveTo(toX, toY, animate: false);
        _movedByReader |= Math.Abs(Rest.X - x) > 0.5 || Math.Abs(Rest.Y - y) > 0.5; // it may have been at the end already
    }

    /// <summary>Follows a link as a click on it would. Does not wait for it.</summary>
    internal void FollowForReader(UiaDocument document, LinkTarget link) => _dq.TryEnqueue(() =>
    {
        if (_closed || _readerDocument != document) return;
        UserInteracted?.Invoke(this, null);
        ActivateLink(link);
    });

    /// <summary>How far the view is through what there is to scroll, or -1 if it cannot be; and how much of that it shows.</summary>
    internal ((double Percent, double ViewSize) X, (double Percent, double ViewSize) Y) ScrollState()
    {
        if (!IsReady || _presenting) return ((-1, 100), (-1, 100));
        var (x, y, z) = Rest;
        return (Of(x, ViewportWidth, _layout.Width * z), Of(y, ViewportHeight, _layout.Height * z));

        static (double, double) Of(double offset, double view, double all) =>
            all - view <= 0.5 ? (-1, 100) : (Math.Clamp(offset / (all - view) * 100, 0, 100), view / all * 100);
    }

    internal void ScrollToPercent(double x, double y)
    {
        if (!IsReady || _presenting) return;
        var (atX, atY, z) = Rest;
        MoveTo(x < 0 ? atX : x / 100 * (_layout.Width * z - ViewportWidth), y < 0 ? atY : y / 100 * (_layout.Height * z - ViewportHeight), animate: false);
    }

    /// <param name="x">A ScrollAmount: 0 a view back, 1 a little back, 2 not at all, 3 a view on, 4 a little on.</param>
    internal void ScrollForReader(int x, int y)
    {
        SmoothScrollBy(Of(x, ViewportWidth), Of(y, ViewportHeight));

        static double Of(int amount, double view) => amount switch { 0 => -0.9 * view, 1 => -3 * LineDip, 3 => 0.9 * view, 4 => 3 * LineDip, _ => 0 };
    }
}

/// <summary>
/// Stands for the viewport among the controls. XAML asks it on the UI thread, so all it does is to lead on
/// to the <see cref="UiaDocument"/>, which has the content and the focus.
/// </summary>
internal sealed partial class PdfViewportAutomationPeer(PdfViewport owner) : FrameworkElementAutomationPeer(owner)
{
    private readonly PdfViewport _owner = owner;

    protected override object NavigateCore(AutomationNavigationDirection direction) => direction switch
    {
        AutomationNavigationDirection.FirstChild => _owner.ReaderDocument!,
        AutomationNavigationDirection.LastChild => (object?)_owner.ReaderForm ?? _owner.ReaderDocument!,
        _ => base.NavigateCore(direction),
    };

    protected override object GetFocusedElementCore() => _owner.HasFocus && _owner.ReaderDocument is { } document ? document : base.GetFocusedElementCore();
    protected override object GetElementFromPointCore(Point point) => _owner.ReaderElementAt(point) ?? base.GetElementFromPointCore(point);

    protected override string GetClassNameCore() => nameof(PdfViewport);
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
    // Only the document in it is worth stopping at.
    protected override bool IsControlElementCore() => false;
    protected override bool IsContentElementCore() => false;
    // XAML announces the focus on this, the viewport that it is on the document.
    protected override bool HasKeyboardFocusCore() => _owner.ReaderDocument is null && base.HasKeyboardFocusCore();
    protected override bool IsKeyboardFocusableCore() => _owner.ReaderDocument is null && base.IsKeyboardFocusableCore();
}

// What is at a point: XAML goes from the peer around what is hit up to the root by the parents, then down
// again by the children, and asks the last peer that both ways have. The pages want that to be the viewport's,
// which knows what is drawn there, so their parent is one that does not list them. A form field wants to be
// found itself: nothing around it may name another parent than XAML would.

/// <summary>Has the drawn pages, and nothing else.</summary>
internal sealed partial class PageLayer(PdfViewport owner) : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, owner);

    private sealed partial class Peer(PageLayer layer, PdfViewport owner) : FrameworkElementAutomationPeer(layer)
    {
        protected override object NavigateCore(AutomationNavigationDirection direction) =>
            direction == AutomationNavigationDirection.Parent ? CreatePeerForElement(owner) : base.NavigateCore(direction);

        protected override string GetClassNameCore() => nameof(PageLayer);
        protected override bool IsControlElementCore() => false;
        protected override bool IsContentElementCore() => false;
    }
}

/// <summary>Has the control of the form field being filled in. For screen readers it comes after the document.</summary>
internal sealed partial class FormLayer(PdfViewport owner) : Canvas
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, owner);

    private sealed partial class Peer(FormLayer layer, PdfViewport owner) : FrameworkElementAutomationPeer(layer)
    {
        protected override object NavigateCore(AutomationNavigationDirection direction) => direction switch
        {
            AutomationNavigationDirection.PreviousSibling => owner.ReaderDocument!,
            AutomationNavigationDirection.NextSibling => null!,
            _ => base.NavigateCore(direction),
        };

        // The frame around the control, where the field is larger than that.
        protected override object GetElementFromPointCore(Point point) => owner.ReaderElementAt(point) ?? base.GetElementFromPointCore(point);

        protected override string GetClassNameCore() => nameof(FormLayer);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
        protected override bool IsControlElementCore() => false;
        protected override bool IsContentElementCore() => false;
    }
}
