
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

    public static Task FlushAsync() => Task.WhenAll(
        Settings.FlushAsync(), Session.FlushAsync(), Recent.FlushAsync(), Notes.FlushAsync());
}
