using PdfX.Workspace.Notes;

namespace PdfX.Workspace.Tests;

internal static class NotesTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(30);

    public static void Register()
    {
        T.Add("notes: add/update/remove, reload, atomic", async () =>
        {
            string root = T.TempDir();
            var store = new NotesStore(root, Fast);
            var events = new List<NotesChangeKind>();
            store.Changed += (_, e) => { T.Eq("doc-1", e.DocumentId); events.Add(e.Kind); };

            var notes = await store.LoadAsync("doc-1", Path.Combine(root, "paper.pdf"));
            T.Eq(0, notes.Highlights.Count);
            T.True(!File.Exists(store.GetNotesFilePath("doc-1")), "opening must not create a file");

            var h1 = store.AddHighlight("doc-1", Highlight.Create(2, 100, 12, [new RectF(10, 20, 100, 12)], "first", HighlightColor.Green, "note $x^2$"));
            var h2 = store.AddHighlight("doc-1", new Highlight { PageIndex = 0, Text = "second", Rects = [new RectF(1, 2, 3, 4), new RectF(1, 16, 3, 4)] });
            T.True(Guid.TryParse(h2.Id, out _), "id assigned");
            T.True(h2.CreatedUtc != default);
            T.True(store.UpdateHighlight("doc-1", h1 with { Note = "edited", Color = HighlightColor.Blue }));
            T.True(!store.UpdateHighlight("doc-1", h1 with { Id = "nope" }));
            T.True(store.RemoveHighlight("doc-1", h2.Id));
            T.True(!store.RemoveHighlight("doc-1", h2.Id));
            var h3 = store.AddHighlight("doc-1", Highlight.Create(5, 0, 3, [new RectF(0, 0, 1, 1)], "third"));
            store.SetMark("doc-1", 'a', new MarkPosition(3, 10, 20, 1.5));
            store.SetMark("doc-1", 'B', new MarkPosition(9, 0, 50, 2));
            T.Seq([NotesChangeKind.HighlightAdded, NotesChangeKind.HighlightAdded, NotesChangeKind.HighlightUpdated, NotesChangeKind.HighlightRemoved,
                   NotesChangeKind.HighlightAdded, NotesChangeKind.MarkSet, NotesChangeKind.GlobalMarkSet], events);

            bool threw = false;
            try { store.AddHighlight("doc-1", h3); } catch (ArgumentException) { threw = true; }
            T.True(threw, "duplicate id rejected");
            threw = false;
            try { store.AddHighlight("unloaded", h3); } catch (InvalidOperationException) { threw = true; }
            T.True(threw, "unloaded doc rejected");
            threw = false;
            try { await store.LoadAsync("..\\evil", "x.pdf"); } catch (ArgumentException) { threw = true; }
            T.True(threw, "path traversal id rejected");

            // Snapshot isolation.
            T.Eq(0, notes.Highlights.Count);

            await store.FlushAsync();
            T.Eq(0, Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Length, "no tmp left");
            T.True(File.Exists(Path.Combine(root, "notes", "doc-1.json")));
            T.True(File.Exists(Path.Combine(root, "marks.json")));

            var fresh = new NotesStore(root, Fast);
            var loaded = await fresh.LoadAsync("doc-1", Path.Combine(root, "paper.pdf"));
            T.Eq(2, loaded.Highlights.Count);
            var r1 = loaded.Highlights.Single(h => h.Id == h1.Id);
            T.Eq("edited", r1.Note);
            T.Eq(HighlightColor.Blue, r1.Color);
            T.Eq(h1.CreatedUtc, r1.CreatedUtc);
            T.True(r1.ModifiedUtc >= h1.ModifiedUtc);
            T.Eq(new RectF(10, 20, 100, 12), r1.Rects[0]);
            T.True(fresh.TryGetMark("doc-1", 'a', out var ma) && ma == new MarkPosition(3, 10, 20, 1.5));
            T.True(!fresh.TryGetMark("doc-1", 'z', out _));
            T.True(fresh.TryGetGlobalMark('B', out var gb));
            T.Eq(Path.Combine(root, "paper.pdf"), gb.FilePath);
            T.Eq(9, gb.Position.PageIndex);
            T.True(fresh.TryGetMark("doc-1", 'B', out var mb) && mb.PageIndex == 9, "uppercase mark visible from its own doc");
            T.True(!fresh.TryGetMark("doc-2", 'B', out _));
        });

        T.Add("notes: moved document updates FilePath", async () =>
        {
            string root = T.TempDir();
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("d", @"C:\old\p.pdf");
            store.AddHighlight("d", Highlight.Create(0, 0, 1, [], "x"));
            await store.FlushAsync();
            var s2 = new NotesStore(root, Fast);
            var n = await s2.LoadAsync("d", @"D:\new\p.pdf");
            T.Eq(@"D:\new\p.pdf", n.FilePath);
            await s2.FlushAsync();
            T.Eq(@"D:\new\p.pdf", (await new NotesStore(root).LoadAsync("d", @"D:\new\p.pdf")).FilePath);
        });

        T.Add("notes: corrupt file -> empty + .bak", async () =>
        {
            string root = T.TempDir();
            Directory.CreateDirectory(Path.Combine(root, "notes"));
            string path = Path.Combine(root, "notes", "bad.json");
            File.WriteAllText(path, "[1,2,");
            var n = await new NotesStore(root).LoadAsync("bad", "x.pdf");
            T.Eq(0, n.Highlights.Count);
            T.True(File.Exists(path + ".bak"));
        });

        T.Add("notes: concurrent adds are all persisted", async () =>
        {
            string root = T.TempDir();
            var store = new NotesStore(root, Fast);
            await store.LoadAsync("c", "c.pdf");
            await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
            {
                for (int i = 0; i < 50; i++) store.AddHighlight("c", Highlight.Create(t, i, 1, [], $"{t}-{i}"));
            })));
            await store.FlushAsync();
            T.Eq(400, (await new NotesStore(root).LoadAsync("c", "c.pdf")).Highlights.Count);
        });

        T.Add("markdown: golden", () =>
        {
            var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var notes = new DocumentNotes
            {
                DocumentId = "x",
                FilePath = @"C:\p\attention.pdf",
                Highlights =
                [
                    new Highlight { Id = "3", PageIndex = 4, CharIndex = 50, Text = "Later on the page", Color = HighlightColor.Pink, CreatedUtc = t0 },
                    new Highlight { Id = "1", PageIndex = 0, CharIndex = 10, Text = "The domi-\nnant sequence   transduction\r\nmodels", Note = "Key claim: $O(n^2)$ cost.\nSecond line", CreatedUtc = t0 },
                    new Highlight { Id = "2", PageIndex = 4, CharIndex = 5, Text = "  multi-head\u00ADattention ", Color = HighlightColor.Green, Note = "  ", CreatedUtc = t0 },
                    new Highlight { Id = "4", PageIndex = 0, CharIndex = 900, Text = "", Note = "Note without quote", CreatedUtc = t0 },
                    new Highlight { Id = "5", PageIndex = 1, CharIndex = 0, Text = "Self-\n Attention and well-known\nResults", CreatedUtc = t0 },
                ],
            };
            string expected =
                "# Attention Is All You Need\n" +
                "\n## Page 1\n" +
                "\n> The dominant sequence transduction models\n" +
                "\nKey claim: $O(n^2)$ cost.\nSecond line\n" +
                "\nNote without quote\n" +
                "\n## Page 2\n" +
                "\n> Self-Attention and well-known Results\n" +
                "\n## Page 5\n" +
                "\n> multi-headattention #green\n" +
                "\n> Later on the page #pink\n";
            string actual = MarkdownExporter.Export(notes, "  Attention Is\nAll You Need ");
            T.Eq(expected, actual);
            T.Eq(actual, MarkdownExporter.Export(notes, "Attention Is All You Need"), "deterministic");
        });

        T.Add("markdown: empty + title fallback", () =>
        {
            T.Eq("# paper\n\n_No highlights._\n", MarkdownExporter.Export(new DocumentNotes { FilePath = @"C:\a\paper.pdf" }, ""));
        });

        T.Add("markdown: collapse rules", () =>
        {
            T.Eq("example text", MarkdownExporter.CollapseText("exam-\nple   text"));
            T.Eq("Self-Attention", MarkdownExporter.CollapseText("Self-\nAttention"));
            T.Eq("pages 3- 4", MarkdownExporter.CollapseText("pages 3-\n 4"));
            T.Eq("a b", MarkdownExporter.CollapseText("\t a \r\n\r\n b \n"));
            T.Eq("中文 混排", MarkdownExporter.CollapseText("中文\n混排"));
        });
    }
}
