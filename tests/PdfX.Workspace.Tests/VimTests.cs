using PdfX.Workspace.Vim;
using K = PdfX.Workspace.Vim.VimActionKind;

namespace PdfX.Workspace.Tests;

internal static class VimTests
{
    /// <summary>Parses "5j&lt;C-d&gt;&lt;Esc&gt;" style input into keys.</summary>
    private static List<VimKey> Keys(string spec)
    {
        var keys = new List<VimKey>();
        for (int i = 0; i < spec.Length; i++)
        {
            if (spec[i] == '<' && spec.IndexOf('>', i) is int end and > 0 && end > i + 1)
            {
                string name = spec[(i + 1)..end];
                i = end;
                keys.Add(name switch
                {
                    "Esc" => VimKey.Escape,
                    "BS" => VimKey.Backspace,
                    "CR" => VimKey.Enter,
                    "Tab" => VimKey.Key(VimNamedKey.Tab),
                    "A-Left" => VimKey.Key(VimNamedKey.Left, VimModifiers.Alt),
                    "A-Right" => VimKey.Key(VimNamedKey.Right, VimModifiers.Alt),
                    "Left" => VimKey.Key(VimNamedKey.Left),
                    _ when name.StartsWith("C-") => VimKey.Ctrl(name[2]),
                    _ when name.StartsWith("A-") => new VimKey(name[2], VimNamedKey.None, VimModifiers.Alt),
                    _ when name.StartsWith("S-") => new VimKey(name[2], VimNamedKey.None, VimModifiers.Shift),
                    _ => throw new ArgumentException(name),
                });
                continue;
            }
            keys.Add(VimKey.Of(spec[i]));
        }
        return keys;
    }

    private static List<VimAction> Run(VimKeyMachine m, string spec)
    {
        var actions = new List<VimAction>();
        foreach (var k in Keys(spec))
            if (m.Feed(k) is { } a) actions.Add(a);
        return actions;
    }

    private static VimAction A(K kind, int count = 1, char mark = '\0') => new(kind, count, mark);

    public static void Register()
    {
        (string Keys, VimAction[] Expected, string Pending)[] table =
        [
            ("j", [A(K.ScrollLines, 1)], ""),
            ("k", [A(K.ScrollLines, -1)], ""),
            ("5j", [A(K.ScrollLines, 5)], ""),
            ("12k", [A(K.ScrollLines, -12)], ""),
            ("10j", [A(K.ScrollLines, 10)], ""),
            ("99999999j", [A(K.ScrollLines, 99_999)], ""),
            ("<C-e><C-y>", [A(K.ScrollLines, 1), A(K.ScrollLines, -1)], ""),
            ("h3l", [A(K.ScrollHorizontal, -1), A(K.ScrollHorizontal, 3)], ""),
            ("du", [A(K.ScrollHalfPage, 1), A(K.ScrollHalfPage, -1)], ""),
            ("<C-d><C-u>2<C-D>", [A(K.ScrollHalfPage, 1), A(K.ScrollHalfPage, -1), A(K.ScrollHalfPage, 2)], ""),
            ("<C-f>3<C-b>", [A(K.ScrollPage, 1), A(K.ScrollPage, -3)], ""),
            ("gg", [A(K.GoToFirstPage)], ""),
            ("G", [A(K.GoToLastPage)], ""),
            ("12G", [A(K.GoToPage, 12)], ""),
            ("12gg", [A(K.GoToPage, 12)], ""),
            ("1gg", [A(K.GoToPage, 1)], ""),
            ("J3K", [A(K.NextPage, 1), A(K.PreviousPage, 3)], ""),
            ("+=-2+", [A(K.ZoomIn), A(K.ZoomIn), A(K.ZoomOut), A(K.ZoomIn, 2)], ""),
            ("as", [A(K.FitPage), A(K.FitWidth)], ""),
            ("/?", [A(K.StartSearch, 1), A(K.StartSearch, -1)], ""),
            ("nN4n", [A(K.NextMatch), A(K.PreviousMatch), A(K.NextMatch, 4)], ""),
            ("fFp", [A(K.LinkHintsNavigate), A(K.LinkHintsPreview), A(K.LinkHintsPreview)], ""),
            ("ma", [A(K.SetMark, 1, 'a')], ""),
            ("mZ", [A(K.SetMark, 1, 'Z')], ""),
            ("5ma", [A(K.SetMark, 1, 'a')], ""),
            ("'a`b", [A(K.JumpToMark, 1, 'a'), A(K.JumpToMark, 1, 'b')], ""),
            ("''", [A(K.Back)], ""),
            ("``", [A(K.Back)], ""),
            ("r:toiy", [A(K.ToggleRuler), A(K.OpenPalette), A(K.ToggleSidebar), A(K.ToggleOutline), A(K.HighlightSelection), A(K.CopySelection)], ""),
            ("gt2gT", [A(K.NextTab), A(K.PreviousTab, 2)], ""),
            ("<C-o><C-i><Tab><A-Left><A-Right>", [A(K.Back), A(K.Forward), A(K.Forward), A(K.Back), A(K.Forward)], ""),
            ("<C-O>", [A(K.Back)], ""),
            ("<Esc>", [A(K.Escape)], ""),
            ("5<Esc>j", [A(K.Escape), A(K.ScrollLines, 1)], ""),
            ("gxj", [A(K.ScrollLines, 1)], ""),
            ("m1j", [A(K.ScrollLines, 1)], ""),
            ("'9j", [A(K.ScrollLines, 1)], ""),
            ("3Qj", [A(K.ScrollLines, 1)], ""),
            ("0j", [A(K.ScrollLines, 1)], ""),
            ("12<BS>j", [A(K.ScrollLines, 1)], ""),
            ("5g<BS>j", [A(K.ScrollLines, 5)], ""),
            ("<C-k>j", [A(K.ScrollLines, 1)], ""),
            ("4<A-j>j", [A(K.ScrollLines, 1)], ""),
            ("<S-G>", [A(K.GoToLastPage)], ""),
            ("2<CR>j", [A(K.ScrollLines, 1)], ""),
            ("<Left>", [], ""),
            ("12", [], "12"),
            ("12g", [], "12g"),
            ("g", [], "g"),
            ("m", [], "m"),
            ("3'", [], "3'"),
            ("1<BS>", [], ""),
            ("x", [], ""),
            ("ZZ", [], ""),
        ];

        T.Add($"vim: table ({table.Length} cases)", () =>
        {
            foreach (var (keys, expected, pending) in table)
            {
                var m = new VimKeyMachine();
                T.Seq(expected, Run(m, keys), $"keys '{keys}'");
                T.Eq(pending, m.PendingText, $"pending after '{keys}'");
            }
        });

        T.Add("vim: pending text, events, reset", () =>
        {
            var m = new VimKeyMachine();
            var seen = new List<string>();
            m.PendingChanged += (_, _) => seen.Add(m.PendingText);
            m.Feed(VimKey.Of('1'));
            m.Feed(VimKey.Of('2'));
            m.Feed(VimKey.Of('g'));
            T.Eq("12g", m.PendingText);
            T.True(m.HasPending);
            m.Reset();
            T.Eq("", m.PendingText);
            m.Reset(); // no duplicate event
            m.Feed(VimKey.Of('m'));
            m.Feed(VimKey.Of('a'));
            m.Feed(VimKey.Of('j')); // no pending change
            T.Seq(["1", "12", "12g", "", "m", ""], seen);
        });

        T.Add("vim: handled flag", () =>
        {
            var m = new VimKeyMachine();
            T.True(m.Feed(VimKey.Of('5'), out bool h) is null && h, "count is handled");
            T.True(m.Feed(VimKey.Of('Q'), out h) is null && !h, "unknown is unhandled");
            T.Eq("", m.PendingText);
            T.True(m.Feed(VimKey.Ctrl('k'), out h) is null && !h, "Ctrl+K left to shell");
            T.True(m.Feed(VimKey.Enter, out h) is null && !h);
            T.True(m.Feed(VimKey.Backspace, out h) is null && !h, "idle backspace unhandled");
            T.True(m.Feed(VimKey.Of('j'), out h) is { Kind: K.ScrollLines } && h);
            T.True(m.Feed(VimKey.Escape, out h) is { Kind: K.Escape } && h);
        });

        T.Add("vim: cheat sheet", () =>
        {
            T.True(VimKeyMachine.CheatSheet.Count >= 20);
            T.True(VimKeyMachine.CheatSheet.All(e => e.Keys.Length > 0 && e.Description.Length > 0));
        });
    }
}
