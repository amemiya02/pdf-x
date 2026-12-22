using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfX.Core;
using PdfX.ViewModels;

namespace PdfX;

// Settings and document properties, and the plain two-column form they share with printing.
public sealed partial class MainWindow
{
    private const double FormWidth = 440;

    private static Grid NewForm()
    {
        var form = new Grid { ColumnSpacing = 20, RowSpacing = 14, Width = FormWidth };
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
        var body = new StackPanel { Spacing = 14 };
        Grid form = null!;
        var dialog = NewDialog(Strings.Settings, Scrolling(body), null, Strings.Close);

        Section(Strings.SettingsAppearance);
        Choice(Strings.SettingTheme, [Strings.ThemeSystem, Strings.ThemeLight, Strings.ThemeDark], (int)s.Theme, i => SetTheme((AppTheme)i));
        Choice(Strings.Language, [Strings.LanguageSystem, Strings.LanguageEnglish, Strings.LanguageChinese], (int)s.Language,
            i => Services.Settings.Update(x => x.Language = (AppLanguage)i));
        Choice(Strings.Paper, [Strings.PaperOriginal, Strings.PaperSepia, Strings.PaperNight], (int)s.PageAppearance, i => SetPaper((PaperTone)i));
        Toggle(Strings.SettingNightFollows, s.NightPaperFollowsDarkTheme, on => Services.Settings.Update(x => x.NightPaperFollowsDarkTheme = on));

        Section(Strings.SettingsReading);
        Choice(Strings.PageLayout, [Strings.LayoutSingle, Strings.LayoutTwoPage, Strings.LayoutBook], (int)s.PageSpread, i => SetSpread((PageSpreadMode)i));
        Choice(Strings.SettingDefaultZoom, [Strings.FitWidth, Strings.FitPage, Strings.ActualSize], (int)s.DefaultZoom,
            i => Services.Settings.Update(x => x.DefaultZoom = (DefaultZoomMode)i));
        Toggle(Strings.SettingSmoothScrolling, s.SmoothScrolling, on => Services.Settings.Update(x => x.SmoothScrolling = on));
        Toggle(Strings.HoverPreviews, s.HoverPreviews, on => Services.Settings.Update(x => x.HoverPreviews = on));
        Toggle(Strings.VimKeys, s.VimKeys, on => Services.Settings.Update(x => x.VimKeys = on));

        Section(Strings.SettingsFiles);
        Toggle(Strings.SettingRestoreSession, s.RestoreSession, on => Services.Settings.Update(x => x.RestoreSession = on));
        Toggle(Strings.SettingReload, s.ReloadChangedFiles, on => Services.Settings.Update(x => x.ReloadChangedFiles = on));
        var size = PrintSizeBox();
        size.SelectionChanged += (_, _) => Services.Settings.Update(x => x.PrintSize = (PrintSize)Math.Max(0, size.SelectedIndex));
        AddRow(form, Strings.SettingPrintSize, size, size);
        var editor = new TextBox { Text = s.EditorCommand, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, IsSpellCheckEnabled = false };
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
        choose.Click += async (_, _) =>
        {
            try
            {
                FileAssociation.Register();
                remove.Visibility = Visibility.Visible;
                await Windows.System.Launcher.LaunchUriAsync(FileAssociation.SettingsPage);
            }
            catch (Exception ex) { App.Log(ex); Notify(Strings.SettingDefaultAppFailed); }
        };
        remove.Click += (_, _) =>
        {
            try
            {
                FileAssociation.Unregister();
                remove.Visibility = Visibility.Collapsed;
                Notify(Strings.SettingDefaultAppRemoved);
            }
            catch (Exception ex) { App.Log(ex); Notify(Strings.SettingDefaultAppFailed); }
        };
        var defaultApp = new StackPanel { Spacing = 6 };
        defaultApp.Children.Add(choose);
        defaultApp.Children.Add(Hint(Strings.SettingDefaultAppHint));
        defaultApp.Children.Add(remove);
        AddRow(form, Strings.SettingDefaultApp, defaultApp, choose);
        Toggle(Strings.AutoCheckUpdates, s.CheckForUpdates, on => Services.Settings.Update(x => x.CheckForUpdates = on));

        Root.ActualThemeChanged += Follow;
        await ShowAsync(dialog);
        Root.ActualThemeChanged -= Follow;
        SaveEditor();
        ActiveView?.FocusViewport();
        if (Services.Settings.Current.Language != language) await SetLanguageAsync(Services.Settings.Current.Language); // offers a restart

        void Follow(FrameworkElement root, object _) => dialog.RequestedTheme = root.ActualTheme;
        void Section(string title)
        {
            body.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, body.Children.Count == 0 ? 0 : 10, 0, 0) });
            body.Children.Add(form = NewForm());
        }
        void Choice(string label, string[] options, int selected, Action<int> set)
        {
            var box = NewChoice(options, selected);
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) set(box.SelectedIndex); };
            AddRow(form, label, box, box);
        }
        void Toggle(string label, bool on, Action<bool> set)
        {
            // The label is the sentence itself, so the row is the switch: no second column.
            var toggle = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = on };
            AutomationProperties.SetName(toggle, label);
            toggle.Click += (_, _) => set(toggle.IsChecked == true);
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
}
