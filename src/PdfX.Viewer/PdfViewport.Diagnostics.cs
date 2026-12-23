using System.Globalization;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PdfX.Viewer.Host")]

namespace PdfX.Viewer;

public sealed partial class PdfViewport
{
    /// <summary>How many hits have been drawn on a page.</summary>
    internal int DiagnosticsHitsDrawn(int page) => _hitRects.TryGetValue(page, out var places) ? places.Count(p => p.Count > 0) : 0;

    /// <summary>One-line raster/cache state for tests and logging.</summary>
    internal string DiagnosticsSummary()
    {
        var c = CultureInfo.InvariantCulture;
        return string.Create(c,
            $"zoom={Zoom:0.###} mode={_zoomMode} page={CurrentPage}/{PageCount} scaleKey={_scaleKey} canvasDpi={_canvas.Dpi:0.##} dpiScale={_canvas.DpiScale:0.####} rasterScale={_rasterizationScale:0.##} " +
            $"pending={_pending.Count} failed={_failed.Count} cache={TileCache.Count} ({TileCache.UsedBytes / 1048576.0:0.0} MB) recentScales={_recentScales.Count} held={_heldTiles.Count} moving={_settling || _scrollAnim || _zoomAnim} " +
            $"offset=({_sv.HorizontalOffset:0.#},{_sv.VerticalOffset:0.#}) viewport=({ViewportWidth:0.#}x{ViewportHeight:0.#}) layout=({_layout.Width:0.#}x{_layout.Height:0.#})");
    }

    /// <summary>What a click on a form field does. False when there is none at this point of the control.</summary>
    internal bool ClickFieldAt(Windows.Foundation.Point viewportPoint, bool ctrl = false)
    {
        var content = ViewportToContent(viewportPoint);
        if (HitField(content) is not { } field) return false;
        Focus(Microsoft.UI.Xaml.FocusState.Pointer);
        ClickField(field, content, ctrl);
        return true;
    }

    /// <summary>The control for the field being filled in, once it has the focus.</summary>
    internal Microsoft.UI.Xaml.Controls.Control? FormInput => _editorHasFocus ? _editor?.Input : null;
    internal PdfX.Core.FormField? FormFieldInUse => _editor?.Field;
    internal int FormControls => _formLayer.Children.Count;

    /// <summary>Checks the assumed content→viewport mapping against XAML's real transform.</summary>
    internal string DiagnosticsTransformCheck()
    {
        if (!IsReady) return "not ready";
        var t = _canvas.TransformToVisual(this);
        var real = t.TransformPoint(new Windows.Foundation.Point(_layout.Left(0), _layout.Top(0)));
        var mine = ContentToViewport(new Windows.Foundation.Point(_layout.Left(0), _layout.Top(0)));
        return string.Create(CultureInfo.InvariantCulture, $"xaml=({real.X:0.##},{real.Y:0.##}) mine=({mine.X:0.##},{mine.Y:0.##})");
    }
}
