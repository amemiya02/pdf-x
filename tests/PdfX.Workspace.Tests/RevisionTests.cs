using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using PdfX.Workspace.Notes;

namespace PdfX.Workspace.Tests;

/// <summary>Notes that follow a document through rebuilds, moves and copies.</summary>
internal static partial class RevisionTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(30);
    /// <summary>Long enough that nothing is on disk unless it was written at once.</summary>
    private static readonly TimeSpan Never = TimeSpan.FromMinutes(10);

    /// <summary>A relocator for a revision that has the given passages, each one page further down. No passages: all of them.</summary>
    private sealed class Revision(params string[] passages)
    {
        public int Calls;
        public Func<int, Task>? During;

        public async Task<IReadOnlyList<Highlight>> Relocate(IReadOnlyList<Highlight> highlights)
        {
            int call = Interlocked.Increment(ref Calls);
            if (During is not null) await During(call);
            return highlights.Select(h => passages.Length == 0 || passages.Contains(h.Text)
                ? h with { PageIndex = h.PageIndex + 1, CharIndex = h.CharIndex + 5, Rects = [new RectF(9, 9, 9, 9)], Detached = false }
                : h with { Detached = true }).ToList();
        }
    }

    private static Highlight Mark(string text, string? note = null) => Highlight.Create(3, 40, text.Length, [new RectF(1, 2, 3, 4)], text, HighlightColor.Green, note, "before ", " after");

    /// <summary>The files of the notes folder that are not put aside.</summary>
    private static string[] Files(string root) => [.. AllFiles(root).Where(f => !IsAside(f)).Select(f => Path.GetFileName(f)).Order()];

    /// <summary>The highlights in the files that are put aside, by id.</summary>
    private static string Aside(string root) => string.Join(" | ", AllFiles(root).Where(IsAside).Order().Select(f =>
        $"{Path.GetFileNameWithoutExtension(f)}: {string.Join(", ", JsonSerializer.Deserialize(File.ReadAllText(f), OldFormatContext.Default.OldNotes)!.Highlights.Select(h => h.Text))}"));

    private static string[] AllFiles(string root) => Directory.Exists(Path.Combine(root, "notes")) ? Directory.GetFiles(Path.Combine(root, "notes")) : [];

    private static bool IsAside(string file) => File.ReadAllText(file).Contains("\"asidePath\": \"");

    private static string NotesPath(string root, string id) => Path.Combine(root, "notes", id + ".json");

    private static IEnumerable<string> Texts(DocumentNotes notes) => notes.Highlights.Select(h => h.Text);

    /// <summary>Notes written by an earlier run of the app, <paramref name="minutesAgo"/> minutes ago.</summary>
    private static async Task<List<Highlight>> WriteAsync(string root, string id, string path, int minutesAgo, params string[] texts)
    {
        var store = new NotesStore(root, Never);
        await store.LoadAsync(id, path);
        var added = texts.Select(t => store.AddHighlight(id, Mark(t, "note on " + t))).ToList();
        store.SetMark(id, 'a', new MarkPosition(7, 1, 2, 1.5));
        await store.FlushAsync();
        File.SetLastWriteTimeUtc(NotesPath(root, id), DateTime.UtcNow.AddMinutes(-minutesAgo));
        return added;
    }

    public static void Register()
    {
        RegisterFormat();
        RegisterRules();
        RegisterEdits();
        RegisterFolder();
        RegisterLosses();
        RegisterSaving();
    }

    private static void RegisterFormat()
    {
        T.Add("revision: context is cut to the characters next to the highlight", () =>
        {
            string far = new('x', 40);
            var h = Highlight.Create(0, 0, 1, [], "t", before: far + "near", after: "near" + far);
            T.Eq(Highlight.MaxContext, h.Before!.Length);
            T.Eq(Highlight.MaxContext, h.After!.Length);
            T.True(h.Before.EndsWith("near") && h.After.StartsWith("near"));
            T.True(Highlight.Create(0, 0, 1, [], "t") is { Before: null, After: null, Detached: false });
        });

        T.Add("revision: file of an earlier version loads", async () =>
        {
            string root = T.TempDir();
            Directory.CreateDirectory(Path.Combine(root, "notes"));
            File.WriteAllText(NotesPath(root, "old"), """
                {
                  "schemaVersion": 1,
                  "documentId": "old",
                  "filePath": "C:\\p\\a.pdf",
                  "highlights": [
                    { "id": "1", "pageIndex": 2, "charIndex": 7, "length": 3, "rects": [ { "x": 1, "y": 2, "w": 3, "h": 4 } ],
                      "text": "abc", "color": "Pink", "note": "n", "createdUtc": "2026-01-01T00:00:00Z", "modifiedUtc": "2026-01-02T00:00:00Z" }
                  ],
                  "marks": { "a": { "pageIndex": 1, "x": 0, "y": 5, "zoom": 1 } }
                }
                """);
            var n = await new NotesStore(root).LoadAsync("old", @"C:\p\a.pdf");
            var h = n.Highlights.Single();
            T.True(h is { Id: "1", PageIndex: 2, Text: "abc", Color: HighlightColor.Pink, Note: "n", Before: null, After: null, Detached: false });
            T.Eq(new RectF(1, 2, 3, 4), h.Rects[0]);
            T.Eq(5f, n.Marks['a'].Y);
            T.Eq(0, n.OtherPaths.Count);
        });

        T.Add("revision: new file is readable by an earlier version", async () =>
        {
            string root = T.TempDir();
            await WriteAsync(root, "a", @"C:\p\1.pdf", 1, "x", "y");
            var store = new NotesStore(root, Never);
            await store.LoadAsync("a", @"C:\p\2.pdf");
            await store.LoadAsync("b", @"C:\p\2.pdf", null, new Revision("x").Relocate);
            string json = File.ReadAllText(NotesPath(root, "b"));
            T.True(json.Contains("\"detached\": true") && json.Contains("\"before\"") && json.Contains("\"otherPaths\""));
            T.True(!json.Contains("\"detached\": false"), "written only when set");
            T.True(json.IndexOf("otherPaths") < json.IndexOf("highlights"), "paths first");
            var old = JsonSerializer.Deserialize(json, OldFormatContext.Default.OldNotes)!;
            T.Eq(1, old.SchemaVersion);
            T.Eq(@"C:\p\2.pdf", old.FilePath);
            T.Seq(["x", "y"], old.Highlights.Select(h => h.Text));
            T.Eq(7, old.Marks['a'].PageIndex);
        });
    }

    private static void RegisterRules()
    {
        T.Add("revision: same content under another path keeps its notes and remembers the path", async () =>
        {
            string root = T.TempDir();
            await WriteAsync(root, "a", @"C:\p\0.pdf", 1, "x");
            var revision = new Revision();
            for (int i = 1; i <= 10; i++)
            {
                var store = new NotesStore(root, Never);
                await store.LoadAsync("a", $@"C:\p\{i}.pdf", null, revision.Relocate);
                await store.FlushAsync();
            }
            var n = await new NotesStore(root).LoadAsync("a", @"c:\P\9.pdf", null, revision.Relocate);
            T.Eq(@"c:\P\9.pdf", n.FilePath);
            T.Seq(new[] { 10, 8, 7, 6, 5, 4, 3, 2 }.Select(i => $@"C:\p\{i}.pdf"), n.OtherPaths);
            T.Eq(3, n.Highlights.Single().PageIndex);
            T.Eq(0, revision.Calls);
        });

        T.Add("revision: rebuild carries highlights and marks over", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\thesis.pdf";
            var old = await WriteAsync(root, "a", path, 5, "one", "two");
            var store = new NotesStore(root, Never);
            store.Changed += (_, _) => throw new TestFailure("adopting is not an edit");
            var n = await store.LoadAsync("b", path, "legacy", new Revision("one").Relocate);

            T.Eq("b", n.DocumentId);
            T.Eq(path, n.FilePath);
            T.Seq(["one", "two"], Texts(n));
            var one = n.Highlights[0];
            T.True(one is { PageIndex: 4, CharIndex: 45, Detached: false, Note: "note on one", Color: HighlightColor.Green });
            T.Eq(new RectF(9, 9, 9, 9), one.Rects.Single());
            T.Eq(old[0].Id, one.Id);
            T.Eq(old[0].CreatedUtc, one.CreatedUtc);
            T.Eq(old[0].ModifiedUtc, one.ModifiedUtc);
            var two = n.Highlights[1];
            T.True(two is { PageIndex: 3, CharIndex: 40, Detached: true, Text: "two", Before: "before ", After: " after", Note: "note on two" });
            T.Eq(new RectF(1, 2, 3, 4), two.Rects.Single());
            T.Eq(7, n.Marks['a'].PageIndex);

            // At once, not after the save delay, and in place of the old file, which is kept without its path.
            T.Seq(["b.json"], Files(root));
            T.Eq("a: one, two", Aside(root));
            T.Seq(["one", "two"], Texts(await new NotesStore(root).LoadAsync("b", path)));
        });

        T.Add("revision: of rebuilds in a row only the last is found by path, in one run or several", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\thesis.pdf";
            await WriteAsync(root, "r0", path, 5, "one");
            var store = new NotesStore(root, Fast);
            for (int i = 1; i <= 3; i++)
            {
                var n = await store.LoadAsync("r" + i, path, null, new Revision().Relocate);
                T.Eq(3 + i, n.Highlights.Single().PageIndex);
                T.Seq([$"r{i}.json"], Files(root));
            }
            for (int i = 4; i <= 6; i++)
            {
                await new NotesStore(root, Fast).LoadAsync("r" + i, path, null, new Revision().Relocate);
                T.Seq([$"r{i}.json"], Files(root));
            }
        });

        T.Add("revision: without a working relocator nothing is adopted, written or changed", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            byte[] before = File.ReadAllBytes(NotesPath(root, "a"));
            var store = new NotesStore(root, Fast);
            T.Eq(0, (await store.LoadAsync("b", path)).Highlights.Count);
            T.Eq(0, (await store.LoadAsync("b", path, null, _ => throw new OperationCanceledException())).Highlights.Count);
            T.Eq(0, (await store.LoadAsync("b", path, null, _ => Task.FromException<IReadOnlyList<Highlight>>(new IOException()))).Highlights.Count);
            T.Eq(0, (await store.LoadAsync("b", path, null, _ => null!)).Highlights.Count);
            await store.FlushAsync();
            T.Seq(["a.json"], Files(root));
            T.Seq(before, File.ReadAllBytes(NotesPath(root, "a")));
            T.Eq(1, (await store.LoadAsync("b", path, null, new Revision().Relocate)).Highlights.Count, "tried again next time");
        });

        T.Add("revision: relocator that forgets or alters highlights loses nothing", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one", "two", "three", "four");
            var store = new NotesStore(root, Fast);
            T.Eq(0, (await store.LoadAsync("b", path, null, list => Task.FromResult<IReadOnlyList<Highlight>>([list[2], list[0]]))).Highlights.Count);
            T.Seq(["a.json"], Files(root), "one was forgotten: they wait");
            var n = await store.LoadAsync("b", path, null, list => Task.FromResult<IReadOnlyList<Highlight>>(
            [
                list[0] with { Text = "", Detached = true, PageIndex = 99 },
                list[1] with { Id = "another" },
                list[2] with { Note = null, Color = HighlightColor.Pink, PageIndex = 1, Rects = [new RectF(float.NaN, 0, 1, 1), new RectF(5, 5, 5, 5)] },
                list[3],
            ]));
            T.Seq(["one", "two", "three", "four"], Texts(n));
            T.True(n.Highlights[0] is { Detached: true, PageIndex: 3 });
            T.True(n.Highlights[1] is { Detached: true, PageIndex: 3 });
            T.True(n.Highlights[2] is { Detached: false, PageIndex: 1, Note: "note on three", Color: HighlightColor.Green });
            T.Eq(new RectF(5, 5, 5, 5), n.Highlights[2].Rects.Single());
            T.Seq(["b.json"], Files(root));
        });

        T.Add("revision: another document of the same name leaves the notes alone; a later good build gets them all", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one", "two");
            byte[] before = File.ReadAllBytes(NotesPath(root, "a"));
            var written = File.GetLastWriteTimeUtc(NotesPath(root, "a"));

            var store = new NotesStore(root, Fast);
            var half = await store.LoadAsync("b", path, null, new Revision("other").Relocate);
            T.Eq(0, half.Highlights.Count);
            T.Eq(0, half.Marks.Count);
            await store.FlushAsync();
            T.Seq(["a.json"], Files(root));
            T.Seq(before, File.ReadAllBytes(NotesPath(root, "a")));
            T.Eq(written, File.GetLastWriteTimeUtc(NotesPath(root, "a")));

            var n = await store.LoadAsync("c", path, null, new Revision().Relocate);
            T.Seq(["one", "two"], Texts(n));
            T.True(n.Highlights.TrueForAll(h => !h.Detached));
            T.Seq(["c.json"], Files(root));
        });

        T.Add("revision: highlights made in a half-finished build do not hide the original ones", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one", "two");
            await WriteAsync(root, "b", path, 1, "only in b");
            var n = await new NotesStore(root, Fast).LoadAsync("c", path, null, new Revision("one", "two").Relocate);
            T.Seq(["one", "two"], Texts(n));
            T.Seq(["b.json", "c.json"], Files(root));
        });

        T.Add("revision: marks alone are adopted without a relocator", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5);
            var n = await new NotesStore(root, Fast).LoadAsync("b", path);
            T.Eq(7, n.Marks['a'].PageIndex);
            T.Seq(["b.json"], Files(root));
        });

        T.Add("revision: the notes of all earlier revisions of the path come together", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 9, "oldest");
            await WriteAsync(root, "b", path, 2, "latest");
            await WriteAsync(root, "c", path, 5, "middle");
            await WriteAsync(root, "d", @"C:\p\other.pdf", 1, "other file");
            var revision = new Revision();
            var n = await new NotesStore(root, Fast).LoadAsync("x", @"C:\P\A.pdf", null, revision.Relocate);
            T.Seq(["oldest", "latest", "middle"], Texts(n), "in the order in which they were made here");
            T.Eq(1, revision.Calls, "one search for all of them");
            T.Seq(["d.json", "x.json"], Files(root));
            T.Eq("a: oldest | b: latest | c: middle", Aside(root));
        });

        T.Add("revision: notes of the former kind of id are taken over as they are", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "legacy", path, 5, "one");
            await WriteAsync(root, "z", path, 1, "a later rebuild");
            byte[] legacy = File.ReadAllBytes(NotesPath(root, "legacy"));
            var revision = new Revision();
            var n = await new NotesStore(root, Never).LoadAsync("b", path, "legacy", revision.Relocate);
            T.Seq(["one", "a later rebuild"], Texts(n));
            T.Eq(1, revision.Calls, "only the rebuild has to be searched");
            T.True(n.Highlights[0] is { PageIndex: 3, CharIndex: 40, Detached: false });
            T.Eq(7, n.Marks['a'].PageIndex);
            T.Seq(["b.json", "legacy.json"], Files(root));
            T.Seq(legacy, File.ReadAllBytes(NotesPath(root, "legacy")), "the release that wrote them still finds them");
        });

        T.Add("revision: highlights that lost their text earlier stay visible after the next change", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.AddHighlight("a", Mark("one"));
            var two = store.AddHighlight("a", Mark("two"));
            T.True((await store.LoadAsync("b", path, null, new Revision("two").Relocate)).Highlights[0].Detached);
            store.RemoveHighlight("b", two.Id);
            var n = await store.LoadAsync("c", path, null, new Revision("nothing").Relocate);
            T.True(n.Highlights.Single() is { Text: "one", Detached: true });
        });

        T.Add("revision: own notes are preferred to those of the former id and to older revisions", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var own = await WriteAsync(root, "b", path, 1, "own");
            foreach (string other in new[] { "a", "legacy" }) // each also has an earlier version of the highlight
            {
                var writer = new NotesStore(root, Never);
                await writer.LoadAsync(other, path);
                writer.AddHighlight(other, own[0] with { PageIndex = 50, Text = "stale", Note = "stale", ModifiedUtc = own[0].ModifiedUtc.AddMinutes(-9) });
                writer.AddHighlight(other, Mark("only in " + other));
                writer.SetMark(other, 'a', new MarkPosition(99, 0, 0, 1));
                await writer.FlushAsync();
                File.SetLastWriteTimeUtc(NotesPath(root, other), DateTime.UtcNow.AddMinutes(-5));
            }
            var editor = new NotesStore(root, Never);
            await editor.LoadAsync("b", @"C:\p\elsewhere.pdf");
            editor.SetMark("b", 'a', new MarkPosition(7, 0, 0, 1)); // later than those
            await editor.FlushAsync();
            var revision = new Revision();
            var n = await new NotesStore(root, Fast).LoadAsync("b", path, "legacy", revision.Relocate);
            T.Eq(1, revision.Calls);
            T.True(n.Highlights.Single(h => h.Id == own[0].Id) is { Text: "own", Note: "note on own", PageIndex: 3 });
            T.Eq(7, n.Marks['a'].PageIndex);
            T.Seq(["only in a", "only in legacy", "own"], Texts(n).Order());
            T.Seq(["b.json", "legacy.json"], Files(root));
        });

        T.Add("revision: back to an older revision takes the newer notes along", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            var one = store.AddHighlight("a", Mark("one"));
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            store.AddHighlight("b", Mark("two"));
            store.UpdateHighlight("b", one.Id, h => h with { Note = "edited in b" });
            var n = await store.LoadAsync("a", path, null, new Revision("one").Relocate);
            T.Seq(["one", "two"], Texts(n));
            T.True(n.Highlights[0] is { PageIndex: 3, Note: "edited in b", Detached: false } && n.Highlights[0].Id == one.Id, "its place in this revision is known");
            T.True(n.Highlights[1].Detached);
            T.Seq(["a.json"], Files(root));
            T.Eq("a", store.TryGetLoaded("b")!.DocumentId, "b leads to a now");
            T.Eq("a", store.TryGetLoaded("a")!.DocumentId);
        });

        T.Add("revision: newer notes win over the document's own, which are not lost", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var own = await WriteAsync(root, "a", path, 5, "shared", "only here");
            await WriteAsync(root, "b", path, 1, "new", "gone");
            var writer = new NotesStore(root, Never);
            await writer.LoadAsync("b", path);
            writer.AddHighlight("b", own[0] with { PageIndex = 50, Note = "later", ModifiedUtc = DateTime.UtcNow });
            await writer.FlushAsync();

            var n = await new NotesStore(root, Fast).LoadAsync("a", path, null, new Revision("new").Relocate);
            T.Seq(["shared", "only here", "new", "gone"], Texts(n));
            T.Seq([false, false, false, true], n.Highlights.Select(h => h.Detached));
            T.True(n.Highlights[0] is { PageIndex: 3, Note: "later" }, "not found again, but this revision knows where it is");
            T.Seq(["a.json"], Files(root));
        });

        T.Add("revision: a copy that still has the old content keeps its notes", async () =>
        {
            foreach (bool sameRun in new[] { false, true }) // adopted from disk, then from memory
            {
                string root = T.TempDir();
                string copy = Path.Combine(root, "copy.pdf"), path = Path.Combine(root, "a.pdf");
                File.WriteAllText(copy, "old");
                var store = new NotesStore(root, Fast);
                await store.LoadAsync("a", copy);
                store.AddHighlight("a", Mark("one"));
                await store.LoadAsync("a", path);
                if (!sameRun)
                {
                    await store.FlushAsync();
                    store = new NotesStore(root, Fast);
                }
                var n = await store.LoadAsync("b", path, null, new Revision().Relocate);
                T.Eq(4, n.Highlights.Single().PageIndex);
                T.Eq(path, n.FilePath);
                T.Seq([], n.OtherPaths);
                T.Seq(["a.json", "b.json"], Files(root));
                T.True(File.GetLastWriteTimeUtc(NotesPath(root, "a")) < File.GetLastWriteTimeUtc(NotesPath(root, "b")), "dropping a path is not an edit");
                if (!sameRun) await store.LoadAsync("a", copy);
                store.AddHighlight("a", Mark("in the copy"));
                T.Eq(1, store.TryGetLoaded("b")!.Highlights.Count, "two documents now");
                await store.FlushAsync();

                var kept = await new NotesStore(root).LoadAsync("a", copy);
                T.Seq(["one", "in the copy"], Texts(kept));
                T.True(kept.Highlights[0] is { PageIndex: 3, Detached: false });
                T.Eq(copy, kept.FilePath);
                T.Seq([], kept.OtherPaths);

                // Rebuilt as well, the copy takes its notes along like any other file.
                T.Seq(["one", "in the copy"], Texts(await new NotesStore(root, Fast).LoadAsync("c", copy, null, new Revision().Relocate)));
                T.Seq(["b.json", "c.json"], Files(root));
            }
        });

        T.Add("revision: a failed relocation does not bury the more recent notes", async () =>
        {
            foreach (bool sameRun in new[] { false, true })
            {
                string root = T.TempDir(), path = @"C:\p\a.pdf";
                await WriteAsync(root, "a", @"C:\p\elsewhere.pdf", 5, "one");
                await WriteAsync(root, "b", path, 1, "two");
                var store = new NotesStore(root, Fast);
                T.Seq(["one"], Texts(await store.LoadAsync("a", path)));
                await store.FlushAsync();
                if (!sameRun) store = new NotesStore(root, Fast);
                T.Seq(["one", "two"], Texts(await store.LoadAsync("a", path, null, new Revision().Relocate)));
                T.Seq(["a.json"], Files(root));
            }
        });

        T.Add("revision: found by an earlier path", async () =>
        {
            string root = T.TempDir();
            await WriteAsync(root, "a", @"C:\p\first.pdf", 5, "one");
            var store = new NotesStore(root, Never);
            await store.LoadAsync("a", @"C:\p\second.pdf");
            await store.FlushAsync();
            var n = await new NotesStore(root, Fast).LoadAsync("b", @"C:\p\first.pdf", null, new Revision().Relocate);
            T.Seq(["one"], Texts(n));
            T.Eq(@"C:\p\first.pdf", n.FilePath);
            T.Seq([@"C:\p\second.pdf"], n.OtherPaths);
        });

        T.Add("revision: global marks follow by path and by id", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.SetGlobalMark('A', path, "a", new MarkPosition(1, 0, 0, 1));
            store.SetGlobalMark('B', @"C:\p\a-old.pdf", "a", new MarkPosition(2, 0, 0, 1));
            store.SetGlobalMark('C', path, "some-former-id", new MarkPosition(3, 0, 0, 1));
            store.SetGlobalMark('D', @"C:\p\other.pdf", "other", new MarkPosition(4, 0, 0, 1));
            store.AddHighlight("a", Mark("one"));
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            await store.FlushAsync();
            foreach (var s in new[] { store, new NotesStore(root) })
            {
                await s.LoadAsync("b", path);
                T.Seq([path, path, path, @"C:\p\other.pdf"], "ABCD".Select(m => s.TryGetGlobalMark(m, out var global) ? global.FilePath : ""));
                T.True(s.TryGetGlobalMark('B', out var b) && b is { DocumentId: "b", Position.PageIndex: 2 }, "the file that had it is gone");
                T.True(s.TryGetGlobalMark('D', out var d) && d.DocumentId == "other");
            }
        });
    }

    private static void RegisterEdits()
    {
        T.Add("revision: an edit still waiting to be saved is carried over, and the old file does not come back", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            var one = store.AddHighlight("a", Mark("one"));
            await store.FlushAsync();
            store.UpdateHighlight("a", one.Id, h => h with { Note = "a moment ago" });
            store.AddHighlight("a", Mark("two"));
            var n = await store.LoadAsync("b", path, null, new Revision().Relocate);
            T.Seq(["a moment ago", null], n.Highlights.Select(h => h.Note));
            T.Seq(["b.json"], Files(root));
            await Task.Delay(150);
            T.Seq(["b.json"], Files(root));
            T.Eq("a: one, two", Aside(root));
        });

        T.Add("revision: edits during relocation", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            var h = new[] { "one", "two", "three" }.Select(t => store.AddHighlight("a", Mark(t))).ToArray();
            var revision = new Revision
            {
                During = call =>
                {
                    if (call > 1) return Task.CompletedTask;
                    store.AddHighlight("a", Mark("late"));
                    store.UpdateHighlight("a", h[0].Id, x => x with { Note = "late note" });
                    store.RemoveHighlight("a", h[1].Id);
                    store.SetMark("a", 'z', new MarkPosition(8, 0, 0, 1));
                    return Task.CompletedTask;
                },
            };
            var n = await store.LoadAsync("b", path, null, revision.Relocate);
            T.Eq(2, revision.Calls);
            T.Seq(["one", "three", "late"], Texts(n));
            T.True(n.Highlights.TrueForAll(x => x is { PageIndex: 4, Detached: false }));
            T.Eq("late note", n.Highlights[0].Note);
            T.Eq(8, n.Marks['z'].PageIndex);
        });

        T.Add("revision: edits that never stop end the relocation, not the highlights", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            store.AddHighlight("a", Mark("one"));
            var revision = new Revision { During = call => { store.AddHighlight("a", Mark("late " + call)); return Task.CompletedTask; } };
            var n = await store.LoadAsync("b", path, null, revision.Relocate);
            T.Eq(3, revision.Calls);
            T.Seq(["one", "late 1", "late 2", "late 3"], Texts(n));
            T.Seq([false, false, false, true], n.Highlights.Select(h => h.Detached), "the last one was not looked for");
            T.Seq(["b.json"], Files(root));
        });

        T.Add("revision: late edits under the old id reach the new notes", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            var one = store.AddHighlight("a", Mark("one"));
            var two = store.AddHighlight("a", Mark("two"));
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            await store.LoadAsync("c", path, null, new Revision().Relocate);

            var ids = new List<string?>();
            store.Changed += (_, e) => ids.Add(e.DocumentId);
            T.True(store.UpdateHighlight("a", one.Id, h => h with { Note = "late", Color = HighlightColor.Pink, PageIndex = 77 }) is { PageIndex: 5 });
            T.True(store.RemoveHighlight("b", two.Id));
            T.True(store.AddHighlight("a", Mark("three")).Detached, "its place in the new revision is unknown");
            store.SetMark("a", 'q', new MarkPosition(1, 0, 0, 1));
            store.SetGlobalMark('Q', path, "a", new MarkPosition(1, 0, 0, 1));
            T.Seq(["c", "c", "c", "c", "c"], ids);
            T.True(store.TryGetMark("b", 'q', out _) && store.TryGetGlobalMark('Q', out var global) && global.DocumentId == "c");
            T.Eq("c", store.TryGetLoaded("a")!.DocumentId);

            await store.FlushAsync();
            T.Seq(["c.json"], Files(root));
            var n = await new NotesStore(root).LoadAsync("c", path);
            T.Seq(["one", "three"], Texts(n));
            T.True(n.Highlights[0] is { PageIndex: 5, Note: "late", Color: HighlightColor.Pink }, "the note changes, the new position stays");
        });

        T.Add("revision: first highlight of a page that was just reloaded goes to the new revision", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("a", path);
            await store.LoadAsync("b", path, null, new Revision().Relocate);
            await store.FlushAsync();
            T.Seq([], Files(root));
            store.AddHighlight("a", Mark("late"));
            await store.FlushAsync();
            T.Seq(["b.json"], Files(root));
        });

        T.Add("revision: concurrent loads of a document share one, later revisions wait their turn", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            var store = new NotesStore(root, Fast);
            var b = new Revision { During = _ => Task.Delay(80) };
            var c = new Revision();
            var loads = Enumerable.Range(0, 5).Select(_ => store.LoadAsync("b", path, null, b.Relocate)).ToList();
            var last = store.LoadAsync("c", path, null, c.Relocate);
            foreach (var n in await Task.WhenAll(loads))
            {
                T.Eq(4, n.Highlights.Single().PageIndex);
                n.Highlights.Clear(); // everyone has a snapshot of their own
            }
            T.Eq(5, (await last).Highlights.Single().PageIndex);
            T.Eq(1, b.Calls);
            T.Eq(1, c.Calls);
            T.Seq(["c.json"], Files(root));

            var refused = new Revision("nothing") { During = _ => Task.Delay(50) };
            await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => store.LoadAsync("d", path, null, refused.Relocate)));
            T.Eq(1, refused.Calls);
        });

        T.Add("revision: two copies loaded at once both get the notes", async () =>
        {
            for (int i = 0; i < 100; i++)
            {
                string root = T.TempDir(), p1 = Path.Combine(root, "1.pdf"), p2 = Path.Combine(root, "2.pdf");
                File.WriteAllText(p1, "");
                File.WriteAllText(p2, "");
                await WriteAsync(root, "a", p1, 5, "one");
                var writer = new NotesStore(root, Fast);
                await writer.LoadAsync("a", p2);
                await writer.FlushAsync();
                var store = new NotesStore(root, Fast);
                var both = await Task.WhenAll(store.LoadAsync("b", p1, null, new Revision().Relocate), store.LoadAsync("c", p2, null, new Revision().Relocate));
                T.Seq(["one"], Texts(both[0]));
                T.Seq(["one"], Texts(both[1]));
                T.Seq(["b.json", "c.json"], Files(root));
            }
        });
    }

    private static void RegisterFolder()
    {
        T.Add("revision: if the new file cannot be written the old one stays", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "a", path, 5, "one");
            byte[] before = File.ReadAllBytes(NotesPath(root, "a"));
            Directory.CreateDirectory(NotesPath(root, "b")); // a folder is in the way
            var store = new NotesStore(root, Fast);
            T.Seq(["one"], Texts(await store.LoadAsync("b", path, null, new Revision().Relocate)));
            T.Seq(before, File.ReadAllBytes(NotesPath(root, "a")));
            Directory.Delete(NotesPath(root, "b"));
            await store.FlushAsync(TimeSpan.FromSeconds(2)); // the old file waits for the new one, and may have been first
            T.Seq(["b.json"], Files(root));
        });

        T.Add("revision: damaged files in the folder are skipped and left as they are", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "good", path, 5, "one");
            string head = """{"schemaVersion":1,"filePath":"C:\\p\\a.pdf","highlights":[""";
            var bad = new Dictionary<string, string>
            {
                ["empty.json"] = "", ["garbage.json"] = "\0\0nonsense", ["array.json"] = "[1,2]", ["null.json"] = "null", ["cut.json"] = """{"schemaVersion":1,"filePath":"C:\\p\\a""",
                ["cut-later.json"] = head + """{"id":"1",""", ["version0.json"] = head.Replace(":1,", ":0,") + "]}",
                ["newer.json"] = head.Replace(":1,", ":99,") + "]}", ["odd.json"] = """{"filePath":{"a":1},"otherPaths":{"highlights":[]},"highlights":7}""",
                ["not a valid id.json"] = head + "]}", ["readme.txt"] = "hello",
            };
            foreach (var (name, text) in bad) File.WriteAllText(Path.Combine(root, "notes", name), text);
            var store = new NotesStore(root, Fast);
            T.Seq(["one"], Texts(await store.LoadAsync("b", path, null, new Revision().Relocate)));
            await store.FlushAsync();
            foreach (var (name, text) in bad) T.Eq(text, File.ReadAllText(Path.Combine(root, "notes", name)), name);
            T.Seq(bad.Keys.Append("b.json").Order(), Files(root));
        });

        T.Add("revision: paths are found wherever they are in the file", async () =>
        {
            string root = T.TempDir();
            Directory.CreateDirectory(Path.Combine(root, "notes"));
            string filler = string.Join(",", Enumerable.Range(0, 2000).Select(i => $"\"k{i}\":[{i}]"));
            string highlights = "\"highlights\":[{\"id\":\"1\",\"text\":\"one\",\"before\":\"the words before\",\"filePath\":\"C:\\\\wrong.pdf\"}]";
            File.WriteAllText(NotesPath(root, "a"), "{ /* moved */ \"x\":{" + filler + "}," + highlights + ",\"FilePath\":\"C:\\\\p\\\\a.pdf\",}");
            T.Seq(["one"], Texts(await new NotesStore(root, Fast).LoadAsync("b", @"C:\p\a.pdf", null, new Revision().Relocate)));
        });

        T.Add("revision: notes that are locked are neither replaced nor overwritten", async () =>
        {
            string root = T.TempDir(), path = @"C:\p\a.pdf";
            await WriteAsync(root, "b", path, 5, "own");
            await WriteAsync(root, "a", path, 1, "newer");
            var store = new NotesStore(root, Fast);
            using (new FileStream(NotesPath(root, "b"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                T.Eq(0, (await store.LoadAsync("b", path, null, new Revision().Relocate)).Highlights.Count);
                store.AddHighlight("b", Mark("meanwhile"));
                await store.FlushAsync();
            }
            await store.FlushAsync();
            T.Seq(["own", "meanwhile"], Texts(await new NotesStore(root).LoadAsync("b", path)));

            // The same for the notes to adopt: they wait for the next load.
            store = new NotesStore(root, Fast);
            using (new FileStream(NotesPath(root, "b"), FileMode.Open, FileAccess.Read, FileShare.None))
                T.Eq(0, (await store.LoadAsync("c", @"C:\p\elsewhere.pdf")).Highlights.Count);
            T.Seq(["own", "newer", "meanwhile"], Texts(await store.LoadAsync("d", path, null, new Revision().Relocate)), "locked while the folder was read");
        });

        T.Add("revision: thousands of notes files", async () =>
        {
            const int count = 4000;
            string root = T.TempDir();
            await WriteAsync(root, "template", @"C:\library\template.pdf", 5, [.. Enumerable.Range(0, 40).Select(i => "passage " + i)]);
            string json = File.ReadAllText(NotesPath(root, "template"));
            for (int i = 0; i < count; i++)
                File.WriteAllText(NotesPath(root, "doc" + i), json.Replace("template.pdf", $"paper{i}.pdf"));
            // Once without the clock: a virus scanner looks at every new file when it is first opened.
            await new NotesStore(root).LoadAsync("new", @"C:\library\none.pdf");
            var store = new NotesStore(root, Fast);
            var watch = Stopwatch.StartNew();
            var first = store.LoadAsync("new", @"C:\library\paper1234.pdf", null, new Revision().Relocate);
            var started = watch.Elapsed;
            T.Eq(40, (await first).Highlights.Count);
            var indexed = watch.Elapsed;
            watch.Restart();
            for (int i = 0; i < 500; i++) await store.LoadAsync("other" + i, $@"C:\library\none{i}.pdf");
            var later = watch.Elapsed;
            Console.WriteLine($"     {count} notes files ({json.Length / 1024} KB each): first load {indexed.TotalMilliseconds:0} ms, then {later.TotalMilliseconds / 500:0.00} ms");
            T.True(started < TimeSpan.FromMilliseconds(200), "the caller must not wait for the folder");
            T.True(indexed < TimeSpan.FromSeconds(15), $"index took {indexed}");
            T.True(later < TimeSpan.FromSeconds(15), $"500 loads took {later}");
        });
    }
}

/// <summary>The notes format as the first releases knew it.</summary>
internal sealed class OldNotes
{
    public int SchemaVersion { get; set; }
    public string DocumentId { get; set; } = "";
    public string FilePath { get; set; } = "";
    public List<OldHighlight> Highlights { get; set; } = [];
    public Dictionary<char, MarkPosition> Marks { get; set; } = [];
}

internal sealed record OldHighlight
{
    public string Id { get; init; } = "";
    public int PageIndex { get; init; }
    public int CharIndex { get; init; }
    public int Length { get; init; }
    public IReadOnlyList<RectF> Rects { get; init; } = [];
    public string Text { get; init; } = "";
    public HighlightColor Color { get; init; }
    public string? Note { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime ModifiedUtc { get; init; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(OldNotes))]
internal sealed partial class OldFormatContext : JsonSerializerContext;
