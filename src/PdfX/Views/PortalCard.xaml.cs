using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfX.Core;
using PdfX.Viewer;
using Windows.Foundation;

namespace PdfX.Views;

/// <summary>
/// A "portal": a floating, live preview of a link or reference target. It opens beside the
/// reference so the reading line is never lost, can be pinned, dragged and resized.
/// </summary>
public sealed partial class PortalCard : UserControl
{
    // Below the title strip: up there the window's drag region would swallow the card's input.
    private const double MinTop = 52;

    private readonly PdfViewport _viewport;
    private bool _dragging;
    private Point _dragOrigin;
    private Point _cardOrigin;
    private Size _sizeOrigin;

    public PortalCard(PdfDocument document, LinkEventArgs link, PageAppearance appearance, Func<int, string> labelOf, PageRotation rotation)
    {
        InitializeComponent();
        Destination = link.Destination;
        FocusRect = link.FocusRect;

        string page = Strings.PageNamed(labelOf(link.Destination.PageIndex));
        Caption.Text = string.IsNullOrEmpty(link.Label) ? page : $"{link.Label}  ·  {page}";

        _viewport = new PdfViewport { IsCompact = true, Appearance = appearance, IsTabStop = false, AccessibilityStrings = Strings.ForScreenReaders(labelOf) };
        _viewport.Document = document;
        _viewport.Rotation = rotation;
        // On turned pages "just above, past the margins" means something else: show the full width.
        if (rotation == PageRotation.None) _viewport.RestoreAnchor(InitialView(document, link));
        else _viewport.GoTo(link.Destination, animate: false);
        Body.Child = _viewport;

        Motion.AttachEntrance(this, new Vector2(0, 6), fromScale: 0.97f);
        PointerEntered += (_, _) => IsPointerInside = true;
        PointerExited += (_, _) => { IsPointerInside = false; PointerLeft?.Invoke(this, EventArgs.Empty); };
    }

    /// <summary>
    /// A whole page squeezed into a small card is unreadable, so the preview zooms past the
    /// margins onto the text column and starts just above the target.
    /// </summary>
    private ViewAnchor InitialView(PdfDocument document, LinkEventArgs link)
    {
        const double marginCrop = 1.3; // show the central ~77 % of the page width
        int page = Math.Clamp(link.Destination.PageIndex, 0, document.PageCount - 1);
        float pageWidth = MathF.Max(1, document.PageSizes[page].Width);
        double bodyWidth = Width - 2 - 16; // card border, compact viewport padding
        double zoom = bodyWidth / (pageWidth * 96.0 / 72.0) * marginCrop;
        float x = (float)(pageWidth * (1 - 1 / marginCrop) / 2);
        float y = (link.FocusRect?.Y ?? link.Destination.Y ?? 0f) - 12f;

        // A figure sits above its caption, so a figure reference opens with the caption low in
        // the card and the artwork above it. Tables and equations read downward from the target.
        if (link.FocusRect is not null && link.Label is { } label &&
            (label.StartsWith("Fig", StringComparison.OrdinalIgnoreCase) || label.StartsWith('图')))
        {
            double visiblePoints = (Height - 36) / (zoom * 96.0 / 72.0);
            y -= (float)(visiblePoints * 0.68);
        }
        return new ViewAnchor(page, x, MathF.Max(0, y), zoom, ZoomMode.Custom);
    }

    public PdfDestination Destination { get; }
    public PdfRect? FocusRect { get; }
    public bool IsPinned => PinButton.IsChecked == true;
    public bool IsPointerInside { get; private set; }

    public event EventHandler? CloseRequested;
    public event EventHandler? JumpRequested;
    public event EventHandler? PointerLeft;

    public PageAppearance Appearance
    {
        get => _viewport.Appearance;
        set => _viewport.Appearance = value;
    }

    /// <summary>Shows the same place in a newer version of the file.</summary>
    public void ReplaceDocument(PdfDocument document) => _viewport.ReplaceDocument(document);

    public void Dispose() => _viewport.Close();

    private void Pin()
    {
        PinButton.IsChecked = true;
        ToolTipService.SetToolTip(PinButton, Strings.Unpin);
    }

    private void Pin_Click(object sender, RoutedEventArgs e) =>
        ToolTipService.SetToolTip(PinButton, IsPinned ? Strings.Unpin : Strings.Pin);

    private void Jump_Click(object sender, RoutedEventArgs e) => JumpRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    // Dragging by the header moves the card inside its canvas. Moving it is a statement of
    // intent to keep it, so it pins itself.
    private Point RootPosition(PointerRoutedEventArgs e) => e.GetCurrentPoint(XamlRoot?.Content as UIElement).Position;

    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    private void Header_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Parent: not null } source && FindAncestorButton(source)) return;
        if (!Header.CapturePointer(e.Pointer)) return;
        _dragging = true;
        _dragOrigin = RootPosition(e);
        _cardOrigin = new Point(Canvas.GetLeft(this), Canvas.GetTop(this));
    }

    [DynamicWindowsRuntimeCast(typeof(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase))]
    private static bool FindAncestorButton(DependencyObject? node)
    {
        for (; node is not null; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return true;
            if (node is PortalCard) return false;
        }
        return false;
    }

    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    private void Header_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var p = RootPosition(e);
        var bounds = (Parent as FrameworkElement)?.ActualSize ?? new Vector2(float.MaxValue);
        double left = Math.Clamp(_cardOrigin.X + p.X - _dragOrigin.X, 8 - ActualWidth + 80, Math.Max(8, bounds.X - 80));
        double top = Math.Clamp(_cardOrigin.Y + p.Y - _dragOrigin.Y, MinTop, Math.Max(MinTop, bounds.Y - 40));
        Canvas.SetLeft(this, left);
        Canvas.SetTop(this, top);
        if (!IsPinned && (Math.Abs(p.X - _dragOrigin.X) > 4 || Math.Abs(p.Y - _dragOrigin.Y) > 4)) Pin();
    }

    private void Header_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        Header.ReleasePointerCapture(e.Pointer);
    }

    private void Header_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => _dragging = false;

    private void Grip_DragStarted(object? sender, EventArgs e)
    {
        _sizeOrigin = new Size(ActualWidth, ActualHeight);
        Pin();
    }

    private void Grip_DragDelta(object? sender, Point delta)
    {
        Width = Math.Clamp(_sizeOrigin.Width + delta.X, MinWidth, 900);
        Height = Math.Clamp(_sizeOrigin.Height + delta.Y, MinHeight, 800);
    }
}
