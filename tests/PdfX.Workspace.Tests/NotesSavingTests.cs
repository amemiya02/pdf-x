using PdfX.Workspace.Notes;
using PdfX.Workspace.Settings;

namespace PdfX.Workspace.Tests;

/// <summary>What ends up on disk: with several windows, on a bad day, and with notes that nobody needs any more.</summary>
internal static partial class RevisionTests
{
    private static FileStream Lock(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.None);

    /// <summary>Saves for ever, as far as other processes can tell, until the returned action is called.</summary>
    private static Action HoldTurn(NotesStore store)
    {
        var (held, done) = (new ManualResetEventSlim(), new ManualResetEventSlim());
        var other = new Thread(() =>
        {
            using var turn = new Mutex(false, store.MutexName);
            turn.WaitOne();
            held.Set();
            done.Wait();
            turn.ReleaseMutex();
        }) { IsBackground = true };
        other.Start();
        held.Wait();
        return () => { done.Set(); other.Join(); };
    }

    private static MarkPosition Page(int index) => new(index, 0, 0, 1);

    private static int PageOf(NotesStore store, char mark) => store.TryGetGlobalMark(mark, out var m) ? m.Position.PageIndex : -1;

    private static async Task<bool> SoonAsync(Func<bool> condition, int seconds = 10)
    {
        for (int i = 0; i < seconds * 20; i++)
        {
            try { if (condition()) return true; } catch (IOException) { }
            await Task.Delay(50);
        }
        return false;
    }

    /// <summary>Changes the text of a notes file but not its time, as if it had been written that way.</summary>
    private static void Rewrite(string path, Func<string, string> edit)
    {
        var written = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, edit(File.ReadAllText(path)));
        File.SetLastWriteTimeUtc(path, written);
    }

    private static void RegisterSaving()
    {
        RegisterWindows();
        RegisterFailures();
        RegisterProof();
        RegisterAside();
    }

    private static void RegisterWindows()
    {
        T.Add("windows: note and colour of one highlight changed in two windows are both kept", async () =>
        {
            foreach (bool noteFirst in new[] { true, false })
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                string id = (await WriteAsync(root, "a", path, 5, "one"))[0].Id;
                NotesStore first = new(root, Never), second = new(root, Never);
                await first.LoadAsync("a", path);
                await second.LoadAsync("a", path);
                void Note() => first.UpdateHighlight("a", id, h => h with { Note = "two pages of thoughts" });
                void Color() => second.UpdateHighlight("a", id, h => h with { Color = HighlightColor.Blue });
                if (noteFirst) { Note(); Color(); } else { Color(); Note(); }
                await first.FlushAsync();
                await second.FlushAsync();
                first.AddHighlight("a", Mark("two"));
                await first.FlushAsync();
                foreach (var store in new[] { first, second, new NotesStore(root) })
                    T.True((await store.LoadAsync("a", path)).Highlights[0] is { Note: "two pages of thoughts", Color: HighlightColor.Blue });
            }
        });

        T.Add("windows: finding the place of a highlight is not an edit of it", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            string id = (await WriteAsync(root, "a", path, 5, "one", "two"))[0].Id;
            NotesStore first = new(root, Never), second = new(root, Never);
            await first.LoadAsync("a", path);
            await second.LoadAsync("a", path);
            var old = first.TryGetLoaded("a")!.Highlights[0];
            first.RemoveHighlight("a", id);
            await first.FlushAsync();
            var placed = second.UpdateHighlight("a", id, h => h with { PageIndex = 8, Before = "other words " })!;
            T.True(placed is { PageIndex: 8, Before: "other words " } && placed.ModifiedUtc == old.ModifiedUtc);
            await second.FlushAsync();
            T.Seq(["two"], Texts(await new NotesStore(root).LoadAsync("a", path)));
        });

        T.Add("windows: what another window saved is told once it is read, but not what was done here", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            string id = (await WriteAsync(root, "a", path, 5, "one"))[0].Id;
            NotesStore first = new(root, Never), second = new(root, Never);
            var events = new List<string>();
            second.Changed += (_, e) => { lock (events) events.Add($"{e.DocumentId} {e.Kind}"); };
            await first.LoadAsync("a", path);
            await second.LoadAsync("a", path);
            await second.LoadAsync("b", @"C:\p\b.pdf");
            T.Seq([], events);
            second.SetMark("a", 'b', Page(1));
            await second.FlushAsync();
            await second.LoadAsync("a", path);
            T.Seq(["a MarkSet"], events);

            first.UpdateHighlight("a", id, h => h with { Note = "new" });
            await first.FlushAsync();
            await second.LoadAsync("b", @"C:\p\b.pdf"); // any document
            T.Seq(["a MarkSet", "a HighlightsMerged"], events);
            T.Eq("new", second.TryGetLoaded("a")!.Highlights[0].Note);

            first.RemoveHighlight("a", id);
            await first.FlushAsync();
            second.SetMark("a", 'c', Page(1));
            await second.FlushAsync();
            T.Seq(["a MarkSet", "a HighlightsMerged", "a MarkSet", "a HighlightsMerged"], events);
        });

        T.Add("windows: global marks of both are kept, and seen by both", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            NotesStore first = new(root, Fast), second = new(root, Fast);
            first.SetGlobalMark('M', path, null, Page(1));
            await first.FlushAsync();
            T.Eq(1, PageOf(second, 'M'));
            first.SetGlobalMark('M', path, null, Page(99));
            first.SetGlobalMark('A', path, null, Page(2));
            second.SetGlobalMark('B', path, null, Page(3));
            await first.FlushAsync();
            await second.FlushAsync();
            foreach (var store in new[] { first, second, new NotesStore(root) })
                T.Seq([99, 2, 3], "MAB".Select(m => PageOf(store, m)));
        });

        T.Add("windows: of a local mark set in two windows or revisions the last one counts", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            NotesStore first = new(root, Never), second = new(root, Never);
            await first.LoadAsync("a", path);
            await second.LoadAsync("a", path);
            first.SetMark("a", 'a', Page(200));
            await first.FlushAsync();
            second.AddHighlight("a", Mark("two"));
            await second.FlushAsync();
            T.Eq(200, (await new NotesStore(root).LoadAsync("a", path)).Marks['a'].PageIndex);

            // Back and forth between two builds: the older notes are the more recent file.
            await first.LoadAsync("b", path, null, new Revision().Relocate);
            first.SetMark("b", 'a', Page(300));
            await first.FlushAsync();
            second.AddHighlight("a", Mark("three"));
            await second.FlushAsync();
            var n = await first.LoadAsync("b", path, null, new Revision().Relocate);
            T.Eq(300, n.Marks['a'].PageIndex);
            T.Seq(["one", "two", "three"], Texts(n));

            // The marks of the first releases have no time: they fill gaps, and never replace one that has.
            await second.LoadAsync("a", @"C:\p\other.pdf");
            second.SetMark("a", 'n', Page(5));
            await second.FlushAsync();
            Rewrite(NotesPath(root, "a"), json => json.Replace("\"markTimes\"", "\"unknown\""));
            n = await new NotesStore(root, Never).LoadAsync("b", @"C:\p\other.pdf", null, new Revision().Relocate);
            T.True(n.Marks['a'].PageIndex == 300 && n.Marks['n'].PageIndex == 5);
        });

        T.Add("windows: the last edit counts although the clock was set back", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            NotesStore first = new(root, Never), second = new(root, Never);
            await first.LoadAsync("a", path);
            var future = DateTime.UtcNow.AddHours(1);
            var one = first.AddHighlight("a", Mark("one") with { CreatedUtc = future, ModifiedUtc = future });
            var two = first.AddHighlight("a", Mark("two") with { CreatedUtc = future, ModifiedUtc = future });
            await first.FlushAsync();
            await second.LoadAsync("a", path);
            T.True(second.UpdateHighlight("a", one.Id, h => h with { Note = "after the correction" })!.ModifiedUtc > future);
            second.RemoveHighlight("a", two.Id);
            await second.FlushAsync();
            first.SetMark("a", 'a', Page(1));
            await first.FlushAsync();
            foreach (var store in new[] { first, second, new NotesStore(root) })
                T.Eq("after the correction", (await store.LoadAsync("a", path)).Highlights.Single().Note);
        });

        T.Add("windows: removing the last highlight is saved, or it would come back from other notes", async () =>
        {
            foreach (bool restart in new[] { false, true })
            {
                string root = T.TempDir(), path = Pdf(root, "a.pdf"), copy = Pdf(root, "copy.pdf");
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("v1", copy);
                var x = store.AddHighlight("v1", Mark("x"));
                await store.LoadAsync("v1", path);
                await store.LoadAsync("v2", path, null, new Revision().Relocate);
                store.RemoveHighlight("v2", x.Id, path);
                store = await NextAsync(store, root, restart);
                T.Eq(0, (await store.LoadAsync("v3", path, null, new Revision().Relocate)).Highlights.Count);
                store = await NextAsync(store, root, restart);
                T.Eq(0, (await store.LoadAsync("v3", copy, null, new Revision().Relocate)).Highlights.Count, "the copy was updated too");
            }

            // The same between two windows, one of which has not saved anything yet.
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                NotesStore first = new(root, Never), second = new(root, Never);
                await second.LoadAsync("a", path);
                var x = second.AddHighlight("a", Mark("x"));
                await second.FlushAsync();
                await first.LoadAsync("a", path);
                first.RemoveHighlight("a", x.Id);
                await first.FlushAsync();
                second.SetMark("a", 'a', Page(1));
                await second.FlushAsync();
                T.Eq(0, (await new NotesStore(root).LoadAsync("a", path)).Highlights.Count);
            }
        });

        T.Add("windows: notes and paths that another window saved are found without a restart", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf", renamed = @"C:\p\renamed.pdf";
            NotesStore first = new(root, Fast), second = new(root, Fast);
            await first.LoadAsync("other", @"C:\p\other.pdf"); // has listed the folder
            await second.LoadAsync("a", path);
            second.AddHighlight("a", Mark("made in the second window"));
            await second.FlushAsync();
            T.Eq(1, (await first.LoadAsync("b", path, null, new Revision().Relocate)).Highlights.Count);

            // A new path alone does not change the time of the file, and the other window writes it with the paths it knows.
            await first.LoadAsync("a2", path, null, new Revision().Relocate);
            await second.LoadAsync("a2", path);
            await second.LoadAsync("a2", renamed);
            await second.FlushAsync();
            first.AddHighlight("a2", Mark("two"));
            await first.FlushAsync();
            var n = await new NotesStore(root).LoadAsync("a2", @"C:\p\third.pdf");
            T.Seq([path, renamed], n.OtherPaths.Order());
            T.Seq(["made in the second window", "two"], Texts(await new NotesStore(root, Fast).LoadAsync("c", renamed, null, new Revision().Relocate)));
        });
    }

    private static void RegisterFailures()
    {
        T.Add("saving: a failed save is tried again by itself, and other files are not held up", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            await store.LoadAsync("b", @"C:\p\b.pdf");
            using (Lock(NotesPath(root, "a")))
            {
                store.AddHighlight("a", Mark("two"));
                store.AddHighlight("b", Mark("in b"));
                store.SetGlobalMark('A', path, "a", Page(1));
                await store.FlushAsync();
                T.Seq(["in b"], Texts(await new NotesStore(root).LoadAsync("b", @"C:\p\b.pdf")));
                T.Eq(1, PageOf(new NotesStore(root), 'A'));
                await Task.Delay(500); // whatever was scheduled by the edit has failed as well
            }
            T.True(await SoonAsync(() => File.ReadAllText(NotesPath(root, "a")).Contains("\"two\"")), "no further edit was needed");
        });

        T.Add("saving: the reader is told once when it keeps failing, and again only after it has worked", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            await WriteAsync(root, "b", @"C:\p\b.pdf", 5, "one");
            var monitor = new SaveMonitor();
            int told = 0;
            monitor.KeepsFailing += (_, _) => Interlocked.Increment(ref told);
            var store = new NotesStore(root, Fast, monitor);
            await store.LoadAsync("a", path);
            await store.LoadAsync("b", @"C:\p\b.pdf");
            for (int time = 1; time <= 2; time++)
            {
                using (Lock(NotesPath(root, "a")))
                using (Lock(NotesPath(root, "b")))
                {
                    store.AddHighlight("a", Mark("two"));
                    store.AddHighlight("b", Mark("two"));
                    T.Eq(time - 1, told, "not for a single failure");
                    T.True(await SoonAsync(() => told == time), "not told");
                    await store.FlushAsync(TimeSpan.FromSeconds(1));
                }
                T.Eq(time, told);
                await store.FlushAsync(TimeSpan.FromSeconds(5));
            }
            T.Eq(2, told);
        });

        T.Add("saving: closing the window waits for a file that is free again soon", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            var store = new NotesStore(root, Never);
            await store.LoadAsync("a", path);
            store.AddHighlight("a", Mark("two"));
            var inUse = Lock(NotesPath(root, "a"));
            _ = Task.Delay(700).ContinueWith(_ => inUse.Dispose());
            await store.FlushAsync(TimeSpan.FromSeconds(10));
            T.Eq(2, (await new NotesStore(root).LoadAsync("a", path)).Highlights.Count);
        });

        T.Add("saving: closing the window does not wait for another process once for every file", async () =>
        {
            string root = T.TempDir();
            var store = new NotesStore(root, Never);
            for (int i = 0; i < 6; i++)
            {
                await store.LoadAsync("d" + i, $@"C:\p\{i}.pdf");
                store.AddHighlight("d" + i, Mark("one"));
            }
            store.SetGlobalMark('A', @"C:\p\1.pdf", null, Page(1));
            var release = HoldTurn(store);
            var flush = store.FlushAsync(TimeSpan.FromSeconds(2));
            bool inTime = await Task.WhenAny(flush, Task.Delay(4000)) == flush; // two seconds in the app; this machine may be busy
            release();
            T.True(inTime, "took too long");
            T.Eq(6, Files(root).Length);
            T.Eq(1, PageOf(new NotesStore(root), 'A'));
        });

        T.Add("saving: while another process has its turn nothing is written, but nothing is held up either", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            var release = HoldTurn(store);
            store.AddHighlight("a", Mark("two"));
            store.SetGlobalMark('A', path, "a", Page(1));
            await store.FlushAsync();
            await Task.Delay(2000);
            T.Seq(["one", "two"], Texts(await store.LoadAsync("b", path, null, new Revision().Relocate)));
            T.Eq("a.json", string.Join(" ", AllFiles(root).Select(Path.GetFileName)), "written without the lock");
            T.True(!File.ReadAllText(NotesPath(root, "a")).Contains("\"two\"") && !File.Exists(Path.Combine(root, "marks.json")), "written without the lock");
            release();
            T.True(await SoonAsync(() => Aside(root) == "a: one, two" && PageOf(new NotesStore(root), 'A') == 1), "tried again");
            T.Seq(["one", "two"], Texts(await new NotesStore(root).LoadAsync("b", path)));
        });

        T.Add("saving: a mark without a position does not block everything else", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            await store.LoadAsync("b", @"C:\p\b.pdf");
            store.AddHighlight("a", Mark("one"));
            store.AddHighlight("b", Mark("two"));
            store.SetMark("a", 'a', new MarkPosition(4, float.NaN, float.PositiveInfinity, double.NaN));
            store.SetGlobalMark('A', path, "a", new MarkPosition(5, float.NaN, 2, double.NegativeInfinity));
            await store.FlushAsync();
            store = new NotesStore(root);
            T.Eq(new MarkPosition(4, 0, 0, 1), (await store.LoadAsync("a", path)).Marks['a']);
            T.Eq(1, (await store.LoadAsync("b", @"C:\p\b.pdf")).Highlights.Count);
            T.True(store.TryGetGlobalMark('A', out var mark) && mark.Position == new MarkPosition(5, 0, 2, 1));
        });

        T.Add("saving: highlights with a missing or repeated id are not doubled", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var written = await WriteAsync(root, "a", path, 5, "one", "two", "three");
            Rewrite(NotesPath(root, "a"), json => json.Replace(written[0].Id, "").Replace(written[2].Id, written[1].Id));
            var store = new NotesStore(root, Never);
            var ids = (await store.LoadAsync("a", path)).Highlights.Select(h => h.Id).ToArray();
            T.Eq(3, ids.Distinct().Count());
            store.AddHighlight("a", Mark("four"));
            await store.FlushAsync();
            foreach (var s in new[] { store, new NotesStore(root) })
            {
                var n = await s.LoadAsync("a", path);
                T.Seq(["four", "one", "three", "two"], Texts(n).Order());
                T.True(ids.All(id => n.Highlights.Exists(h => h.Id == id)));
            }
        });

        T.Add("saving: a damaged or newer file that cannot be backed up is not overwritten", async () =>
        {
            foreach (var (text, suffix) in new[] { ("{ \"precious\": ", ".bak"), ("{ \"schemaVersion\": 99, \"precious\": 1 }", ".v99.bak") })
            {
                string root = T.TempDir(), notes = NotesPath(root, "a"), settings = Path.Combine(root, "settings.json"), path = @"C:\p\a.pdf";
                Directory.CreateDirectory(notes + suffix); // in the way of the backup
                Directory.CreateDirectory(settings + suffix);
                File.WriteAllText(notes, text);
                File.WriteAllText(settings, text);
                var store = new NotesStore(root, Never);
                await store.LoadAsync("a", path);
                store.AddHighlight("a", Mark("one"));
                await store.FlushAsync();
                var settingsStore = new SettingsStore(root, Never);
                settingsStore.Update(s => s.SidebarWidth++);
                if (suffix != ".bak") Directory.CreateDirectory(settings + ".bak");
                await settingsStore.FlushAsync();
                T.Eq(text, File.ReadAllText(notes));
                T.Eq(text, File.ReadAllText(settings));

                foreach (string folder in Directory.GetDirectories(root, "*.bak", SearchOption.AllDirectories)) Directory.Delete(folder);
                await store.FlushAsync();
                await settingsStore.FlushAsync();
                T.Eq(1, (await new NotesStore(root).LoadAsync("a", path)).Highlights.Count);
                T.Eq(settingsStore.Current.SidebarWidth, new SettingsStore(root).Current.SidebarWidth);
                T.Seq([text, text], Directory.GetFiles(root, "*.bak", SearchOption.AllDirectories).Select(File.ReadAllText));
            }
        });

        T.Add("saving: a second damaged file does not replace the first backup", async () =>
        {
            string root = T.TempDir(), file = NotesPath(root, "a");
            Directory.CreateDirectory(Path.Combine(root, "notes"));
            foreach (string text in new[] { "{ first", "{ second", "{ first" })
            {
                File.WriteAllText(file, text);
                await new NotesStore(root).LoadAsync("a", @"C:\p\a.pdf");
                T.True(!File.Exists(file));
            }
            T.Seq(["{ first", "{ second"], Directory.GetFiles(Path.Combine(root, "notes")).Select(File.ReadAllText).Order());
            T.True(File.Exists(file + ".bak"));
        });
    }

    private static void RegisterProof()
    {
        T.Add("proof: notes stay with their document when another one has a sentence in common", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\download.pdf", licence = "Permission to make digital or hard copies of all or part of this work is granted";
            var written = await WriteAsync(root, "one", path, 5, [licence, .. Enumerable.Range(1, 9).Select(i => $"finding {i} of the first paper, in words that no other paper has")]);
            byte[] before = File.ReadAllBytes(NotesPath(root, "one"));
            T.Eq(0, (await new NotesStore(root, Fast).LoadAsync("two", path, null, new Revision(licence).Relocate)).Highlights.Count);
            T.Seq(before, File.ReadAllBytes(NotesPath(root, "one")));
            T.Eq(10, (await new NotesStore(root, Fast).LoadAsync("one", @"C:\p\renamed.pdf")).Highlights.Count(h => !h.Detached));
        });

        T.Add("proof: how much of a document may be missing or edited", async () =>
        {
            string Long(int i) => $"sentence number {i}, which is long enough to be in one document only";
            Highlight Edited(string text, bool left = true, bool right = true) => Mark(text) with
            {
                Before = left ? "the words before it, " : "Invoice 4711 ", After = right ? " and those that follow" : " Item: printer paper",
            };
            var here = (Text: "Your invoice 4988 of 2 April over 75 Euro is due in 30 days.", Before: "the words before it, ", After: " and those that follow");
            foreach (var (name, highlights, found, adopted) in new (string, Highlight[], string[], bool)[]
            {
                ("as many found as missing", [Mark(Long(1)), Mark(Long(2)), Mark(Long(3)), Mark(Long(4))], [Long(1), Long(2)], true),
                ("one found, two missing", [Mark(Long(1)), Mark(Long(2)), Mark(Long(3))], [Long(1)], true),
                ("one found, three missing", [.. Enumerable.Range(1, 4).Select(i => Mark(Long(i)))], [Long(1)], false),
                ("two found, three missing", [.. Enumerable.Range(1, 5).Select(i => Mark(Long(i)))], [Long(1), Long(2)], true),
                ("two found, five missing", [.. Enumerable.Range(1, 7).Select(i => Mark(Long(i)))], [Long(1), Long(2)], false),
                ("most of it rewritten, but three passages are the same", [.. Enumerable.Range(1, 20).Select(i => Mark(Long(i)))], [Long(1), Long(2), Long(3)], true),
                ("three headings among many missing", [Mark("Abstract"), Mark("3 Results"), Mark("Notes"), .. Enumerable.Range(1, 7).Select(i => Mark(Long(i)))], ["Abstract", "3 Results", "Notes"], false),
                ("the form of an invoice", [Edited("EDITED Your invoice 4711 of 3 March over 120 Euro is due in 30 days.", false, false)], [], false),
                ("only the left side agrees", [Edited("EDITED Your invoice 4711 of 3 March over 120 Euro is due in 30 days.", true, false)], [], false),
                ("a correction in a sentence", [Edited("EDITED Your invoice 4711 of 3 March over 120 Euro is due in 30 days.")], [], true),
                ("edited passages count, but do not prove anything", [Edited("EDITED A", false, false), Edited("EDITED B", false, false)], [], false),
                ("they make up for missing ones", [Edited("EDITED A", false, false), Mark(Long(1)), Mark(Long(2)), Mark(Long(3))], [Long(1)], true),
            })
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("a", path);
                foreach (var h in highlights) store.AddHighlight("a", h);
                var n = await store.LoadAsync("b", path, null, list => Task.FromResult<IReadOnlyList<Highlight>>([.. list.Select(h =>
                    h.Text.StartsWith("EDITED") ? h with { Text = here.Text, Before = here.Before, After = here.After } :
                    h with { Detached = !found.Contains(h.Text) })]));
                T.Eq(adopted ? highlights.Length : 0, n.Highlights.Count, name);
            }
        });

        T.Add("proof: a partly built document gets its notes back when it is complete again", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\thesis.pdf";
            string[] all = [.. Enumerable.Range(0, 12).Select(i => $"passage {i} of the thesis, which is somewhere in chapter {i}")];
            await WriteAsync(root, "full", path, 5, all);
            foreach (int built in new[] { 1, 4, 12 }) // refused, adopted with most of them missing, complete
            {
                var n = await new NotesStore(root, Fast).LoadAsync("build" + built, path, null, new Revision(all[..built]).Relocate);
                T.Eq(built == 1 ? 0 : 12, n.Highlights.Count);
                T.Eq(built == 1 ? 0 : built, n.Highlights.Count(h => !h.Detached));
            }
        });
    }

    private static void RegisterAside()
    {
        T.Add("aside: the notes of an earlier revision are kept as they were, without their path", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one", "two");
            var written = File.GetLastWriteTimeUtc(NotesPath(root, "a"));
            var store = new NotesStore(root, Fast);
            var n = await store.LoadAsync("b", path, null, new Revision("one").Relocate);
            store.RemoveHighlight("b", n.Highlights[0].Id);
            store.RemoveHighlight("b", n.Highlights[1].Id);
            await store.FlushAsync();
            T.Eq("a: one, two", Aside(root));
            T.Eq(written, File.GetLastWriteTimeUtc(NotesPath(root, "a")), "that is not an edit");

            var other = new Revision();
            T.Eq(0, (await new NotesStore(root, Fast).LoadAsync("c", path, null, other.Relocate)).Highlights.Count);
            T.Eq(0, other.Calls);
            n = await new NotesStore(root, Fast).LoadAsync("a", @"C:\p\original.pdf");
            T.Seq(["one", "two"], Texts(n));
            T.True(n.Highlights.TrueForAll(h => h is { PageIndex: 3, Detached: false }));
            T.True(n is { AsidePath: null, AsideUtc: null });
        });

        T.Add("aside: not before the notes that replace them are saved", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.AddHighlight("a", Mark("two")); // waits to be saved
            Directory.CreateDirectory(NotesPath(root, "b")); // a folder is in the way
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            await Task.Delay(300);
            await store.FlushAsync();
            T.Seq(["a.json"], [.. AllFiles(root).Where(f => !IsAside(f)).Select(f => Path.GetFileName(f))], "still found by path");
            Directory.Delete(NotesPath(root, "b"));
            T.True(await SoonAsync(() => Aside(root) == "a: one, two"));
            T.Seq(["one", "two"], Texts(await new NotesStore(root).LoadAsync("b", path)));
        });

        T.Add("aside: files of the first release stay as they are, and what it adds later comes over", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "legacy", path, 5, "one");
            Rewrite(NotesPath(root, "legacy"), json => json.Replace("\"otherPaths\"", "\"x\"").Replace("\"adopted\"", "\"y\"").Replace("\"markTimes\"", "\"z\""));
            byte[] before = File.ReadAllBytes(NotesPath(root, "legacy"));
            for (int i = 0; i < 2; i++)
            {
                var store = new NotesStore(root, Fast);
                T.Seq(["one"], Texts(await store.LoadAsync("a", path, "legacy", new Revision().Relocate)));
                await store.FlushAsync();
                T.Seq(["one"], Texts(await store.LoadAsync("b", path, "legacy2", new Revision().Relocate)));
                await store.LoadAsync("a", path, "legacy", new Revision().Relocate);
                await store.FlushAsync();
                T.Seq(before, File.ReadAllBytes(NotesPath(root, "legacy")));
            }
            var old = new NotesStore(root, Fast); // stands for the earlier release
            await old.LoadAsync("legacy", path);
            old.AddHighlight("legacy", Mark("made after going back"));
            await old.FlushAsync();
            var again = new NotesStore(root, Fast);
            T.Seq(["one", "made after going back"], Texts(await again.LoadAsync("a", path, "legacy", new Revision().Relocate)));
            again.RemoveHighlight("a", again.TryGetLoaded("a")!.Highlights[1].Id);
            await again.FlushAsync();
            T.Seq(["one"], Texts(await new NotesStore(root, Fast).LoadAsync("a", path, "legacy", new Revision().Relocate)));
        });

        T.Add("aside: nothing is ever deleted, however old and wherever its notes have gone", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\contract.pdf";
            await WriteAsync(root, "first", path, 9, "one");
            var store = new NotesStore(root, Fast);
            store.RemoveHighlight("second", (await store.LoadAsync("second", path, null, new Revision().Relocate)).Highlights[0].Id);
            await store.FlushAsync();
            Rewrite(NotesPath(root, "first"), json => System.Text.RegularExpressions.Regex.Replace(json, "\"asideUtc\": \"[^\"]+\"", "\"asideUtc\": \"2020-01-01T00:00:00Z\""));
            T.Eq(0, (await new NotesStore(root, Fast).LoadAsync("second", path, null, new Revision().Relocate)).Highlights.Count);
            var original = await new NotesStore(root, Fast).LoadAsync("first", @"C:\p\moved.pdf");
            T.Seq(["one"], Texts(original));
            T.Eq(7, original.Marks['a'].PageIndex);
        });

        T.Add("aside: a tab that already shows the content is told when another file brings notes to it", async () =>
        {
            string root = T.TempDir();
            await WriteAsync(root, "a", @"C:\p\one.pdf", 5, "one");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("b", @"C:\p\copy.pdf");
            int told = 0;
            store.Changed += (_, e) => { if (e is { Kind: NotesChangeKind.HighlightsMerged, DocumentId: "b" }) Interlocked.Increment(ref told); };
            await store.LoadAsync("b", @"C:\p\one.pdf", null, new Revision().Relocate);
            T.Eq(1, told);
        });

        T.Add("aside: nor if another window has refused its notes, or the search failed at first", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\draft.pdf";
            await WriteAsync(root, "a", path, 5, "one", "two");
            NotesStore reader = new(root, Fast), other = new(root, Fast);
            await reader.LoadAsync("a", path);
            T.Eq(0, (await other.LoadAsync("b", path, null, new Revision("nothing").Relocate)).Highlights.Count, "the other window has not seen them");
            await other.FlushAsync();
            T.Seq(["one", "two"], Texts(await reader.LoadAsync("b", path, null, new Revision("nothing").Relocate, "a")));

            root = T.TempDir();
            await WriteAsync(root, "a", path, 5, "one", "two");
            reader = new NotesStore(root, Fast);
            await reader.LoadAsync("a", path);
            T.Eq(0, (await reader.LoadAsync("b", path, null, _ => throw new IOException("half a file"), "a")).Highlights.Count);
            T.Seq(["one", "two"], Texts(await reader.LoadAsync("c", path, null, new Revision("nothing").Relocate, "b")));
        });

        T.Add("aside: a revision that was open when the file changed needs no proof", async () =>
        {
            foreach (var (before, left, replaces, kept) in new (string[], string[], string?, bool)[]
            {
                (["all of it reworded"], ["nothing"], "a", true),
                (["one", "two", "three"], ["nothing"], "a", true),
                (["all of it reworded"], ["nothing"], null, false),
                (["all of it reworded"], ["nothing"], "some other", false),
            })
            {
                string root = T.TempDir(), path = @"C:\p\draft.pdf";
                await WriteAsync(root, "a", path, 5, before);
                var store = new NotesStore(root, Fast);
                var told = new List<NotesChangeKind>();
                store.Changed += (_, e) => { lock (told) told.Add(e.Kind); };
                var n = await store.LoadAsync("b", path, null, new Revision(left).Relocate, replaces);
                T.Eq(kept ? before.Length : 0, n.Highlights.Count(h => h.Detached && h.Note == "note on " + h.Text), $"{before.Length} passages, replaces {replaces}");
                T.Eq(!kept, told.Contains(NotesChangeKind.EarlierNotesRefused), "the reader is told");
                told.Clear();
                await store.FlushAsync();
                await store.LoadAsync("b", path, null, new Revision(left).Relocate);
                T.Eq(0, told.Count, "once");
            }
        });
    }
}
