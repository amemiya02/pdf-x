using PdfX.Workspace.Commands;
using PdfX.Workspace.Notes;

namespace PdfX.Workspace.Tests;

internal static class CommandTests
{
    private static Command C(string id, params string[] keys) => new(id, id, "", () => { }) { Keys = keys };

    private static bool Refused(Action action)
    {
        try { action(); return false; }
        catch (Exception e) when (e is ArgumentException or FormatException) { return true; }
    }

    public static void Register()
    {
        T.Add("shortcut: reads what it shows", () =>
        {
            T.Eq(new Shortcut(KeyModifiers.Ctrl, 'O'), Shortcut.Parse("Ctrl+O"));
            T.Eq(new Shortcut(KeyModifiers.Ctrl | KeyModifiers.Shift, 'T'), Shortcut.Parse("Ctrl+Shift+T"));
            T.Eq(Shortcut.Parse("Shift+Ctrl+t"), Shortcut.Parse("Ctrl+Shift+T"));
            T.Eq(new Shortcut(KeyModifiers.Ctrl, 187), Shortcut.Parse("Ctrl++"));
            T.Eq(new Shortcut(KeyModifiers.Ctrl, 189), Shortcut.Parse("Ctrl+−"));
            T.Eq(new Shortcut(KeyModifiers.Ctrl, 107), Shortcut.Parse("Ctrl+Num+"));
            T.Eq(new Shortcut(KeyModifiers.Ctrl, 96), Shortcut.Parse("Ctrl+Num0"));
            T.Eq(new Shortcut(KeyModifiers.Alt, 37), Shortcut.Parse("Alt+←"));
            T.Eq(new Shortcut(KeyModifiers.None, 122), Shortcut.Parse("F11"));
            T.Eq(new Shortcut(KeyModifiers.Ctrl, 220), Shortcut.Parse("Ctrl+\\"));
            foreach (string wrong in new[] { "", "Ctrl+", "Ctrl+Ctrl+A", "Ctrl+Foo", "F25", "Win+E" }) T.True(Refused(() => Shortcut.Parse(wrong)), wrong);
        });

        T.Add("commands: found by name and keys, with Shift where it takes Shift to type them", () =>
        {
            var set = new CommandSet([C("open", "Ctrl+O"), C("reopen", "Ctrl+Shift+T"), C("zoom", "Ctrl++", "Ctrl+Num+"), C("none")]);
            T.Eq("open", set["open"].Id);
            T.Eq("Ctrl+O", set["open"].Shortcut);
            T.Eq("", set["none"].Shortcut);
            T.Eq("zoom", set.Find(Shortcut.Parse("Ctrl+Shift+="))?.Id);
            T.Eq("zoom", set.Find(Shortcut.Parse("Ctrl+Num+"))?.Id);
            T.Eq("reopen", set.Find(Shortcut.Parse("Ctrl+Shift+T"))?.Id);
            T.True(set.Find(Shortcut.Parse("Ctrl+T")) is null && set.Find(Shortcut.Parse("O")) is null && set.Find(Shortcut.Parse("Ctrl+Alt+O")) is null);
        });

        T.Add("commands: two with the same keys or name are refused", () =>
        {
            T.True(Refused(() => new CommandSet([C("a", "Ctrl+=")  , C("b", "Ctrl++")])), "the same key by two names");
            T.True(Refused(() => new CommandSet([C("a"), C("a")])));
            T.True(Refused(() => new CommandSet([C("a", "Ctrl+Nonsense")])));
        });

        T.Add("commands: a choice is named with what it is a choice of", () =>
        {
            T.Eq("Paper: Night", (C("Night") with { Group = "Paper" }).FullTitle);
            T.Eq("Open", C("Open").FullTitle);
            T.True(C("a").IsAvailable && !(C("a") with { When = () => false }).IsAvailable);
        });

        T.Add("highlight history: random edits can be taken back to the start and made again", () =>
        {
            var random = new Random(7);
            for (int round = 0; round < 200; round++)
            {
                var history = new HighlightHistory();
                var state = new Dictionary<string, Highlight>();
                var states = new List<Dictionary<string, Highlight>> { new(state) };
                for (int step = random.Next(1, 30); step > 0; step--)
                {
                    var changes = new List<HighlightChange>();
                    for (int n = random.Next(1, 4); n > 0; n--)
                    {
                        var known = state.Values.Where(h => changes.All(c => c.Id != h.Id)).ToArray();
                        Highlight? before = known.Length > 0 && random.Next(3) > 0 ? known[random.Next(known.Length)] : null;
                        var after = before is null ? Highlight.Create(random.Next(9), random.Next(99), 5, [], "words", HighlightColor.Yellow)
                            : random.Next(2) == 0 ? before with { Note = random.Next(1000).ToString() } : null;
                        changes.Add(new(before, after));
                    }
                    Apply(changes);
                    history.Add([.. changes]);
                    states.Add(new(state));
                }
                for (int again = 0; again < 2; again++)
                {
                    for (int i = states.Count - 2; i >= 0; i--) { T.True(history.Undo(Make)); Same(states[i]); }
                    T.True(!history.CanUndo && !history.Undo(Make));
                    for (int i = 1; i < states.Count; i++) { T.True(history.Redo(Make)); Same(states[i]); }
                    T.True(!history.CanRedo && !history.Redo(Make));
                }

                void Same(Dictionary<string, Highlight> expected) =>
                    T.Seq(expected.Values.OrderBy(h => h.Id, StringComparer.Ordinal), state.Values.OrderBy(h => h.Id, StringComparer.Ordinal));
                void Apply(IReadOnlyList<HighlightChange> changes)
                {
                    foreach (var c in changes) Make(c);
                }
                HighlightChange? Make(HighlightChange c)
                {
                    T.Eq(c.Before, state.GetValueOrDefault(c.Id), "changes the state it was made for");
                    if (c.After is null) state.Remove(c.Id); else state[c.Id] = c.After;
                    return c;
                }
            }
        });

        T.Add("highlight history: a new step forgets what was taken back; a limit; clearing", () =>
        {
            var history = new HighlightHistory();
            Highlight H() => Highlight.Create(0, 0, 1, [], "x", HighlightColor.Blue);
            HighlightChange first = new(null, H()), second = new(null, H());
            history.Add(first);
            history.Add(first, second);
            T.True(!history.IsLast(first) && !history.IsLast(second), "one of several is not the whole step");
            history.Undo(c => c);
            T.True(history.IsLast(first) && !history.IsLast(second), "what a notice offers to undo is the last step");
            history.Undo(c => c);
            T.True(!history.IsLast(first), "but not once it has been taken back");
            T.True(history.CanRedo);
            history.Add(new HighlightChange(null, H()));
            T.True(!history.CanRedo && history.CanUndo);
            history.Add();
            for (int i = 0; i < HighlightHistory.Capacity * 2; i++) history.Add(new HighlightChange(null, H()));
            int steps = 0;
            while (history.Undo(c => c)) steps++;
            T.Eq(HighlightHistory.Capacity, steps);
            T.True(!history.Redo(_ => null) && !history.CanUndo, "what could not be made cannot be taken back");
            history.Clear();
            T.True(!history.CanRedo && !history.CanUndo);
        });

        T.Add("highlight history: taking back keeps what another window has changed meanwhile", async () =>
        {
            string root = T.TempDir(), file = Path.Combine(root, "paper.pdf");
            var store = new NotesStore(root, TimeSpan.FromMilliseconds(30));
            await store.LoadAsync("doc", file);
            var history = new HighlightHistory();
            HighlightChange? Make(HighlightChange c) => store.Make("doc", c, file);
            Highlight? Stored() => store.TryGetLoaded("doc")!.Highlights.SingleOrDefault();

            var made = store.AddHighlight("doc", Highlight.Create(1, 5, 5, [new RectF(0, 0, 9, 9)], "words", HighlightColor.Yellow));
            history.Add(new HighlightChange(null, made));
            Highlight? was = null;
            var green = store.UpdateHighlight("doc", made.Id, h => (was = h) with { Color = HighlightColor.Green })!;
            history.Add(new HighlightChange(was, green));
            store.UpdateHighlight("doc", made.Id, h => h with { Note = "written elsewhere", Before = "the ", After = " after" });

            T.True(history.Undo(Make));
            T.True(Stored() is { Color: HighlightColor.Yellow, Note: "written elsewhere" }, "only the colour goes back");
            T.True(history.Undo(Make) && Stored() is null);
            T.True(history.Redo(Make));
            T.True(Stored() is { Color: HighlightColor.Yellow, Note: "written elsewhere", Before: "the ", After: " after" }, "it comes back as it was, not as it was first made");
            T.True(history.Redo(Make) && Stored() is { Color: HighlightColor.Green });

            // Gone, or back already, through another window: nothing to do, and no exception.
            store.RemoveHighlight("doc", made.Id);
            T.True(!history.Undo(Make) && !history.CanRedo);
            T.True(store.Make("doc", new HighlightChange(null, made)) is not null && store.Make("doc", new HighlightChange(null, made)) is null);
        });

        T.Add("notices: a failure outlives a word in passing; an offer gets its time", () =>
        {
            var notices = new Notices();
            T.True(notices.Shown is null);
            notices.Tell("copied");
            notices.Tell("reloaded");
            T.True(notices.Shown is { Message: "reloaded", IsFailure: false });
            notices.Fail("a is damaged");
            T.True(notices.Shown is { Message: "a is damaged", IsFailure: true }, "a failure does not wait");
            notices.Fail("b is damaged");
            notices.Fail("a is damaged");
            T.Eq("b is damaged\na is damaged", notices.Shown!.Message);
            notices.Tell("copied");
            T.Eq("copied", notices.Shown!.Message);
            notices.PutAway(); // its time is over
            T.True(notices.Shown is { Message: "b is damaged\na is damaged", IsFailure: true }, "still there");
            notices.PutAway(); // closed
            T.True(notices.Shown is null);

            notices.Tell("deleted", "Undo", () => { });
            notices.Fail("c is damaged");
            T.Eq("Undo", notices.Shown!.Action, "the offer stays");
            notices.PutAway();
            T.Eq("c is damaged", notices.Shown!.Message);
            for (int i = 0; i < 50; i++) notices.Fail($"{i}");
            T.Eq(Notices.MaxFailures, notices.Shown!.Message.Split('\n').Length);
        });
    }
}
