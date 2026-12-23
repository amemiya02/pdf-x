using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfX.Core;
using PdfX.ViewModels;

namespace PdfX;

// What the commands do, where it takes more than a line.
public sealed partial class MainWindow
{
    private static void ToggleRuler() => Services.Settings.Update(s => s.RulerEnabled = !s.RulerEnabled);

    // ───────────────────────── pages ─────────────────────────

    /// <summary>The page box in the title bar, or the palette when that is out of sight.</summary>
    private void AskForPage()
    {
        if (_fullScreen) Palette.Show(":");
        else PageBox.Focus(FocusState.Keyboard);
    }

    private void PageBox_GotFocus(object sender, RoutedEventArgs e) => PageBox.SelectAll();
    private void PageBox_LostFocus(object sender, RoutedEventArgs e) => ShowPageName();

    private void PageBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || ViewModel.ActiveTab is not { } tab) return;
        e.Handled = true;
        // Left as it was. Looked for, it might be found on another page: a name can be printed on several.
        if (PageBox.Text == ViewModel.PageName) { ActiveView?.FocusViewport(); return; }
        if (tab.FindPage(PageBox.Text) is not { } page)
        {
            Notify(string.Format(Strings.TypePageFormat, tab.PageCount));
            PageBox.SelectAll();
            return;
        }
        tab.GoToPage(page);
        ActiveView?.FocusViewport();
    }

    /// <summary>What is being typed stays, whatever page scrolls by meanwhile.</summary>
    private void ShowPageName()
    {
        if (PageBox.FocusState == FocusState.Unfocused) PageBox.Text = ViewModel.PageName;
        // As wide as the last page's number, so that it does not twitch while reading.
        PageBox.Width = 20 + 8 * Math.Clamp(Math.Max(ViewModel.PageName.Length, ViewModel.PageTotal.Length - 2), 2, 8);
    }

    // ───────────────────────── window ─────────────────────────

    private void ToggleFullScreen()
    {
        _fullScreen = !_fullScreen;
        AppWindow.SetPresenter(_fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        Root.RowDefinitions[0].Height = _fullScreen ? new GridLength(0) : (GridLength)Application.Current.Resources["TitleBarRowHeight"];
        TitleRow.Visibility = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        SidebarToggle.Visibility = !_fullScreen && ViewModel.HasDocument ? Visibility.Visible : Visibility.Collapsed;
        foreach (var view in _views.Values) view.ShowsPageWhileMoving = _fullScreen;
        UpdateSidebar(animate: false);
        SetDeskSeam(_deskSeam);
        UpdateTitleBar();
        if (!_fullScreen) LimitSize(Scale);
        if (_fullScreen && !IsPresenting) Notify(Strings.LeaveFullScreenHint);
    }

    /// <summary>
    /// Text is bound at compile time, so a new language takes a restart. Offer one straight away:
    /// the session comes back exactly as it was.
    /// </summary>
    private async Task OfferRestartAsync()
    {
        if (Strings.Resolve(Services.Settings.Current.Language) == Strings.Effective) return; // already showing it
        string text = Services.Settings.Current.RestoreSession ? Strings.RestartBody : Strings.RestartBodyPlain;
        if (await ShowAsync(NewDialog(Strings.RestartTitle, Paragraph(text), Strings.RestartNow, Strings.Later)) != ContentDialogResult.Primary) return;
        _restartAfterClose = true;
        CloseWhenIdle();
    }

    // ───────────────────────── files ─────────────────────────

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
        catch (Exception ex) { App.Log(ex); }
    }

    private async Task ExportNotesAsync(DocumentTab tab)
    {
        if (!tab.NotesReady() || Services.Notes.TryGetLoaded(tab.Document.DocumentId) is not { Highlights.Count: > 0 } notes) return;
        if (await PickSavePathAsync(tab.Title + Strings.NotesSuffix, "Markdown", ".md") is not { } target) return;
        try
        {
            await File.WriteAllTextAsync(target, MarkdownExporter.Export(notes, tab.Document.Title ?? tab.Title));
            NotifySaved(target);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            NotifyProblem(string.Format(Strings.SaveFailedFormat, Path.GetFileName(target)));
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
        catch (Exception ex)
        {
            App.Log(ex);
            NotifyProblem(Strings.SyncTexFailed);
        }
    }

    private async Task ForwardSearchAsync(DocumentTab tab, ForwardSearchRequest request)
    {
        if (!Services.SyncTex.IsAvailable) { Notify(Strings.SyncTexMissing); return; }
        try
        {
            var target = await Services.SyncTex.ForwardAsync(tab.FilePath, request.TexPath, request.Line, request.Column);
            if (target is null) { Notify(Strings.SyncTexNoMatch); return; }
            tab.Show(target.PageIndex, new PdfRect(target.X, target.Y, target.Width, target.Height));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            NotifyProblem(Strings.SyncTexLookupFailed);
        }
    }
}
