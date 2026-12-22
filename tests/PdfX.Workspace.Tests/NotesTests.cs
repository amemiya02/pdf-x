using PdfX.Workspace.Commands;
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
            T.True(store.UpdateHighlight("doc-1", h1.Id, h => h with { Note = "edited", Color = HighlightColor.Blue }) is { Note: "edited" });
            T.True(store.UpdateHighlight("doc-1", "nope", h => h) is null);
            T.True(store.RemoveHighlight("doc-1", h2.Id));
            T.True(!store.RemoveHighlight("doc-1", h2.Id));
            var h3 = store.AddHighlight("doc-1", Highlight.Create(5, 0, 3, [new RectF(0, 0, 1, 1)], "third"));
            store.SetMark("doc-1", 'a', new MarkPosition(3, 10, 20, 1.5));
            store.SetGlobalMark('B', Path.Combine(root, "paper.pdf"), "doc-1", new MarkPosition(9, 0, 50, 2));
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
            threw = false;
            try { store.SetMark("doc-1", 'B', default); } catch (ArgumentOutOfRangeException) { threw = true; }
            T.True(threw, "global marks are set with their path");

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
            T.Eq("doc-1", gb.DocumentId);
            T.Eq(9, gb.Position.PageIndex);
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

        T.Add("markdown: detached highlights come last, in their own section", () =>
        {
            var notes = new DocumentNotes
            {
                Highlights =
                [
                    new Highlight { Id = "1", PageIndex = 0, Text = "gone", Note = "why", Detached = true },
                    new Highlight { Id = "2", PageIndex = 3, Text = "here", Color = HighlightColor.Blue },
                    new Highlight { Id = "3", PageIndex = 7, Text = "gone too", Detached = true },
                ],
            };
            T.Eq("# t\n\n## Page 4\n\n> here #blue\n\n## No longer in the document\n\n> gone\n\nwhy\n\n> gone too\n",
                MarkdownExporter.Export(notes, "t"));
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
            T.Eq("中文混排", MarkdownExporter.CollapseText("中文\r\n混排"));
            T.Eq("中文 混排", MarkdownExporter.CollapseText("中文 混排"), "a space within a line was meant");
            T.Eq("ひらがなカタカナ", MarkdownExporter.CollapseText("ひらがな \n カタカナ"));
            T.Eq("使用 PDF 阅读，see", MarkdownExporter.CollapseText("使用\nPDF\n阅读，\nsee"));
            T.Eq("한국어 문장", MarkdownExporter.CollapseText("한국어\n문장"), "Korean separates words");
            T.Eq("\U00020BB7\U00030000野", MarkdownExporter.CollapseText("\U00020BB7\n\U00030000\n野"), "rare ideographs");
            T.Eq("every \U0001D465 \U0001D466 is", MarkdownExporter.CollapseText("every \U0001D465\n\U0001D466 is"), "mathematical letters are not ideographs");
            T.Eq("great \U0001F600 \U0001F680", MarkdownExporter.CollapseText("great \U0001F600\n\U0001F680"));
        });

        T.Add("print: page ranges", () =>
        {
            Ranges("1-3, 5", 0, 1, 2, 4);
            Ranges(" 2 - 4 ", 1, 2, 3);
            Ranges("8-", 7, 8, 9);
            Ranges("-2", 0, 1);
            Ranges("3-1", 2, 1, 0);
            Ranges("4 4,4", 3, 3, 3);
            Ranges("1，3；5—6", 0, 2, 4, 5);
            foreach (string bad in new[] { "", " ", ",", "-", "0", "11", "9-11", "1-2-3", "a", "+1", "1.5", "99999999999" })
                T.True(!PageRanges.TryParse(bad, 10, out _), $"'{bad}' was accepted");
            T.True(!PageRanges.TryParse("1", 0, out _));

            static void Ranges(string text, params int[] expected)
            {
                T.True(PageRanges.TryParse(text, 10, out var pages), $"'{text}' was refused");
                T.Seq(expected, pages, text);
            }
        });
    }
}
