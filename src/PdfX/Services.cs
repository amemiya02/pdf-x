
namespace PdfX;

/// <summary>Process-wide stores. Created once before the first window.</summary>
internal static class Services
{
    public static SettingsStore Settings { get; private set; } = null!;
    public static SessionStore Session { get; private set; } = null!;
    public static RecentFilesStore Recent { get; private set; } = null!;
    public static NotesStore Notes { get; private set; } = null!;
    public static SyncTexBridge SyncTex { get; private set; } = null!;

    public static void Initialize()
    {
        var root = WorkspacePaths.DefaultRoot;
        Directory.CreateDirectory(root);
        Settings = new SettingsStore(root);
        Session = new SessionStore(root);
        Recent = new RecentFilesStore(root);
        Notes = new NotesStore(root);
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

    public static Task FlushAsync() => Task.WhenAll(
        Settings.FlushAsync(), Session.FlushAsync(), Recent.FlushAsync(), Notes.FlushAsync());
}
