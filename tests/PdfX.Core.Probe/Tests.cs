using System.Diagnostics;
using System.Runtime.InteropServices;
using PdfX.Core;

namespace PdfX.Core.Probe;

internal static class Tests
{
    private static bool Near(float a, float b, float tolerance = 0.5f) => MathF.Abs(a - b) <= tolerance;

    private static int Find(PageText text, string s) => text.Text.IndexOf(s, StringComparison.Ordinal);

    private static PdfPoint Centre(PdfRect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    public static async Task OpenAndShare(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        p.Check("page count", doc.PageCount == 6, $"{doc.PageCount}");
        p.Check("file path/name", doc.FilePath == Path.GetFullPath(path) && doc.FileName == "fixture.pdf", doc.FilePath);
        p.Check("document id is 32 hex chars", doc.DocumentId.Length == 32 && doc.DocumentId.All(Uri.IsHexDigit), doc.DocumentId);
        p.Check("metadata", doc.Title == "Probe Fixture" && doc.Author == "PdfX Probe", $"{doc.Title}/{doc.Author}");

        var same = await PdfDocument.OpenAsync(path.ToUpperInvariant());
        p.Check("open twice (different case) returns same instance", ReferenceEquals(doc, same));
        var third = doc.AddRef();
        p.Check("AddRef returns same instance", ReferenceEquals(doc, third));
        same.Release();
        third.Release();
        var text = await doc.GetPageTextAsync(0);
        p.Check("still usable after releasing extra refs", !text.IsEmpty);

        var sizes = doc.PageSizes;
        p.Check("size page 0", Near(sizes[0].Width, 612) && Near(sizes[0].Height, 792), $"{sizes[0]}");
        p.Check("size rotated page 3 swapped", Near(sizes[3].Width, 792) && Near(sizes[3].Height, 612), $"{sizes[3]}");
        p.Check("size cropped page 4", Near(sizes[4].Width, 300.9f, 0.05f) && Near(sizes[4].Height, 440.7f, 0.05f), $"{sizes[4]}");

        try
        {
            await doc.GetPageTextAsync(0, new CancellationToken(true));
            p.Check("pre-cancelled text request throws", false);
        }
        catch (OperationCanceledException)
        {
            p.Check("pre-cancelled text request throws", true);
        }
        var nothing = await doc.RenderAsync(new TileRequest(0, 1, 0, 0, 64, 64), RenderPriority.Visible, new CancellationToken(true));
        p.Check("pre-cancelled render returns null", nothing is null);

        try
        {
            await PdfDocument.OpenAsync(Path.Combine(Path.GetDirectoryName(path)!, "missing.pdf"));
            p.Check("missing file throws PdfLoadException", false);
        }
        catch (PdfLoadException ex)
        {
            p.Check("missing file throws PdfLoadException", ex is not PdfPasswordRequiredException);
        }

        string garbage = Path.Combine(Path.GetDirectoryName(path)!, "garbage.pdf");
        File.WriteAllBytes(garbage, [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7))]);
        try
        {
            await PdfDocument.OpenAsync(garbage);
            p.Check("corrupt file throws PdfLoadException", false);
        }
        catch (PdfLoadException)
        {
            p.Check("corrupt file throws PdfLoadException", true);
        }
        doc.Release();
    }

    public static async Task Outline(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        var outline = await doc.GetOutlineAsync();
        p.Check("outline top-level count", outline.Count == 3, $"{outline.Count}");
        if (outline.Count == 3)
        {
            p.Check("outline titles", outline[0].Title == "Introduction" && outline[1].Title == "Figures" && outline[2].Title == "参考文献",
                string.Join(",", outline.Select(o => o.Title)));
            p.Check("outline child", outline[0].Children.Count == 1 && outline[0].Children[0].Title == "Background");
            var d0 = outline[0].Destination;
            p.Check("outline dest XYZ -> top-left", d0 is { PageIndex: 0 } && Near(d0.Value.X ?? -1, 72) && Near(d0.Value.Y ?? -1, 52), $"{d0}");
            p.Check("outline action dest", outline[2].Destination is { PageIndex: 5 } d2 && Near(d2.Y ?? -1, 32), $"{outline[2].Destination}");
            p.Check("outline child dest", outline[0].Children[0].Destination is { PageIndex: 1 } d1 && Near(d1.Y ?? -1, 192), $"{outline[0].Children[0].Destination}");
        }
        doc.Release();
    }

    public static async Task TextLayer(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        var text = await doc.GetPageTextAsync(0);
        p.Check("text extracted", text.Text.Contains("Introduction") && text.Text.Contains("accuracy improves"), text.Text[..Math.Min(80, text.Text.Length)]);
        p.Check("one bound per UTF-16 unit", text.CharBounds.Length == text.Text.Length);
        p.Check("keeps CRLF breaks", text.Text.Contains("\r\n"));
        p.Check("CJK text extracted", text.Text.Contains("如图"), string.Join("|", text.Lines.Select(l => text.Text.Substring(l.Start, l.Length).Trim())));
        p.Check("line count", text.Lines.Length == 8, $"{text.Lines.Length}");
        bool partition = text.Lines.Length > 0 && text.Lines[0].Start == 0
            && text.Lines.Zip(text.Lines.Skip(1)).All(z => z.First.Start + z.First.Length == z.Second.Start)
            && text.Lines[^1].Start + text.Lines[^1].Length == text.Text.Length;
        p.Check("lines partition the text", partition);

        int asIndex = Find(text, "As shown");
        PdfRect aRect = text.CharBounds[asIndex];
        // Baseline 710 → top-left y 82; glyph box spans roughly 72..80 vertically.
        p.Check("char box in top-left space", Near(aRect.X, 72, 1.5f) && aRect.Y > 70 && aRect.Bottom < 88 && aRect.Bottom > 80, $"{aRect}");
        p.Check("HitTest on glyph", text.HitTest(Centre(aRect)) == asIndex);
        p.Check("HitTest off text = -1", text.HitTest(new PdfPoint(600, 780)) == -1);

        int lineIdx = text.LineIndexAt(Centre(aRect).Y);
        p.Check("LineIndexAt", lineIdx >= 0 && text.Text.Substring(text.Lines[lineIdx].Start, text.Lines[lineIdx].Length).StartsWith("As shown"));
        p.Check("LineIndexAt far below gives nearest line", text.LineIndexAt(10_000) == text.Lines.Length - 1);
        var line = text.Lines[lineIdx];
        p.Check("NearestIndex left of line = line start", text.NearestIndex(new PdfPoint(0, Centre(aRect).Y)) == line.Start);
        int nearEnd = text.NearestIndex(new PdfPoint(611, Centre(aRect).Y));
        string lineText = text.Text.Substring(line.Start, line.Length);
        p.Check("NearestIndex right of line = after last glyph", nearEnd == line.Start + lineText.TrimEnd().Length, $"{nearEnd} vs {line.Start + lineText.TrimEnd().Length}");
        p.Check("NearestIndex far away still valid", text.NearestIndex(new PdfPoint(-500, -500)) is >= 0 and <= int.MaxValue);
        int mid = text.NearestIndex(new PdfPoint(aRect.X + aRect.Width * 0.75f, Centre(aRect).Y));
        p.Check("NearestIndex caret after glyph when right of centre", mid == asIndex + 1, $"{mid}");

        int accuracy = Find(text, "accuracy");
        var word = text.GetWordAt(accuracy + 3);
        p.Check("GetWordAt latin", text.Text.Substring(word.Start, word.Length) == "accuracy", text.Text.Substring(word.Start, word.Length));
        var punct = text.GetWordAt(Find(text, ","));
        p.Check("GetWordAt punctuation is single char", punct.Length == 1);
        int cjk = Find(text, "图");
        p.Check("GetWordAt CJK single char", cjk >= 0 && text.GetWordAt(cjk) == (cjk, 1));

        int span = Find(text, "steadily");
        var rects = text.GetRangeRects(span, Find(text, "numbers") + 7 - span);
        p.Check("GetRangeRects: one rect per line", rects.Count == 2, $"{rects.Count}");
        p.Check("GetRangeRects: empty range", text.GetRangeRects(5, 0).Count == 0 && text.GetRangeRects(-10, 5).Count == 0);

        var cols = await doc.GetPageTextAsync(1);
        string Line(TextLine l) => cols.Text.Substring(l.Start, l.Length).Trim();
        var right = cols.Lines.FirstOrDefault(l => Line(l).StartsWith("Right column line one"));
        p.Check("two columns: right column is its own line", right.Length > 0 && right.Bounds.X > 300, string.Join(" | ", cols.Lines.Select(Line)));
        p.Check("two columns: no line spans both columns", cols.Lines.All(l => !(l.Bounds.X < 100 && l.Bounds.Right > 330)));
        p.Check("equation number on the equation's line", cols.Lines.Any(l => Line(l).StartsWith("L = a + b") && Line(l).EndsWith("(4)")));

        var rotated = await doc.GetPageTextAsync(3);
        int r = Find(rotated, "Rotated");
        PdfRect rr = r >= 0 ? rotated.CharBounds[r] : default;
        // Unrotated top-left (72, ~64..72) → rotated 90° cw: X = 792 - y, Y = x.
        p.Check("rotated page char box", r >= 0 && rr.X > 715 && rr.Right < 735 && Near(rr.Y, 72, 1.5f), $"{rr}");

        var cropped = await doc.GetPageTextAsync(4);
        int c = Find(cropped, "Cropped");
        PdfRect cr = c >= 0 ? cropped.CharBounds[c] : default;
        // User (60, 480) with crop origin (50.5, 500.95 top) → top-left x 9.5, baseline y 20.95.
        p.Check("crop-offset page char box", c >= 0 && Near(cr.X, 9.5f, 1.5f) && cr.Bottom > 18 && cr.Bottom < 25, $"{cr}");
        doc.Release();
    }

    public static async Task Links(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        var links = await doc.GetLinksAsync(0);
        var internalLink = links.FirstOrDefault(l => l.Destination is not null);
        p.Check("internal link annotation", internalLink is { Destination: { PageIndex: 2 } d } && Near(d.Y ?? -1, 492) && Near(d.X ?? -1, 72),
            internalLink?.ToString());
        p.Check("internal link bounds", internalLink is not null && Near(internalLink.Bounds.X, 70) && Near(internalLink.Bounds.Y, 128) && Near(internalLink.Bounds.Height, 14));
        p.Check("URI link", links.Any(l => l.Uri == "https://example.org/"));
        p.Check("auto-detected web link", links.Any(l => l.Uri == "http://example.com/auto"), string.Join(", ", links.Select(l => l.Uri)));
        p.Check("links cached", ReferenceEquals(links, await doc.GetLinksAsync(0)));
        var page1 = await doc.GetLinksAsync(1);
        p.Check("GoTo action link", page1.Any(l => l.Destination is { PageIndex: 5 }), string.Join(", ", page1));
        doc.Release();
    }

    public static async Task Render(Checks p, string path, string workDir)
    {
        var doc = await PdfDocument.OpenAsync(path);
        const float scale = 2f;
        using (var full = await doc.RenderAsync(new TileRequest(0, scale, 0, 0, 1224, 1584), RenderPriority.Visible))
        using (var tile = await doc.RenderAsync(new TileRequest(0, scale, 100, 100, 256, 256), RenderPriority.Visible))
        {
            p.Check("render returns tiles", full is not null && tile is not null);
            if (full is null || tile is null)
                return;
            Bmp.Write(Path.Combine(workDir, "page0.bmp"), full);
            Bmp.Write(Path.Combine(workDir, "tile0.bmp"), tile);
            p.Check("tile stride and size", tile.Width == 256 && tile.Height == 256 && tile.Stride == 1024 && tile.AsSpan().Length == 256 * 1024);
            p.Check("tile is opaque", IsOpaque(tile));
            p.Check("tile is not blank", CountDark(tile) > 200, $"{CountDark(tile)} dark px");
            p.Check("full page is opaque", IsOpaque(full));
            int same = 0, total = 256 * 256;
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 256; x++)
                    if (Pixel(tile, x, y) == Pixel(full, x + 100, y + 100))
                        same++;
            p.Check("tile matches crop of full render", same >= total * 0.995, $"{same}/{total} identical");
            var topLeft = Pixel(full, 2, 2);
            p.Check("background is white", topLeft == 0xFFFFFFFF, $"{topLeft:X8}");
            // "As shown" sits at x 72..~115 pt, baseline 82 pt: top-down rows must show ink there.
            p.Check("rendering is top-down", CountDark(full, 144, 150, 230, 166) > 20 && CountDark(full, 144, 1420, 230, 1436) == 0);
        }

        using (var rotated = await doc.RenderAsync(new TileRequest(3, 1, 0, 0, 792, 612), RenderPriority.Visible))
        {
            Bmp.Write(Path.Combine(workDir, "page3-rotated.bmp"), rotated!);
            // Box at user [300,700]-[400,750] on a 90° cw page → top-left X 700..750, Y 300..400.
            p.Check("rotated render: box where expected", IsDark(Pixel(rotated!, 725, 350)) && !IsDark(Pixel(rotated!, 690, 350))
                && !IsDark(Pixel(rotated!, 725, 290)) && !IsDark(Pixel(rotated!, 760, 350)));
        }

        // Cropped page rendered at 8x: box user [100,200]² → top-left X 49.5..149.5, Y 300.95..400.95.
        const float s8 = 8;
        using (var crop = await doc.RenderAsync(new TileRequest(4, s8, 0, 0, (int)MathF.Ceiling(300.9f * s8), (int)MathF.Ceiling(440.7f * s8)), RenderPriority.Visible))
        {
            Bmp.Write(Path.Combine(workDir, "page4-cropped.bmp"), crop!);
            int Edge(int y, bool fromLeft)
            {
                if (fromLeft) { for (int x = 0; x < crop!.Width; x++) if (IsDark(Pixel(crop, x, y))) return x; }
                else { for (int x = crop!.Width - 1; x >= 0; x--) if (IsDark(Pixel(crop, x, y))) return x + 1; }
                return -1;
            }
            int TopEdge(int x) { for (int y = 0; y < crop!.Height; y++) if (IsDark(Pixel(crop, x, y)) && y > 1000) return y; return -1; }
            int left = Edge(2800, true), rightEdge = Edge(2800, false), top = TopEdge(800);
            p.Check("crop render: left edge", Math.Abs(left - 49.5 * s8) <= 2, $"{left} vs {49.5 * s8}");
            p.Check("crop render: right edge", Math.Abs(rightEdge - 149.5 * s8) <= 2, $"{rightEdge} vs {149.5 * s8}");
            p.Check("crop render: top edge", Math.Abs(top - 300.95 * s8) <= 2, $"{top} vs {300.95 * s8}");
        }

        // An offset tile of the cropped page matches the same pixels of a full render.
        using (var cropFull = await doc.RenderAsync(new TileRequest(4, 1.5f, 0, 0, 452, 662), RenderPriority.Visible))
        using (var cropTile = await doc.RenderAsync(new TileRequest(4, 1.5f, 50, 400, 128, 128), RenderPriority.Secondary))
        {
            int same = 0;
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 128; x++)
                    if (Pixel(cropTile!, x, y) == Pixel(cropFull!, x + 50, y + 400))
                        same++;
            p.Check("cropped page: offset tile matches full render", same >= 128 * 128 * 0.995, $"{same}");
        }

        var disposed = await doc.RenderAsync(new TileRequest(0, 1, 0, 0, 64, 64), RenderPriority.Thumbnail);
        disposed!.Dispose();
        disposed.Dispose();
        p.Check("double dispose is safe", true);
        try
        {
            await doc.RenderAsync(new TileRequest(9, 1, 0, 0, 64, 64), RenderPriority.Visible);
            p.Check("bad page index throws", false);
        }
        catch (ArgumentOutOfRangeException)
        {
            p.Check("bad page index throws", true);
        }
        doc.Release();
    }

    public static async Task Search(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        async Task<List<SearchHit>> All(SearchQuery q, int start = 0)
        {
            var hits = new List<SearchHit>();
            await foreach (var h in doc.SearchAsync(q, start))
                hits.Add(h);
            return hits;
        }

        var ci = await All(new SearchQuery("accuracy"));
        p.Check("literal ignore-case", ci.Count == 3 && ci.Select(h => h.PageIndex).SequenceEqual([0, 2, 2]), string.Join(",", ci.Select(h => h.PageIndex)));
        var cs = await All(new SearchQuery("Accuracy", MatchCase: true));
        p.Check("literal match-case", cs.Count == 2 && cs.All(h => h.PageIndex == 2), $"{cs.Count}");
        if (ci.Count > 0)
        {
            var h = ci[0];
            var text = await doc.GetPageTextAsync(h.PageIndex);
            p.Check("hit indices map to page text", text.Text.Substring(h.CharIndex, h.Length) == "accuracy");
            p.Check("snippet marks the match", h.Snippet.Substring(h.SnippetMatchStart, h.SnippetMatchLength).Equals("accuracy", StringComparison.OrdinalIgnoreCase)
                && h.Snippet.Length <= 30 + 8 + 50 && !h.Snippet.Contains('\n'), h.Snippet);
            p.Check("hit has rects", h.Rects.Count == 1);
        }

        var joined = (await All(new SearchQuery("experiment"))).Where(h => h.PageIndex == 0).ToList();
        p.Check("match across hyphenated line break", joined.Count == 1 && joined[0].Rects.Count == 2, $"{joined.Count}");
        var p0 = await doc.GetPageTextAsync(0);
        var hyphenWord = p0.GetWordAt(p0.Text.IndexOf("experi", StringComparison.Ordinal));
        p.Check("PDFium hyphen marker exposed as soft hyphen", p0.Text.Substring(hyphenWord.Start, hyphenWord.Length) == $"experi{(char)0x00AD}ment");
        var acrossLine = await All(new SearchQuery("the numbers"));
        p.Check("match across soft line break", acrossLine.Count == 1 && acrossLine[0].Rects.Count == 2, $"{acrossLine.Count}");
        p.Check("whole word rejects partial", (await All(new SearchQuery("experi", WholeWord: true))).Count == 0
            && (await All(new SearchQuery("column", WholeWord: true))).Count == 10);
        p.Check("partial without whole word", (await All(new SearchQuery("experi"))).Count == 2); // + "Experimental"

        var regex = await All(new SearchQuery(@"Fig(ure)?\.? \d", UseRegex: true));
        p.Check("regex", regex.Count >= 3, $"{regex.Count}");
        var backref = await All(new SearchQuery(@"(\w)\1", UseRegex: true, MatchCase: true));
        p.Check("regex with backreference (backtracking fallback)", backref.Count > 0, $"{backref.Count}");
        p.Check("regex whole word", (await All(new SearchQuery("colu.n", UseRegex: true, WholeWord: true))).Count == 10);
        try
        {
            doc.SearchAsync(new SearchQuery("a(", UseRegex: true));
            p.Check("invalid regex throws ArgumentException eagerly", false);
        }
        catch (ArgumentException ex)
        {
            p.Check("invalid regex throws ArgumentException eagerly", ex.Message.Length > 0);
        }

        var wrapped = await All(new SearchQuery("page"), start: 3);
        p.Check("start page and wrap order", wrapped.Count > 0 && wrapped[0].PageIndex == 3, string.Join(",", wrapped.Select(h => h.PageIndex)));

        using var cts = new CancellationTokenSource();
        var sw = Stopwatch.StartNew();
        int seen = 0;
        try
        {
            await foreach (var _ in doc.SearchAsync(new SearchQuery("e"), 0, cts.Token))
            {
                if (++seen == 1)
                    cts.Cancel();
            }
            p.Check("search cancellation", false, "completed without cancellation");
        }
        catch (OperationCanceledException)
        {
            p.Check("search cancellation", sw.ElapsedMilliseconds < 2000);
        }
        doc.Release();
    }

    public static async Task SmartJump(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        var refs = await doc.FindReferencesAsync(0);
        foreach (var r in refs)
            Console.WriteLine($"      {r.Kind,-9} {r.Label,-14} -> p{r.Destination.PageIndex} y={r.Destination.Y:0.#} conf={r.Confidence:0.00}");

        ReferenceTarget? One(ReferenceKind kind, string label) => refs.FirstOrDefault(r => r.Kind == kind && r.Label == label);
        p.Check("figure reference", One(ReferenceKind.Figure, "Fig. 2") is { Destination.PageIndex: 2, FocusRect: { } f } fig
            && fig.Destination.Y < f.Y && Near(f.Y, 792 - 280 - 9, 4));
        p.Check("table reference", One(ReferenceKind.Table, "Table 1") is { Destination.PageIndex: 2 });
        p.Check("equation reference", One(ReferenceKind.Equation, "Eq. (4)") is { Destination.PageIndex: 1 });
        p.Check("section reference", One(ReferenceKind.Section, "Section 2.1") is { Destination.PageIndex: 1, FocusRect: { } s } && Near(s.Y, 792 - 640 - 10, 4));
        var citations = refs.Where(r => r.Kind == ReferenceKind.Citation).Select(r => r.Label).Order().ToList();
        p.Check("citations [1] [2, 3] [4-6] each resolved", citations.SequenceEqual(["[1]", "[2]", "[3]", "[4]", "[5]", "[6]"]), string.Join(" ", citations));
        p.Check("citations go to the bibliography", refs.Where(r => r.Kind == ReferenceKind.Citation).All(r => r.Destination.PageIndex == 5));
        p.Check("linked mention skipped", refs.Count(r => r.Kind == ReferenceKind.Figure && r.Label.StartsWith("Fig")) == 1);
        p.Check("Chinese figure reference", One(ReferenceKind.Figure, "图 3") is { Destination.PageIndex: 2 }, string.Join(",", refs.Select(r => r.Label)));
        p.Check("confidence in range", refs.All(r => r.Confidence is > 0 and <= 1));

        var captionPage = await doc.FindReferencesAsync(2);
        p.Check("caption does not resolve to itself", captionPage.All(r => !(r.Destination.PageIndex == 2 && r.FocusRect is { } fr && fr.Contains(Centre(r.SourceBounds)))));
        var bibliography = await doc.FindReferencesAsync(5);
        p.Check("bibliography entries do not resolve to themselves", bibliography.Count == 0, string.Join(",", bibliography.Select(r => r.Label)));
        doc.Release();
    }

    public static async Task Stress(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        var random = new Random(42);
        var tasks = new List<Task<RenderedTile?>>();
        var sources = new List<CancellationTokenSource>();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 500; i++)
        {
            var cts = new CancellationTokenSource();
            sources.Add(cts);
            int page = random.Next(doc.PageCount);
            var request = new TileRequest(page, 0.5f + (float)random.NextDouble() * 2.5f, random.Next(0, 400), random.Next(0, 400), 256, 256);
            tasks.Add(doc.RenderAsync(request, (RenderPriority)random.Next(4), cts.Token));
            if (random.Next(3) == 0)
                cts.CancelAfter(random.Next(0, 30));
        }
        var all = Task.WhenAll(tasks);
        bool finished = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(120))) == all;
        p.Check("500 concurrent renders complete", finished && all.IsCompletedSuccessfully, all.Exception?.ToString());
        if (finished)
        {
            int rendered = 0, dropped = 0;
            foreach (var t in tasks)
            {
                if (t.Result is { } tile)
                {
                    rendered++;
                    if (!IsOpaque(tile)) p.Check("stress tile opaque", false);
                    tile.Dispose();
                }
                else dropped++;
            }
            Console.WriteLine($"      rendered {rendered}, dropped {dropped}, {sw.ElapsedMilliseconds} ms");
            p.Check("stress: cancelled requests dropped, others rendered", rendered > 0 && dropped > 0 && rendered + dropped == 500);
        }
        foreach (var cts in sources) cts.Dispose();

        // Mixed concurrent text/links work while renders are queued.
        Task Mixed(int i) => (i % 3) switch
        {
            0 => doc.GetPageTextAsync(i % doc.PageCount),
            1 => doc.GetLinksAsync(i % doc.PageCount),
            _ => doc.RenderAsync(new TileRequest(i % doc.PageCount, 1, 0, 0, 128, 128), RenderPriority.Prefetch).ContinueWith(t => t.Result?.Dispose()),
        };
        var mixed = Enumerable.Range(0, 60).Select(Mixed).ToArray();
        await Task.WhenAll(mixed);
        p.Check("mixed concurrent work", mixed.All(t => t.IsCompletedSuccessfully));
        doc.Release();
    }

    public static async Task Password(Checks p, string path)
    {
        try
        {
            await PdfDocument.OpenAsync(path);
            p.Check("password required", false);
        }
        catch (PdfPasswordRequiredException ex)
        {
            p.Check("password required", !ex.WrongPassword);
        }
        try
        {
            await PdfDocument.OpenAsync(path, "nope");
            p.Check("wrong password", false);
        }
        catch (PdfPasswordRequiredException ex)
        {
            p.Check("wrong password", ex.WrongPassword);
        }
        var doc = await PdfDocument.OpenAsync(path, Fixtures.UserPassword);
        var text = await doc.GetPageTextAsync(0);
        p.Check("correct password opens and decrypts", text.Text.Contains("Secret text"), text.Text);
        doc.Release();
    }

    public static async Task ReleaseClosesFile(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        var second = await PdfDocument.OpenAsync(path);
        var pending = doc.RenderAsync(new TileRequest(0, 4, 0, 0, 2000, 2000), RenderPriority.Prefetch);
        doc.Release();
        p.Check("file stays open while referenced", !CanOpenExclusively(path));
        second.Release();
        var stale = await pending;
        stale?.Dispose();

        var sw = Stopwatch.StartNew();
        bool closed = false;
        while (sw.ElapsedMilliseconds < 5000 && !(closed = CanOpenExclusively(path)))
            await Task.Delay(20);
        p.Check("release closes the file", closed, $"after {sw.ElapsedMilliseconds} ms");
        try
        {
            await doc.GetPageTextAsync(1);
            p.Check("released document rejects work", false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            p.Check("released document rejects work", true);
        }
        File.Delete(path);
        p.Check("file can be deleted", !File.Exists(path));
        var reopened = PdfDocument.OpenAsync(path);
        try { await reopened; p.Check("reopen after delete fails cleanly", false); }
        catch (PdfLoadException) { p.Check("reopen after delete fails cleanly", true); }
    }

    public static async Task RealWorld(Checks p, string path, string workDir)
    {
        var doc = await PdfDocument.OpenAsync(path);
        Console.WriteLine($"      {doc.PageCount} pages, title={doc.Title ?? "(none)"}, first size={doc.PageSizes.FirstOrDefault()}");
        var outline = await doc.GetOutlineAsync();
        int pages = Math.Min(doc.PageCount, 60), chars = 0, links = 0, refs = 0;
        for (int i = 0; i < pages; i++)
        {
            var text = await doc.GetPageTextAsync(i);
            chars += text.Text.Length;
            if (!text.IsEmpty)
            {
                text.GetRangeRects(0, text.Text.Length);
                text.NearestIndex(new PdfPoint(100, 100));
                text.GetWordAt(text.Text.Length / 2);
            }
            links += (await doc.GetLinksAsync(i)).Count;
            refs += (await doc.FindReferencesAsync(i)).Count;
            var size = doc.PageSizes[i];
            using var tile = await doc.RenderAsync(new TileRequest(i, 1, 0, 0, (int)MathF.Ceiling(size.Width), (int)MathF.Ceiling(size.Height)), RenderPriority.Visible);
            if (i == 0) Bmp.Write(Path.Combine(workDir, "realworld-p0.bmp"), tile!);
            if (!IsOpaque(tile!)) p.Check($"real-world page {i} opaque", false);
        }
        int hits = 0;
        await foreach (var _ in doc.SearchAsync(new SearchQuery("the")))
            hits++;
        Console.WriteLine($"      outline={outline.Count} chars={chars} links={links} smartjump={refs} hits(the)={hits}");
        p.Check("real-world document processed without errors", true);
        doc.Release();
    }

    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static uint Pixel(RenderedTile t, int x, int y) =>
        MemoryMarshal.Read<uint>(t.AsSpan().Slice(y * t.Stride + x * 4, 4));

    private static bool IsDark(uint bgra) => (bgra & 0xFF) < 80 && ((bgra >> 8) & 0xFF) < 80 && ((bgra >> 16) & 0xFF) < 80;

    private static bool IsOpaque(RenderedTile t)
    {
        var span = t.AsSpan();
        for (int i = 3; i < span.Length; i += 4)
            if (span[i] != 255)
                return false;
        return true;
    }

    private static int CountDark(RenderedTile t, int x0 = 0, int y0 = 0, int x1 = int.MaxValue, int y1 = int.MaxValue)
    {
        int n = 0;
        for (int y = Math.Max(0, y0); y < Math.Min(t.Height, y1); y++)
            for (int x = Math.Max(0, x0); x < Math.Min(t.Width, x1); x++)
                if (IsDark(Pixel(t, x, y)))
                    n++;
        return n;
    }
}

/// <summary>Minimal 32-bit top-down BMP writer for eyeballing renders.</summary>
internal static class Bmp
{
    public static void Write(string path, RenderedTile tile)
    {
        int size = tile.Width * 4 * tile.Height;
        using var w = new BinaryWriter(File.Create(path));
        w.Write((byte)'B'); w.Write((byte)'M');
        w.Write(54 + size); w.Write(0); w.Write(54);
        w.Write(40); w.Write(tile.Width); w.Write(-tile.Height);
        w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(size);
        w.Write(2835); w.Write(2835); w.Write(0); w.Write(0);
        for (int y = 0; y < tile.Height; y++)
            w.Write(tile.AsSpan().Slice(y * tile.Stride, tile.Width * 4));
    }
}
