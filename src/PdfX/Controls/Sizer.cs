using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace PdfX.Controls;

public enum SizerDirection { Horizontal, Vertical, Diagonal }

/// <summary>
/// An invisible drag handle with the right resize cursor. Used for the sidebar edge, the split
/// divider and the portal corner. Reports movement in DIPs relative to the drag start.
/// </summary>
public sealed partial class Sizer : Grid
{
    private bool _dragging;
    private Point _origin;
    private SizerDirection _direction;

    public Sizer()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Direction = SizerDirection.Horizontal;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => End();
        DoubleTapped += (_, _) => DoubleClicked?.Invoke(this, EventArgs.Empty);
    }

    public SizerDirection Direction
    {
        get => _direction;
        set
        {
            _direction = value;
            ProtectedCursor = InputSystemCursor.Create(value switch
            {
                SizerDirection.Vertical => InputSystemCursorShape.SizeNorthSouth,
                SizerDirection.Diagonal => InputSystemCursorShape.SizeNorthwestSoutheast,
                _ => InputSystemCursorShape.SizeWestEast,
            });
        }
    }

    /// <summary>Total offset from where the drag began.</summary>
    public event EventHandler<Point>? DragDelta;
    public event EventHandler? DragStarted;
    public event EventHandler? DragCompleted;
    public event EventHandler? DoubleClicked;

    private Point Position(PointerRoutedEventArgs e) =>
        e.GetCurrentPoint(XamlRoot?.Content as UIElement).Position;

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!CapturePointer(e.Pointer)) return;
        _dragging = true;
        _origin = Position(e);
        DragStarted?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var p = Position(e);
        DragDelta?.Invoke(this, new Point(p.X - _origin.X, p.Y - _origin.Y));
        e.Handled = true;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        ReleasePointerCapture(e.Pointer);
        End();
    }

    private void End()
    {
        if (!_dragging) return;
        _dragging = false;
        DragCompleted?.Invoke(this, EventArgs.Empty);
    }
}
