using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfX.Workspace.Updates;

namespace PdfX;

// Updates: a quiet check against the project's GitHub releases, a chip in the title strip when
// there is something newer, and an in-place install that ends in a restart.
public sealed partial class MainWindow
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(20);

    private UpdateInfo? _update;
    private bool _checkingForUpdates;
    private bool _installingUpdate;
    private bool _swappingFiles;

    private static Version CurrentVersion =>
        UpdateFeed.Normalize(typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 1, 0));

    private static string PackageArchitecture =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    private void InitializeUpdates()
    {
        // The build this one replaced is kept for a little while: if the new one cannot even
        // stay up, the previous files are still there under .update\old.
        string appDirectory = AppContext.BaseDirectory;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
            if (!_installingUpdate) UpdateInstaller.CleanUp(appDirectory); // never under a download in progress
        });

        // Closing the window while files are being swapped would leave half of each build.
        AppWindow.Closing += (_, e) => { if (_swappingFiles) e.Cancel = true; };

        // Say so once when the app comes back as a newer version.
        string running = CurrentVersion.ToString(3);
        string? previous = Services.Settings.Current.LastRunVersion;
        if (previous != running)
        {
            Services.Settings.Update(s => s.LastRunVersion = running);
            if (Version.TryParse(previous, out var before) && UpdateFeed.IsNewer(CurrentVersion, before))
                Root.Loaded += (_, _) => Notify(string.Format(Strings.UpdatedToFormat, running));
        }

        _ = CheckOnStartupAsync();
    }

    private async Task CheckOnStartupAsync()
    {
        var settings = Services.Settings.Current;
        if (!settings.CheckForUpdates) return;

        // Ask at most about once a day — unless the last answer was "there is a newer version",
        // in which case the chip should be back on every start until it is installed.
        bool due = settings.LastUpdateCheckUtc is not { } last || DateTime.UtcNow - last > CheckInterval || last > DateTime.UtcNow;
        bool pending = Version.TryParse(settings.KnownLatestVersion, out var known) && UpdateFeed.IsNewer(known, CurrentVersion);
        if (!due && !pending) return;

        await Task.Delay(TimeSpan.FromSeconds(4)); // never compete with opening the reader's documents
        // Read the switch again: it may have been turned off while waiting.
        if (!_closed && Services.Settings.Current.CheckForUpdates) await CheckForUpdatesAsync(manual: false);
    }

    /// <summary>Asks GitHub for the latest release. A manual check reports its result; a background one only shows the chip.</summary>
    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_checkingForUpdates || _installingUpdate) return;
        _checkingForUpdates = true;
        try
        {
            if (manual) Notify(Strings.CheckingForUpdates);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var latest = await UpdateFeed.FetchLatestAsync(Services.Http, PackageArchitecture, timeout.Token);
            if (_closed) return;

            Services.Settings.Update(s =>
            {
                s.LastUpdateCheckUtc = DateTime.UtcNow;
                s.KnownLatestVersion = latest?.Version.ToString(3);
            });

            if (latest is not null && UpdateFeed.IsNewer(latest.Version, CurrentVersion))
            {
                _update = latest;
                ViewModel.UpdateVersion = latest.Version.ToString(3);
                if (manual) await ShowUpdateAsync();
            }
            else
            {
                _update = null;
                ViewModel.UpdateVersion = "";
                if (manual) Notify(string.Format(Strings.UpToDateFormat, CurrentVersion.ToString(3)));
            }
        }
        catch (Exception ex)
        {
            // Offline, rate-limited, blocked by a proxy: only worth mentioning if the reader asked.
            if (manual && !_closed)
            {
                App.Log(ex);
                Notify(Strings.UpdateCheckFailed);
            }
        }
        finally
        {
            _checkingForUpdates = false;
        }
    }

    private void UpdateButton_Click(object sender, RoutedEventArgs e) => _ = ShowUpdateAsync();

    /// <summary>Describes the available version and offers to install it.</summary>
    private async Task ShowUpdateAsync()
    {
        try
        {
            await ShowUpdateCoreAsync();
        }
        catch (Exception ex)
        {
            App.Log(ex); // nothing awaits this task; do not let a failure vanish
        }
    }

    private async Task ShowUpdateCoreAsync()
    {
        if (_update is not { } update || _installingUpdate) return;

        string appDirectory = AppContext.BaseDirectory;
        bool installable = update.Package is not null && UpdateInstaller.CanUpdateInPlace(appDirectory);

        var panel = new StackPanel { Spacing = 10, Width = 420 };
        panel.Children.Add(new TextBlock
        {
            Text = string.Format(Strings.UpdateCurrentFormat, CurrentVersion.ToString(3)),
            Style = Resource.Style("CaptionText"),
        });

        string notes = PlainNotes(update.Notes);
        if (notes.Length > 0)
        {
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = 220,
                Padding = new Thickness(0, 0, 14, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 20, IsTextSelectionEnabled = true },
            });
        }
        if (!installable)
        {
            panel.Children.Add(new TextBlock
            {
                Text = update.Package is null ? Strings.UpdateNoPackage : Strings.UpdateNotWritable,
                TextWrapping = TextWrapping.Wrap,
                Style = Resource.Style("CaptionText"),
            });
        }
        panel.Children.Add(new HyperlinkButton
        {
            Content = Strings.ReleaseNotes, NavigateUri = update.PageUrl, Padding = new Thickness(0),
        });

        var dialog = NewDialog(string.Format(Strings.UpdateAvailableFormat, update.Version.ToString(3)), panel,
            installable ? Strings.InstallAndRestart : Strings.OpenDownloadPage, Strings.Later);
        if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;

        if (installable) await InstallUpdateAsync(update, update.Package!, appDirectory);
        else await Windows.System.Launcher.LaunchUriAsync(update.PageUrl);
    }

    private async Task InstallUpdateAsync(UpdateInfo update, UpdatePackage package, string appDirectory)
    {
        if (_installingUpdate) return;
        if (_outputBusy) { Notify(Strings.JobRunning); return; } // it ends with a restart
        if (!await MayDropEntriesAsync(_ => true) || _installingUpdate) return;
        _installingUpdate = true;

        var status = new TextBlock { Text = string.Format(Strings.DownloadingFormat, 0) };
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Width = 360 };
        var panel = new StackPanel { Spacing = 12, Width = 360 };
        panel.Children.Add(status);
        panel.Children.Add(bar);
        var dialog = NewDialog(string.Format(Strings.UpdatingToFormat, update.Version.ToString(3)), panel, null, Strings.Cancel);
        dialog.DefaultButton = ContentDialogButton.None; // Cancel should not look like the thing to press

        using var cancel = new CancellationTokenSource();
        bool replacing = false, installed = false, finished = false;
        Exception? failure = null;

        // Once files are being swapped the step must run to its end (or roll back by itself);
        // the dialog stays until it has.
        dialog.Closing += (_, e) =>
        {
            if (replacing && !finished) e.Cancel = true;
            else cancel.Cancel(); // closing during the download is a cancel, effective before the swap can start
        };

        var progress = new Progress<double>(value =>
        {
            if (replacing) return;
            bar.Value = Math.Clamp(value, 0, 1);
            status.Text = string.Format(Strings.DownloadingFormat, (int)Math.Floor(Math.Clamp(value, 0, 1) * 100));
        });

        async Task RunAsync()
        {
            try
            {
                // The verified file stays open and locked until it has been unpacked.
                await using var zip = await UpdateInstaller.DownloadAsync(Services.Http, package, appDirectory, progress, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();

                replacing = true;
                _swappingFiles = true;
                status.Text = Strings.Installing;
                bar.IsIndeterminate = true;
                await Task.Run(() => UpdateInstaller.Apply(UpdateInstaller.Extract(zip, appDirectory), appDirectory));
                installed = true;
            }
            catch (OperationCanceledException)
            {
                // The reader pressed Cancel during the download.
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                finished = true;
                _swappingFiles = false;
                dialog.Hide();
            }
        }

        Task? work = null;
        dialog.Opened += (_, _) => work ??= RunAsync();
        await ShowAsync(dialog);
        cancel.Cancel();
        if (work is not null) await work;
        _installingUpdate = false;

        if (installed)
        {
            // The files on disk are the new build now; this process must not keep running on them.
            _restartAfterClose = true;
            Close();
            return;
        }

        foreach (var tab in ViewModel.Tabs) tab.KeepEntries(); // the window stays open after all
        if (failure is null) return; // cancelled
        App.Log(failure);
        _ = Task.Run(() => UpdateInstaller.CleanUp(appDirectory));
        var body = new TextBlock { Text = Strings.UpdateFailedBody, TextWrapping = TextWrapping.Wrap, Width = 380 };
        if (await ShowAsync(NewDialog(Strings.UpdateFailedTitle, body, Strings.OpenDownloadPage, Strings.Close)) == ContentDialogResult.Primary)
            await Windows.System.Launcher.LaunchUriAsync(update.PageUrl);
    }

    /// <summary>Release notes are Markdown; shown as plain text, lightly tidied and capped.</summary>
    private static string PlainNotes(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var text = new StringBuilder();
        foreach (string raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.StartsWith("**SHA-256**", StringComparison.Ordinal)) continue; // a checksum is not reading matter
            string trimmed = line.TrimStart('#', ' ');
            if (line.StartsWith('#')) line = trimmed;
            else if (line.StartsWith("- ", StringComparison.Ordinal)) line = "•  " + line[2..];
            text.Append(line.Replace("**", "").Replace("`", "")).Append('\n');
            if (text.Length > 1600) { text.Append('…'); break; }
        }
        return text.ToString().Trim();
    }
}
