
namespace PdfX;

/// <summary>Process-wide stores. Created once before the first window.</summary>
internal static class Services
{
    public static SettingsStore Settings { get; private set; } = null!;
    public static SessionStore Session { get; private set; } = null!;
    public static RecentFilesStore Recent { get; private set; } = null!;
    public static NotesStore Notes { get; private set; } = null!;
    public static SyncTexBridge SyncTex { get; private set; } = null!;
    /// <summary>Tells when what the stores hold cannot be written to disk.</summary>
    public static SaveMonitor Saving { get; } = new();

    public static void Initialize()
    {
        var root = WorkspacePaths.DefaultRoot;
        Directory.CreateDirectory(root);
        Settings = new SettingsStore(root, monitor: Saving);
        Session = new SessionStore(root, monitor: Saving);
        Recent = new RecentFilesStore(root, monitor: Saving);
        Notes = new NotesStore(root, monitor: Saving);
        SyncTex = new SyncTexBridge();
    }

    private static HttpClient? _http;

    /// <summary>The one HTTP client, created on first use: the app is offline until it checks for updates.</summary>
    public static HttpClient Http => _http ??= CreateHttp();

    private static HttpClient CreateHttp()
    {
        // Each call brings its own deadline or cancellation; a large download must not hit a blanket timeout.
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var version = typeof(Services).Assembly.GetName().Version ?? new Version(0, 1, 0);
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"pdf-x/{version.ToString(3)}");
        return http;
    }

    /// <summary>Writes what is still waiting to be saved. A file that is locked just now is tried again for <paramref name="retryFor"/>.</summary>
    public static Task FlushAsync(TimeSpan retryFor) => Task.WhenAll(
        Settings.FlushAsync(retryFor), Session.FlushAsync(retryFor), Recent.FlushAsync(retryFor), Notes.FlushAsync(retryFor));
}
