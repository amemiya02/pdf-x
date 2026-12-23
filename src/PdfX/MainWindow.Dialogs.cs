using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfX.Core;
using PdfX.ViewModels;

namespace PdfX;

// Settings, document properties, notes, the list of shortcuts, and what all dialogs are built from.
public sealed partial class MainWindow
{
    private const double FormWidth = 440;

    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = FormWidth };

    private static TextBlock Heading(string text) => new() { Text = text, Style = Resource.Style("SubheadingText") };

    private static Grid NewForm()
    {
        var form = new Grid { ColumnSpacing = 20, RowSpacing = 12, Width = FormWidth };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return form;
    }

    /// <summary>Adds a labelled row and returns its index. <paramref name="labelled"/> is what a screen reader should call by the label.</summary>
    private static int AddRow(Grid form, string label, FrameworkElement value, FrameworkElement? labelled = null)
    {
        int row = form.RowDefinitions.Count;
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var caption = new TextBlock
        {
            Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0),
            Style = Resource.Style("SecondaryText"),
        };
        Grid.SetRow(caption, row);
        Grid.SetRow(value, row);
        Grid.SetColumn(value, 1);
        form.Children.Add(caption);
        form.Children.Add(value);
        if (labelled is not null) AutomationProperties.SetName(labelled, label);
        return row;
    }

    private static ComboBox NewChoice(string[] options, int selected)
    {
        // Added one by one: Native AOT cannot hand every kind of list to XAML as an items source.
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (string option in options) box.Items.Add(option);
        box.SelectedIndex = Math.Clamp(selected, 0, options.Length - 1);
        return box;
    }

    private static void SetRowVisible(Grid form, int row, bool visible)
    {
        foreach (var child in form.Children)
            if ((int)child.GetValue(Grid.RowProperty) == row) child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Lets a dialog's content scroll in a short window, with the scroll bar beside it instead of over it.</summary>
    private static ScrollViewer Scrolling(FrameworkElement content)
    {
        // Room for focus rings and the scroll bar, taken back outside so that the content stays where it was.
        // Not as padding: a scroll viewer clips its content to the inside of that.
        content.Margin = new Thickness(4, 4, 18, 4);
        return new() { Content = content, Margin = new Thickness(-4, -4, -18, -4), HorizontalScrollMode = ScrollMode.Disabled };
    }

    // ───────────────────────── settings ─────────────────────────

    private bool _askedForDialog;

    /// <summary>A key that is held down asks again and again: one dialog is enough.</summary>
    private async Task OnceAsync(Func<Task> show)
    {
        if (_askedForDialog) return;
        _askedForDialog = true;
        try { await show(); }
        finally { _askedForDialog = false; }
    }

    private Task ShowSettingsAsync() => OnceAsync(SettingsDialogAsync);

    private async Task SettingsDialogAsync()
    {
        var s = Services.Settings.Current;
        var language = s.Language;
        var body = new StackPanel { Spacing = 12 };
        Grid form = null!;
        var dialog = NewDialog(Strings.Settings, Scrolling(body), null, Strings.Close);

        Section(Strings.SettingsAppearance);
        Choice(Strings.Theme, [Strings.ThemeSystem, Strings.ThemeLight, Strings.ThemeDark], (int)s.Theme, (x, i) => x.Theme = (AppTheme)i);
        Choice(Strings.Paper, [Strings.PaperOriginal, Strings.PaperSepia, Strings.PaperNight, Strings.PaperAutomatic], (int)s.PageAppearance,
            (x, i) => x.PageAppearance = (PaperTone)i);
        Choice(Strings.Language, [Strings.LanguageSystem, Strings.LanguageEnglish, Strings.LanguageChinese], (int)s.Language,
            (x, i) => x.Language = (AppLanguage)i);

        Section(Strings.SettingsReading);
        Toggle(Strings.SettingRestoreSession, s.RestoreSession, (x, on) => x.RestoreSession = on);
        Toggle(Strings.HoverPreviews, s.HoverPreviews, (x, on) => x.HoverPreviews = on);
        Toggle(Strings.VimKeys, s.VimKeys, (x, on) => x.VimKeys = on);
        var editor = new TextBox { Text = s.EditorCommand, Style = Resource.Style("CodeField") };
        // An empty field goes back to the default the next time the settings are read.
        editor.LostFocus += (_, _) => SaveEditor();
        var editorRow = new StackPanel { Spacing = 4 };
        editorRow.Children.Add(editor);
        editorRow.Children.Add(Hint(Strings.SettingEditorHint));
        AddRow(form, Strings.SettingEditor, editorRow, editor);

        Section(Strings.SettingsWindows);
        var choose = new Button { Content = Strings.SettingDefaultAppChoose };
        var remove = new HyperlinkButton
        {
            Content = Strings.SettingDefaultAppRemove, Padding = new Thickness(0),
            Visibility = FileAssociation.IsRegistered ? Visibility.Visible : Visibility.Collapsed,
        };
        // Said here, not in a notice: that would come up behind the dialog.
        var outcome = Hint("");
        outcome.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(outcome, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        choose.Click += async (_, _) =>
        {
            try
            {
                FileAssociation.Register();
                remove.Visibility = Visibility.Visible;
                await Windows.System.Launcher.LaunchUriAsync(FileAssociation.SettingsPage);
            }
            catch (Exception ex) { App.Log(ex); Say(Strings.SettingDefaultAppFailed); }
        };
        remove.Click += (_, _) =>
        {
            try
            {
                FileAssociation.Unregister();
                remove.Visibility = Visibility.Collapsed;
                Say(Strings.SettingDefaultAppRemoved);
            }
            catch (Exception ex) { App.Log(ex); Say(Strings.SettingDefaultAppFailed); }
        };
        var defaultApp = new StackPanel { Spacing = 4 };
        defaultApp.Children.Add(choose);
        defaultApp.Children.Add(Hint(Strings.SettingDefaultAppHint));
        defaultApp.Children.Add(remove);
        defaultApp.Children.Add(outcome);
        AddRow(form, Strings.SettingDefaultApp, defaultApp, choose);
        Toggle(Strings.AutoCheckUpdates, s.CheckForUpdates, (x, on) => x.CheckForUpdates = on);

        Root.ActualThemeChanged += Follow;
        await ShowAsync(dialog);
        Root.ActualThemeChanged -= Follow;
        SaveEditor();
        ActiveView?.FocusViewport();
        if (Services.Settings.Current.Language != language) await OfferRestartAsync();

        void Follow(FrameworkElement root, object _) => dialog.RequestedTheme = root.ActualTheme;
        void Say(string text)
        {
            outcome.Text = text;
            outcome.Visibility = Visibility.Visible;
            Announce(outcome);
        }
        void Section(string title)
        {
            var heading = Heading(title);
            if (body.Children.Count > 0) heading.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(heading);
            body.Children.Add(form = NewForm());
        }
        void Choice(string label, string[] options, int selected, Action<AppSettings, int> set)
        {
            var box = NewChoice(options, selected);
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex is >= 0 and var i) Services.Settings.Update(x => set(x, i)); };
            AddRow(form, label, box, box);
        }
        void Toggle(string label, bool isOn, Action<AppSettings, bool> set)
        {
            // The label is the sentence itself, so the row is the switch: no second column.
            var toggle = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = isOn };
            AutomationProperties.SetName(toggle, label);
            toggle.Click += (_, _) => Services.Settings.Update(x => set(x, toggle.IsChecked == true));
            int row = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(toggle, row);
            Grid.SetColumnSpan(toggle, 2);
            form.Children.Add(toggle);
        }
        void SaveEditor()
        {
            string command = editor.Text.Trim();
            if (command.Length == 0) command = AppSettings.DefaultEditorCommand;
            if (command != Services.Settings.Current.EditorCommand) Services.Settings.Update(x => x.EditorCommand = command);
        }
    }

    private static TextBlock Hint(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Style = Resource.Style("CaptionText") };

    // ───────────────────────── document properties ─────────────────────────

    private Task ShowPropertiesAsync() => OnceAsync(PropertiesDialogAsync);

    private async Task PropertiesDialogAsync()
    {
        if (ViewModel.ActiveTab is not { } tab) return;
        var document = tab.Document;
        DocumentProperties p;
        try { p = await document.GetPropertiesAsync(); }
        catch (Exception ex)
        {
            App.Log(ex);
            return;
        }

        var form = NewForm();
        form.RowSpacing = 6;
        Row(Strings.PropFile, tab.FilePath);
        Row(Strings.PropSize, FormatSize(p.FileLength));
        Row(Strings.PropPages, document.PageCount.ToString("N0", Strings.Culture));
        if (tab.PageCount > 0) Row(Strings.PropPageSize, DescribePageSize(document, tab.CurrentPage));
        Row(Strings.PropTitle, p.Title);
        Row(Strings.PropAuthor, p.Author);
        Row(Strings.PropSubject, p.Subject);
        Row(Strings.PropKeywords, p.Keywords);
        Row(Strings.PropCreated, p.Created?.LocalDateTime.ToString("g", Strings.Culture));
        Row(Strings.PropModified, p.Modified?.LocalDateTime.ToString("g", Strings.Culture));
        Row(Strings.PropCreator, p.Creator);
        Row(Strings.PropProducer, p.Producer);
        Row(Strings.PropVersion, p.PdfVersion);
        Row(Strings.PropSecurity, !p.IsEncrypted ? Strings.PropSecurityNone : p.CanPrint ? Strings.PropSecurityEncrypted : Strings.PropSecurityNoPrint);
        await ShowAsync(NewDialog(Strings.Properties, Scrolling(form), null, Strings.Close));
        ActiveView?.FocusViewport();

        void Row(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Margin = new Thickness(0, 6, 0, 0) };
            AddRow(form, label, text);
        }
    }

    private static string FormatSize(long bytes)
    {
        string exact = bytes.ToString("N0", Strings.Culture);
        if (bytes < 1024) return $"{exact} B";
        double size = bytes / 1024.0;
        string unit = "KB";
        if (size >= 1024) { size /= 1024; unit = "MB"; }
        if (size >= 1024) { size /= 1024; unit = "GB"; }
        return $"{size.ToString(size < 10 ? "0.0" : "0", Strings.Culture)} {unit} ({exact} B)";
    }

    private static string DescribePageSize(PdfDocument document, int pageIndex)
    {
        var size = document.PageSizes[pageIndex];
        bool metric = RegionInfo.CurrentRegion.IsMetric;
        double unit = metric ? 25.4 / 72 : 1.0 / 72;
        string format = metric ? "0" : "0.##";
        string text = $"{(size.Width * unit).ToString(format, Strings.Culture)} × {(size.Height * unit).ToString(format, Strings.Culture)} {(metric ? "mm" : "in")}";
        if (PaperName(size) is { } name) text = $"{name}, {text}";
        foreach (var other in document.PageSizes)
            if (Math.Abs(other.Width - size.Width) > 1 || Math.Abs(other.Height - size.Height) > 1) return string.Format(Strings.PropMixedSizes, text);
        return text;
    }

    private static string? PaperName(PdfSize size)
    {
        double w = Math.Min(size.Width, size.Height), h = Math.Max(size.Width, size.Height);
        foreach (var (name, width, height) in (ReadOnlySpan<(string, double, double)>)
            [("A3", 841.9, 1190.6), ("A4", 595.3, 841.9), ("A5", 419.5, 595.3), ("B5", 498.9, 708.7), ("Letter", 612, 792), ("Legal", 612, 1008), ("Tabloid", 792, 1224)])
            if (Math.Abs(w - width) <= 2 && Math.Abs(h - height) <= 2) return name;
        return null;
    }

    // ───────────────────────── notes ─────────────────────────

    private async Task EditNoteAsync(DocumentTab tab, HighlightItem item)
    {
        var box = new TextBox
        {
            Text = item.Note, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            PlaceholderText = Strings.NotePlaceholder, MinHeight = 120, MaxHeight = 280,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, Strings.AddNote);
        var quote = new TextBlock { Text = item.Quote, MaxLines = 3, TextWrapping = TextWrapping.Wrap, Style = Resource.Style("SecondaryText") };
        var panel = new StackPanel { Spacing = 12, Width = FormWidth };
        panel.Children.Add(quote);
        panel.Children.Add(box);
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Resource.Style("ProblemText"), Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(problem, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        panel.Children.Add(problem);
        var dialog = NewDialog(item.HasNote ? Strings.EditNote : Strings.AddNote, panel, Strings.Save, Strings.Cancel);
        dialog.Opened += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectionStart = box.Text.Length; };
        // If it cannot be stored, the editor comes back with what was typed, and with why: a notice would be behind it.
        while (await ShowAsync(dialog) == ContentDialogResult.Primary && !tab.UpdateHighlight(item, note: box.Text, setNote: true))
        {
            // Removed meanwhile, in another window or with the text it was on: all that is left is to copy what was typed.
            bool gone = tab.NotesReady();
            dialog.IsPrimaryButtonEnabled = !gone;
            problem.Text = gone ? Strings.NoteHasNoPlace : Strings.NotesNotReady;
            problem.Visibility = Visibility.Visible;
        }
        ActiveView?.FocusViewport();
    }

    // ───────────────────────── help ─────────────────────────

    private const string ProjectUrl = "https://github.com/amemiya02/pdf-x";

    private Task ShowAboutAsync() => OnceAsync(async () =>
    {
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(new TextBlock { Text = Strings.AppName, Style = Resource.Style("SubtitleText") });
        text.Children.Add(new TextBlock { Text = string.Format(Strings.VersionFormat, CurrentVersion.ToString(3)), Style = Resource.Style("CaptionText") });
        text.Children.Add(new TextBlock { Text = Strings.AboutBody, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        text.Children.Add(new HyperlinkButton { Content = "github.com/amemiya02/pdf-x", NavigateUri = new Uri(ProjectUrl), Padding = new Thickness(0) });

        var panel = new Grid { ColumnSpacing = 16, Width = 380 };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        panel.Children.Add(new Image { Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top, Source = Resource.AppIcon(48) });
        panel.Children.Add(text);
        if (await ShowAsync(NewDialog("", panel, Strings.CheckForUpdates, Strings.Close)) == ContentDialogResult.Primary)
            _ = CheckForUpdatesAsync(manual: true);
    });

    private Task ShowShortcutsAsync() => OnceAsync(async () =>
    {
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8, Width = FormWidth };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        foreach (var command in Commands.All)
            if (command.Shortcut.Length > 0) Row(command.Shortcut, command.FullTitle);
        Row("Alt+1…9", Strings.NumberedDocument);
        Row("Tab", Strings.NextField);
        Row(Strings.DoubleClick, Strings.InverseSearch);
        if (Services.Settings.Current.VimKeys)
        {
            var heading = Heading(Strings.VimKeys);
            heading.Margin = new Thickness(0, 12, 0, 0);
            Place(heading, NextRow(), 0);
            Grid.SetColumnSpan(heading, 2);
            foreach (var (keys, description) in Strings.VimCheatSheet) Row(keys, description);
        }

        await ShowAsync(NewDialog(Strings.KeyboardShortcuts, Scrolling(grid), null, Strings.Close));

        int NextRow()
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            return grid.RowDefinitions.Count - 1;
        }
        void Place(FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
        void Row(string keys, string description)
        {
            int row = NextRow();
            Place(new Border { Style = Resource.Style("KeyCap"), Child = new TextBlock { Text = keys, Style = Resource.Style("CaptionText") } }, row, 0);
            Place(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, row, 1);
        }
    });
}
