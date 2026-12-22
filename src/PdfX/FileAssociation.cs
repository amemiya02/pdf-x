using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PdfX;

/// <summary>
/// Puts pdf-x on the list Windows offers for PDF files. Only the user can pick the default app, in
/// Windows Settings; an app can do no more than appear there. Everything is written for the current
/// user, only when they ask for it, and removed the same way.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class FileAssociation
{
    private const string AppName = "pdf-x";
    private const string ProgId = "pdf-x.Document";
    private const string Classes = @"Software\Classes\";
    private const string Vendor = @"Software\pdf-x";
    private const string Capabilities = Vendor + @"\Capabilities";
    private const string RegisteredApps = @"Software\RegisteredApplications";
    private const string OpenWith = Classes + @".pdf\OpenWithProgids";

    public static bool IsRegistered
    {
        get
        {
            try
            {
                using var apps = Registry.CurrentUser.OpenSubKey(RegisteredApps);
                return apps?.GetValue(AppName) is not null;
            }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Throws when the registry refuses, for example under a policy.</summary>
    public static void Register()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("The app's own path is unknown.");
        using (var type = Registry.CurrentUser.CreateSubKey(Classes + ProgId))
        {
            type.SetValue(null, Strings.Zh("PDF Document", "PDF 文档"));
            using var icon = type.CreateSubKey("DefaultIcon");
            icon.SetValue(null, $"\"{exe}\",0");
            using var command = type.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{exe}\" \"%1\"");
        }
        using (var about = Registry.CurrentUser.CreateSubKey(Capabilities))
        {
            about.SetValue("ApplicationName", AppName);
            about.SetValue("ApplicationDescription", Strings.Tagline);
            about.SetValue("ApplicationIcon", $"\"{exe}\",0");
            using var types = about.CreateSubKey("FileAssociations");
            types.SetValue(".pdf", ProgId);
        }
        using (var openWith = Registry.CurrentUser.CreateSubKey(OpenWith)) openWith.SetValue(ProgId, "");
        using (var apps = Registry.CurrentUser.CreateSubKey(RegisteredApps)) apps.SetValue(AppName, Capabilities);
        TellExplorer();
    }

    public static void Unregister()
    {
        using (var apps = Registry.CurrentUser.OpenSubKey(RegisteredApps, writable: true)) apps?.DeleteValue(AppName, throwOnMissingValue: false);
        using (var openWith = Registry.CurrentUser.OpenSubKey(OpenWith, writable: true)) openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        Registry.CurrentUser.DeleteSubKeyTree(Vendor, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(Classes + ProgId, throwOnMissingSubKey: false);
        TellExplorer();
    }

    /// <summary>pdf-x's own page under Default apps, or the whole list on Windows 10, which ignores the argument.</summary>
    public static Uri SettingsPage { get; } = new($"ms-settings:defaultapps?registeredAppUser={AppName}");

    private static void TellExplorer() => SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, 0, 0);

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0;

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
