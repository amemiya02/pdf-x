using System.Text.Json.Serialization;
using PdfX.Workspace.Serialization;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Settings;

/// <summary>Application chrome theme.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<AppTheme>))]
public enum AppTheme
{
    /// <summary>Follow the Windows app mode.</summary>
    System,
    /// <summary>Always light.</summary>
    Light,
    /// <summary>Always dark.</summary>
    Dark,
}

/// <summary>Interface language.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<AppLanguage>))]
public enum AppLanguage
{
    /// <summary>Follow the Windows display language.</summary>
    System,
    /// <summary>English.</summary>
    English,
    /// <summary>Simplified Chinese.</summary>
    ChineseSimplified,
}

/// <summary>How PDF pages are tinted.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<PaperTone>))]
public enum PaperTone
{
    /// <summary>Unmodified page colours.</summary>
    Original,
    /// <summary>Warm paper.</summary>
    Sepia,
    /// <summary>Smart dark inversion.</summary>
    Night,
    /// <summary>Night while the app is dark, unmodified otherwise.</summary>
    Automatic,
}

/// <summary>How pages are arranged on screen.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<PageSpreadMode>))]
public enum PageSpreadMode
{
    /// <summary>One page per row.</summary>
    Single,
    /// <summary>Two facing pages per row: 1–2, 3–4, …</summary>
    TwoPage,
    /// <summary>Two facing pages, the first page on its own: 1, 2–3, 4–5, …</summary>
    Book,
}

/// <summary>Panel shown in the sidebar.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<SidebarPanel>))]
public enum SidebarPanel
{
    /// <summary>Page thumbnails.</summary>
    Thumbnails,
    /// <summary>Document outline / bookmarks.</summary>
    Outline,
    /// <summary>Highlights and notes.</summary>
    Highlights,
    /// <summary>Search results.</summary>
    Search,
}

/// <summary>How a document without a remembered position is fitted into the window.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<DefaultZoomMode>))]
public enum DefaultZoomMode
{
    /// <summary>Fit the page width to the viewport.</summary>
    FitWidth,
    /// <summary>Fit the whole page in the viewport.</summary>
    FitPage,
    /// <summary>100 %.</summary>
    ActualSize,
}

/// <summary>How a page is sized on the paper when printing.</summary>
[JsonConverter(typeof(ForgivingEnumConverter<PrintSize>))]
public enum PrintSize
{
    /// <summary>Actual size, but larger pages are shrunk to the printable area.</summary>
    ShrinkToFit,
    /// <summary>Shrunk or enlarged to fill the printable area.</summary>
    Fit,
    /// <summary>100 %, even if the edges are cut off.</summary>
    ActualSize,
}

/// <summary>
/// User preferences. Instances returned by <see cref="SettingsStore.Current"/> are snapshots:
/// treat them as read-only and change settings through <see cref="SettingsStore.Update"/>.
/// </summary>
public sealed class AppSettings : IVersionedDocument
{
    /// <summary>Current file format version.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Minimum sidebar width in DIPs.</summary>
    public const double MinSidebarWidth = 180;
    /// <summary>Maximum sidebar width in DIPs.</summary>
    public const double MaxSidebarWidth = 480;

    /// <inheritdoc />
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Chrome theme.</summary>
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>Interface language. Read once at startup; a change applies after a restart.</summary>
    public AppLanguage Language { get; set; } = AppLanguage.System;

    /// <summary>Page tint.</summary>
    public PaperTone PageAppearance { get; set; } = PaperTone.Original;

    /// <summary>One page per row, or facing pages.</summary>
    public PageSpreadMode PageSpread { get; set; } = PageSpreadMode.Single;

    /// <summary>Only read: how version 0.1.3 and older wrote <see cref="PaperTone.Automatic"/>. Never written.</summary>
    public bool? NightPaperFollowsDarkTheme { get; set; }

    /// <summary>Enables the Vim key layer (see <c>VimKeyMachine</c>).</summary>
    public bool VimKeys { get; set; } = true;

    /// <summary>Whether the sidebar is visible.</summary>
    public bool SidebarOpen { get; set; } = true;

    /// <summary>Sidebar width in DIPs, clamped to [180, 480].</summary>
    public double SidebarWidth { get; set; } = 240;

    /// <summary>Selected sidebar panel. Never <see cref="SidebarPanel.Search"/>, which is only there while something is searched for.</summary>
    public SidebarPanel SidebarPanel { get; set; } = SidebarPanel.Thumbnails;

    /// <summary>Reading ruler enabled.</summary>
    public bool RulerEnabled { get; set; }

    /// <summary>Restore open tabs on startup.</summary>
    public bool RestoreSession { get; set; } = true;

    /// <summary>
    /// SyncTeX inverse-search editor template. <c>%f</c> = source file, <c>%l</c> = line, <c>%c</c> = column,
    /// <c>%%</c> = literal percent. Parsed without a shell (see <c>SyncTexBridge.LaunchEditor</c>).
    /// </summary>
    public string EditorCommand { get; set; } = DefaultEditorCommand;

    /// <summary>Default for <see cref="EditorCommand"/> (VS Code).</summary>
    public const string DefaultEditorCommand = "code -g \"%f\":%l:%c";

    /// <summary>Show link/reference previews on hover.</summary>
    public bool HoverPreviews { get; set; } = true;

    /// <summary>Look for a newer release on GitHub about once a day.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>When the releases feed was last read successfully (UTC).</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>The newest released version seen by the last check, e.g. "0.2.0".</summary>
    public string? KnownLatestVersion { get; set; }

    /// <summary>The version that last ran with this data, used to notice that an update was installed.</summary>
    public string? LastRunVersion { get; set; }

    /// <summary>How new documents are fitted: the way the reader last chose for any.</summary>
    public DefaultZoomMode DefaultZoom { get; set; } = DefaultZoomMode.FitWidth;

    /// <summary>Size of printed pages, as last chosen.</summary>
    public PrintSize PrintSize { get; set; } = PrintSize.ShrinkToFit;

    /// <summary>Returns a member-wise copy.</summary>
    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    /// <summary>Clamps out-of-range values and repairs invalid ones in place.</summary>
    public void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;
        if (NightPaperFollowsDarkTheme == true && PageAppearance == PaperTone.Original) PageAppearance = PaperTone.Automatic;
        NightPaperFollowsDarkTheme = null;
        SidebarWidth = double.IsFinite(SidebarWidth) ? Math.Clamp(SidebarWidth, MinSidebarWidth, MaxSidebarWidth) : 240;
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (!Enum.IsDefined(Language)) Language = AppLanguage.System;
        if (!Enum.IsDefined(PageSpread)) PageSpread = PageSpreadMode.Single;
        if (!Enum.IsDefined(PageAppearance)) PageAppearance = PaperTone.Original;
        if (!Enum.IsDefined(SidebarPanel) || SidebarPanel == SidebarPanel.Search) SidebarPanel = SidebarPanel.Thumbnails;
        if (!Enum.IsDefined(DefaultZoom)) DefaultZoom = DefaultZoomMode.FitWidth;
        if (!Enum.IsDefined(PrintSize)) PrintSize = PrintSize.ShrinkToFit;
        if (string.IsNullOrWhiteSpace(EditorCommand)) EditorCommand = DefaultEditorCommand;
    }
}
