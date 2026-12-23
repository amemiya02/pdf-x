using Microsoft.UI.Xaml.Controls;
using PdfX.Core;
using Windows.Foundation;
using Windows.System;

namespace PdfX.Viewer;

// Presenting: one row of pages at a time, filling the view. The layout is one where every other row lies
// off the canvas (see PageLayout.Present) and the canvas is exactly as large as the view, so there is
// nothing to scroll and everything else works on it as usual.
public sealed partial class PdfViewport
{
    private bool _presenting;
    private int _presentPage;            // a page of the row being shown
    private ViewAnchor _returnAnchor;    // the view to go back to, if this page is shown again by then:
    private int _returnPage;
    private PageRotation _returnRotation;
    private readonly WheelSteps _wheelSteps = new();

    /// <summary>
    /// Shows one page, or one spread, at a time, fitted to the view and without scrolling: keys, the wheel
    /// and clicks turn the page. Setting it back to false returns to the zoom there was before, at the
    /// page reached. The control fills only what the page covers; the background is the owner's.
    /// </summary>
    public bool IsPresenting
    {
        get => _presenting;
        set
        {
            if (_presenting == value || _closed) return;
            LeaveForm();
            _pressPending = false;
            _pressLink = null;
            if (_selDragging) FinishDrag();
            ReleaseCapture();
            EndPan();
            if (value && IsReady)
            {
                FinishGlide();
                RememberForAfterPresentation(GetAnchor());
                _returnPage = _presentPage = CurrentPage; // what is being read, wherever the top-left corner lies
            }
            RebuildLayout(() =>
            {
                _presenting = value;
                _wheelSteps.Reset();
                ApplyScrollModes();
            });
            InvalidateRuler();
        }
    }

    private void ApplyScrollModes()
    {
        _sv.HorizontalScrollMode = _sv.VerticalScrollMode = _presenting ? ScrollMode.Disabled : ScrollMode.Auto;
        _sv.HorizontalScrollBarVisibility = _sv.VerticalScrollBarVisibility = _presenting ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        _sv.ZoomMode = _presenting ? Microsoft.UI.Xaml.Controls.ZoomMode.Disabled : Microsoft.UI.Xaml.Controls.ZoomMode.Enabled;
        // The limits are for reading; a presented page fits whatever its size.
        _sv.MinZoomFactor = _presenting ? 0.1f : (float)_minZoom;
        _sv.MaxZoomFactor = _presenting ? 100f : (float)_maxZoom;
        // Layout rounding would cut up to half a unit, magnified by the zoom, off the edge of the page.
        _canvas.UseLayoutRounding = !_presenting;
    }

    private void RememberForAfterPresentation(ViewAnchor anchor)
    {
        _returnAnchor = anchor;
        _returnPage = anchor.PageIndex;
        _returnRotation = _rotation;
    }

    /// <summary>The view that ending the presentation now would return to.</summary>
    private ViewAnchor AnchorAfterPresentation()
    {
        int last = _layout.Count - 1, from = Math.Clamp(_returnPage, 0, last);
        if (_rotation == _returnRotation && _layout.RowFirst(from) == _layout.RowFirst(_presentPage)) return _returnAnchor;
        // Another page: its top, as far to the right as the view was.
        int page = _layout.RowFirst(_presentPage), corner = Math.Clamp(_returnAnchor.PageIndex, 0, last);
        double inset = _rotation == _returnRotation
            ? CornerOf(_returnAnchor, corner).X - _layout.Left(corner) : 0;
        var top = _layout.ToPage(page, new Point(_layout.Left(page) + inset, _layout.Top(page)));
        return _returnAnchor with { PageIndex = page, X = top.X, Y = top.Y };
    }

    /// <summary>Lays out and shows the presented row for the view as large as it is now.</summary>
    private void ShowPresentation()
    {
        StopAnimations();
        _layout = _layout.Present(_presentPage, _sv.ActualWidth, _sv.ActualHeight);
        ApplyCanvasSize();
        _sv.UpdateLayout(); // or the ScrollViewer would hold the new view against the old canvas
        ApplyPresentationView();
        StartSettleTimer();
        ApplyRasterScale(force: true);
        _canvas.Invalidate();
    }

    private void ApplyPresentationView() => _sv.ChangeView(0, 0, (float)_layout.FittedZoom, true);

    private bool IsPresentationInPlace
        => Math.Abs(_sv.ZoomFactor - _layout.FittedZoom) <= 1e-4 && _sv.HorizontalOffset <= 0.5 && _sv.VerticalOffset <= 0.5;

    private void PresentPage(int page)
    {
        _moves++;
        if (!IsReady) return; // the file may have been rewritten without any pages
        page = Math.Clamp(page, 0, _layout.Count - 1);
        if (_layout.RowFirst(page) == _layout.RowFirst(_presentPage)) return;
        _presentPage = page;
        EndHover();
        CancelLinkHints();
        ShowPresentation();
        QueueViewChanged();
    }

    private bool HandlePresentationKey(VirtualKey key, bool ctrl, bool shift)
    {
        if (ctrl && key is not (VirtualKey.Home or VirtualKey.End or VirtualKey.Left or VirtualKey.Right)) return false;
        switch (key)
        {
            case VirtualKey.PageDown or VirtualKey.Right or VirtualKey.Down or VirtualKey.Enter or VirtualKey.N:
                NextPage();
                return true;
            case VirtualKey.PageUp or VirtualKey.Left or VirtualKey.Up or VirtualKey.Back or VirtualKey.P:
                PreviousPage();
                return true;
            case VirtualKey.Space: if (shift) PreviousPage(); else NextPage(); return true;
            case VirtualKey.Home: ScrollToStart(); return true;
            case VirtualKey.End: ScrollToEnd(); return true;
            default: return false;
        }
    }

    internal void TurnByWheel(int delta, double milliseconds)
    {
        int steps = _wheelSteps.Add(delta, milliseconds);
        for (; steps < 0; steps++) NextPage();
        for (; steps > 0; steps--) PreviousPage();
    }
}

/// <summary>
/// Turns wheel messages into whole steps. A notched wheel sends 120 a notch and gets a step for each. A
/// high-resolution wheel sends equal fractions, which add up. A touchpad sends deltas of all sizes that die
/// away long after the fingers have left; one swipe is one step, however far it coasts.
/// </summary>
internal sealed class WheelSteps
{
    private const int Notch = 120;
    private const int SmallestFraction = 8; // of a high-resolution wheel; a touchpad's deltas have no such unit
    private const double PauseMs = 200, CoastMs = 250;

    private double _last = double.NegativeInfinity, _stepped;
    private int _sign, _unit, _sum;
    private bool _spent;      // this swipe has had its step
    private int _peak, _low;  // its fastest delta, and the slowest since then

    public void Reset() => _last = double.NegativeInfinity;

    /// <summary>Adds one message and returns the steps it completes, with the sign of the delta.</summary>
    public int Add(int delta, double milliseconds)
    {
        int size = Math.Abs(delta), sign = Math.Sign(delta);
        if (size == 0) return 0;
        if (milliseconds - _last > PauseMs || sign != _sign)
        {
            _sign = sign;
            _unit = _sum = _peak = _low = 0;
            _spent = false;
        }
        _last = milliseconds;
        _unit = GreatestCommonDivisor(_unit, size);

        bool isWheel = _unit >= SmallestFraction;
        if (_spent && !isWheel)
        {
            // Coasting only ever slows down, so a delta that picks up again is the next swipe.
            bool next = milliseconds - _stepped > CoastMs && size > 2 * _low + 4;
            if (!next)
            {
                if (size >= _peak) _peak = _low = size;
                _low = Math.Min(_low, size);
                return 0;
            }
            _spent = false;
            _sum = _peak = 0;
        }
        if (size >= _peak) _peak = _low = size;
        _low = Math.Min(_low, size);
        _sum += size;
        if (_sum < Notch) return 0;
        int steps = isWheel ? _sum / Notch : 1;
        _sum = isWheel ? _sum % Notch : 0;
        _spent = true;
        _stepped = milliseconds;
        return steps * sign;
    }

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
