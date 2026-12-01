using System.Globalization;

namespace PdfX;

/// <summary>
/// UI text in English and Simplified Chinese. The language is chosen once, before any XAML
/// loads: the user's setting, or the Windows display language. Text stays in plain static
/// properties so XAML can <c>{x:Bind}</c> to it at compile time (no resource lookups, AOT-safe);
/// that is also why a language change needs a restart.
/// </summary>
public static class Strings
{
    private static bool IsChinese = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    /// <summary>Culture for dates and numbers shown in the interface.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.CurrentCulture;

    /// <summary>The language actually in use, after resolving "match Windows".</summary>
    public static AppLanguage Effective => IsChinese ? AppLanguage.ChineseSimplified : AppLanguage.English;

    // Assigned at the top of Use(), before the thread culture is overridden. A field initializer
    // is not enough: static initializers run lazily, which under Native AOT is after the override.
    private static AppLanguage SystemLanguage = FromCulture(CultureInfo.CurrentUICulture);

    private static AppLanguage FromCulture(CultureInfo culture) =>
        culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? AppLanguage.ChineseSimplified : AppLanguage.English;

    /// <summary>What a setting would display: itself, or the Windows display language for "match Windows".</summary>
    public static AppLanguage Resolve(AppLanguage setting) => setting == AppLanguage.System ? SystemLanguage : setting;

    /// <summary>Selects the interface language. Call before the first window is created.</summary>
    public static void Use(AppLanguage language)
    {
        SystemLanguage = FromCulture(CultureInfo.CurrentUICulture);

        string? tag = language switch
        {
            AppLanguage.English => "en-US",
            AppLanguage.ChineseSimplified => "zh-CN",
            _ => null,
        };

        if (tag is not null)
        {
            var ui = CultureInfo.GetCultureInfo(tag);
            CultureInfo.DefaultThreadCurrentUICulture = ui;
            CultureInfo.CurrentUICulture = ui;
        }
        try
        {
            // WinUI's own text (context menus, dialogs, tooltips of system controls) follows this.
            // An empty value hands the choice back to Windows.
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = tag ?? "";
        }
        catch (Exception)
        {
            // Older runtimes: our text still switches, the framework's stays in the system language.
        }

        IsChinese = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

        // Keep the user's regional formats when they belong to the interface language;
        // otherwise an English interface would show weekdays in Chinese, or the reverse.
        var regional = CultureInfo.CurrentCulture;
        bool regionalIsChinese = regional.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        Culture = regionalIsChinese == IsChinese ? regional : CultureInfo.GetCultureInfo(IsChinese ? "zh-CN" : "en-US");
    }

    public static string Zh(string en, string zh) => IsChinese ? zh : en;
    private static string T(string en, string zh) => Zh(en, zh);

    public static string AppName => "pdf-x";

    // Title bar
    public static string ToggleSidebar => T("Sidebar", "边栏");
    public static string NewTab => T("Open file", "打开文件");
    public static string CloseTab => T("Close tab", "关闭标签页");
    public static string Find => T("Find", "查找");
    public static string ZoomIn => T("Zoom in", "放大");
    public static string ZoomOut => T("Zoom out", "缩小");
    public static string ZoomMenu => T("Zoom", "缩放");
    public static string More => T("More", "更多");

    // Menu
    public static string Open => T("Open…", "打开…");
    public static string OpenRecent => T("Open recent", "最近打开");
    public static string ClearRecent => T("Clear list", "清除列表");
    public static string CommandPalette => T("Command palette", "命令面板");
    public static string SplitView => T("Split view", "分屏阅读");
    public static string SplitRight => T("Side by side", "左右分屏");
    public static string SplitDown => T("Stacked", "上下分屏");
    public static string SplitOff => T("Single", "单栏");
    public static string PageLayout => T("Page layout", "页面布局");
    public static string LayoutSingle => T("Single page", "单页");
    public static string LayoutTwoPage => T("Two pages", "双页");
    public static string LayoutBook => T("Two pages, cover alone", "双页（封面单独）");
    public static string ReadingRuler => T("Reading ruler", "阅读标尺");
    public static string Paper => T("Paper", "纸张");
    public static string PaperOriginal => T("Original", "原色");
    public static string PaperSepia => T("Sepia", "暖纸");
    public static string PaperNight => T("Night", "夜间");
    public static string Theme => T("Appearance", "外观");
    public static string ThemeSystem => T("Match Windows", "跟随系统");
    public static string ThemeLight => T("Light", "浅色");
    public static string ThemeDark => T("Dark", "深色");
    public static string VimKeys => T("Vim keys", "Vim 键位");
    public static string HoverPreviews => T("Preview references on hover", "悬停预览引用");
    public static string ExportNotes => T("Export highlights as Markdown…", "导出高亮为 Markdown…");
    public static string KeyboardShortcuts => T("Keyboard shortcuts", "键盘快捷键");
    public static string FullScreen => T("Full screen", "全屏");
    public static string About => T("About pdf-x", "关于 pdf-x");
    public static string ShowInExplorer => T("Show in File Explorer", "在文件资源管理器中显示");
    public static string CopyPath => T("Copy path", "复制路径");
    public static string CloseOtherTabs => T("Close other tabs", "关闭其他标签页");

    // Zoom
    public static string FitWidth => T("Fit width", "适合宽度");
    public static string FitPage => T("Fit page", "适合页面");
    public static string ActualSize => T("Actual size", "实际大小");

    // Sidebar
    public static string Thumbnails => T("Thumbnails", "缩略图");
    public static string Outline => T("Contents", "目录");
    public static string Highlights => T("Highlights", "高亮");
    public static string NoOutline => T("This document has no table of contents.", "此文档没有目录。");
    public static string NoHighlights => T("Select text, then press Ctrl+H to highlight it.", "选中文字后按 Ctrl+H 即可高亮。");
    public static string NoResults => T("No results", "无结果");
    public static string Searching => T("Searching…", "正在搜索…");
    public static string Page => T("Page", "第");
    public static string PageSuffix => T("", " 页");

    // Find
    public static string FindPlaceholder => T("Find in document", "在文档中查找");
    public static string MatchCase => T("Match case", "区分大小写");
    public static string UseRegex => T("Regular expression", "正则表达式");
    public static string Previous => T("Previous", "上一个");
    public static string Next => T("Next", "下一个");
    public static string Close => T("Close", "关闭");

    // Selection / highlights
    public static string Copy => T("Copy", "复制");
    public static string Highlight => T("Highlight", "高亮");
    public static string AddNote => T("Add note", "添加批注");
    public static string EditNote => T("Edit note", "编辑批注");
    public static string NotePlaceholder => T("Note — $LaTeX$ is kept as written", "批注，$LaTeX$ 原样保留");
    public static string Delete => T("Delete", "删除");
    public static string Save => T("Save", "保存");
    public static string Cancel => T("Cancel", "取消");
    public static string SearchSelection => T("Find in document", "在文档中查找");
    public static string SelectAll => T("Select all", "全选");

    // Portal
    public static string Pin => T("Keep open", "固定");
    public static string Unpin => T("Unpin", "取消固定");
    public static string JumpThere => T("Go to page", "跳转到该页");

    // Welcome
    public static string Tagline => T("A fast, quiet PDF reader for Windows.", "安静、迅速的 Windows PDF 阅读器。");
    public static string DropHint => T("or drop a PDF anywhere in this window", "或把 PDF 拖到窗口任意位置");
    public static string Recent => T("Recent", "最近");
    public static string ContinueReading => T("Continue reading", "继续阅读");
    public static string ChooseFile => T("Open file…", "打开文件…");
    public static string RemoveFromRecent => T("Remove from list", "从列表中移除");
    public static string HintOpen => T("Open a file", "打开文件");
    public static string HintPalette => T("Search commands and documents", "搜索命令与文档");
    public static string HintShortcuts => T("See every shortcut", "查看全部快捷键");
    public static string Today => T("Today", "今天");
    public static string Yesterday => T("Yesterday", "昨天");
    public static string PageProgress(int page, int count) => count <= 0
        ? PageNumber(page)
        : IsChinese ? $"第 {page} / {count} 页" : $"Page {page} of {count}";
    public static string DropToOpen => T("Drop to open", "松开以打开");

    // Language
    public static string Language => T("Language", "语言");
    public static string LanguageSystem => T("Match Windows", "跟随系统");
    public static string LanguageEnglish => "English";
    public static string LanguageChinese => "简体中文";
    public static string RestartTitle => T("Restart to change language", "重新启动以切换语言");
    public static string RestartBody => T(
        "pdf-x will reopen your documents where you left off.",
        "pdf-x 会重新打开当前文档，并回到你正在阅读的位置。");
    public static string RestartBodyPlain => T(
        "The new language is used the next time pdf-x starts.",
        "新的语言会在 pdf-x 下次启动时生效。");
    public static string RestartNow => T("Restart now", "立即重启");
    public static string Later => T("Later", "稍后");

    // Palette
    public static string PalettePlaceholder => T("Search commands, files, contents, or type a page number", "搜索命令、文件、目录，或输入页码");
    public static string GroupCommands => T("Commands", "命令");
    public static string GroupTabs => T("Open documents", "已打开");
    public static string GroupRecent => T("Recent", "最近");
    public static string GroupOutline => T("Contents", "目录");
    public static string GoToPageFormat => T("Go to page {0}", "跳转到第 {0} 页");
    public static string FindInDocumentFormat => T("Find “{0}” in document", "在文档中查找“{0}”");

    // Dialogs / messages
    public static string PasswordTitle => T("This PDF is protected", "此 PDF 受密码保护");
    public static string PasswordWrong => T("That password didn’t work. Try again.", "密码不正确，请重试。");
    public static string Password => T("Password", "密码");
    public static string Unlock => T("Unlock", "解锁");
    public static string OpenFailedFormat => T("Couldn’t open {0}", "无法打开 {0}");
    public static string FileMissingFormat => T("{0} is no longer at its old location.", "{0} 已不在原来的位置。");
    public static string CopiedPath => T("Path copied", "已复制路径");
    public static string MarkSetFormat => T("Mark {0} set", "已设置标记 {0}");
    public static string MarkMissingFormat => T("No mark {0}", "没有标记 {0}");
    public static string NothingSelected => T("Select some text first", "请先选中文字");
    public static string NoLinksVisible => T("No links on screen", "当前画面没有链接");
    public static string ExportedFormat => T("Exported to {0}", "已导出到 {0}");
    public static string NoHighlightsToExport => T("There are no highlights to export yet", "还没有可导出的高亮");
    public static string SyncTexMissing => T("SyncTeX isn’t available for this document", "此文档没有可用的 SyncTeX 数据");
    public static string SyncTexNoMatch => T("No source line matches this spot", "这个位置没有对应的源码行");
    public static string Ok => T("OK", "好");
    public static string AboutBody => T(
        "A fast, native PDF reader for Windows.\nBuilt with WinUI 3, Win2D and PDFium.",
        "为 Windows 打造的原生高速 PDF 阅读器。\n基于 WinUI 3、Win2D 与 PDFium 构建。");
    public static string VersionFormat => T("Version {0}", "版本 {0}");

    // Updates
    public static string UpdateChip => T("Update", "更新");
    public static string UpdateChipTip => T("A new version of pdf-x is available", "pdf-x 有新版本");
    public static string CheckForUpdates => T("Check for updates…", "检查更新…");
    public static string AutoCheckUpdates => T("Check for updates automatically", "自动检查更新");
    public static string CheckingForUpdates => T("Checking for updates…", "正在检查更新…");
    public static string UpToDateFormat => T("pdf-x {0} is the latest version", "pdf-x {0} 已是最新版本");
    public static string UpdateCheckFailed => T("Couldn’t check for updates", "无法检查更新");
    public static string UpdateAvailableFormat => T("pdf-x {0} is available", "pdf-x {0} 已发布");
    public static string UpdateCurrentFormat => T("You have version {0}.", "当前版本为 {0}。");
    public static string ReleaseNotes => T("View on GitHub", "在 GitHub 上查看");
    public static string InstallAndRestart => T("Install and restart", "安装并重启");
    public static string OpenDownloadPage => T("Open download page", "打开下载页面");
    public static string UpdateNoPackage => T(
        "This release has no download that pdf-x can verify, so it has to be installed by hand.",
        "此版本没有 pdf-x 可以校验的下载文件，需要手动安装。");
    public static string UpdateNotWritable => T(
        "pdf-x can’t write to the folder it runs from, so this update has to be installed by hand.",
        "pdf-x 无法写入自己所在的文件夹，需要手动安装此更新。");
    public static string UpdatingToFormat => T("Updating to pdf-x {0}", "正在更新到 pdf-x {0}");
    public static string DownloadingFormat => T("Downloading… {0}%", "正在下载… {0}%");
    public static string Installing => T("Installing…", "正在安装…");
    public static string UpdateFailedTitle => T("The update couldn’t be installed", "更新未能安装");
    public static string UpdateFailedBody => T(
        "pdf-x is unchanged. You can download the new version from its release page instead.",
        "pdf-x 没有任何改动。你可以改从发布页面下载新版本。");
    public static string UpdatedToFormat => T("Updated to pdf-x {0}", "已更新到 pdf-x {0}");

    // Commands that only appear in the palette and the shortcut sheet
    public static string GoToPage => T("Go to page…", "跳转到页码…");
    public static string Back => T("Back", "返回");
    public static string Forward => T("Forward", "前进");
    public static string NextDocument => T("Next document", "下一个文档");
    public static string InverseSearch => T("Jump to LaTeX source (SyncTeX)", "跳转到 LaTeX 源码（SyncTeX）");
    public static string DoubleClick => T("Ctrl+Double-click", "Ctrl+双击");

    // Inks
    public static string InkYellow => T("Yellow", "黄色");
    public static string InkGreen => T("Green", "绿色");
    public static string InkBlue => T("Blue", "蓝色");
    public static string InkPink => T("Pink", "粉色");
    public static string InkPurple => T("Purple", "紫色");

    /// <summary>The Vim key layer, for the shortcut sheet.</summary>
    public static (string Keys, string Description)[] VimCheatSheet =>
    [
        ("j / k", T("Scroll down / up (5j scrolls five steps); moves the ruler when it is on", "向下 / 向上滚动（5j 滚动五步）；标尺开启时移动标尺")),
        ("d / u", T("Half a page down / up", "向下 / 向上半页")),
        ("J / K", T("Next / previous page", "下一页 / 上一页")),
        ("gg / G", T("First / last page", "第一页 / 最后一页")),
        ("12G", T("Go to page 12", "跳转到第 12 页")),
        ("+ / -", T("Zoom in / out", "放大 / 缩小")),
        ("a / s", T("Fit page / fit width", "适合页面 / 适合宽度")),
        ("/", T("Find", "查找")),
        ("n / N", T("Next / previous match", "下一个 / 上一个匹配")),
        ("f", T("Link hints: follow a link", "链接提示：跳转")),
        ("F", T("Link hints: preview a reference", "链接提示：预览引用")),
        (T("m + letter", "m + 字母"), T("Set a mark (A–Z are remembered across documents)", "设置标记（A–Z 跨文档保留）")),
        (T("' + letter", "' + 字母"), T("Jump to a mark", "跳转到标记")),
        ("r", T("Reading ruler", "阅读标尺")),
        ("t / o", T("Sidebar / contents", "边栏 / 目录")),
        ("i / y", T("Highlight / copy the selection", "高亮 / 复制选中文字")),
        ("gt / gT", T("Next / previous tab", "下一个 / 上一个标签页")),
        (":", T("Command palette", "命令面板")),
        ("Esc", T("Cancel pending keys, close hints and previews", "取消未完成的按键，关闭提示与预览")),
    ];

    public static string PageOf(int page, int count) => $"{page} / {count}";
    /// <summary>"4 / 107", or "4–5 / 107" when a spread shows two pages.</summary>
    public static string PageOf(int page, int count, int lastPage) =>
        lastPage > page ? $"{page}–{lastPage} / {count}" : PageOf(page, count);
    public static string PageNumber(int page) => IsChinese ? $"第 {page} 页" : $"Page {page}";
    public static string ResultCount(int count, bool capped) =>
        IsChinese ? $"{count}{(capped ? "+" : "")} 个结果" : count == 1 ? "1 result" : $"{count}{(capped ? "+" : "")} results";
    public static string MatchPosition(int index, int count) => count == 0 ? "" : $"{index} / {count}";
}
