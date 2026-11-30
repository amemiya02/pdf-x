using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PdfX.Controls;

/// <summary>
/// A floating surface that casts a shadow. The shadow comes from a separate, hit-test-invisible
/// layer behind the content: lifting the content itself on the Z axis makes XAML stop delivering
/// pointer input to it when it floats above a zoomable ScrollViewer.
/// </summary>
public sealed partial class Card : Grid
{
    private readonly Border _caster = new()
    {
        IsHitTestVisible = false,
        Shadow = new ThemeShadow(),
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
    };

    public Card()
    {
        Children.Add(_caster);
        Depth = 32;
        RegisterPropertyChangedCallback(PaddingProperty, (_, _) => Sync());
        RegisterPropertyChangedCallback(CornerRadiusProperty, (_, _) => Sync());
        Loaded += (_, _) => Sync();
    }

    /// <summary>How far the surface floats above the page; larger casts a wider, softer shadow.</summary>
    public double Depth
    {
        get => _caster.Translation.Z;
        set => _caster.Translation = new Vector3(0, 0, (float)value);
    }

    private void Sync()
    {
        // The caster must cover the whole card, including the padding around its content.
        var p = Padding;
        _caster.Margin = new Thickness(-p.Left, -p.Top, -p.Right, -p.Bottom);
        _caster.CornerRadius = CornerRadius;
        Grid.SetRowSpan(_caster, Math.Max(1, RowDefinitions.Count));
        Grid.SetColumnSpan(_caster, Math.Max(1, ColumnDefinitions.Count));
    }
}
