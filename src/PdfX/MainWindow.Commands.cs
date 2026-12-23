using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfX.ViewModels;
using PdfX.Viewer;

namespace PdfX;

// Everything the reader can do, once. The keyboard, the palette, the menus, tooltips and the list of
// shortcuts are all made from this table.
public sealed partial class MainWindow
{
    private CommandSet Commands => field ??= new(ByEitherName());

    /// <summary>The table, with every command also found by its name in the other interface language.</summary>
    private Command[] ByEitherName()
    {
        var other = Strings.InOther(() => DefineCommands().Select(c => c.FullTitle).ToArray());
        return DefineCommands().Select((c, i) => c with { Keywords = [.. c.Keywords, other[i]] }).ToArray();
    }

    private IEnumerable<Command> DefineCommands()
    {
        // Files
        yield return new("file.open", Strings.Open, "\uE8E5", () => _ = ViewModel.OpenFileAsync())
            { Keys = ["Ctrl+O"], Keywords = ["file", "文件"] };
        yield return OfDocument("print", Strings.Print, "\uE749", tab => _ = PrintAsync())
            with { Keys = ["Ctrl+P"], Keywords = ["printer", "paper"] };
        yield return OfDocument("save.copy", Strings.SaveCopy, "\uE792", tab => _ = SaveCopyAsync())
            with { Keys = ["Ctrl+S"], Keywords = ["export", "annotations", "另存为"] };
        yield return OfDocument("notes.export", Strings.ExportNotes, "\uEDE1", tab => _ = ExportNotesAsync(tab), when: tab => tab.Highlights.Count > 0)
            with { Keywords = ["notes", "批注"] };
        yield return OfDocument("properties", Strings.Properties, "\uE946", tab => _ = ShowPropertiesAsync())
            with { Keys = ["Alt+Enter"], Keywords = ["info", "metadata", "author", "信息"] };
        yield return OfDocument("reveal", Strings.ShowInExplorer, "\uE838", tab => RevealInExplorer(tab.FilePath))
            with { Keywords = ["folder", "reveal", "文件夹"] };
        yield return OfDocument("copy.path", Strings.CopyPath, "\uE8C8", tab => ViewModel.CopyPath(tab.FilePath));

        // Tabs
        yield return OfDocument("tab.close", Strings.CloseTab, "\uE8BB", tab => _ = CloseTabAsync(tab))
            with { Keys = ["Ctrl+W"] };
        yield return new("tab.reopen", Strings.ReopenClosedTab, "\uE7A7", () => _ = ViewModel.ReopenClosedTabAsync())
            { Keys = ["Ctrl+Shift+T"], Keywords = ["undo", "restore", "恢复"], When = () => ViewModel.HasClosedTabs };
        yield return OfDocument("tab.next", Strings.NextDocument, "\uE8A5", _ => ViewModel.CycleTab(1))
            with { Keys = ["Ctrl+Tab", "Ctrl+PageDown"], Unlisted = true };
        yield return OfDocument("tab.previous", Strings.PreviousDocument, "\uE8A5", _ => ViewModel.CycleTab(-1))
            with { Keys = ["Ctrl+Shift+Tab", "Ctrl+PageUp"], Unlisted = true };

        // Getting around
        yield return OfDocument("find", Strings.Find, "\uE721", _ => ShowFind(null))
            with { Keys = ["Ctrl+F"], Keywords = ["search", "搜索"] };
        yield return OfDocument("find.next", Strings.NextMatch, "\uE70D", tab => tab.StepHit(1), when: tab => tab.HasFindQuery)
            with { Keys = ["F3"], Unlisted = true };
        yield return OfDocument("find.previous", Strings.PreviousMatch, "\uE70E", tab => tab.StepHit(-1), when: tab => tab.HasFindQuery)
            with { Keys = ["Shift+F3"], Unlisted = true };
        yield return OfDocument("go.page", Strings.GoToPage, "\uE8AD", _ => AskForPage())
            with { Keys = ["Ctrl+G"], Keywords = ["goto", "jump"] };
        yield return OfDocument("go.back", Strings.Back, "\uE72B", tab => tab.Back())
            with { Keys = ["Alt+←"], Keywords = ["history", "后退"] };
        yield return OfDocument("go.forward", Strings.Forward, "\uE72A", tab => tab.Forward())
            with { Keys = ["Alt+→"], Keywords = ["history"] };
        yield return OfDocument("view.sidebar", Strings.ToggleSidebar, "\uE8A0", _ => ViewModel.ToggleSidebar())
            with { Keys = ["Ctrl+B"], Keywords = ["panel", "侧栏"] };
        yield return OfDocument("view.thumbnails", Strings.Thumbnails, "\uE8A9", _ => ViewModel.ShowPanel(SidebarPanel.Thumbnails))
            with { Keywords = ["pages"] };
        yield return OfDocument("view.outline", Strings.Outline, "\uE8FD", _ => ViewModel.ShowPanel(SidebarPanel.Outline))
            with { Keywords = ["outline", "toc", "大纲"] };
        yield return OfDocument("view.highlights", Strings.Highlights, "\uE7E6", _ => ViewModel.ShowPanel(SidebarPanel.Highlights))
            with { Keywords = ["notes", "annotations", "批注"] };

        // Text and highlights
        yield return OfDocument("copy", Strings.Copy, "\uE8C8", tab => _ = tab.CopySelectionAsync(), when: tab => tab.Active.HasSelection)
            with { Keys = ["Ctrl+C"], Unlisted = true, YieldsToText = true };
        yield return OfDocument("copy.paragraph", Strings.CopyAsParagraph, "\uE8C8", tab => _ = tab.CopySelectionAsync(MarkdownExporter.CollapseText))
            with { Keys = ["Ctrl+Shift+C"], Keywords = ["paragraph", "段落"], YieldsToText = true };
        yield return OfDocument("select.all", Strings.SelectAll, "\uE8B3", tab => tab.Active.SelectAll())
            with { Keys = ["Ctrl+A"], Unlisted = true, YieldsToText = true };
        yield return OfDocument("highlight", Strings.HighlightSelection, "\uE7E6", tab => _ = tab.HighlightSelectionAsync(HighlightColor.Yellow))
            with { Keys = ["Ctrl+H"], Keywords = ["mark"] };
        yield return OfDocument("highlight.undo", Strings.UndoHighlight, "\uE7A7", tab => tab.Undo(), when: tab => tab.CanUndo)
            with { Keys = ["Ctrl+Z"], YieldsToText = true };
        yield return OfDocument("highlight.redo", Strings.RedoHighlight, "\uE7A6", tab => tab.Redo(), when: tab => tab.CanRedo)
            with { Keys = ["Ctrl+Y", "Ctrl+Shift+Z"], YieldsToText = true };

        // How pages look
        yield return OfDocument("zoom.in", Strings.ZoomIn, "\uE8A3", tab => tab.Active.ZoomIn())
            with { Keys = ["Ctrl++", "Ctrl+Num+"], Keywords = ["bigger"] };
        yield return OfDocument("zoom.out", Strings.ZoomOut, "\uE71F", tab => tab.Active.ZoomOut())
            with { Keys = ["Ctrl+−", "Ctrl+Num-"], Keywords = ["smaller"] };
        yield return OfDocument("zoom.width", Strings.FitWidth, "\uE9A6", _ => ViewModel.Fit(DefaultZoomMode.FitWidth))
            with { Keys = ["Ctrl+2", "Ctrl+Num2"], Keywords = ["zoom"], Checked = () => Viewport?.ZoomMode == ZoomMode.FitWidth, IsChoice = true };
        yield return OfDocument("zoom.page", Strings.FitPage, "\uE9A6", _ => ViewModel.Fit(DefaultZoomMode.FitPage))
            with { Keys = ["Ctrl+0", "Ctrl+Num0"], Keywords = ["zoom", "whole", "整页"], Checked = () => Viewport?.ZoomMode == ZoomMode.FitPage, IsChoice = true };
        yield return OfDocument("zoom.actual", Strings.ActualSize, "\uE71E", _ => ViewModel.Fit(DefaultZoomMode.ActualSize))
            with { Keys = ["Ctrl+1", "Ctrl+Num1"], Keywords = ["zoom", "100", "原始"] };
        yield return OfDocument("rotate.right", Strings.RotateRight, "\uE7AD", tab => tab.Rotate(1))
            with { Keys = ["Ctrl+]"], Keywords = ["turn", "clockwise"] };
        yield return OfDocument("rotate.left", Strings.RotateLeft, "\uE7AD", tab => tab.Rotate(-1))
            with { Keys = ["Ctrl+["], Keywords = ["turn", "counterclockwise"] };
        yield return Layout("layout.single", Strings.LayoutSingle, "\uE7C3", PageSpreadMode.Single, "one");
        yield return Layout("layout.two", Strings.LayoutTwoPage, "\uE89A", PageSpreadMode.TwoPage, "facing", "spread", "double", "dual", "双栏", "对开");
        yield return Layout("layout.book", Strings.LayoutBook, "\uE736", PageSpreadMode.Book, "facing", "spread", "书");
        yield return Split("split.columns", Strings.SplitRight, "\uE89F", SplitMode.Columns, "compare") with { Keys = ["Ctrl+\\"] };
        yield return Split("split.rows", Strings.SplitDown, "\uE8A7", SplitMode.Rows, "compare");
        yield return OfPaper("paper.original", Strings.PaperOriginal, PaperTone.Original, "white");
        yield return OfPaper("paper.sepia", Strings.PaperSepia, PaperTone.Sepia, "warm");
        yield return OfPaper("paper.night", Strings.PaperNight, PaperTone.Night, "dark", "invert", "反色");
        yield return OfPaper("paper.automatic", Strings.PaperAutomatic, PaperTone.Automatic, "自动");
        yield return OfDocument("ruler", Strings.ReadingRuler, "\uECC6", _ => ToggleRuler())
            with { Keywords = ["line", "focus"], Checked = () => Services.Settings.Current.RulerEnabled };
        yield return OfDocument("present", Strings.Present, "\uE7B5", _ => TogglePresentation())
            with { Keys = ["F5"], Keywords = ["presentation", "slideshow", "slides", "演示", "幻灯片"] };
        yield return new("fullscreen", Strings.FullScreen, "\uE740", ToggleFullScreen)
            { Keys = ["F11"], Checked = () => _fullScreen };

        // The app
        yield return Theme("theme.system", Strings.ThemeSystem, "\uE771", AppTheme.System);
        yield return Theme("theme.light", Strings.ThemeLight, "\uE706", AppTheme.Light);
        yield return Theme("theme.dark", Strings.ThemeDark, "\uE708", AppTheme.Dark);
        yield return new("palette", Strings.CommandPalette, "\uE721", () => Palette.Show())
            { Keys = ["Ctrl+K"], Unlisted = true };
        yield return new("settings", Strings.Settings, "\uE713", () => _ = ShowSettingsAsync())
            { Keys = ["Ctrl+,"], Keywords = ["preferences", "options", "default", "language", "vim", "选项", "默认", "语言"] };
        yield return new("help.keys", Strings.KeyboardShortcuts, "\uE765", () => _ = ShowShortcutsAsync())
            { Keys = ["F1"], Keywords = ["help", "帮助"] };
        yield return new("update.check", Strings.CheckForUpdates, "\uE895", () => _ = CheckForUpdatesAsync(manual: true))
            { Keywords = ["upgrade", "version", "release", "升级", "版本"] };
        yield return new("about", Strings.About, "\uE946", () => _ = ShowAboutAsync())
            { Keywords = ["version"] };

        Command OfDocument(string id, string title, string glyph, Action<DocumentTab> run, Func<DocumentTab, bool>? when = null) =>
            new(id, title, glyph, () => { if (ViewModel.ActiveTab is { } tab) run(tab); })
            { When = () => ViewModel.ActiveTab is { } tab && (when?.Invoke(tab) ?? true) };

        Command Layout(string id, string title, string glyph, PageSpreadMode mode, params string[] keywords) =>
            Setting(id, title, glyph, Strings.PageLayout, keywords, s => s.PageSpread == mode, s => s.PageSpread = mode);

        Command OfPaper(string id, string title, PaperTone tone, params string[] keywords) =>
            Setting(id, title, "\uE790", Strings.Paper, keywords, s => s.PageAppearance == tone, s => s.PageAppearance = tone);

        Command Theme(string id, string title, string glyph, AppTheme theme, params string[] keywords) =>
            Setting(id, title, glyph, Strings.Theme, keywords, s => s.Theme == theme, s => s.Theme = theme);

        Command Setting(string id, string title, string glyph, string group, string[] keywords, Func<AppSettings, bool> has, Action<AppSettings> set) =>
            new(id, title, glyph, () => Services.Settings.Update(set))
            { Group = group, Keywords = [group, .. keywords], IsChoice = true, Checked = () => has(Services.Settings.Current) };

        Command Split(string id, string title, string glyph, SplitMode mode, params string[] keywords) =>
            OfDocument(id, title, glyph, tab => tab.SetSplit(tab.Split == mode ? SplitMode.None : mode))
                with { Group = Strings.SplitView, Keywords = [Strings.SplitView, .. keywords], Checked = () => ViewModel.ActiveTab?.Split == mode };
    }

    private PdfViewport? Viewport => ViewModel.ActiveTab?.Active;

    private void InitializeCommands()
    {
        CommandUi.Attach(SidebarToggle, Commands["view.sidebar"]);
        CommandUi.Attach(NewTabButton, Commands["file.open"]);
        CommandUi.Attach(FindButton, Commands["find"]);
        CommandUi.Attach(ZoomOutButton, Commands["zoom.out"]);
        CommandUi.Attach(ZoomInButton, Commands["zoom.in"]);
        CommandUi.Describe(PageBox, Commands["go.page"]);
        Welcome.Commands = Commands;
        Sidebar.Commands = Commands;
    }

    // ───────────────────────── menus ─────────────────────────

    private void Add(IList<MenuFlyoutItemBase> items, params ReadOnlySpan<string> ids)
    {
        foreach (string id in ids) items.Add(Commands[id]);
    }

    private void ZoomFlyout_Opening(object sender, object e)
    {
        ZoomFlyout.Items.Clear();
        FillZoomMenu(ZoomFlyout.Items);
    }

    private void FillZoomMenu(IList<MenuFlyoutItemBase> items)
    {
        Add(items, "zoom.width", "zoom.page", "zoom.actual");
        items.AddSeparator();
        foreach (int percent in (ReadOnlySpan<int>)[50, 75, 125, 150, 200, 300, 400])
        {
            double zoom = percent / 100.0;
            items.Add($"{percent}%", "", () => Viewport?.SetZoom(zoom));
        }
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        var items = MoreFlyout.Items;
        items.Clear();

        Add(items, "file.open");
        if (Services.Recent.Items.Count > 0)
        {
            var recent = items.AddSubmenu(Strings.OpenRecent, "\uE823");
            foreach (var file in Services.Recent.Items.Take(12))
            {
                string path = file.FilePath;
                recent.Add(Path.GetFileName(path), "", () => _ = ViewModel.OpenAsync(path));
            }
            recent.AddSeparator();
            recent.Add(Strings.ClearRecent, "", ViewModel.ClearRecent);
        }

        if (ViewModel.HasDocument)
        {
            items.AddSeparator();
            Add(items, "print", "save.copy", "properties");
            items.AddSeparator();
            // Whatever does not fit in the title bar is still a click away.
            if (ZoomButton.Visibility == Visibility.Collapsed) FillZoomMenu(items.AddSubmenu(Strings.ZoomMenu, "\uE71E"));
            var layout = items.AddSubmenu(Strings.PageLayout, "\uE7C3");
            Add(layout, "layout.single", "layout.two", "layout.book");
            layout.AddSeparator();
            Add(layout, "rotate.right", "rotate.left");
            Add(items.AddSubmenu(Strings.SplitView, "\uE89F"), "split.columns", "split.rows");
            Add(items.AddSubmenu(Strings.Paper, "\uE790"), "paper.original", "paper.sepia", "paper.night", "paper.automatic");
            Add(items, "ruler");
            items.AddSeparator();
            Add(items, "present", "fullscreen");
        }
        items.AddSeparator();
        Add(items, "palette", "settings", "help.keys", "about");
    }

    /// <summary>All open documents, for when there are more tabs than room for them.</summary>
    private void TabsFlyout_Opening(object sender, object e)
    {
        TabsFlyout.Items.Clear();
        foreach (var tab in ViewModel.Tabs)
            TabsFlyout.Items.AddChoice("tabs", tab.Title, ReferenceEquals(tab, ViewModel.ActiveTab), () => ViewModel.ActiveTab = tab);
    }
}
