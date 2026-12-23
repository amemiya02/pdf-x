using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfX.Core;
using PdfX.ViewModels;
using PdfX.Viewer;
using Windows.System;
using Windows.UI.Core;

namespace PdfX;

// Keyboard: standard Windows shortcuts always work; Vim keys layer on top while reading.
public sealed partial class MainWindow
{
    private readonly VimKeyMachine _vim = new();
    private readonly DispatcherTimer _vimTimer = new() { Interval = TimeSpan.FromSeconds(1.6) };

    private void InitializeInput()
    {
        Root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(Root_PreviewKeyDown), handledEventsToo: true);
        Root.CharacterReceived += Root_CharacterReceived;
        _vim.PendingChanged += (_, _) =>
        {
            var active = ActiveView;
            foreach (var view in _views.Values) view.ShowKeyEcho(ReferenceEquals(view, active) ? _vim.PendingText : "");
            _vimTimer.Stop();
            if (_vim.HasPending) _vimTimer.Start();
        };
        _vimTimer.Tick += (_, _) => { _vimTimer.Stop(); _vim.Reset(); };
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private bool IsTextInputFocused
    {
        [DynamicWindowsRuntimeCast(typeof(TextBox))]
        [DynamicWindowsRuntimeCast(typeof(PasswordBox))]
        [DynamicWindowsRuntimeCast(typeof(RichEditBox))]
        [DynamicWindowsRuntimeCast(typeof(AutoSuggestBox))]
        get => FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox;
    }

    /// <summary>A menu, dialog or flyout is open: it owns the keyboard.</summary>
    private bool HasOpenPopup
    {
        [DynamicWindowsRuntimeCast(typeof(ToolTip))]
        get
        {
            // Tooltips are popups too, and must not silence the keyboard while the pointer rests on a button.
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
                if (popup.Child is not ToolTip) return true;
            return false;
        }
    }

    /// <summary>True when keystrokes should drive the document rather than a control.</summary>
    private bool IsReading => ViewModel.ActiveTab is not null && !Palette.IsOpen && !IsTextInputFocused && !HasOpenPopup
        && Viewport is not { IsFillingIn: true };

    private static bool IsLetterOfVim(VirtualKey key) => key is VirtualKey.D or VirtualKey.U or VirtualKey.E or VirtualKey.Y;

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled) return;
        var held = (IsDown(VirtualKey.Control) ? KeyModifiers.Ctrl : 0) | (IsDown(VirtualKey.Shift) ? KeyModifiers.Shift : 0)
            | (IsDown(VirtualKey.Menu) ? KeyModifiers.Alt : 0);
        var command = Commands.Find(new Shortcut(held, (int)e.Key));

        // The palette toggles from anywhere but a presentation, and otherwise keeps the keyboard to itself.
        if (command?.Id == "palette" && !IsPresenting)
        {
            if (Palette.IsOpen) Palette.Hide(); else if (!HasOpenPopup) command.Run();
            e.Handled = true;
            return;
        }
        if (Palette.IsOpen || HasOpenPopup) return;

        if (IsPresenting)
        {
            // Everything else either turns pages, which the viewport does, or belongs to the hidden chrome.
            e.Handled = (e.Key == VirtualKey.Escape || command?.Id is "present" or "fullscreen") && Do(EndPresentation);
            return;
        }

        // Vim's control chords, only while reading and only the ones that do not shadow a Windows
        // convention: Ctrl+F stays Find, Ctrl+O stays Open, and Ctrl+Y redoes while there is something to redo.
        bool runs = command is { IsAvailable: true } && (!command.YieldsToText || IsReading);
        if (!runs && held == KeyModifiers.Ctrl && IsLetterOfVim(e.Key) && IsReading && Services.Settings.Current.VimKeys)
            e.Handled = FeedVim(VimKey.Ctrl((char)('a' + (e.Key - VirtualKey.A))));
        else if (runs) e.Handled = Do(command!.Run);
        else if (e.Key == VirtualKey.Escape && held is KeyModifiers.None or KeyModifiers.Shift) e.Handled = HandleEscape();
        else if (held == KeyModifiers.Alt && e.Key is >= VirtualKey.Number1 and <= VirtualKey.Number9) e.Handled = SelectTab(e.Key - VirtualKey.Number1);
    }

    private static bool Do(Action action)
    {
        action();
        return true;
    }

    private bool SelectTab(int index)
    {
        if (index < 0 || index >= ViewModel.Tabs.Count) return false;
        ViewModel.ActiveTab = ViewModel.Tabs[index];
        return true;
    }

    /// <summary>Escape peels back one transient layer at a time.</summary>
    private bool HandleEscape()
    {
        var view = ActiveView;
        var viewport = Viewport;
        if (viewport is { IsFillingIn: true }) return false; // the form field has a use for it
        if (PageBox.FocusState != FocusState.Unfocused) { view?.FocusViewport(); return true; }
        if (viewport is { IsShowingLinkHints: true }) { viewport.CancelLinkHints(); return true; }
        if (_vim.HasPending) { _vim.Reset(); return true; }
        if (ViewModel.ActiveTab is { IsFindOpen: true }) { view?.CloseFind(); return true; }
        if (DismissHoverPortals()) return true;
        if (viewport is { HasSelection: true }) { viewport.ClearSelection(); return true; }
        if (_notices.Shown is { IsFailure: true }) { PutNoticeAway(); return true; }
        if (ViewModel is { IsCompact: true, IsSidebarOpen: true }) { ViewModel.LeaveSidebar(); return true; }
        if (_fullScreen) { ToggleFullScreen(); return true; }
        return false;
    }

    private void Root_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        char c = e.Character;
        if (e.Handled || c < ' ' || c == 127 || !IsReading) return;
        // AltGr arrives as Ctrl+Alt and types real characters ('[', '@' on many layouts);
        // Ctrl or Alt on their own are shortcuts, not text.
        if (IsDown(VirtualKey.Control) != e.KeyStatus.IsMenuKeyDown) return;

        if (IsPresenting)
        {
            // The viewport itself takes N, P and the usual keys of a presenter.
            e.Handled = c switch
            {
                'j' or 'l' => Do(() => Viewport?.NextPage()),
                'k' or 'h' => Do(() => Viewport?.PreviousPage()),
                _ => false,
            };
            return;
        }

        if (Viewport is { IsShowingLinkHints: true } hinting)
        {
            hinting.FeedLinkHintKey(char.ToLowerInvariant(c));
            e.Handled = true;
            return;
        }

        if (Services.Settings.Current.VimKeys)
        {
            // Space is the standard "page down" key and is handled by the viewport itself.
            if (c != ' ') e.Handled = FeedVim(VimKey.Of(c));
            return;
        }

        // Without Vim keys a few single keys are still too useful to drop.
        e.Handled = c switch
        {
            ':' => Do(() => Palette.Show()),
            '/' => Do(() => ShowFind(null)),
            '+' or '=' => Do(() => Viewport?.ZoomIn()),
            '-' => Do(() => Viewport?.ZoomOut()),
            _ => false,
        };
    }

    private bool FeedVim(VimKey key)
    {
        var action = _vim.Feed(key, out bool handled);
        if (action is { } a) Execute(a);
        return handled;
    }

    private void Execute(VimAction action)
    {
        if (ViewModel.ActiveTab is not { } tab) return;
        var v = tab.Active;
        int n = action.Count;

        switch (action.Kind)
        {
            case VimActionKind.ScrollLines:
                if (v.RulerEnabled) v.MoveRuler(n); else v.ScrollByLines(n * 2.0);
                break;
            case VimActionKind.ScrollHalfPage: v.ScrollByViewport(0.5 * n); break;
            case VimActionKind.ScrollPage: v.ScrollByViewport(0.9 * n); break;
            case VimActionKind.GoToFirstPage: tab.History.Push(v.GetAnchor()); v.ScrollToStart(); break;
            case VimActionKind.GoToLastPage: tab.History.Push(v.GetAnchor()); v.ScrollToEnd(); break;
            case VimActionKind.GoToPage: tab.GoToPage(n - 1); break;
            case VimActionKind.NextPage: v.NextPage(); break;
            case VimActionKind.PreviousPage: v.PreviousPage(); break;
            case VimActionKind.ZoomIn: v.ZoomIn(); break;
            case VimActionKind.ZoomOut: v.ZoomOut(); break;
            case VimActionKind.FitPage: ViewModel.Fit(DefaultZoomMode.FitPage); break;
            case VimActionKind.FitWidth: ViewModel.Fit(DefaultZoomMode.FitWidth); break;
            case VimActionKind.StartSearch: ShowFind(null); break;
            case VimActionKind.NextMatch: tab.StepHit(1); break;
            case VimActionKind.PreviousMatch: tab.StepHit(-1); break;
            case VimActionKind.LinkHintsNavigate:
                if (!v.BeginLinkHints(LinkHintAction.Navigate)) Notify(Strings.NoLinksVisible);
                break;
            case VimActionKind.LinkHintsPreview:
                if (!v.BeginLinkHints(LinkHintAction.Preview)) Notify(Strings.NoLinksVisible);
                break;
            case VimActionKind.SetMark:
                tab.SetMark(action.Mark);
                Notify(string.Format(Strings.MarkSetFormat, action.Mark));
                break;
            case VimActionKind.JumpToMark: _ = JumpToMarkAsync(tab, action.Mark); break;
            case VimActionKind.ToggleRuler: ToggleRuler(); break;
            case VimActionKind.Back: tab.Back(); break;
            case VimActionKind.Forward: tab.Forward(); break;
            case VimActionKind.OpenPalette: Palette.Show(); break;
            case VimActionKind.ToggleSidebar: ViewModel.ToggleSidebar(); break;
            case VimActionKind.ToggleOutline: ViewModel.ShowPanel(SidebarPanel.Outline); break;
            case VimActionKind.HighlightSelection: Commands["highlight"].Run(); break;
            case VimActionKind.CopySelection: _ = tab.CopySelectionAsync(); break;
            case VimActionKind.NextTab: ViewModel.CycleTab(1); break;
            case VimActionKind.PreviousTab: ViewModel.CycleTab(-1); break;
            case VimActionKind.Escape: HandleEscape(); break;
            case VimActionKind.ScrollHorizontal: v.ScrollHorizontallyByLines(n * 2.0); break;
        }
    }

    private async Task JumpToMarkAsync(DocumentTab tab, char mark)
    {
        if (!char.IsUpper(mark))
        {
            if (!tab.JumpToMark(mark)) Notify(string.Format(Strings.MarkMissingFormat, mark));
            return;
        }

        // Upper-case marks are global: they remember the file too.
        if (!Services.Notes.TryGetGlobalMark(mark, out var global))
        {
            Notify(string.Format(Strings.MarkMissingFormat, mark));
            return;
        }
        var target = await ViewModel.OpenAsync(global.FilePath);
        target?.GoTo(global.Position);
    }
}
