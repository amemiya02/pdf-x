using Microsoft.UI.Xaml;
using PdfX.ViewModels;

namespace PdfX;

// Presenting: one page (or spread) at a time on a black screen, nothing else.
public sealed partial class MainWindow
{
    private DocumentTab? _presenting;
    private bool _wasFullScreen;

    private bool IsPresenting => _presenting is not null;

    private void TogglePresentation()
    {
        if (IsPresenting) { EndPresentation(); return; }
        if (ViewModel.ActiveTab is not { PageCount: > 0 } tab || ActiveView is not { } view) return;
        _wasFullScreen = _fullScreen;
        _presenting = tab;
        _vim.Reset();
        DismissHoverPortals();
        PortalLayer.Visibility = Visibility.Collapsed; // pinned previews come back afterwards
        Blackout.Visibility = Visibility.Visible;
        if (!_fullScreen) ToggleFullScreen();
        view.SetPresenting(true);
        view.FocusViewport();
    }

    private void EndPresentation()
    {
        if (_presenting is not { } tab) return;
        _presenting = null;
        if (_views.TryGetValue(tab, out var view)) view.SetPresenting(false);
        Blackout.Visibility = Visibility.Collapsed;
        PortalLayer.Visibility = Visibility.Visible;
        if (_fullScreen && !_wasFullScreen) ToggleFullScreen();
        ActiveView?.FocusViewport();
    }
}
