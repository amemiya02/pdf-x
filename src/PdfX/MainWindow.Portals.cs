using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfX.Core;
using PdfX.ViewModels;
using PdfX.Views;
using Windows.Foundation;

namespace PdfX;

// Portals: floating previews of link and reference targets (the Sioyek idea, made tangible).
public sealed partial class MainWindow
{
    private sealed record PortalEntry(PortalCard Card, DocumentTab Tab, bool FromHover);

    private readonly List<PortalEntry> _portals = [];
    private DispatcherTimer? _portalTimer;

    private void ShowPortal(PortalRequest request)
    {
        _portalTimer?.Stop();
        if (IsPresenting) return;

        // Hovering the same reference again must not rebuild the preview that is already up.
        foreach (var existing in _portals)
            if (ReferenceEquals(existing.Tab, request.Tab) && existing.Card.Destination == request.Link.Destination)
                return;

        DismissHoverPortals();

        var card = new PortalCard(request.Tab.Document, request.Link, ViewModel.EffectiveAppearance,
            request.Tab.LabelOf(request.Link.Destination.PageIndex), request.Tab.Rotation);
        var entry = new PortalEntry(card, request.Tab, request.FromHover);
        card.CloseRequested += (_, _) => ClosePortal(entry);
        card.PointerLeft += (_, _) => SchedulePortalDismiss();
        card.JumpRequested += (_, _) =>
        {
            request.Tab.GoTo(card.Destination);
            if (card.FocusRect is { } focus) request.Tab.Active.Flash(card.Destination.PageIndex, focus);
            if (!card.IsPinned) ClosePortal(entry);
        };

        Place(card, request);
        _portals.Add(entry);
        PortalLayer.Children.Add(card);
    }

    /// <summary>Below the reference when there is room, otherwise above — never covering the line being read.</summary>
    private void Place(PortalCard card, PortalRequest request)
    {
        Rect source;
        try { source = request.Source.TransformToVisual(PortalLayer).TransformBounds(request.Link.SourceBounds); }
        catch (Exception) { source = new Rect(80, 120, 40, 16); }

        const double gap = 8, margin = 12;
        double width = card.Width, height = card.Height;
        double layerWidth = PortalLayer.ActualWidth, layerHeight = PortalLayer.ActualHeight;

        double left = Math.Clamp(source.X - 28, margin, Math.Max(margin, layerWidth - width - margin));
        double top = source.Bottom + gap;
        if (top + height > layerHeight - margin)
        {
            double above = source.Top - gap - height;
            top = above >= 56 ? above : Math.Max(56, layerHeight - height - margin);
        }
        Canvas.SetLeft(card, left);
        Canvas.SetTop(card, top);
    }

    private void SchedulePortalDismiss()
    {
        _portalTimer ??= CreatePortalTimer();
        _portalTimer.Stop();
        _portalTimer.Start();
    }

    private DispatcherTimer CreatePortalTimer()
    {
        // Grace period so the pointer can travel from the reference into the preview.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            for (int i = _portals.Count - 1; i >= 0; i--)
            {
                var p = _portals[i];
                if (p.FromHover && !p.Card.IsPinned && !p.Card.IsPointerInside) ClosePortal(p);
            }
        };
        return timer;
    }

    /// <summary>Closes every preview that has not been pinned. Returns whether anything closed.</summary>
    private bool DismissHoverPortals()
    {
        bool any = false;
        for (int i = _portals.Count - 1; i >= 0; i--)
        {
            if (_portals[i].Card.IsPinned) continue;
            ClosePortal(_portals[i]);
            any = true;
        }
        return any;
    }

    private void ClosePortal(PortalEntry entry)
    {
        if (!_portals.Remove(entry)) return;
        PortalLayer.Children.Remove(entry.Card);
        entry.Card.Dispose();
    }

    private void ClosePortals(DocumentTab? tab)
    {
        for (int i = _portals.Count - 1; i >= 0; i--)
            if (tab is null || ReferenceEquals(_portals[i].Tab, tab)) ClosePortal(_portals[i]);
    }

    /// <summary>Pinned previews belong to their document: they hide with its tab and come back with it.</summary>
    private void SyncPortalVisibility()
    {
        DismissHoverPortals();
        foreach (var p in _portals)
            p.Card.Visibility = ReferenceEquals(p.Tab, ViewModel.ActiveTab) ? Visibility.Visible : Visibility.Collapsed;
    }
}
