using System.Globalization;

namespace PdfX.Workspace.Vim;

/// <summary>
/// Pure Vim-style key interpreter for the reading view. No timers: the shell owns the "pending sequence" timeout
/// and calls <see cref="Reset"/>.
/// <para><b>Feed only when <c>AppSettings.VimKeys</c> is on</b> and no text box / IME / dialog has focus. In particular
/// Ctrl+F (page down) and Ctrl+B (page up) shadow the standard-mode "Find" shortcut only in Vim mode.</para>
/// <para>Closing a tab is intentionally not bound (too easy to trigger by accident); expose it via the palette/Ctrl+W.</para>
/// </summary>
public sealed class VimKeyMachine
{
    private const int MaxCount = 99_999;
    private int _count;
    private char _prefix;

    /// <summary>Keys typed so far in an incomplete sequence, e.g. <c>"12g"</c>, <c>"m"</c>; empty when idle.</summary>
    public string PendingText =>
        _count == 0 && _prefix == '\0' ? "" :
        (_count > 0 ? _count.ToString(CultureInfo.InvariantCulture) : "") + (_prefix == '\0' ? "" : _prefix.ToString());

    /// <summary>True while a sequence is incomplete.</summary>
    public bool HasPending => _count != 0 || _prefix != '\0';

    /// <summary>Raised whenever <see cref="PendingText"/> changes.</summary>
    public event EventHandler? PendingChanged;

    /// <summary>Clears any pending count/prefix (call on the shell's timeout or on focus loss).</summary>
    public void Reset() => SetPending(0, '\0');

    /// <summary>Feeds one key. Returns the completed action, or null when the key was consumed as part of a sequence or not handled.</summary>
    public VimAction? Feed(VimKey key) => Feed(key, out _);

    /// <summary>
    /// Feeds one key. <paramref name="handled"/> is false when the key means nothing in Vim mode
    /// (pending state is reset and the shell should let the key bubble to its normal handling).
    /// </summary>
    public VimAction? Feed(VimKey key, out bool handled)
    {
        handled = true;
        int n = _count > 0 ? _count : 1;

        switch (key.Named)
        {
            case VimNamedKey.None:
                break;
            case VimNamedKey.Escape:
                Reset();
                return new VimAction(VimActionKind.Escape);
            case VimNamedKey.Backspace when key.Modifiers == VimModifiers.None:
                if (_prefix != '\0') SetPending(_count, '\0');
                else if (_count > 0) SetPending(_count / 10, '\0');
                else handled = false;
                return null;
            case VimNamedKey.Tab when key.Modifiers == VimModifiers.None:
                return Complete(VimActionKind.Forward, n);
            case VimNamedKey.Left when key.Modifiers == VimModifiers.Alt:
                return Complete(VimActionKind.Back, n);
            case VimNamedKey.Right when key.Modifiers == VimModifiers.Alt:
                return Complete(VimActionKind.Forward, n);
            default:
                return Unhandled(out handled);
        }

        char c = key.Char;
        if (key.HasAlt) return Unhandled(out handled);

        if (key.HasCtrl)
        {
            return char.ToLowerInvariant(c) switch
            {
                'd' => Complete(VimActionKind.ScrollHalfPage, n),
                'u' => Complete(VimActionKind.ScrollHalfPage, -n),
                'f' => Complete(VimActionKind.ScrollPage, n),
                'b' => Complete(VimActionKind.ScrollPage, -n),
                'e' => Complete(VimActionKind.ScrollLines, n),
                'y' => Complete(VimActionKind.ScrollLines, -n),
                'o' => Complete(VimActionKind.Back, n),
                'i' => Complete(VimActionKind.Forward, n),
                _ => Unhandled(out handled),
            };
        }

        switch (_prefix)
        {
            case 'm':
                return char.IsAsciiLetter(c) ? Complete(VimActionKind.SetMark, 1, c) : Unhandled(out handled);
            case '\'' or '`':
                if (c is '\'' or '`') return Complete(VimActionKind.Back, 1);
                return char.IsAsciiLetter(c) ? Complete(VimActionKind.JumpToMark, 1, c) : Unhandled(out handled);
            case 'g':
                return c switch
                {
                    'g' => _count > 0 ? Complete(VimActionKind.GoToPage, _count) : Complete(VimActionKind.GoToFirstPage, 1),
                    't' => Complete(VimActionKind.NextTab, n),
                    'T' => Complete(VimActionKind.PreviousTab, n),
                    _ => Unhandled(out handled),
                };
        }

        if (char.IsAsciiDigit(c) && (c != '0' || _count > 0))
        {
            SetPending(Math.Min(MaxCount, _count * 10 + (c - '0')), '\0');
            return null;
        }

        switch (c)
        {
            case 'g' or 'm' or '\'' or '`':
                SetPending(_count, c);
                return null;
            case 'j': return Complete(VimActionKind.ScrollLines, n);
            case 'k': return Complete(VimActionKind.ScrollLines, -n);
            case 'h': return Complete(VimActionKind.ScrollHorizontal, -n);
            case 'l': return Complete(VimActionKind.ScrollHorizontal, n);
            case 'd': return Complete(VimActionKind.ScrollHalfPage, n);
            case 'u': return Complete(VimActionKind.ScrollHalfPage, -n);
            case 'J': return Complete(VimActionKind.NextPage, n);
            case 'K': return Complete(VimActionKind.PreviousPage, n);
            case 'G': return _count > 0 ? Complete(VimActionKind.GoToPage, _count) : Complete(VimActionKind.GoToLastPage, 1);
            case '+' or '=': return Complete(VimActionKind.ZoomIn, n);
            case '-': return Complete(VimActionKind.ZoomOut, n);
            case 'a': return Complete(VimActionKind.FitPage, 1);
            case 's': return Complete(VimActionKind.FitWidth, 1);
            case '/': return Complete(VimActionKind.StartSearch, 1);
            case '?': return Complete(VimActionKind.StartSearch, -1);
            case 'n': return Complete(VimActionKind.NextMatch, n);
            case 'N': return Complete(VimActionKind.PreviousMatch, n);
            case 'f': return Complete(VimActionKind.LinkHintsNavigate, 1);
            case 'F' or 'p': return Complete(VimActionKind.LinkHintsPreview, 1);
            case 'r': return Complete(VimActionKind.ToggleRuler, 1);
            case ':': return Complete(VimActionKind.OpenPalette, 1);
            case 't': return Complete(VimActionKind.ToggleSidebar, 1);
            case 'o': return Complete(VimActionKind.ToggleOutline, 1);
            case 'i': return Complete(VimActionKind.HighlightSelection, 1);
            case 'y': return Complete(VimActionKind.CopySelection, 1);
            default: return Unhandled(out handled);
        }
    }

    /// <summary>Key bindings for the help overlay, in display order.</summary>
    public static IReadOnlyList<(string Keys, string Description)> CheatSheet { get; } =
    [
        ("j / k", "Scroll down / up (count: 5j); moves the ruler when it is on"),
        ("Ctrl+E / Ctrl+Y", "Scroll one line down / up"),
        ("h / l", "Scroll left / right"),
        ("d / u, Ctrl+D / Ctrl+U", "Half page down / up"),
        ("Ctrl+F / Ctrl+B", "Full page down / up (Vim mode only; Ctrl+F is Find otherwise)"),
        ("J / K", "Next / previous page"),
        ("gg / G", "First / last page"),
        ("12G or 12gg", "Go to page 12"),
        ("+ or = / -", "Zoom in / out"),
        ("a / s", "Fit page / fit width"),
        ("/ / ?", "Search forward / backward"),
        ("n / N", "Next / previous match"),
        ("f", "Link hints: follow link"),
        ("F or p", "Link hints: preview reference"),
        ("m + letter", "Set mark (A–Z: global, across documents)"),
        ("' + letter or ` + letter", "Jump to mark"),
        ("'' or Ctrl+O / Alt+Left", "Back to previous position"),
        ("Ctrl+I (Tab) / Alt+Right", "Forward"),
        ("r", "Toggle reading ruler"),
        ("t / o", "Toggle sidebar / outline"),
        ("i / y", "Highlight / copy selection"),
        ("gt / gT", "Next / previous tab"),
        (":", "Command palette"),
        ("Esc", "Cancel pending keys, close hints and previews"),
    ];

    private VimAction Complete(VimActionKind kind, int count, char mark = '\0')
    {
        Reset();
        return new VimAction(kind, count, mark);
    }

    private VimAction? Unhandled(out bool handled)
    {
        handled = false;
        Reset();
        return null;
    }

    private void SetPending(int count, char prefix)
    {
        if (count == _count && prefix == _prefix) return;
        _count = count;
        _prefix = prefix;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }
}
