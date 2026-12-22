using Microsoft.UI.Xaml;

namespace PdfX.Viewer.Host;

public partial class App : Application
{
    private HostWindow? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new HostWindow(Environment.GetCommandLineArgs().Skip(1).ToArray());
        if (Environment.GetCommandLineArgs().Contains("--selftest")) _window.AppWindow.Show(activateWindow: false);
        else _window.Activate();
    }
}
