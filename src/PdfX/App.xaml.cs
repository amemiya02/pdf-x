using Microsoft.UI.Xaml;

namespace PdfX;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        // A reader should never vanish mid-document because of a stray exception in UI code:
        // keep running, but leave a trace so the bug can be found.
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Log(e.Exception);
        };
    }

    internal static void Log(Exception exception)
    {
        try
        {
            var path = Path.Combine(WorkspacePaths.DefaultRoot, "crash.log");
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:O}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Logging is best effort.
        }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();

        Program.Redirected += launch => _window.DispatcherQueue.TryEnqueue(async () =>
        {
            _window.BringToFront();
            await _window.HandleLaunchAsync(launch, isFirstLaunch: false);
        });

        await _window.HandleLaunchAsync(Program.Launch, isFirstLaunch: true);
    }
}
