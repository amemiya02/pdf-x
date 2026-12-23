using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfX.Core;
using PdfX.Core.Printing;
using PdfX.ViewModels;

namespace PdfX;

// What leaves the app: printouts and saved copies. Both run in the background, one at a time, with
// a small card that shows progress and can stop them; reading goes on meanwhile.
public sealed partial class MainWindow
{
    private CancellationTokenSource? _job; // while the progress card is up
    private bool _outputBusy;              // from the first question to the last page
    private bool _jobSucceeded, _closeAfterJob, _askingToClose;
    private string? _lastPrinter;

    private void InitializeOutput()
    {
        Motion.AttachEntrance(JobCard, new System.Numerics.Vector2(0, 8));
        // The pages are produced by this process: closing now would cut the job short.
        AppWindow.Closing += (sender, e) =>
        {
            if (_job is null && !ViewModel.Tabs.Any(t => t.HasUnsavedEntries)) return;
            e.Cancel = true;
            _ = _job is null ? CloseAsync() : AskToCloseLaterAsync();
        };
    }

    private async Task AskToCloseLaterAsync()
    {
        if (_askingToClose) return;
        _askingToClose = true;
        _closeAfterJob = false; // open again until answered: the window must not go away under the question
        JobHint.Visibility = Visibility.Collapsed;
        try
        {
            bool close = await ShowAsync(NewDialog(Strings.CloseLaterTitle, Paragraph(Strings.CloseLaterBody), Strings.CloseLater, Strings.KeepOpen)) == ContentDialogResult.Primary;
            if (!close) CancelClose();
            else if (_job is not null || _jobSucceeded) CloseWhenIdle(); // after a failure the message is worth staying for
        }
        catch (Exception ex) { App.Log(ex); }
        finally { _askingToClose = false; }
    }

    /// <summary>
    /// Closes the window, after the running job if there is one. Closing from code does not pass
    /// through <c>AppWindow.Closing</c>, so it has to look for itself.
    /// </summary>
    private void CloseWhenIdle()
    {
        if (_job is null) { _ = CloseAsync(); return; }
        _closeAfterJob = true;
        JobHint.Visibility = Visibility.Visible;
    }

    private void CancelClose()
    {
        _closeAfterJob = _restartAfterClose = false;
        JobHint.Visibility = Visibility.Collapsed;
    }

    /// <summary>Runs one printout or copy from its first question to its end. A second one has to wait.</summary>
    private async Task OutputAsync(DocumentTab? tab, Func<DocumentTab, Task> run)
    {
        if (tab is null) return;
        if (_outputBusy)
        {
            if (_job is not null) Notify(Strings.JobRunning);
            return;
        }
        _outputBusy = true;
        try
        {
            await tab.CommitEntriesAsync(); // with what is being typed right now
            await run(tab);
        }
        catch (Exception ex) { App.Log(ex); }
        finally { _outputBusy = false; }
    }

    private Task PrintAsync() => OutputAsync(ViewModel.ActiveTab, PrintCoreAsync);
    private Task SaveCopyAsync() => SaveCopyAsync(ViewModel.ActiveTab);
    private Task SaveCopyAsync(DocumentTab? tab) => OutputAsync(tab, SaveCopyCoreAsync);

    /// <summary>Shows the progress card while <paramref name="work"/> runs. False when it was cancelled or failed.</summary>
    private async Task<bool> RunJobAsync(string text, string failure, Func<CancellationToken, Task> work, string? cancelled = null)
    {
        using var cts = _job = new CancellationTokenSource();
        JobText.Text = text;
        JobProgress.IsIndeterminate = true;
        AutomationProperties.SetName(JobProgress, text);
        JobCancel.IsEnabled = true;
        JobCard.Visibility = Visibility.Visible;
        Announce(JobText);
        _jobSucceeded = false;
        try
        {
            await work(cts.Token);
            return _jobSucceeded = true;
        }
        catch (OperationCanceledException)
        {
            if (cancelled is not null) Notify(cancelled);
            return false;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            NotifyProblem(failure);
            return false;
        }
        finally
        {
            _job = null;
            JobCard.Visibility = Visibility.Collapsed;
            // Something went wrong or was stopped: stay, so that the message is seen.
            if (_closeAfterJob)
            {
                if (_jobSucceeded) DispatcherQueue.TryEnqueue(() => _ = CloseAsync());
                else CancelClose();
            }
        }
    }

    private void JobCancel_Click(object sender, RoutedEventArgs e)
    {
        JobCancel.IsEnabled = false;
        _job?.Cancel();
    }

    // ───────────────────────── printing ─────────────────────────

    private async Task PrintCoreAsync(DocumentTab tab)
    {
        string[] printers;
        string? preferred;
        try
        {
            if (!(await tab.Document.GetPropertiesAsync()).CanPrint) { Notify(Strings.PrintNotAllowed); return; }
            (printers, preferred) = await Task.Run(() => (PrinterDevice.Installed().ToArray(), _lastPrinter ?? PrinterDevice.DefaultName()));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            NotifyProblem(Strings.PrintFailed);
            return;
        }
        if (printers.Length == 0) { Notify(Strings.NoPrinters); return; }

        PrinterDevice? device = null;
        int opening = 0;

        var printer = NewChoice(printers, Array.IndexOf(printers, preferred));
        var preferences = new HyperlinkButton { Content = Strings.PrinterPreferences, Padding = new Thickness(0), IsEnabled = false };
        var all = new RadioButton { Content = $"{Strings.PagesAll} ({tab.PageCount})", GroupName = "pages", IsChecked = true, MinWidth = 0 };
        var current = new RadioButton { Content = Strings.PagesCurrent(tab.CurrentPage + 1, tab.LabelOf(tab.CurrentPage)), GroupName = "pages", MinWidth = 0 };
        var chosen = new RadioButton { Content = Strings.PagesRange, GroupName = "pages", MinWidth = 0 };
        var range = new TextBox { PlaceholderText = Strings.PagesRangeHint, IsEnabled = false };
        AutomationProperties.SetName(range, Strings.PagesRange);
        var copies = new NumberBox
        {
            Value = 1, Minimum = 1, Maximum = 999, SmallChange = 1, HorizontalAlignment = HorizontalAlignment.Left, Width = 140,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        var sides = NewChoice([Strings.TwoSidedOff, Strings.TwoSidedLong, Strings.TwoSidedShort], 0);
        var size = NewChoice([Strings.PrintScaleShrink, Strings.PrintScaleFit, Strings.PrintScaleActual], (int)Services.Settings.Current.PrintSize);
        var problem = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Style = Resource.Style("ProblemText"),
        };
        AutomationProperties.SetLiveSetting(problem, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        var pageChoice = new StackPanel { Spacing = 2 };
        pageChoice.Children.Add(all);
        pageChoice.Children.Add(current);
        pageChoice.Children.Add(chosen);
        pageChoice.Children.Add(range);
        foreach (var choice in new[] { all, current, chosen }) AutomationProperties.SetName(choice, $"{Strings.PagesToPrint}: {choice.Content}");

        var printerChoice = new StackPanel { Spacing = 6 };
        printerChoice.Children.Add(printer);
        printerChoice.Children.Add(preferences);

        var form = NewForm();
        AddRow(form, Strings.Printer, printerChoice, printer);
        AddRow(form, Strings.PagesToPrint, pageChoice);
        AddRow(form, Strings.Copies, copies, copies);
        var sidesRow = AddRow(form, Strings.TwoSided, sides, sides);
        AddRow(form, Strings.PrintScale, size, size);
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(form);
        body.Children.Add(problem);

        var dialog = NewDialog(string.Format(Strings.PrintTitleFormat, tab.Title), Scrolling(body), Strings.PrintAction, Strings.Cancel);
        dialog.IsPrimaryButtonEnabled = false;

        IReadOnlyList<int>? pages = null;
        bool inPreferences = false;
        void Check()
        {
            range.IsEnabled = chosen.IsChecked == true;
            bool valid = true;
            if (chosen.IsChecked == true) valid = PageRanges.TryParse(range.Text, tab.PageCount, out pages);
            else pages = current.IsChecked == true ? new[] { tab.CurrentPage } : Enumerable.Range(0, tab.PageCount).ToArray();
            // An empty field is not a mistake yet.
            Problem(valid || range.Text.Length == 0 ? null : Strings.PagesRangeInvalid(tab.PageCount));
            dialog.IsPrimaryButtonEnabled = valid && device is not null && !inPreferences;
        }
        void Problem(string? text)
        {
            if (problem.Text == (text ?? "")) return;
            problem.Text = text ?? "";
            problem.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
            if (text is not null) Announce(problem);
        }

        async void OpenPrinter()
        {
            int request = ++opening;
            device = null;
            preferences.IsEnabled = false;
            Check();
            if (printer.SelectedIndex < 0) return;
            string name = printers[printer.SelectedIndex];
            PrinterDevice? opened = null;
            try { opened = await Task.Run(() => PrinterDevice.Open(name)); }
            catch (Exception ex) { App.Log(ex); }
            if (request != opening) return; // another printer has been picked since
            device = opened;
            preferences.IsEnabled = opened is not null;
            SetRowVisible(form, sidesRow, opened?.SupportsDuplex == true);
            sides.SelectedIndex = opened is null ? 0 : (int)opened.Duplex - 1;
            Check();
            if (opened is null) Problem(Strings.PrintFailed);
        }

        printer.SelectionChanged += (_, _) => OpenPrinter();
        all.Checked += (_, _) => Check();
        current.Checked += (_, _) => Check();
        chosen.Checked += (_, _) => { Check(); range.Focus(FocusState.Programmatic); };
        range.TextChanged += (_, _) => Check();
        preferences.Click += async (_, _) =>
        {
            if (device is not { } target) return;
            nint owner = WinRT.Interop.WindowNative.GetWindowHandle(this);
            preferences.IsEnabled = false;
            inPreferences = true; // they edit the settings this printout would use
            Check();
            try
            {
                if (await OnOwnThreadAsync(() => target.ShowPreferences(owner)) && ReferenceEquals(target, device))
                    sides.SelectedIndex = (int)target.Duplex - 1;
            }
            catch (Exception ex) { App.Log(ex); }
            inPreferences = false;
            preferences.IsEnabled = device is not null;
            Check();
        };
        OpenPrinter();

        if (await ShowAsync(dialog) != ContentDialogResult.Primary || device is not { } chosenDevice || pages is not { Count: > 0 }) return;
        _lastPrinter = chosenDevice.Name;
        var printSize = (PrintSize)Math.Max(0, size.SelectedIndex); // for the next time, too
        if (Services.Settings.Current.PrintSize != printSize) Services.Settings.Update(s => s.PrintSize = printSize);

        string? file = null;
        if (chosenDevice.AsksForFile)
        {
            string kind = chosenDevice.FileExtension switch { ".pdf" => "PDF", ".oxps" => "XPS", _ => Strings.PrinterFile };
            if ((file = await PickSavePathAsync(tab.Title + Strings.PrintedSuffix, kind, chosenDevice.FileExtension)) is null) return;
        }

        int copyCount = double.IsNaN(copies.Value) ? 1 : (int)copies.Value;
        var duplex = (DuplexMode)(Math.Max(0, sides.SelectedIndex) + 1);
        var scaling = (PrintScaling)(int)printSize;
        bool everything = all.IsChecked == true;
        bool sent = await RunJobAsync(string.Format(Strings.PrintingFormat, 1, pages.Count), Strings.PrintFailed, ct => FromCurrentFileAsync(tab, async () =>
        {
            // Held for the whole job, which goes on when the tab is closed or shows a newer revision.
            var document = tab.Document.AddRef();
            nint hdc = 0;
            try
            {
                int count = document.PageCount;
                var selected = everything ? Enumerable.Range(0, count).ToArray() : pages.Where(p => p < count).ToArray();
                if (selected.Length == 0) throw new IOException("None of the chosen pages is left.");
                var sheets = await Task.Run(() =>
                {
                    if (chosenDevice.SupportsDuplex) chosenDevice.Duplex = duplex;
                    var order = chosenDevice.PrepareCopies(selected, copyCount);
                    hdc = chosenDevice.CreateContext();
                    return order;
                }, ct);
                var progress = new Progress<int>(done =>
                {
                    JobProgress.IsIndeterminate = false;
                    JobProgress.Maximum = sheets.Count;
                    JobProgress.Value = done;
                    JobText.Text = string.Format(Strings.PrintingFormat, Math.Min(done + 1, sheets.Count), sheets.Count);
                });
                await document.PrintAsync(new PrintJob(hdc, sheets, tab.Title, scaling, file), progress, ct);
            }
            finally
            {
                if (hdc != 0) PrinterDevice.DeleteContext(hdc);
                document.Release();
            }
        }, ct), Strings.PrintCancelled);
        if (!sent) return;
        if (file is null) Notify(string.Format(Strings.PrintedFormat, tab.Title, chosenDevice.Name));
        else NotifySaved(file);
    }

    /// <summary>Printer drivers show Win32 dialogs with their own message loop, which must not run inside a XAML handler.</summary>
    private static Task<T> OnOwnThreadAsync<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "pdf-x printer preferences" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    // ───────────────────────── saving a copy ─────────────────────────

    private async Task SaveCopyCoreAsync(DocumentTab tab)
    {
        if (!tab.NotesReady()) return; // or the copy would silently go without them
        bool withHighlights = Annotations(tab).Count > 0;
        if (withHighlights)
        {
            var include = new CheckBox { Content = Strings.IncludeHighlights, IsChecked = true };
            var body = new StackPanel { Spacing = 4, Width = 380 };
            body.Children.Add(include);
            body.Children.Add(new TextBlock
            {
                Text = Strings.IncludeHighlightsHint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 0),
                Style = Resource.Style("CaptionText"),
            });
            if (await ShowAsync(NewDialog(Strings.SaveCopyTitle, body, Strings.ChooseLocation, Strings.Cancel)) != ContentDialogResult.Primary) return;
            withHighlights = include.IsChecked == true;
        }

        if (await PickSavePathAsync(tab.Title + Strings.CopySuffix, "PDF", ".pdf") is not { } target) return;
        string name = Path.GetFileName(target);
        bool saved = await RunJobAsync(Strings.SavingCopy, string.Format(Strings.SaveFailedFormat, name), ct =>
            FromCurrentFileAsync(tab, () => tab.Document.SaveCopyAsync(target, withHighlights ? Annotations(tab) : [], ct), ct));
        if (saved) NotifySaved(target);
    }

    private void NotifySaved(string path) =>
        Notify(string.Format(Strings.SavedFormat, Path.GetFileName(path)), Strings.ShowInFolder, () => RevealInExplorer(path));

    /// <summary>The highlights that have a place in the document, as PDF annotations.</summary>
    private static List<HighlightAnnotation> Annotations(DocumentTab tab)
    {
        var list = new List<HighlightAnnotation>(tab.Highlights.Count);
        foreach (var item in tab.Highlights)
        {
            var m = item.Model;
            if (m.Detached || m.Rects.Count == 0) continue;
            var ink = Inks.Swatch(m.Color);
            list.Add(new HighlightAnnotation(m.PageIndex, m.Rects.Select(r => new PdfRect(r.X, r.Y, r.W, r.H)).ToArray(),
                (uint)(ink.R << 16 | ink.G << 8 | ink.B), m.Note));
        }
        return list;
    }

    /// <summary>
    /// Runs work that reads the document's file again. If that has been rewritten since it was opened,
    /// the tab is reloaded first, so that what leaves the app is what is on screen. A form loses what was
    /// filled in by that; then there is nothing left to go on with.
    /// </summary>
    private async Task FromCurrentFileAsync(DocumentTab tab, Func<Task> work, CancellationToken ct)
    {
        try { await work(); }
        catch (PdfFileChangedException)
        {
            bool filledIn = tab.Document.IsFilledIn;
            if (!await tab.MatchFileAsync().WaitAsync(ct)) throw;
            if (filledIn)
            {
                Notify(Strings.StoppedByReload);
                throw new OperationCanceledException();
            }
            await work();
        }
    }

    /// <summary>Asks where to save. Null when the user backed out, or chose a document that is open: it would be destroyed.</summary>
    private async Task<string?> PickSavePathAsync(string suggestedName, string kind, string extension)
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id) { SuggestedFileName = suggestedName };
            picker.FileTypeChoices.Add(kind, [extension]);
            if ((await picker.PickSaveFileAsync())?.Path is not { } path) return null;
            foreach (var document in ViewModel.Tabs.Select(t => t.Document).ToArray())
            {
                if (!await Task.Run(() => document.IsFile(path))) continue;
                Notify(Strings.SaveOverOpenFile);
                return null;
            }
            return path;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return null;
        }
    }
}
