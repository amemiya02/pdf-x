using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Settings;

/// <summary>Application chrome theme.</summary>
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
public enum PaperTone
{
    /// <summary>Unmodified page colours.</summary>
    Original,
    /// <summary>Warm paper.</summary>
    Sepia,
    /// <summary>Smart dark inversion.</summary>
    Night,
}

/// <summary>How pages are arranged on screen.</summary>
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

/// <summary>Zoom applied to newly opened documents without a remembered position.</summary>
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

    /// <summary>When true, pages switch to <see cref="PaperTone.Night"/> whenever the effective theme is dark.</summary>
    public bool NightPaperFollowsDarkTheme { get; set; }

    /// <summary>Enables the Vim key layer (see <c>VimKeyMachine</c>).</summary>
    public bool VimKeys { get; set; } = true;

    /// <summary>Whether the sidebar is visible.</summary>
    public bool SidebarOpen { get; set; } = true;

    /// <summary>Sidebar width in DIPs, clamped to [180, 480].</summary>
    public double SidebarWidth { get; set; } = 240;

    /// <summary>Selected sidebar panel.</summary>
    public SidebarPanel SidebarPanel { get; set; } = SidebarPanel.Thumbnails;

    /// <summary>Reading ruler enabled.</summary>
    public bool RulerEnabled { get; set; }

    /// <summary>Restore open tabs on startup.</summary>
    public bool RestoreSession { get; set; } = true;

    /// <summary>Animated scrolling.</summary>
    public bool SmoothScrolling { get; set; } = true;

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

    /// <summary>Zoom for newly opened documents.</summary>
    public DefaultZoomMode DefaultZoom { get; set; } = DefaultZoomMode.FitWidth;

    /// <summary>Size of printed pages, as last chosen.</summary>
    public PrintSize PrintSize { get; set; } = PrintSize.ShrinkToFit;

    /// <summary>Reload an open document when its file changes on disk.</summary>
    public bool ReloadChangedFiles { get; set; } = true;

    /// <summary>Returns a member-wise copy.</summary>
    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    /// <summary>Clamps out-of-range values and repairs invalid ones in place.</summary>
    public void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;
        SidebarWidth = double.IsFinite(SidebarWidth) ? Math.Clamp(SidebarWidth, MinSidebarWidth, MaxSidebarWidth) : 240;
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (!Enum.IsDefined(Language)) Language = AppLanguage.System;
        if (!Enum.IsDefined(PageSpread)) PageSpread = PageSpreadMode.Single;
        if (!Enum.IsDefined(PageAppearance)) PageAppearance = PaperTone.Original;
        if (!Enum.IsDefined(SidebarPanel)) SidebarPanel = SidebarPanel.Thumbnails;
        if (!Enum.IsDefined(DefaultZoom)) DefaultZoom = DefaultZoomMode.FitWidth;
        if (!Enum.IsDefined(PrintSize)) PrintSize = PrintSize.ShrinkToFit;
        if (string.IsNullOrWhiteSpace(EditorCommand)) EditorCommand = DefaultEditorCommand;
    }
}
