using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfX.Core;
using PdfX.ViewModels;
using PdfX.Viewer;
using Windows.ApplicationModel.DataTransfer;

namespace PdfX;

// Commands: one catalogue feeds the palette, the "more" menu and the shortcut sheet.
public sealed partial class MainWindow
{
    private sealed record AppCommand(string Id, string Title, string Glyph, string Shortcut, string[] Keywords,
        Action Run, bool NeedsDocument = true);

    private AppCommand[]? _commands;

    private AppCommand[] Commands => _commands ??=
    [
        new("file.open", Strings.Open, "", "Ctrl+O", ["open", "file", "打开", "文件"], () => ViewModel.OpenFileCommand.Execute(null), NeedsDocument: false),
        new("tab.close", Strings.CloseTab, "", "Ctrl+W", ["close", "tab", "关闭"], () => _ = CloseTabAsync(ViewModel.ActiveTab)),
        new("tab.reopen", Strings.ReopenClosedTab, "\uE7A7", "Ctrl+Shift+T", ["reopen", "undo", "closed", "tab", "恢复", "重新打开"], () => _ = ViewModel.ReopenClosedTabAsync(), NeedsDocument: false),
        new("print", Strings.Print, "\uE749", "Ctrl+P", ["print", "printer", "paper", "打印"], () => _ = PrintAsync()),
        new("save.copy", Strings.SaveCopy, "\uE792", "Ctrl+S", ["save", "copy", "export", "annotations", "保存", "副本", "另存为"], () => _ = SaveCopyAsync()),
        new("find", Strings.Find, "", "Ctrl+F", ["find", "search", "查找", "搜索"], () => ShowFind(null)),
        new("go.page", Strings.GoToPage, "", "Ctrl+G", ["goto", "page", "jump", "页码", "跳转"], () => Palette.Show(":")),
        new("go.back", Strings.Back, "", "Alt+←", ["back", "history", "返回", "后退"], () => ViewModel.ActiveTab?.Back()),
        new("go.forward", Strings.Forward, "", "Alt+→", ["forward", "history", "前进"], () => ViewModel.ActiveTab?.Forward()),
        new("view.sidebar", Strings.ToggleSidebar, "", "Ctrl+B", ["sidebar", "panel", "边栏", "侧栏"], () => ViewModel.ToggleSidebarCommand.Execute(null)),
        new("view.thumbnails", Strings.Thumbnails, "", "", ["thumbnails", "pages", "缩略图"], () => ViewModel.ShowPanel(SidebarPanel.Thumbnails)),
        new("view.outline", Strings.Outline, "", "", ["outline", "contents", "toc", "目录", "大纲"], () => ViewModel.ShowPanel(SidebarPanel.Outline)),
        new("view.highlights", Strings.Highlights, "", "", ["highlights", "notes", "annotations", "高亮", "批注"], () => ViewModel.ShowPanel(SidebarPanel.Highlights)),
        new("zoom.in", Strings.ZoomIn, "", "Ctrl++", ["zoom", "bigger", "放大"], () => Viewport?.ZoomIn()),
        new("zoom.out", Strings.ZoomOut, "", "Ctrl+−", ["zoom", "smaller", "缩小"], () => Viewport?.ZoomOut()),
        new("zoom.width", Strings.FitWidth, "", "Ctrl+2", ["fit", "width", "适合", "宽度"], () => Viewport?.FitWidth()),
        new("zoom.page", Strings.FitPage, "", "Ctrl+0", ["fit", "page", "whole", "适合", "整页"], () => Viewport?.FitPage()),
        new("zoom.actual", Strings.ActualSize, "", "Ctrl+1", ["actual", "100", "实际", "原始"], () => Viewport?.ActualSize()),
        new("rotate.right", Strings.RotateRight, "\uE7AD", "Ctrl+]", ["rotate", "turn", "clockwise", "旋转", "向右"], () => ViewModel.ActiveTab?.Rotate(1)),
        new("rotate.left", Strings.RotateLeft, "\uE7AD", "Ctrl+[", ["rotate", "turn", "counterclockwise", "旋转", "向左"], () => ViewModel.ActiveTab?.Rotate(-1)),
        new("split.columns", Strings.SplitRight, "", "Ctrl+\\", ["split", "side", "compare", "分屏", "左右"], () => ToggleSplit(SplitMode.Columns)),
        new("split.rows", Strings.SplitDown, "", "", ["split", "stack", "分屏", "上下"], () => ToggleSplit(SplitMode.Rows)),
        new("layout.single", $"{Strings.PageLayout}: {Strings.LayoutSingle}", "\uE7C3", "", ["layout", "single", "page", "one", "布局", "单页"], () => SetSpread(PageSpreadMode.Single), NeedsDocument: false),
        new("layout.two", $"{Strings.PageLayout}: {Strings.LayoutTwoPage}", "\uE89A", "", ["layout", "two", "pages", "facing", "spread", "double", "dual", "布局", "双页", "双栏", "对开"], () => SetSpread(PageSpreadMode.TwoPage), NeedsDocument: false),
        new("layout.book", $"{Strings.PageLayout}: {Strings.LayoutBook}", "\uE736", "", ["layout", "book", "cover", "facing", "spread", "布局", "双页", "书", "封面"], () => SetSpread(PageSpreadMode.Book), NeedsDocument: false),
        new("ruler", Strings.ReadingRuler, "", "R", ["ruler", "line", "focus", "标尺"], ToggleRuler),
        new("highlight", Strings.HighlightSelection, "", "Ctrl+H", ["highlight", "mark", "高亮"], () => HighlightSelection()),
        new("copy.paragraph", Strings.CopyAsParagraph, "\uE8C8", "Ctrl+Shift+C", ["copy", "paragraph", "line", "breaks", "复制", "换行", "段落"], CopyAsParagraph),
        new("notes.export", Strings.ExportNotes, "", "", ["export", "markdown", "notes", "导出"], () => _ = ExportNotesAsync()),
        new("paper.original", $"{Strings.Paper}: {Strings.PaperOriginal}", "", "", ["paper", "original", "white", "纸张", "原色"], () => SetPaper(PaperTone.Original), NeedsDocument: false),
        new("paper.sepia", $"{Strings.Paper}: {Strings.PaperSepia}", "", "", ["paper", "sepia", "warm", "暖纸"], () => SetPaper(PaperTone.Sepia), NeedsDocument: false),
        new("paper.night", $"{Strings.Paper}: {Strings.PaperNight}", "", "", ["paper", "night", "dark", "invert", "夜间", "反色"], () => SetPaper(PaperTone.Night), NeedsDocument: false),
        new("theme.system", $"{Strings.Theme}: {Strings.ThemeSystem}", "", "", ["theme", "appearance", "system", "windows", "外观", "系统"], () => SetTheme(AppTheme.System), NeedsDocument: false),
        new("theme.light", $"{Strings.Theme}: {Strings.ThemeLight}", "", "", ["theme", "appearance", "light", "浅色"], () => SetTheme(AppTheme.Light), NeedsDocument: false),
        new("theme.dark", $"{Strings.Theme}: {Strings.ThemeDark}", "", "", ["theme", "appearance", "dark", "深色"], () => SetTheme(AppTheme.Dark), NeedsDocument: false),
        new("language.system", $"{Strings.Language}: {Strings.LanguageSystem}", "\uE774", "", ["language", "locale", "system", "windows", "语言", "系统"], () => _ = SetLanguageAsync(AppLanguage.System), NeedsDocument: false),
        new("language.en", $"{Strings.Language}: {Strings.LanguageEnglish}", "\uE774", "", ["language", "english", "英语", "英文", "语言"], () => _ = SetLanguageAsync(AppLanguage.English), NeedsDocument: false),
        new("language.zh", $"{Strings.Language}: {Strings.LanguageChinese}", "\uE774", "", ["language", "chinese", "中文", "简体", "语言"], () => _ = SetLanguageAsync(AppLanguage.ChineseSimplified), NeedsDocument: false),
        new("vim", Strings.VimKeys, "", "", ["vim", "keys", "keyboard", "键位"], () => Services.Settings.Update(s => s.VimKeys = !s.VimKeys), NeedsDocument: false),
        new("present", Strings.Present, "\uE7B5", "F5", ["present", "presentation", "slideshow", "slides", "放映", "演示", "幻灯片"], TogglePresentation),
        new("fullscreen", Strings.FullScreen, "", "F11", ["fullscreen", "full", "全屏"], ToggleFullScreen, NeedsDocument: false),
        new("reveal", Strings.ShowInExplorer, "", "", ["explorer", "folder", "reveal", "资源管理器", "文件夹"], () => { if (ViewModel.ActiveTab is { } t) RevealInExplorer(t.FilePath); }),
        new("copy.path", Strings.CopyPath, "", "", ["copy", "path", "路径"], () => { if (ViewModel.ActiveTab is { } t) CopyText(t.FilePath, Strings.CopiedPath); }),
        new("properties", Strings.Properties, "\uE946", "Alt+Enter", ["properties", "info", "metadata", "author", "属性", "信息"], () => _ = ShowPropertiesAsync()),
        new("settings", Strings.Settings, "\uE713", "Ctrl+,", ["settings", "preferences", "options", "default", "设置", "选项", "默认"], () => _ = ShowSettingsAsync(), NeedsDocument: false),
        new("help.keys", Strings.KeyboardShortcuts, "", "F1", ["keyboard", "shortcuts", "help", "快捷键", "帮助"], () => _ = ShowShortcutsAsync(), NeedsDocument: false),
        new("update.check", Strings.CheckForUpdates, "\uE895", "", ["update", "upgrade", "version", "release", "更新", "升级", "版本"], () => _ = CheckForUpdatesAsync(manual: true), NeedsDocument: false),
        new("about", Strings.About, "", "", ["about", "version", "关于"], () => _ = ShowAboutAsync(), NeedsDocument: false),
    ];

    private PdfViewport? Viewport => ViewModel.ActiveTab?.Active;

    // ───────────────────────── actions ─────────────────────────

    private void ToggleSplit(SplitMode mode)
    {
        if (ViewModel.ActiveTab is { } tab) tab.SetSplit(tab.Split == mode ? SplitMode.None : mode);
    }

    private void ToggleRuler() => Services.Settings.Update(s => s.RulerEnabled = !s.RulerEnabled);
    private static void SetSpread(PageSpreadMode mode) => Services.Settings.Update(s => s.PageSpread = mode);
    private static void SetPaper(PaperTone tone) => Services.Settings.Update(s => s.PageAppearance = tone);
    private static void SetTheme(AppTheme theme) => Services.Settings.Update(s => s.Theme = theme);

    /// <summary>
    /// Text is bound at compile time, so a new language takes a restart. Offer one straight away:
    /// the session comes back exactly as it was.
    /// </summary>
    private async Task SetLanguageAsync(AppLanguage language)
    {
        if (Services.Settings.Current.Language != language) Services.Settings.Update(s => s.Language = language);
        if (Strings.Resolve(language) == Strings.Effective) return; // already showing it

        var body = new TextBlock
        {
            Text = Services.Settings.Current.RestoreSession ? Strings.RestartBody : Strings.RestartBodyPlain,
            TextWrapping = TextWrapping.Wrap, Width = 360,
        };
        if (await ShowAsync(NewDialog(Strings.RestartTitle, body, Strings.RestartNow, Strings.Later)) != ContentDialogResult.Primary) return;
        _restartAfterClose = true;
        CloseWhenIdle();
    }

    private void HighlightSelection() => ViewModel.ActiveTab?.HighlightSelection(HighlightColor.Yellow);

    private void CopyAsParagraph()
    {
        if (Viewport?.CopySelection(MarkdownExporter.CollapseText) != true) Notify(Strings.NothingSelected);
    }

    private void ToggleFullScreen()
    {
        _fullScreen = !_fullScreen;
        AppWindow.SetPresenter(_fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        Root.RowDefinitions[0].Height = _fullScreen ? new GridLength(0) : (GridLength)Application.Current.Resources["TitleBarRowHeight"];
        TitleRow.Visibility = SidebarToggle.Visibility = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        if (!_fullScreen) SidebarToggle.Visibility = ViewModel.HasDocument ? Visibility.Visible : Visibility.Collapsed;
        UpdateSidebar(animate: false);
        SetDeskSeam(_deskSeam);
        UpdateCaptionInset();
    }

    internal static void RevealInExplorer(string path)
    {
        try
        {
            // Explorer parses its own command line: the path must be quoted as part of the
            // /select switch, or a comma in the file name splits it.
            var info = new System.Diagnostics.ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = false,
                Arguments = "/select,\"" + path.Replace("\"", "") + "\"",
            };
            System.Diagnostics.Process.Start(info)?.Dispose();
        }
        catch (Exception) { /* Explorer unavailable: nothing useful to say */ }
    }

    private void CopyText(string text, string? confirmation = null)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush(); // so that it outlives the app
        }
        catch (Exception ex)
        {
            App.Log(ex); // another program is holding the clipboard
            Notify(Strings.CopyFailed);
            return;
        }
        if (confirmation is not null) Notify(confirmation);
    }

    private async Task ExportNotesAsync()
    {
        if (ViewModel.ActiveTab is not { } tab || !tab.NotesReady()) return;
        var notes = Services.Notes.TryGetLoaded(tab.Document.DocumentId);
        if (notes is null || notes.Highlights.Count == 0) { Notify(Strings.NoHighlightsToExport); return; }
        string title = tab.Document.Title ?? tab.Title;
        if (await PickSavePathAsync(tab.Title + " — notes", "Markdown", ".md") is not { } target) return;
        try
        {
            await File.WriteAllTextAsync(target, MarkdownExporter.Export(notes, title));
            Notify(string.Format(Strings.ExportedFormat, Path.GetFileName(target)));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            Notify(string.Format(Strings.SaveFailedFormat, Path.GetFileName(target)));
        }
    }

    private async Task EditNoteAsync(HighlightItem item)
    {
        if (ViewModel.ActiveTab is not { } tab) return;
        var box = new TextBox
        {
            Text = item.Note, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            PlaceholderText = Strings.NotePlaceholder, MinHeight = 120, MaxHeight = 280, Width = 400,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var quote = new TextBlock
        {
            Text = item.Quote, MaxLines = 3, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            Style = Resource.Style("SecondaryText"),
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(quote);
        panel.Children.Add(box);
        var dialog = NewDialog(item.HasNote ? Strings.EditNote : Strings.AddNote, panel, Strings.Save, Strings.Cancel);
        dialog.Opened += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectionStart = box.Text.Length; };
        // If it cannot be stored just now, the editor comes back with what was typed.
        while (await ShowAsync(dialog) == ContentDialogResult.Primary && !tab.UpdateHighlight(item, note: box.Text, setNote: true)) { }
        ActiveView?.FocusViewport();
    }

    private async Task ShowAboutAsync()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        string number = version is null ? "0.1.0" : $"{version.Major}.{version.Minor}.{version.Build}";

        var icon = new Image
        {
            Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top,
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")))
            {
                DecodePixelWidth = 144, DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Physical,
            },
        };
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = Strings.AppName, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = string.Format(Strings.VersionFormat, number), Style = Resource.Style("CaptionText") });
        text.Children.Add(new TextBlock { Text = Strings.AboutBody, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        text.Children.Add(new HyperlinkButton
        {
            Content = "github.com/amemiya02/pdf-x", NavigateUri = new Uri(ProjectUrl),
            Padding = new Thickness(0), Margin = new Thickness(0, 6, 0, 0),
        });

        var panel = new Grid { ColumnSpacing = 16, Width = 380 };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        panel.Children.Add(icon);
        panel.Children.Add(text);
        await ShowAsync(NewDialog("", panel, null, Strings.Ok));
    }

    private const string ProjectUrl = "https://github.com/amemiya02/pdf-x";

    private Task ShowShortcutsAsync() => OnceAsync(ShortcutsDialogAsync);

    private async Task ShortcutsDialogAsync()
    {
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8, Width = 480 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int row = 0;

        foreach (var c in Commands) if (c.Shortcut.Length > 0) Row(c.Shortcut, c.Title);
        Row("Ctrl+K", Strings.CommandPalette);
        Row("Ctrl+Tab", Strings.NextDocument);
        Row("Tab", Strings.NextField);
        Row(Strings.DoubleClick, Strings.InverseSearch);
        if (Services.Settings.Current.VimKeys)
            foreach (var (keys, description) in Strings.VimCheatSheet) Row(keys, description);

        var scroller = new ScrollViewer { Content = grid, MaxHeight = 460, Padding = new Thickness(0, 0, 16, 0) };
        await ShowAsync(NewDialog(Strings.KeyboardShortcuts, scroller, null, Strings.Close));

        void Row(string keys, string description)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cap = new Border { Style = Resource.Style("KeyCap"), HorizontalAlignment = HorizontalAlignment.Left };
            cap.Child = new TextBlock { Text = keys, FontSize = 12 };
            var text = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            Grid.SetRow(cap, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
            grid.Children.Add(cap); grid.Children.Add(text);
            row++;
        }
    }

    // ───────────────────────── SyncTeX ─────────────────────────

    private async Task InverseSearchAsync(DocumentTab tab, int pageIndex, PdfPoint point)
    {
        if (!Services.SyncTex.IsAvailable || !SyncTexBridge.HasSyncTexFile(tab.FilePath)) { Notify(Strings.SyncTexMissing); return; }
        try
        {
            var source = await Services.SyncTex.InverseAsync(tab.FilePath, pageIndex, point.X, point.Y);
            if (source is null) { Notify(Strings.SyncTexNoMatch); return; }
            SyncTexBridge.LaunchEditor(Services.Settings.Current.EditorCommand, source)?.Dispose();
        }
        catch (Exception)
        {
            Notify(Strings.SyncTexNoMatch);
        }
    }

    private async Task ForwardSearchAsync(DocumentTab tab, ForwardSearchRequest request)
    {
        if (!Services.SyncTex.IsAvailable) { Notify(Strings.SyncTexMissing); return; }
        try
        {
            var target = await Services.SyncTex.ForwardAsync(tab.FilePath, request.TexPath, request.Line, request.Column);
            if (target is null) { Notify(Strings.SyncTexNoMatch); return; }
            tab.GoTo(new PdfDestination(target.PageIndex, null, MathF.Max(0, target.Y - 160)));
            tab.Active.Flash(target.PageIndex, new PdfRect(target.X, target.Y, target.Width, target.Height));
        }
        catch (Exception)
        {
            Notify(Strings.SyncTexNoMatch);
        }
    }

    // ───────────────────────── menus ─────────────────────────

    private static MenuFlyoutItem AddItem(IList<MenuFlyoutItemBase> items, string text, Action action, string? accelerator = null, string? glyph = null)
    {
        var item = new MenuFlyoutItem { Text = text };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
        if (accelerator is not null) item.KeyboardAcceleratorTextOverride = accelerator;
        item.Click += (_, _) => action();
        items.Add(item);
        return item;
    }

    private static void AddToggle(IList<MenuFlyoutItemBase> items, string text, bool isChecked, Action action, string? accelerator = null)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = isChecked };
        if (accelerator is not null) item.KeyboardAcceleratorTextOverride = accelerator;
        item.Click += (_, _) => action();
        items.Add(item);
    }

    private static void AddRadio(IList<MenuFlyoutItemBase> items, string group, string text, bool isChecked, Action action)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = isChecked };
        item.Click += (_, _) => action();
        items.Add(item);
    }

    private void ZoomFlyout_Opening(object sender, object e)
    {
        var items = ZoomFlyout.Items;
        items.Clear();
        if (Viewport is not { } v) return;
        AddRadio(items, "fit", Strings.FitWidth, v.ZoomMode == ZoomMode.FitWidth, v.FitWidth);
        AddRadio(items, "fit", Strings.FitPage, v.ZoomMode == ZoomMode.FitPage, v.FitPage);
        AddItem(items, Strings.ActualSize, v.ActualSize, "Ctrl+1");
        items.Add(new MenuFlyoutSeparator());
        foreach (int percent in (ReadOnlySpan<int>)[50, 75, 100, 125, 150, 200, 300, 400])
        {
            double zoom = percent / 100.0;
            AddItem(items, $"{percent}%", () => v.SetZoom(zoom));
        }
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        var items = MoreFlyout.Items;
        items.Clear();
        var settings = Services.Settings.Current;
        var tab = ViewModel.ActiveTab;

        AddItem(items, Strings.Open, () => ViewModel.OpenFileCommand.Execute(null), "Ctrl+O");
        if (Services.Recent.Items.Count > 0)
        {
            var recent = new MenuFlyoutSubItem { Text = Strings.OpenRecent };
            foreach (var file in Services.Recent.Items.Take(12))
            {
                string path = file.FilePath;
                AddItem(recent.Items, Path.GetFileName(path), () => _ = ViewModel.OpenAsync(path));
            }
            recent.Items.Add(new MenuFlyoutSeparator());
            AddItem(recent.Items, Strings.ClearRecent, ViewModel.ClearRecent);
            items.Add(recent);
        }
        AddItem(items, Strings.CommandPalette, () => Palette.Show(), "Ctrl+K");
        items.Add(new MenuFlyoutSeparator());

        if (tab is not null)
        {
            AddItem(items, Strings.Print, () => _ = PrintAsync(), "Ctrl+P").IsEnabled = _job is null;
            AddItem(items, Strings.SaveCopy, () => _ = SaveCopyAsync(), "Ctrl+S").IsEnabled = _job is null;
            AddItem(items, Strings.ExportNotes, () => _ = ExportNotesAsync());
            AddItem(items, Strings.Properties, () => _ = ShowPropertiesAsync(), "Alt+Enter");
            items.Add(new MenuFlyoutSeparator());

            var split = new MenuFlyoutSubItem { Text = Strings.SplitView };
            AddRadio(split.Items, "split", Strings.SplitOff, tab.Split == SplitMode.None, () => tab.SetSplit(SplitMode.None));
            AddRadio(split.Items, "split", Strings.SplitRight, tab.Split == SplitMode.Columns, () => tab.SetSplit(SplitMode.Columns));
            AddRadio(split.Items, "split", Strings.SplitDown, tab.Split == SplitMode.Rows, () => tab.SetSplit(SplitMode.Rows));
            items.Add(split);

            var layout = new MenuFlyoutSubItem { Text = Strings.PageLayout };
            AddRadio(layout.Items, "layout", Strings.LayoutSingle, settings.PageSpread == PageSpreadMode.Single, () => SetSpread(PageSpreadMode.Single));
            AddRadio(layout.Items, "layout", Strings.LayoutTwoPage, settings.PageSpread == PageSpreadMode.TwoPage, () => SetSpread(PageSpreadMode.TwoPage));
            AddRadio(layout.Items, "layout", Strings.LayoutBook, settings.PageSpread == PageSpreadMode.Book, () => SetSpread(PageSpreadMode.Book));
            items.Add(layout);
            AddItem(items, Strings.RotateRight, () => tab.Rotate(1), "Ctrl+]");
            AddItem(items, Strings.RotateLeft, () => tab.Rotate(-1), "Ctrl+[");
            AddToggle(items, Strings.ReadingRuler, settings.RulerEnabled, ToggleRuler);
        }

        var paper = new MenuFlyoutSubItem { Text = Strings.Paper };
        AddRadio(paper.Items, "paper", Strings.PaperOriginal, settings.PageAppearance == PaperTone.Original, () => SetPaper(PaperTone.Original));
        AddRadio(paper.Items, "paper", Strings.PaperSepia, settings.PageAppearance == PaperTone.Sepia, () => SetPaper(PaperTone.Sepia));
        AddRadio(paper.Items, "paper", Strings.PaperNight, settings.PageAppearance == PaperTone.Night, () => SetPaper(PaperTone.Night));
        items.Add(paper);

        var theme = new MenuFlyoutSubItem { Text = Strings.Theme };
        AddRadio(theme.Items, "theme", Strings.ThemeSystem, settings.Theme == AppTheme.System, () => SetTheme(AppTheme.System));
        AddRadio(theme.Items, "theme", Strings.ThemeLight, settings.Theme == AppTheme.Light, () => SetTheme(AppTheme.Light));
        AddRadio(theme.Items, "theme", Strings.ThemeDark, settings.Theme == AppTheme.Dark, () => SetTheme(AppTheme.Dark));
        items.Add(theme);

        var language = new MenuFlyoutSubItem { Text = Strings.Language };
        AddRadio(language.Items, "language", Strings.LanguageSystem, settings.Language == AppLanguage.System, () => _ = SetLanguageAsync(AppLanguage.System));
        AddRadio(language.Items, "language", Strings.LanguageEnglish, settings.Language == AppLanguage.English, () => _ = SetLanguageAsync(AppLanguage.English));
        AddRadio(language.Items, "language", Strings.LanguageChinese, settings.Language == AppLanguage.ChineseSimplified, () => _ = SetLanguageAsync(AppLanguage.ChineseSimplified));
        items.Add(language);
        items.Add(new MenuFlyoutSeparator());

        if (tab is not null) AddItem(items, Strings.Present, TogglePresentation, "F5");
        AddItem(items, Strings.FullScreen, ToggleFullScreen, "F11");
        items.Add(new MenuFlyoutSeparator());
        AddItem(items, Strings.Settings, () => _ = ShowSettingsAsync(), "Ctrl+,");
        AddItem(items, Strings.KeyboardShortcuts, () => _ = ShowShortcutsAsync(), "F1");
        AddItem(items, Strings.CheckForUpdates, () => _ = CheckForUpdatesAsync(manual: true));
        AddItem(items, Strings.About, () => _ = ShowAboutAsync());
    }

    // ───────────────────────── palette ─────────────────────────

    private IReadOnlyList<PaletteItem> BuildPaletteRows(string text)
    {
        var tab = ViewModel.ActiveTab;
        var query = PaletteQuery.Parse(text);
        var rows = new List<PaletteItem>();

        switch (query.Kind)
        {
            case PaletteQueryKind.Page when tab is not null:
                int page = Math.Clamp(query.Number, 1, tab.PageCount);
                // In a book whose page 1 comes after a preface, "12" means the page with 12 printed on
                // it first, and the twelfth page of the file second.
                int named = tab.FindPageByLabel(query.Number.ToString());
                bool differs = named >= 0 && named != page - 1;
                if (differs) rows.Add(NamedPageRow(named));
                rows.Add(new PaletteItem
                {
                    Glyph = "", Title = string.Format(differs ? Strings.GoToFilePageFormat : Strings.GoToPageFormat, page),
                    Detail = Strings.PageOf(page, tab.PageCount), Invoke = () => tab.GoToPage(page - 1),
                });
                if (query.Text.Length > 0 && !char.IsDigit(text.TrimStart()[0])) return rows; // ":12" or "p12" is unambiguous
                break;
            case PaletteQueryKind.RelativePage when tab is not null:
                int target = Math.Clamp(tab.CurrentPage + 1 + query.Number, 1, tab.PageCount);
                rows.Add(new PaletteItem
                {
                    Glyph = "", Title = string.Format(Strings.GoToPageFormat, target),
                    Detail = Strings.PageOf(target, tab.PageCount), Invoke = () => tab.GoToPage(target - 1),
                });
                return rows;
            case PaletteQueryKind.DocumentSearch when tab is not null:
                if (query.Text.Length > 0) rows.Add(FindRow(query.Text));
                return rows;
        }

        string needle = query.Kind is PaletteQueryKind.Command or PaletteQueryKind.Outline ? query.Text : text.Trim();
        if (tab is not null && query.Kind is PaletteQueryKind.Mixed or PaletteQueryKind.Command && tab?.FindPageByLabel(needle) is >= 0 and var byName)
            rows.Add(NamedPageRow(byName)); // "iv", ":A-3"
        bool all = query.Kind is PaletteQueryKind.Empty or PaletteQueryKind.Mixed or PaletteQueryKind.Page;

        if (all || query.Kind == PaletteQueryKind.Command)
        {
            var available = new List<AppCommand>();
            foreach (var c in Commands) if (!c.NeedsDocument || tab is not null) available.Add(c);
            Append(rows, Strings.GroupCommands,
                PaletteRanker.Rank(needle, available, c => c.Title, c => c.Keywords, needle.Length == 0 ? 9 : 8),
                c => new PaletteItem { Glyph = c.Glyph, Title = c.Title, Shortcut = c.Shortcut, Invoke = c.Run });
        }

        if (all && needle.Length > 0)
        {
            var others = new List<DocumentTab>();
            foreach (var t in ViewModel.Tabs) if (!ReferenceEquals(t, tab)) others.Add(t);
            Append(rows, Strings.GroupTabs, PaletteRanker.Rank(needle, others, t => t.Title, null, 4),
                t => new PaletteItem { Glyph = "", Title = t.Title, Invoke = () => ViewModel.ActiveTab = t });
        }

        if ((all && needle.Length > 0 || query.Kind == PaletteQueryKind.Outline) && tab is not null)
        {
            var entries = new List<OutlineItem>();
            foreach (var item in tab.FlattenOutline())
            {
                if (item.Destination is null) continue;
                entries.Add(item);
                if (entries.Count >= 4000) break;
            }
            Append(rows, Strings.GroupOutline, Solid(PaletteRanker.Rank(needle, entries, o => o.Title, null, query.Kind == PaletteQueryKind.Outline ? 12 : 5)),
                o => new PaletteItem { Glyph = "", Title = o.Title, Detail = Strings.PageNamed(tab.LabelOf(o.PageIndex)), Invoke = () => tab.GoTo(o.Destination!.Value) });
        }

        if (all)
        {
            var recent = new List<RecentFile>();
            foreach (var f in Services.Recent.Items)
            {
                bool open = false;
                foreach (var t in ViewModel.Tabs) open |= string.Equals(t.FilePath, f.FilePath, StringComparison.OrdinalIgnoreCase);
                if (!open) recent.Add(f);
            }
            Append(rows, Strings.GroupRecent,
                PaletteRanker.Rank(needle, recent, f => Path.GetFileNameWithoutExtension(f.FilePath), null, needle.Length == 0 ? 4 : 5),
                f => new PaletteItem
                {
                    Glyph = "", Title = Path.GetFileNameWithoutExtension(f.FilePath),
                    Detail = Path.GetDirectoryName(f.FilePath) ?? "", Invoke = () => _ = ViewModel.OpenAsync(f.FilePath),
                });
        }

        if (all && tab is not null && needle.Length > 1 && query.Kind != PaletteQueryKind.Page) rows.Add(FindRow(needle));
        return rows;

        PaletteItem NamedPageRow(int index) => new()
        {
            Glyph = "\uE8A5", Title = string.Format(Strings.GoToPageFormat, tab!.LabelOf(index)),
            Detail = Strings.PageOf(index + 1, tab.PageCount), Invoke = () => tab.GoToPage(index),
        };

        PaletteItem FindRow(string term) => new()
        {
            Glyph = "", Title = string.Format(Strings.FindInDocumentFormat, term), Invoke = () => ShowFind(term),
        };
    }

    /// <summary>
    /// Drops scattered-letter matches. Fine for a short list of commands ("fw" → Fit Width), but
    /// against hundreds of headings almost any query matches something by subsequence.
    /// </summary>
    private static IReadOnlyList<PaletteMatch<T>> Solid<T>(IReadOnlyList<PaletteMatch<T>> matches)
    {
        var kept = new List<PaletteMatch<T>>(matches.Count);
        foreach (var m in matches) if (m.Score >= FuzzyMatcher.TierSubstring) kept.Add(m);
        return kept;
    }

    private static void Append<T>(List<PaletteItem> rows, string header, IReadOnlyList<PaletteMatch<T>> matches, Func<T, PaletteItem> make)
    {
        if (matches.Count == 0) return;
        rows.Add(PaletteItem.Section(header));
        foreach (var match in matches) rows.Add(make(match.Item));
    }
}
