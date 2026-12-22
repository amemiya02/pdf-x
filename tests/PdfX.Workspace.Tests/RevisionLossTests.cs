using PdfX.Workspace.Notes;

namespace PdfX.Workspace.Tests;

/// <summary>Ways in which a reader could lose sight of notes that are still there.</summary>
internal static partial class RevisionTests
{
    /// <summary>A highlight as the first releases stored it: nothing is known about the words around it.</summary>
    private static Highlight Bare(string text) => Highlight.Create(3, 40, text.Length, [new RectF(1, 2, 3, 4)], text);

    /// <summary>A new PDF, or a new version of it, as far as the store is concerned.</summary>
    private static string Pdf(string root, string name)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, "");
        return path;
    }

    /// <summary>The same store after a restart, if wanted.</summary>
    private static async Task<NotesStore> NextAsync(NotesStore store, string root, bool restart)
    {
        await store.FlushAsync();
        return restart ? new NotesStore(root, Fast) : store;
    }

    private static void RegisterLosses()
    {
        RegisterWaiting();
        RegisterOriginals();
        RegisterEvidence();
        RegisterCopies();
        RegisterMarks();
        RegisterProcesses();
    }

    private static void RegisterWaiting()
    {
        T.Add("loss: a highlight made in a partial build does not bury those of the missing chapters", async () =>
        {
            foreach (bool restart in new[] { false, true })
            {
                string root = T.TempDir(), path = @"C:\p\thesis.pdf";
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("full", path);
                store.AddHighlight("full", Mark("chapter 2"));
                store.AddHighlight("full", Mark("chapter 3"));
                store = await NextAsync(store, root, restart);
                T.Eq(0, (await store.LoadAsync("partial", path, null, new Revision("chapter 1").Relocate)).Highlights.Count);
                store.AddHighlight("partial", Mark("chapter 1"));
                store = await NextAsync(store, root, restart);

                var n = await store.LoadAsync("full-again", path, null, new Revision().Relocate);
                T.Seq(["chapter 1", "chapter 2", "chapter 3"], Texts(n).Order());
                T.True(n.Highlights.TrueForAll(h => !h.Detached));
                T.Seq(["full-again.json"], Files(root));
                store = await NextAsync(store, root, restart);
                T.Eq(3, (await store.LoadAsync("full-again", path)).Highlights.Count);
            }
        });

        T.Add("loss: notes that do not belong to a build are searched for once, unless they change", async () =>
        {
            foreach (bool restart in new[] { false, true })
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                await WriteAsync(root, "a", path, 5, "one");
                var store = new NotesStore(root, Fast);
                var partial = new Revision("late");
                await store.LoadAsync("b", path, null, partial.Relocate);
                store.AddHighlight("b", Mark("in b"));
                T.Eq(1, partial.Calls);
                for (int i = 0; i < 3; i++)
                {
                    store = await NextAsync(store, root, restart);
                    T.Seq(["in b"], Texts(await store.LoadAsync("b", path, null, partial.Relocate)));
                }
                T.Eq(1, partial.Calls);

                // The other revision is opened again and gets a highlight that this one has as well.
                await store.LoadAsync("a", path, null, new Revision("nothing").Relocate);
                store.AddHighlight("a", Mark("late"));
                store = await NextAsync(store, root, restart);
                var n = await store.LoadAsync("b", path, null, partial.Relocate);
                T.Eq(2, partial.Calls);
                T.Seq(["one", "in b", "late"], Texts(n));
                T.Seq([true, false, false], n.Highlights.Select(h => h.Detached));
            }
        });

        T.Add("loss: many notes under one path take one search, also in the next run if they do not belong there", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            for (int i = 0; i < 8; i++) await WriteAsync(root, "r" + i, path, 10 + i, "passage " + i);
            var store = new NotesStore(root, Fast);
            var other = new Revision("passage 7");
            T.Seq(["passage 7"], Texts(await store.LoadAsync("other", path, null, other.Relocate)));
            var foreign = new Revision("nothing");
            foreach (bool restart in new[] { true, false, true, true })
            {
                T.Eq(0, (await store.LoadAsync("foreign", path, null, foreign.Relocate)).Highlights.Count);
                store = await NextAsync(store, root, restart);
            }
            T.Eq(1, other.Calls);
            T.Eq(1, foreign.Calls, "remembered, although the document has no notes itself");
            var revision = new Revision();
            T.Eq(8, (await store.LoadAsync("x", path, null, revision.Relocate)).Highlights.Count);
            T.Eq(1, revision.Calls);
            T.Seq(["x.json"], Files(root));
        });

        T.Add("loss: notes that were locked are adopted later, whatever was edited meanwhile", async () =>
        {
            foreach (bool restart in new[] { false, true })
            foreach (string? legacy in new[] { null, "a" })
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                await WriteAsync(root, "a", path, 5, "one", "two");
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("other", @"C:\p\other.pdf"); // the folder has been read
                using (new FileStream(NotesPath(root, "a"), FileMode.Open, FileAccess.Read, FileShare.None))
                    T.Eq(0, (await store.LoadAsync("b", path, legacy, new Revision().Relocate)).Highlights.Count);
                store.AddHighlight("b", Mark("meanwhile"));
                store = await NextAsync(store, root, restart);
                T.Seq(["one", "two", "meanwhile"], Texts(await store.LoadAsync("b", path, legacy, new Revision().Relocate)));
                T.Seq(legacy is null ? ["b.json"] : ["a.json", "b.json"], Files(root));
            }
        });

        T.Add("loss: a failing search keeps the notes that need it waiting, not the others", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            await WriteAsync(root, "legacy", path, 9, "from the first release");
            await WriteAsync(root, "b", path, 1, "two");
            var store = new NotesStore(root, Fast);
            T.Seq(["from the first release"], Texts(await store.LoadAsync("c", path, "legacy", _ => throw new IOException())));
            T.Seq(["from the first release", "one", "two"], Texts(await store.LoadAsync("c", path, "legacy", new Revision().Relocate)).Order());
        });
    }

    private static void RegisterOriginals()
    {
        T.Add("loss: a renamed original keeps its highlights when a new version takes its place", async () =>
        {
            foreach (bool restart in new[] { false, true })
            {
                string root = T.TempDir(), path = Pdf(root, "report.pdf"), v1 = Path.Combine(root, "report-v1.pdf");
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("old", path);
                store.AddHighlight("old", Mark("in both"));
                var lost = store.AddHighlight("old", Mark("only in the old one"));
                store.SetMark("old", 'a', new MarkPosition(7, 0, 0, 1));
                store = await NextAsync(store, root, restart);

                File.Move(path, v1);
                Pdf(root, "report.pdf");
                T.Eq(2, (await store.LoadAsync("new", path, null, new Revision("in both").Relocate)).Highlights.Count);
                store.AddHighlight("new", Mark("only in the new one"));
                for (int i = 2; i <= 30; i++) await store.LoadAsync("new" + i, path, null, new Revision("in both", "only in the new one").Relocate); // built again and again
                store = await NextAsync(store, root, restart);

                var n = await store.LoadAsync("old", v1, null, new Revision("in both", "only in the old one").Relocate);
                T.Seq(["in both", "only in the old one"], Texts(n));
                T.True(n.Highlights.TrueForAll(h => !h.Detached));
                T.Eq(7, n.Marks['a'].PageIndex);
                T.Eq(v1, n.FilePath);
                T.Seq([], n.OtherPaths);

                // Two documents from now on.
                store.RemoveHighlight("old", lost.Id, v1);
                store.AddHighlight("old", Mark("late, in the old one"), v1);
                store = await NextAsync(store, root, restart);
                T.Seq(["in both", "only in the old one", "only in the new one"], Texts(await store.LoadAsync("new30", path)));
                var again = new Revision();
                T.Seq(["in both", "late, in the old one"], Texts(await store.LoadAsync("old", v1, null, again.Relocate)));
                T.Eq(0, again.Calls);
                T.Seq(["new30.json", "old.json"], Files(root));
            }
        });

        T.Add("loss: a copy that was never opened has the highlights of the original", async () =>
        {
            string root = T.TempDir(), path = Pdf(root, "a.pdf");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.AddHighlight("a", Mark("one"));
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            string copy = Pdf(root, "copy.pdf");
            T.Seq(["one"], Texts(await store.LoadAsync("a", copy, null, new Revision().Relocate)));

            // Both back at the same path: everything of both, and what was deleted in the original stays deleted.
            store.AddHighlight("b", Mark("in b"), path);
            store.RemoveHighlight("a", store.TryGetLoaded("a")!.Highlights[0].Id, copy);
            await store.FlushAsync();
            store = new NotesStore(root, Fast);
            T.Seq(["in b"], Texts(await store.LoadAsync("a", path, null, new Revision().Relocate)));
        });

        T.Add("loss: an original does not need the notes of the later version", async () =>
        {
            string root = T.TempDir(), path = Pdf(root, "a.pdf"), v1 = Path.Combine(root, "v1.pdf");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.AddHighlight("a", Mark("one"));
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            File.Copy(path, v1);
            store = new NotesStore(root, Fast);
            await store.LoadAsync("other", @"C:\p\other.pdf");
            using (new FileStream(NotesPath(root, "b"), FileMode.Open, FileAccess.Read, FileShare.None))
                T.Seq(["one"], Texts(await store.LoadAsync("a", v1, null, new Revision().Relocate)));
            store.AddHighlight("a", Mark("meanwhile"), v1);
            T.Seq(["one", "meanwhile"], Texts(await store.LoadAsync("a", v1, null, new Revision().Relocate)));
        });

        T.Add("loss: the list of earlier revisions is bounded", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var notes = new DocumentNotes();
            for (int i = 0; i < 1000; i++)
            {
                notes.Adopted["r" + i] = DateTime.UtcNow.AddMinutes(i);
                notes = notes.Clone();
            }
            T.Eq(DocumentNotes.MaxRevisions, notes.Adopted.Count);
            T.True(notes.Adopted.ContainsKey("R999") && !notes.Adopted.ContainsKey("r1"), "the latest are kept, whatever their case");

            // The longest list is still found by reading only the start of the file.
            var store = new NotesStore(root, Never);
            await store.LoadAsync("r0", path);
            store.AddHighlight("r0", Mark("one"));
            for (int i = 1; i <= DocumentNotes.MaxRevisions; i++) await store.LoadAsync(i.ToString("x32"), path, null, new Revision().Relocate);
            await store.FlushAsync();
            var n = await new NotesStore(root, Fast).LoadAsync(1.ToString("X32"), @"C:\p\v1.pdf", null, new Revision().Relocate);
            T.Seq(["one"], Texts(n));
        });
    }

    private static void RegisterEvidence()
    {
        T.Add("loss: a common word does not move notes to another document", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\download.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("paper", path);
            store.AddHighlight("paper", Bare("data"));
            store.AddHighlight("paper", Bare("identical laboratory conditions"));
            await store.FlushAsync();
            byte[] before = File.ReadAllBytes(NotesPath(root, "paper"));
            T.Eq(0, (await store.LoadAsync("invoice", path, null, new Revision("data").Relocate)).Highlights.Count);
            await store.FlushAsync();
            T.Seq(before, File.ReadAllBytes(NotesPath(root, "paper")));
            T.Eq(2, (await store.LoadAsync("rebuilt", path, null, new Revision().Relocate)).Highlights.Count);
        });

        T.Add("loss: what shows that it is the same document", async () =>
        {
            string sentence = "a sentence that is long enough to be found in one document only";
            foreach (var (highlights, found, adopted) in new (Highlight[], string[], bool)[]
            {
                ([Bare("data")], ["data"], false),
                ([Bare("data"), Bare("model"), Bare("result")], ["data", "model", "result"], true),
                ([Bare("laboratory conditions")], ["laboratory conditions"], true),
                ([Bare("laboratory conditions"), Bare("margin")], ["laboratory conditions"], false),
                ([Bare(sentence), Bare("margin")], [sentence], true),
                ([Bare("data") with { Before = "trained on public ", After = " gathered over" }, Bare("margin")], ["data"], true),
                ([Bare("data") with { Before = " ", After = "" }, Bare("margin")], ["data"], false),
                ([Bare("gone") with { Detached = true }], [], true),
            })
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("a", path);
                foreach (var h in highlights) store.AddHighlight("a", h);
                var n = await store.LoadAsync("b", path, null, found.Length == 0 ? new Revision("nothing").Relocate : new Revision(found).Relocate);
                T.Eq(adopted ? highlights.Length : 0, n.Highlights.Count, string.Join(" | ", highlights.Select(h => h.Text)));
            }
        });
    }

    private static void RegisterCopies()
    {
        T.Add("loss: what was removed does not come back from notes that were adopted before", async () =>
        {
            foreach (bool restart in new[] { false, true })
            {
                string root = T.TempDir(), path = Pdf(root, "a.pdf"), copy = Pdf(root, "copy.pdf");
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("a", copy);
                var one = store.AddHighlight("a", Mark("one"));
                store.AddHighlight("a", Mark("two"));
                await store.LoadAsync("a", path);
                await store.LoadAsync("b", path, null, new Revision().Relocate);
                store.RemoveHighlight("b", one.Id, path);
                store = await NextAsync(store, root, restart);

                // The copy is changed in the same way: nothing new in its old notes.
                var revision = new Revision();
                T.Seq(["two"], Texts(await store.LoadAsync("b", copy, null, revision.Relocate)));
                T.Eq(0, revision.Calls);
                store = await NextAsync(store, root, restart);

                // Only the highlight made in the copy since then is new.
                await store.LoadAsync("a", Pdf(root, "third.pdf"));
                store.AddHighlight("a", Mark("three"));
                store = await NextAsync(store, root, restart);
                T.Seq(["two", "three"], Texts(await store.LoadAsync("b", Path.Combine(root, "third.pdf"), null, revision.Relocate)));
            }
        });

        T.Add("loss: going back to a revision that kept its notes, removals included", async () =>
        {
            string root = T.TempDir(), path = Pdf(root, "a.pdf"), copy = Pdf(root, "copy.pdf");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", copy);
            var one = store.AddHighlight("a", Mark("one"));
            store.AddHighlight("a", Mark("two"));
            await store.LoadAsync("a", path);
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            store.RemoveHighlight("b", one.Id, path);
            store.AddHighlight("b", Mark("three"), path);
            File.Delete(copy);
            await store.FlushAsync();
            var n = await new NotesStore(root, Fast).LoadAsync("a", path, null, new Revision("three").Relocate);
            T.Seq(["two", "three"], Texts(n));
            T.True(n.Highlights.TrueForAll(h => !h.Detached));
            T.Seq(["a.json"], Files(root));
        });

        T.Add("loss: of one highlight in several files the latest version counts, whichever file is more recent", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var a = (await WriteAsync(root, "a", path, 1, "shared"))[0];
            var writer = new NotesStore(root, Never);
            await writer.LoadAsync("b", path);
            writer.AddHighlight("b", a with { Note = "the latest", ModifiedUtc = a.ModifiedUtc.AddMinutes(1) });
            await writer.FlushAsync();
            File.SetLastWriteTimeUtc(NotesPath(root, "b"), DateTime.UtcNow.AddMinutes(-9));
            var n = await new NotesStore(root, Fast).LoadAsync("c", path, null, new Revision().Relocate);
            T.Eq("the latest", n.Highlights.Single().Note);
        });

        T.Add("loss: an edit made while the file changes goes with its path, not to a copy", async () =>
        {
            string root = T.TempDir(), path = Pdf(root, "a.pdf"), copy = Pdf(root, "copy.pdf");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", copy);
            await store.LoadAsync("a", path);
            var one = store.AddHighlight("a", Mark("one"), path);
            var two = store.AddHighlight("a", Mark("two"), path);
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            await store.LoadAsync("c", path, null, new Revision().Relocate);

            // The tab still shows the old document.
            T.True(store.AddHighlight("a", Mark("three"), path.ToUpperInvariant()).Detached);
            T.True(store.UpdateHighlight("a", one.Id, h => h with { Note = "late" }, path) is not null);
            T.True(store.RemoveHighlight("a", two.Id, path));
            store.SetMark("a", 'q', new MarkPosition(5, 0, 0, 1), path);
            store.SetGlobalMark('Q', path, "a", new MarkPosition(5, 0, 0, 1));
            var n = store.TryGetLoaded("c")!;
            T.Seq(["one", "three"], Texts(n));
            T.True(n.Highlights[0] is { Note: "late", PageIndex: 5 });
            T.Eq(5, n.Marks['q'].PageIndex);
            T.True(store.TryGetGlobalMark('Q', out var global) && global.DocumentId == "c" && global.FilePath == path);

            // So does the first highlight of all, and one in the copy stays there.
            T.True(!store.AddHighlight("a", Mark("in the copy"), copy).Detached);
            T.Seq(["one", "two", "in the copy"], Texts(store.TryGetLoaded("a")!));
            T.Eq(copy, store.TryGetLoaded("a")!.FilePath);
        });

        T.Add("loss: the first highlight of a file that is open twice goes with its path as well", async () =>
        {
            string root = T.TempDir(), path = Pdf(root, "a.pdf"), copy = Pdf(root, "copy.pdf");
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", copy);
            await store.LoadAsync("a", path);
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            store.AddHighlight("a", Mark("one"), path);
            store.AddHighlight("a", Mark("two"), copy);
            T.Seq(["one"], Texts(store.TryGetLoaded("b")!));
            T.Seq(["two"], Texts(store.TryGetLoaded("a")!));
        });

        T.Add("loss: an edit made while another document takes the place stays with the old one", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.AddHighlight("a", Mark("one"), path);
            await store.LoadAsync("b", path, null, new Revision("nothing").Relocate);
            T.True(!store.AddHighlight("a", Mark("two"), path).Detached);
            T.Eq(0, store.TryGetLoaded("b")!.Highlights.Count);
            T.Seq(["one", "two"], Texts(await store.LoadAsync("c", path, null, new Revision().Relocate)));
        });
    }

    private static void RegisterMarks()
    {
        T.Add("loss: a mark remembers how the pages were turned, and one without that stays without", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var turned = new MarkPosition(3, 10, 20, 1.5) { Rotation = 3 };
            var plain = new MarkPosition(4, 1, 2, 1);
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.SetMark("a", 't', turned with { X = float.NaN });
            store.SetMark("a", 't', turned with { X = 10 }, path);
            store.SetMark("a", 'p', plain);
            store.SetMark("a", 'z', plain with { Rotation = 0 });
            store.SetGlobalMark('T', path, "a", turned);
            store.AddHighlight("a", Mark("one"));
            await store.FlushAsync();
            string json = File.ReadAllText(NotesPath(root, "a"));
            T.Eq(2, json.Split("\"rotation\"").Length - 1, "written only where it is known");

            store = new NotesStore(root, Fast);
            var n = await store.LoadAsync("b", path, null, new Revision().Relocate);
            await store.FlushAsync();
            foreach (var notes in new[] { n, await new NotesStore(root).LoadAsync("a", @"C:\p\original.pdf"), await new NotesStore(root).LoadAsync("b", path) })
            {
                T.Eq(turned, notes.Marks['t']);
                T.Eq(plain, notes.Marks['p']);
                T.True(notes.Marks['p'].Rotation is null && notes.Marks['z'].Rotation == 0);
            }
            T.True(new NotesStore(root).TryGetGlobalMark('T', out var global) && global.Position == turned);
        });

        T.Add("loss: global marks survive a marks file that was locked when first read", async () =>
        {
            string root = T.TempDir();
            var store = new NotesStore(root, Fast);
            store.SetGlobalMark('A', @"C:\p\a.pdf", null, new MarkPosition(1, 0, 0, 1));
            store.SetGlobalMark('B', @"C:\p\b.pdf", null, new MarkPosition(1, 0, 0, 1));
            await store.FlushAsync();
            byte[] before = File.ReadAllBytes(Path.Combine(root, "marks.json"));
            store = new NotesStore(root, Never);
            using (new FileStream(Path.Combine(root, "marks.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                T.True(!store.TryGetGlobalMark('A', out _));
                store.SetGlobalMark('B', @"C:\p\b.pdf", null, new MarkPosition(2, 0, 0, 1));
                store.SetGlobalMark('C', @"C:\p\c.pdf", null, new MarkPosition(3, 0, 0, 1));
                await store.FlushAsync();
            }
            T.Seq(before, File.ReadAllBytes(Path.Combine(root, "marks.json")), "not overwritten while it could not be read");
            await store.FlushAsync();
            foreach (var s in new[] { store, new NotesStore(root) })
                T.Seq([1, 2, 3], "ABC".Select(c => s.TryGetGlobalMark(c, out var m) ? m.Position.PageIndex : -1));
        });

        T.Add("loss: global marks follow a file that was moved", async () =>
        {
            foreach (string? legacy in new[] { null, "former" })
            {
                string root = T.TempDir(), path = Pdf(root, "a.pdf"), moved = Path.Combine(root, "moved.pdf");
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("a", path);
                store.SetGlobalMark('A', path, legacy ?? "a", new MarkPosition(1, 0, 0, 1));
                store.SetGlobalMark('B', path, "another document", new MarkPosition(2, 0, 0, 1));
                await store.FlushAsync();

                File.Copy(path, moved);
                store = new NotesStore(root, Fast);
                await store.LoadAsync("a", moved, legacy);
                T.True(store.TryGetGlobalMark('A', out var mark) && mark.FilePath == path, "only copied");

                File.Delete(path);
                store = new NotesStore(root, Fast);
                await store.LoadAsync("a", moved, legacy);
                await store.FlushAsync();
                store = new NotesStore(root);
                T.True(store.TryGetGlobalMark('A', out mark) && mark.FilePath == moved && mark.DocumentId == "a");
                T.True(store.TryGetGlobalMark('B', out mark) && mark.FilePath == path);
            }
        });
    }

    /// <summary>Two stores on one folder stand for two windows started with --new-window.</summary>
    private static void RegisterProcesses()
    {
        T.Add("loss: two processes that adopt the same notes keep the highlights of both", async () =>
        {
            for (int i = 0; i < 20; i++)
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                await WriteAsync(root, "a", path, 5, "one");
                NotesStore first = new(root, Fast), second = new(root, Fast);
                await first.LoadAsync("a", path);
                await second.LoadAsync("a", path);
                first.AddHighlight("a", Mark("in the first"));
                if (i % 2 == 0) await first.FlushAsync(); // or still waiting to be saved
                second.AddHighlight("a", Mark("in the second"));

                await Task.WhenAll(first.LoadAsync("b", path, null, new Revision().Relocate), second.LoadAsync("b", path, null, new Revision().Relocate));
                await Task.WhenAll(first.FlushAsync(), second.FlushAsync());
                await Task.Delay(60); // whatever was still scheduled
                var n = await new NotesStore(root).LoadAsync("b", path, null, new Revision().Relocate);
                T.Seq(["in the first", "in the second", "one"], Texts(n).Order());
            }
        });

        T.Add("loss: an unsaved highlight counts, although another process has adopted the notes at a later time", async () =>
        {
            foreach (bool restart in new[] { false, true })
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                await WriteAsync(root, "a", path, 5, "one", "two");
                NotesStore first = new(root, TimeSpan.FromMinutes(1)), second = new(root, TimeSpan.FromMinutes(1));
                await first.LoadAsync("a", path);
                await second.LoadAsync("a", path);
                first.AddHighlight("a", Mark("in the first"));
                second.AddHighlight("a", Mark("in the second"));
                var n = await second.LoadAsync("b", path, null, new Revision().Relocate);
                second.RemoveHighlight("b", n.Highlights.Single(h => h.Text == "one").Id);
                await second.FlushAsync();

                if (restart) // the file comes back with an edit that is older than what was adopted from it
                {
                    await first.FlushAsync();
                    first = new NotesStore(root, Fast);
                }
                await first.LoadAsync("b", path, null, new Revision().Relocate);
                await first.FlushAsync();
                T.Seq(["in the first", "in the second", "two"], Texts(await new NotesStore(root).LoadAsync("b", path)).Order());
                T.Seq(["b.json"], Files(root));
            }
        });

        T.Add("loss: a process that finds nothing does not overwrite what the other has just adopted", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            NotesStore first = new(root, Fast), second = new(root, Fast);
            await second.LoadAsync("b", @"C:\p\elsewhere.pdf"); // has seen that there are no notes yet
            await first.LoadAsync("b", path, null, new Revision().Relocate);
            second.AddHighlight("b", Mark("two"));
            await second.FlushAsync();
            T.Seq(["one", "two"], Texts(await new NotesStore(root).LoadAsync("b", path)));

            // What one removes stays removed, although the other still has it.
            var one = first.TryGetLoaded("b")!.Highlights[0];
            T.True(first.RemoveHighlight("b", one.Id));
            await first.FlushAsync();
            T.Seq(["two"], Texts(first.TryGetLoaded("b")!));
            T.Seq(["two"], Texts(await new NotesStore(root).LoadAsync("b", path)));
        });

        T.Add("loss: a highlight removed in one process is removed in the other, unless it was edited there later", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one", "two", "three");
            NotesStore first = new(root, Fast), second = new(root, TimeSpan.FromMinutes(1));
            await first.LoadAsync("a", path);
            var n = await second.LoadAsync("a", path);
            second.UpdateHighlight("a", n.Highlights[0].Id, h => h with { Note = "edited before" });
            first.RemoveHighlight("a", n.Highlights[0].Id);
            first.RemoveHighlight("a", n.Highlights[1].Id);
            await first.FlushAsync();
            second.UpdateHighlight("a", n.Highlights[1].Id, h => h with { Note = "edited after" });
            await second.FlushAsync();
            foreach (var store in new[] { first, second, new NotesStore(root) })
                T.Seq(["two", "three"], Texts(await store.LoadAsync("a", path)).OrderDescending());
        });

        T.Add("loss: a late save of the old notes by the other process is not deleted", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one", "two");
            NotesStore first = new(root, Fast), second = new(root, Fast);
            await second.LoadAsync("a", path); // still shows the old revision
            var revision = new Revision
            {
                During = async call =>
                {
                    if (call > 1) return;
                    second.AddHighlight("a", Mark("late"));
                    await second.FlushAsync();
                },
            };
            var n = await first.LoadAsync("b", path, null, revision.Relocate);
            first.RemoveHighlight("b", n.Highlights.Single(h => h.Text == "one").Id);
            await first.FlushAsync();
            n = await new NotesStore(root, Fast).LoadAsync("b", path, null, new Revision().Relocate);
            T.Seq(["late", "two"], Texts(n).Order());
            T.Seq(["b.json"], Files(root));
        });
    }
}
