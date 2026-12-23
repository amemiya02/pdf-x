using System.Globalization;
using PdfX.Viewer;

namespace PdfX;

/// <summary>
/// UI text in English and Simplified Chinese. The language is chosen once, before any XAML
/// loads: the user's setting, or the Windows display language. Text stays in plain static
/// properties so XAML can <c>{x:Bind}</c> to it at compile time (no resource lookups, AOT-safe);
/// that is also why a language change needs a restart.
/// </summary>
public static class Strings
{
    internal static bool IsChinese = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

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

    [ThreadStatic] private static bool _inOther;

    /// <summary>Reads something in the interface language that is not in use.</summary>
    public static TResult InOther<TResult>(Func<TResult> read)
    {
        _inOther = true;
        try { return read(); }
        finally { _inOther = false; }
    }

    public static string Zh(string en, string zh) => IsChinese != _inOther ? zh : en;
    private static string T(string en, string zh) => Zh(en, zh);

    public static string AppName => "pdf-x";

    // Title bar
    public static string ToggleSidebar => T("Sidebar", "边栏");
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
    public static string CommandPalette => T("Search commands and documents", "搜索命令与文档");
    public static string SplitView => T("Split view", "分屏阅读");
    public static string SplitRight => T("Side by side", "左右分屏");
    public static string SplitDown => T("Stacked", "上下分屏");
    public static string PageLayout => T("Page layout", "页面布局");
    public static string LayoutSingle => T("Single page", "单页");
    public static string LayoutTwoPage => T("Two pages", "双页");
    public static string LayoutBook => T("Two pages, cover alone", "双页（封面单独）");
    public static string ReadingRuler => T("Reading ruler", "阅读标尺");
    public static string Paper => T("Paper", "纸张");
    public static string PaperOriginal => T("Original", "原色");
    public static string PaperSepia => T("Sepia", "暖纸");
    public static string PaperNight => T("Night", "夜间");
    public static string PaperAutomatic => T("Night when the app is dark", "深色外观时使用夜间纸张");
    public static string Theme => T("Theme", "主题");
    public static string ThemeSystem => T("Match Windows", "跟随系统");
    public static string ThemeLight => T("Light", "浅色");
    public static string ThemeDark => T("Dark", "深色");
    public static string VimKeys => T("Vim keys", "Vim 键位");
    public static string HoverPreviews => T("Preview references on hover", "悬停预览引用");
    public static string ExportNotes => T("Export highlights as Markdown…", "导出高亮为 Markdown…");
    public static string OpenDocuments => T("Open documents", "已打开的文档");
    public static string LeaveFullScreenHint => T("Press F11 or Esc to leave full screen", "按 F11 或 Esc 退出全屏");
    public static string KeyboardShortcuts => T("Keyboard shortcuts", "键盘快捷键");
    public static string FullScreen => T("Full screen", "全屏");
    public static string About => T("About pdf-x", "关于 pdf-x");
    public static string ShowInExplorer => T("Show in File Explorer", "在文件资源管理器中显示");
    public static string CopyPath => T("Copy path", "复制路径");
    public static string CloseOtherTabs => T("Close other tabs", "关闭其他标签页");
    public static string ReopenClosedTab => T("Reopen closed tab", "重新打开关闭的标签页");
    public static string Print => T("Print…", "打印…");
    public static string SaveCopy => T("Save a copy…", "保存副本…");
    public static string Properties => T("Document properties", "文档属性");
    public static string Settings => T("Settings", "设置");
    public static string RotateRight => T("Rotate right", "向右旋转");
    public static string RotateLeft => T("Rotate left", "向左旋转");
    public static string Present => T("Present", "放映");

    // Zoom
    public static string FitWidth => T("Fit width", "适合宽度");
    public static string FitPage => T("Fit page", "适合页面");
    public static string ActualSize => T("Actual size", "实际大小");

    // Sidebar
    public static string Thumbnails => T("Thumbnails", "缩略图");
    public static string Outline => T("Contents", "目录");
    public static string Highlights => T("Highlights", "高亮");
    public static string OutlineUnreadable => T("The table of contents can’t be read right now.", "暂时无法读取目录。");
    public static string NoOutline => T("This document has no table of contents.", "此文档没有目录。");
    public static string NoHighlights => T("Select text and choose a colour, or press Ctrl+H, to highlight it.", "选中文字后选择颜色或按 Ctrl+H，即可高亮。");
    public static string HighlightCount(int count) => IsChinese ? $"{count} 处高亮" : count == 1 ? "1 highlight" : $"{count} highlights";
    public static string NoResults => T("No results", "无结果");
    public static string DetachedHighlight => T("No longer in this version of the document", "此版本的文档中已没有这段文字");
    public static string Searching => T("Searching…", "正在搜索…");
    public static string SearchResults => T("Search results", "搜索结果");
    public static string NoText => T("No text", "没有文字");
    public static string NoTextToSearch => T(
        "There is no text to search in this document. It may be a scan.", "此文档中没有可搜索的文字，可能是扫描件。");
    public static string InvalidPattern => T("Incomplete", "不完整");
    public static string InvalidPatternBody => T("This regular expression is not complete or not valid.", "此正则表达式不完整或无效。");
    public static string SearchFailed => T("Search failed", "搜索失败");
    public static string SearchFailedBody => T("This document can’t be read any more. Is its drive still connected?", "无法继续读取此文档，请检查其所在的驱动器是否仍然连接。");

    // Find
    public static string FindPlaceholder => T("Find in document", "在文档中查找");
    public static string MatchCase => T("Match case", "区分大小写");
    public static string WholeWord => T("Whole words", "全字匹配");
    public static string UseRegex => T("Regular expression", "正则表达式");
    public static string Close => T("Close", "关闭");

    // Selection / highlights
    public static string Copy => T("Copy", "复制");
    public static string CopyAsParagraph => T("Copy without line breaks", "复制为一段（去除换行）");
    public static string Highlight => T("Highlight", "高亮");
    public static string HighlightSelection => T("Highlight the selection", "高亮选中文字");
    public static string AddNote => T("Add note", "添加批注");
    public static string EditNote => T("Edit note", "编辑批注");
    public static string NotePlaceholder => T("Note — $LaTeX$ is kept as written", "批注，$LaTeX$ 原样保留");
    public static string Delete => T("Delete", "删除");
    public static string Undo => T("Undo", "撤销");
    public static string UndoHighlight => T("Undo the last change to highlights", "撤销对高亮的更改");
    public static string RedoHighlight => T("Redo the last change to highlights", "重做对高亮的更改");
    public static string HighlightDeleted => T("Highlight deleted", "已删除高亮");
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
    public static string RemoveFromRecent => T("Remove from list", "从列表中移除");
    public static string Yesterday => T("Yesterday", "昨天");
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

    // Files that change on disk
    public static string ReloadedFormat => T("{0} changed and was reloaded", "{0} 已更改，并已重新加载");
    public static string ReloadedDetachedFormat(int count) => IsChinese
        ? $"文档已重新加载，有 {count} 处高亮的原文已不存在"
        : count == 1 ? "Reloaded. One highlighted passage is no longer in the document"
                     : $"Reloaded. {count} highlighted passages are no longer in the document";

    // Forms
    public static string OfForm(PdfX.Viewer.FormNotice notice) => notice switch
    {
        PdfX.Viewer.FormNotice.XfaCannotBeFilledIn => T("This is an XFA form. pdf-x can show it, but not fill it in.", "这是 XFA 表单，pdf-x 可以显示，但无法填写。"),
        PdfX.Viewer.FormNotice.SignedCannotBeFilledIn => T("This form is signed. Filling it in would break the signature.", "此表单已签名，填写会使签名失效。"),
        PdfX.Viewer.FormNotice.RestrictedCannotBeFilledIn => T("The author of this document does not allow filling in the form", "此文档的作者不允许填写表单"),
        _ => T("This form works out some fields with scripts, which pdf-x does not run. Please fill them in yourself.", "此表单的部分内容由脚本计算，pdf-x 不会运行脚本，请自行填写。"),
    };
    public static string UnsavedEntriesTitle => T("Save what you filled in?", "是否保存填写的内容？");
    public static string UnsavedEntriesFormat => T(
        "Your entries in “{0}” will be lost unless you save a copy. The original file is not changed.",
        "如果不保存副本，在“{0}”中填写的内容将会丢失。原文件不会被更改。");
    public static string DontSave => T("Don’t save", "不保存");
    public static string ReloadEntriesTitle => T("The file has changed", "文件已更改");
    public static string ReloadEntriesFormat => T(
        "Another program has changed “{0}”. Reloading it discards what you filled in.",
        "“{0}”已被其他程序更改。重新加载会丢弃你填写的内容。");
    public static string Reload => T("Reload", "重新加载");
    public static string KeepEntries => T("Keep what I filled in", "保留填写的内容");

    // Print
    public static string PrintTitleFormat => T("Print {0}", "打印 {0}");
    public static string PrintAction => T("Print", "打印");
    public static string Printer => T("Printer", "打印机");
    public static string PrinterPreferences => T("Printer preferences…", "打印机首选项…");
    public static string Copies => T("Copies", "份数");
    public static string PagesToPrint => T("Pages", "页面");
    public static string PagesAll => T("All", "全部");
    /// <param name="label">What the document calls the page, which may be another number.</param>
    public static string PagesCurrent(int number, string label) => label == number.ToString()
        ? string.Format(T("This page ({0})", "当前页（{0}）"), number)
        : string.Format(T("This page ({0} of the file, printed as “{1}”)", "当前页（文件第 {0} 页，标为“{1}”）"), number, label);
    public static string PagesRange => T("Choose pages", "指定页面");
    public static string PagesRangeHint => T("For example 1-5, 8, 11-", "例如 1-5, 8, 11-");
    public static string PagesRangeInvalid(int count) => IsChinese ? $"请输入 1 到 {count} 之间的页码" : $"Enter pages between 1 and {count}";
    public static string TwoSided => T("Two-sided", "双面打印");
    public static string TwoSidedOff => T("One side", "单面");
    public static string TwoSidedLong => T("Both sides, flip on long edge", "双面，沿长边翻转");
    public static string TwoSidedShort => T("Both sides, flip on short edge", "双面，沿短边翻转");
    public static string PrintScale => T("Size", "大小");
    public static string PrintScaleShrink => T("Shrink oversized pages", "仅缩小超出纸张的页面");
    public static string PrintScaleFit => T("Fit to paper", "适合纸张");
    public static string PrintScaleActual => T("Actual size", "实际大小");
    public static string NoPrinters => T("No printer is installed", "没有安装打印机");
    public static string PrintNotAllowed => T("The author of this document does not allow printing", "此文档的作者不允许打印");
    public static string PrintingFormat => T("Printing page {0} of {1}", "正在打印第 {0} 页，共 {1} 页");
    public static string PrintedFormat => T("{0} was sent to {1}", "{0} 已发送到 {1}");
    public static string PrintFailed => T("The printer did not accept the document", "打印机未接受此文档");
    public static string StoppedByReload => T("The document was reloaded without your entries. Nothing was saved or printed.", "文档已重新加载，填写的内容未保留。未保存或打印任何内容。");
    public static string PrintCancelled => T("Printing cancelled", "已取消打印");
    public static string PrintedSuffix => T(" - printed", " - 打印");
    public static string PrinterFile => T("Printer file", "打印机文件");

    // Closing while something is being printed or saved
    public static string JobRunning => T("Please wait until the current job is done", "请等待当前任务完成");
    public static string CloseLaterTitle => T("Still working", "任务尚未完成");
    public static string CloseLaterBody => T(
        "A document is being printed or saved. Closing pdf-x now would cut it short.",
        "正在打印或保存文档，现在关闭 pdf-x 会使其中断。");
    public static string CloseLater => T("Close when done", "完成后关闭");
    public static string KeepOpen => T("Keep open", "不关闭");
    public static string FinishingJob => T("pdf-x will close when this is done", "完成后 pdf-x 会自动关闭");

    // Save a copy
    public static string SaveCopyTitle => T("Save a copy", "保存副本");
    public static string IncludeHighlights => T("Include highlights and notes", "包含高亮与批注");
    public static string IncludeHighlightsHint => T(
        "They are written as standard PDF annotations, which other readers can show and edit.",
        "会写成标准的 PDF 注释，其他阅读器也能显示和编辑。");
    public static string ChooseLocation => T("Choose location…", "选择位置…");
    public static string SavingCopy => T("Saving a copy…", "正在保存副本…");
    public static string SavedFormat => T("Saved {0}", "已保存 {0}");
    public static string ShowInFolder => T("Show in folder", "在文件夹中显示");
    public static string NotesSuffix => T(" - notes", " - 批注");
    public static string SaveFailedFormat => T("Couldn’t save {0}", "无法保存 {0}");
    public static string SaveOverOpenFile => T("That PDF is open in pdf-x. Choose another name.", "这个 PDF 正在 pdf-x 中打开，请换一个名称。");
    public static string CopySuffix => T(" - copy", " - 副本");

    // Properties
    public static string PropFile => T("File", "文件");
    public static string PropSize => T("Size", "大小");
    public static string PropTitle => T("Title", "标题");
    public static string PropAuthor => T("Author", "作者");
    public static string PropSubject => T("Subject", "主题");
    public static string PropKeywords => T("Keywords", "关键词");
    public static string PropCreated => T("Created", "创建时间");
    public static string PropModified => T("Modified", "修改时间");
    public static string PropCreator => T("Made with", "创建程序");
    public static string PropProducer => T("PDF producer", "PDF 生成程序");
    public static string PropVersion => T("PDF version", "PDF 版本");
    public static string PropPages => T("Pages", "页数");
    public static string PropPageSize => T("Page size", "页面尺寸");
    public static string PropSecurity => T("Security", "安全性");
    public static string PropSecurityNone => T("None", "无");
    public static string PropSecurityEncrypted => T("Encrypted", "已加密");
    public static string PropSecurityNoPrint => T("Encrypted, printing not allowed", "已加密，不允许打印");
    public static string PropMixedSizes => T("{0}, and other sizes", "{0}，以及其他尺寸");

    // Settings
    public static string SettingsAppearance => T("Appearance", "外观");
    public static string SettingsReading => T("Reading", "阅读");
    public static string SettingsWindows => T("Windows", "Windows");
    public static string SettingRestoreSession => T("Reopen documents when pdf-x starts", "启动时重新打开上次的文档");
    public static string SettingEditor => T("Editor for LaTeX source (SyncTeX)", "LaTeX 源码编辑器（SyncTeX）");
    public static string SettingEditorHint => T("%f is the file, %l the line, %c the column", "%f 为文件，%l 为行，%c 为列");
    public static string SettingDefaultApp => T("Open PDF files with pdf-x", "用 pdf-x 打开 PDF 文件");
    public static string SettingDefaultAppHint => T(
        "Adds pdf-x to the list in Windows Settings, where you choose the default app.",
        "把 pdf-x 加入 Windows 设置中的列表，再由你在那里选择默认应用。");
    public static string SettingDefaultAppChoose => T("Choose in Windows…", "在 Windows 中选择…");
    public static string SettingDefaultAppRemove => T("Remove pdf-x from Windows", "从 Windows 中移除 pdf-x");
    public static string SettingDefaultAppRemoved => T("pdf-x was removed from the list of PDF apps", "已从 PDF 应用列表中移除 pdf-x");
    public static string SettingDefaultAppFailed => T("Windows did not accept the change", "Windows 未接受此更改");

    // Palette
    public static string PalettePlaceholder => T("Search commands, documents and contents", "搜索命令、文档与目录");
    public static string GroupCommands => T("Commands", "命令");
    public static string TypePageFormat => T("Type a page number from 1 to {0}", "输入 1 到 {0} 之间的页码");
    public static string GoToPageFormat => T("Go to page {0}", "跳转到第 {0} 页");
    public static string FindInDocumentFormat => T("Find “{0}” in document", "在文档中查找“{0}”");

    // Dialogs / messages
    public static string PasswordTitle => T("This PDF is protected", "此 PDF 受密码保护");
    public static string PasswordWrong => T("That password didn’t work. Try again.", "密码不正确，请重试。");
    public static string Password => T("Password", "密码");
    public static string Unlock => T("Unlock", "解锁");
    public static string OpenFailedFormat => T("{0} can’t be read. Is its drive still connected?", "无法读取 {0}，请检查其所在的驱动器是否仍然连接。");
    public static string OpenTooLargeFormat => T("{0} can’t be opened. It is larger than 4 GB.", "无法打开 {0}：文件大于 4 GB。");
    public static string OpenProtectionFormat => T("{0} can’t be opened. It is protected in a way pdf-x does not support.", "无法打开 {0}：不支持它的加密方式。");
    public static string OpenDamagedFormat => T("{0} can’t be opened. It is damaged, or not a PDF.", "无法打开 {0}：文件已损坏，或不是 PDF。");
    public static string OpenInUseFormat => T("{0} can’t be opened because another program is using it.", "无法打开 {0}：另一个程序正在使用它。");
    public static string OpenDeniedFormat => T("{0} can’t be opened. You don’t have permission to read it.", "无法打开 {0}：你没有读取它的权限。");
    public static string FileMissingFormat => T("{0} is no longer at its old location.", "{0} 已不在原来的位置。");
    public static string CopiedPath => T("Path copied", "已复制路径");
    public static string MarkSetFormat => T("Mark {0} set", "已设置标记 {0}");
    public static string MarkMissingFormat => T("No mark {0}", "没有标记 {0}");
    public static string NotesNotReady => T("The notes of this document are still being read. Try again in a moment.", "正在读取此文档的批注，请稍后再试。");
    public static string SavingKeepsFailing => T("Your notes and settings can’t be saved at the moment. pdf-x keeps trying.", "暂时无法保存批注和设置，pdf-x 会继续重试。");
    public static string EarlierNotesKeptFormat => T(
        "{0} has changed too much to carry over the notes on its earlier version. They are kept with that version.",
        "{0} 改动过大，无法沿用旧版本上的批注。这些批注仍随旧版本保留。");
    public static string NoteHasNoPlace => T("This highlight no longer exists, so the note can’t be saved. Copy the text if you want to keep it.", "此高亮已不存在，无法保存批注。如需保留，请复制以上文字。");
    public static string OutOfReach => T("The file can’t be read right now. Is its drive still connected?", "暂时无法读取文件，请检查其所在的驱动器是否仍然连接。");
    public static string HighlightGone => T("This highlight no longer exists", "此高亮已不存在");
    public static string CopyFailed => T("Couldn’t copy: another app is using the clipboard", "无法复制：剪贴板正被其他应用占用");
    public static string NothingSelected => T("Select some text first", "请先选中文字");
    public static string NoLinksVisible => T("No links on screen", "当前画面没有链接");
    public static string SyncTexMissing => T("SyncTeX isn’t available for this document", "此文档没有可用的 SyncTeX 数据");
    public static string SyncTexLookupFailed => T("SyncTeX could not look up the place of this source line.", "SyncTeX 无法查找此源代码行对应的位置。");
    public static string SyncTexFailed => T("The editor for LaTeX source could not be started. Check its command in Settings.", "无法启动 LaTeX 源码编辑器，请在设置中检查其命令。");
    public static string SyncTexNoMatch => T("No source line matches this spot", "这个位置没有对应的源码行");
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
    public static string NextField => T("Next form field (with Shift: previous)", "下一个表单域（加 Shift：上一个）");
    public static string PreviousDocument => T("Previous document", "上一个文档");
    public static string NumberedDocument => T("Go to an open document by its number", "按序号切换到已打开的文档");
    public static string NextMatch => T("Next result", "下一个结果");
    public static string PreviousMatch => T("Previous result", "上一个结果");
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
        ("h / l", T("Pan left / right when the page is wider than the window", "页面宽于窗口时向左 / 向右平移")),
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
        (":", CommandPalette),
        ("Esc", T("Cancel pending keys, close hints and previews", "取消未完成的按键，关闭提示与预览")),
    ];

    public static string GoToFilePageFormat => T("Go to page {0} of the file", "跳转到文件的第 {0} 页");
    /// <summary>"iv  ·  4 / 107": the page's printed name, then where it is in the file.</summary>
    public static string LabelledPage(string label, string position) => $"{label}  ·  {position}";
    public static string PageNamed(string label) => IsChinese ? $"第 {label} 页" : $"Page {label}";
    public static string PageOf(int page, int count) => $"{page} / {count}";
    /// <summary>"4 / 107", or "4–5 / 107" when a spread shows two pages.</summary>
    public static string PageOf(int page, int count, int lastPage) =>
        lastPage > page ? $"{page}–{lastPage} / {count}" : PageOf(page, count);

    /// <summary>What screen readers are told about the pages. <paramref name="labelOf"/> gives a page's printed name, by index.</summary>
    public static AccessibilityStrings ForScreenReaders(Func<int, string> labelOf) => new()
    {
        PageName = page => PageNamed(labelOf(page)),
        Position = (first, last, count) =>
        {
            string from = $"{first + 1}", to = $"{last + 1}", name = labelOf(first), lastName = labelOf(last);
            bool named = name != from || lastName != to, two = last > first;
            if (IsChinese)
            {
                string place = two ? $"第 {from} 至 {to} 页，共 {count} 页" : $"第 {from} 页，共 {count} 页";
                return !named ? place : two ? $"第 {name} 至 {lastName} 页（{place}）" : $"第 {name} 页（{place}）";
            }
            string where = two ? $"{from} to {to} of {count}" : $"{from} of {count}";
            string pages = two ? "Pages" : "Page";
            return !named ? $"{pages} {where}" : two ? $"{pages} {name} to {lastName}, {where}" : $"{pages} {name}, {where}";
        },
        PageWithoutText = T("This page has no text to read aloud. It may be a scanned image.", "此页没有可朗读的文字，可能是扫描图像。"),
        LinkTo = target => IsChinese ? $"链接到{(target.StartsWith('第') ? "" : " ")}{target}" : $"Link to {target}",
        Highlight = (text, note) =>
            IsChinese ? $"高亮：{text}{(note.Length > 0 ? $"；批注：{note}" : "")}"
            : $"Highlight: {text}{(note.Length > 0 ? $"; note: {note}" : "")}",
    };
    public static string UnreadPages(int count) =>
        IsChinese ? $"有 {count} 页无法读取" : count == 1 ? "1 page can’t be read" : $"{count} pages can’t be read";
    public static string ResultCount(int count, bool capped) =>
        IsChinese ? $"{count}{(capped ? "+" : "")} 个结果" : count == 1 ? "1 result" : $"{count}{(capped ? "+" : "")} results";
    public static string MatchPosition(int index, int count) => count == 0 ? "" : $"{index} / {count}";
}
