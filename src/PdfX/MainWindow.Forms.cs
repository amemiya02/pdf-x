using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfX.ViewModels;

namespace PdfX;

// Forms that have been filled in. The entries live in the open document only, until a copy is saved:
// whatever would drop them asks first.
public sealed partial class MainWindow
{
    private bool _askingAboutEntries;

    private async Task CloseTabAsync(DocumentTab? tab)
    {
        if (tab is not null && await MayDropEntriesAsync(t => ReferenceEquals(t, tab))) ViewModel.CloseTab(tab);
    }

    private async Task CloseOtherTabsAsync(DocumentTab keep)
    {
        if (await MayDropEntriesAsync(t => !ReferenceEquals(t, keep))) ViewModel.CloseOtherTabs(keep);
    }

    /// <summary>Closes the window unless the reader decides to stay with a form. <see cref="Window.Close"/> itself does not ask.</summary>
    private async Task CloseAsync()
    {
        if (_closed) return;
        if (await MayDropEntriesAsync(_ => true)) Close();
        else CancelClose();
    }

    /// <summary>
    /// True when the documents that are <paramref name="leaving"/> can go: nothing was filled in, or it has
    /// been saved, or the reader does not want it. Does not ask, and is done at once, when there is nothing
    /// to lose.
    /// </summary>
    private async Task<bool> MayDropEntriesAsync(Func<DocumentTab, bool> leaving)
    {
        // While a question is on screen, or a copy is being saved because of one, only what has nothing to lose can go.
        if (_askingAboutEntries) return !ViewModel.Tabs.Any(t => leaving(t) && t.HasUnsavedEntries);
        _askingAboutEntries = true;
        bool agreed = false;
        try
        {
            // From the start each time: a form dealt with before may have been filled in further.
            while (true)
            {
                foreach (var t in ViewModel.Tabs.Where(leaving).ToArray()) await t.CommitEntriesAsync();
                if (ViewModel.Tabs.FirstOrDefault(t => leaving(t) && t.HasEntriesToLose) is not { } tab) return agreed = true;
                ViewModel.ActiveTab = tab; // to see what the question is about
                if (IsPresenting) EndPresentation();

                var body = new TextBlock { Text = string.Format(Strings.UnsavedEntriesFormat, tab.Title), TextWrapping = TextWrapping.Wrap, Width = 380 };
                var dialog = NewDialog(Strings.UnsavedEntriesTitle, body, Strings.SaveCopy, Strings.Cancel);
                dialog.SecondaryButtonText = Strings.DontSave;
                switch (await ShowAsync(dialog))
                {
                    case ContentDialogResult.Primary:
                        await SaveCopyAsync(tab);
                        if (tab.HasUnsavedEntries) return false;
                        break;
                    case ContentDialogResult.Secondary:
                        await tab.GiveUpEntriesAsync();
                        break;
                    default:
                        return false;
                }
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return false;
        }
        finally
        {
            if (!agreed)
                foreach (var tab in ViewModel.Tabs) tab.KeepEntries();
            _askingAboutEntries = false;
        }
    }

    /// <summary>The file has a new version, which does not have what was filled in. Null when this is no time to ask.</summary>
    public async Task<bool?> AskToReloadAsync(DocumentTab tab)
    {
        if (_closed || _askingAboutEntries || IsPresenting || !ReferenceEquals(tab, ViewModel.ActiveTab)) return null;
        var body = new TextBlock { Text = string.Format(Strings.ReloadEntriesFormat, tab.Title), TextWrapping = TextWrapping.Wrap, Width = 380 };
        var dialog = NewDialog(Strings.ReloadEntriesTitle, body, Strings.Reload, Strings.KeepEntries);
        dialog.DefaultButton = ContentDialogButton.Close;
        return await ShowAsync(dialog) == ContentDialogResult.Primary;
    }
}
