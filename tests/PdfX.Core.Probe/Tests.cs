using System.Diagnostics;
using System.Runtime.InteropServices;
using PdfX.Core;
using PdfX.Core.Engine;

namespace PdfX.Core.Probe;

internal static partial class Tests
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
            var d0 = await doc.ResolveAsync(outline[0].Target!.Value);
            p.Check("outline dest XYZ -> top-left", d0 is { PageIndex: 0 } && Near(d0.X ?? -1, 72) && Near(d0.Y ?? -1, 52), $"{d0}");
            var d2 = await doc.ResolveAsync(outline[2].Target!.Value);
            p.Check("outline action dest", outline[2].Target is { PageIndex: 5 } && d2.PageIndex == 5 && Near(d2.Y ?? -1, 32), $"{d2}");
            var d1 = await doc.ResolveAsync(outline[0].Children[0].Target!.Value);
            p.Check("outline child dest", d1.PageIndex == 1 && Near(d1.Y ?? -1, 192), $"{d1}");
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
        var internalLink = links.FirstOrDefault(l => l.Target is not null);
        var d = internalLink?.Target is { } target ? await doc.ResolveAsync(target) : default;
        p.Check("internal link annotation", internalLink is { Target.PageIndex: 2 } && d.PageIndex == 2 && Near(d.Y ?? -1, 492) && Near(d.X ?? -1, 72), $"{internalLink} {d}");
        p.Check("internal link bounds", internalLink is not null && Near(internalLink.Bounds.X, 70) && Near(internalLink.Bounds.Y, 128) && Near(internalLink.Bounds.Height, 14));
        p.Check("URI link", links.Any(l => l.Uri == "https://example.org/"));
        p.Check("auto-detected web link", links.Any(l => l.Uri == "http://example.com/auto"), string.Join(", ", links.Select(l => l.Uri)));
        p.Check("links cached", ReferenceEquals(links, await doc.GetLinksAsync(0)));
        var page1 = await doc.GetLinksAsync(1);
        p.Check("GoTo action link", page1.Any(l => l.Target is { PageIndex: 5 }), string.Join(", ", page1));
        doc.Release();
    }

    public static async Task FormFields(Checks p, string path, string barePath)
    {
        var doc = await PdfDocument.OpenAsync(path);
        using (var page = await doc.RenderAsync(new TileRequest(0, 1, 0, 0, 612, 792), RenderPriority.Visible))
        {
            p.Check("form: text field shows its appearance", IsDark(Pixel(page!, 200, 82)), $"{Pixel(page!, 200, 82):X8}");
            p.Check("form: ticked box shows its appearance", IsDark(Pixel(page!, 110, 132)), $"{Pixel(page!, 110, 132):X8}");
        }
        // Turned a quarter clockwise, the field's centre (200, 82) lands at (792 - 82, 200).
        using (var turned = await doc.RenderAsync(new TileRequest(0, 1, 600, 100, 192, 256, PageRotation.Quarter), RenderPriority.Visible))
            p.Check("form: fields turn with the page", IsDark(Pixel(turned!, 710 - 600, 200 - 100)), $"{Pixel(turned!, 110, 100):X8}");
        doc.Release();

        var bare = await PdfDocument.OpenAsync(barePath);
        using (var page = await bare.RenderAsync(new TileRequest(0, 1, 0, 0, 612, 792), RenderPriority.Visible))
        {
            int name = CountDark(page!, 100, 72, 300, 92), city = CountDark(page!, 100, 172, 300, 192);
            p.Check("form: values are drawn when the reader has to", name > 10 && city > 40, $"{name}/{city} dark px");
        }
        bare.Release();
    }

    public static async Task Rotation(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        // Every turn of a page (one plain, one with its own /Rotate, one cropped) must be the same
        // picture turned: compare inked area per cell, since glyph anti-aliasing differs by direction.
        foreach (int pageIndex in new[] { 0, 3, 4 })
        {
            var size = doc.PageSizes[pageIndex];
            int w = (int)MathF.Round(size.Width), h = (int)MathF.Round(size.Height);
            using var upright = await doc.RenderAsync(new TileRequest(pageIndex, 1, 0, 0, w, h), RenderPriority.Visible);
            foreach (var rotation in new[] { PageRotation.Quarter, PageRotation.Half, PageRotation.ThreeQuarter })
            {
                bool sideways = rotation != PageRotation.Half;
                using var turned = await doc.RenderAsync(new TileRequest(pageIndex, 1, 0, 0, sideways ? h : w, sideways ? w : h, rotation), RenderPriority.Visible);
                const int Cell = 24;
                int wrong = 0, inked = 0;
                for (int cy = 0; cy + Cell <= h; cy += Cell)
                    for (int cx = 0; cx + Cell <= w; cx += Cell)
                    {
                        int before = CountDark(upright!, cx, cy, cx + Cell, cy + Cell);
                        var (x, y) = rotation switch
                        {
                            PageRotation.Quarter => (h - cy - Cell, cx),
                            PageRotation.Half => (w - cx - Cell, h - cy - Cell),
                            _ => (cy, w - cx - Cell),
                        };
                        int after = CountDark(turned!, x, y, x + Cell, y + Cell);
                        inked += before > 30 ? 1 : 0;
                        wrong += before > 30 && after < 8 || after > 30 && before < 8 ? 1 : 0;
                    }
                p.Check($"page {pageIndex} turned {rotation}: same picture", inked > 3 && wrong == 0, $"{wrong} of {inked} cells differ");
            }
        }
        using (var full = await doc.RenderAsync(new TileRequest(0, 1.5f, 0, 0, 1188, 918, PageRotation.Quarter), RenderPriority.Visible))
        using (var tile = await doc.RenderAsync(new TileRequest(0, 1.5f, 900, 100, 200, 200, PageRotation.Quarter), RenderPriority.Visible))
        {
            int same = 0;
            for (int y = 0; y < 200; y++)
                for (int x = 0; x < 200; x++)
                    same += Pixel(tile!, x, y) == Pixel(full!, x + 900, y + 100) ? 1 : 0;
            p.Check("turned: offset tile matches full render", same >= 200 * 200 * 0.995 && CountDark(tile!) > 100, $"{same}, {CountDark(tile!)} dark");
        }
        doc.Release();
    }

    private static readonly string[][] Draft =
    [
        ["Preface", "The model is trained on public data."],
        ["Contents"],
        ["Results", "The model improves accuracy by a wide margin on every benchmark we tried.", "A second model does not."],
    ];

    public static async Task IdentityAndReload(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "identity.pdf"), copy = Path.Combine(workDir, "identity-copy.pdf");
        Fixtures.WriteLines(path, Draft);
        File.Copy(path, copy, overwrite: true);
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddDays(-3));
        var doc = await PdfDocument.OpenAsync(path);
        var other = await PdfDocument.OpenAsync(copy);
        p.Check("id: same content elsewhere has the same id", doc.DocumentId == other.DocumentId && doc.LegacyDocumentId != other.LegacyDocumentId);
        other.Release();
        p.Check("unchanged file is not stale", !doc.HasChangedOnDisk());

        File.WriteAllText(path, "%PDF-1.7 half written");
        p.Check("rewritten file is stale", doc.HasChangedOnDisk());
        try
        {
            await doc.ReopenAsync();
            p.Check("reload of a half-written file fails", false);
        }
        catch (PdfLoadException)
        {
            var still = await PdfDocument.OpenAsync(path);
            p.Check("reload of a half-written file changes nothing", ReferenceEquals(still, doc));
            still.Release();
        }

        Fixtures.WriteLines(path, [.. Draft, ["Appendix"]]);
        var fresh = await doc.ReopenAsync();
        var opened = await PdfDocument.OpenAsync(path);
        p.Check("reload sees the new content", fresh.PageCount == 4 && fresh.DocumentId != doc.DocumentId && !fresh.HasChangedOnDisk());
        p.Check("opening the path now gives the new revision", ReferenceEquals(opened, fresh));
        opened.Release();
        doc.Release();
        var text = await fresh.GetPageTextAsync(3);
        p.Check("new revision outlives the old one", text.Text.Contains("Appendix"), text.Text);
        var again = await PdfDocument.OpenAsync(path);
        p.Check("releasing the old revision keeps the new one registered", ReferenceEquals(again, fresh));
        again.Release();
        fresh.Release();
    }

    public static async Task Relocate(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "relocate.pdf");
        Fixtures.WriteLines(path, Draft);
        var before = await PdfDocument.OpenAsync(path);
        var first = await before.GetPageTextAsync(0);
        var results = await before.GetPageTextAsync(2);
        TextAnchor Anchor(PageText page, string words, int occurrence = 0)
        {
            int at = -1;
            for (int i = 0; i <= occurrence; i++)
                at = page.Text.IndexOf(words, at + 1, StringComparison.Ordinal);
            return new TextAnchor(page.PageIndex, at, words, page.Text[Math.Max(0, at - 32)..at],
                page.Text[(at + words.Length)..Math.Min(page.Text.Length, at + words.Length + 32)]);
        }
        const string Sentence = "The model improves accuracy by a wide margin on every benchmark we tried.";
        TextAnchor[] anchors =
        [
            Anchor(first, "model"),
            Anchor(results, "model", 1), // the one in "A second model"
            Anchor(results, Sentence),
            Anchor(results, "Results"),
            Anchor(first, "Preface"),
        ];
        var same = await before.LocateAsync(anchors);
        p.Check("anchors: found in place when nothing changed",
            same.Zip(anchors).All(z => z.First is { } l && l.PageIndex == z.Second.PageIndex && l.CharIndex == z.Second.CharIndex && l.Text == z.Second.Text));

        // A page is added in front, a paragraph re-flows, the long sentence is edited, "Preface" goes.
        Fixtures.WriteLines(path,
            ["Cover of the model"],
            ["Introduction", "The model is trained on public data."],
            ["Contents"],
            ["Results", "The model improves accuracy by a very", "wide mar-", "gin on every benchmark we tried.", "And yet a second model does not."]);
        var after = await before.ReopenAsync();
        before.Release();
        var moved = await after.LocateAsync(anchors);
        p.Check("anchors: a repeated word is told apart by its surroundings",
            moved[0] is { PageIndex: 1 } && moved[1] is { PageIndex: 3 } second && second.CharIndex > 100, $"{moved[0]} {moved[1]}");
        p.Check("anchors: an edited, re-flowed sentence is still found",
            moved[2] is { PageIndex: 3, Rects.Count: 3 } edited && edited.Text.StartsWith("The model") && edited.Text.EndsWith("tried."), $"{moved[2]}");
        p.Check("anchors: unique word follows its page", moved[3] is { PageIndex: 3, Text: "Results" });
        p.Check("anchors: a deleted passage is reported gone", moved[4] is null);
        after.Release();
    }

    public static async Task Properties(Checks p, string workDir, string mainPdf, string lockedPdf)
    {
        string path = Path.Combine(workDir, "properties.pdf");
        Fixtures.WriteLines(path, Draft);
        var doc = await PdfDocument.OpenAsync(path);
        var info = await doc.GetPropertiesAsync();
        p.Check("properties: text", info is { Title: "Lines", Producer: "Probe", Keywords: "a, b", Author: null, PdfVersion: "1.7", IsEncrypted: false, CanPrint: true }, $"{info}");
        p.Check("properties: dates", info.Created == new DateTimeOffset(2024, 2, 29, 13, 30, 15, TimeSpan.FromHours(8)) && info.Modified == new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), $"{info.Created} {info.Modified}");
        p.Check("properties: size", info.FileLength == new FileInfo(path).Length);
        var labels = await doc.GetPageLabelsAsync();
        p.Check("page labels", labels is ["i", "ii", "1"], string.Join(",", labels ?? []));
        doc.Release();

        var plain = await PdfDocument.OpenAsync(mainPdf);
        p.Check("no page labels when they are plain numbers", await plain.GetPageLabelsAsync() is null);
        plain.Release();
        var locked = await PdfDocument.OpenAsync(lockedPdf, Fixtures.UserPassword);
        p.Check("properties: encrypted", (await locked.GetPropertiesAsync()).IsEncrypted);
        locked.Release();
        foreach (var bad in new[] { "", "D:", "D:20241399", "yesterday", "D:20240101000000+99'00'" })
            p.Check($"date \"{bad}\" is no date", Engine.PdfDate.Parse(bad) is null);
    }

    public static async Task SaveCopy(Checks p, string workDir, string mainPdf, string lockedPdf)
    {
        string copy = Path.Combine(workDir, "copy.pdf");
        var doc = await PdfDocument.OpenAsync(mainPdf);
        await doc.SaveCopyAsync(copy, []);
        p.Check("copy without highlights is identical", File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(mainPdf)));

        var marked = new List<HighlightAnnotation>();
        foreach (int page in new[] { 0, 3, 4 }) // plain, /Rotate 90, cropped
        {
            var text = await doc.GetPageTextAsync(page);
            int at = page switch { 0 => Find(text, "accuracy"), 3 => Find(text, "Rotated"), _ => Find(text, "Cropped") };
            marked.Add(new HighlightAnnotation(page, text.GetRangeRects(at, 7), 0xFFD400, page == 0 ? "笔记: check this" : null));
        }
        await doc.SaveCopyAsync(copy, marked);
        var saved = await PdfDocument.OpenAsync(copy);
        foreach (var h in marked)
        {
            using var tile = await saved.RenderAsync(new TileRequest(h.PageIndex, 2, 0, 0, (int)(saved.PageSizes[h.PageIndex].Width * 2), (int)(saved.PageSizes[h.PageIndex].Height * 2)), RenderPriority.Visible);
            using var plain = await doc.RenderAsync(new TileRequest(h.PageIndex, 2, 0, 0, tile!.Width, tile.Height), RenderPriority.Visible);
            Bmp.Write(Path.Combine(workDir, $"copy-page{h.PageIndex}.bmp"), tile);
            var r = h.Rects.Aggregate(PdfRect.Union);
            int yellow = 0, dark = 0, area = 0, outside = 0;
            for (int y = 0; y < tile.Height; y++)
                for (int x = 0; x < tile.Width; x++)
                {
                    uint c = Pixel(tile, x, y);
                    bool inside = x > r.X * 2 + 1 && x < r.Right * 2 - 1 && y > r.Y * 2 + 1 && y < r.Bottom * 2 - 1;
                    bool near = x > r.X * 2 - 3 && x < r.Right * 2 + 3 && y > r.Y * 2 - 3 && y < r.Bottom * 2 + 3;
                    if (inside) { area++; if ((c & 0xFFFFFF) == 0xFFD400) yellow++; if (IsDark(c)) dark++; }
                    else if (!near && c != Pixel(plain!, x, y)) outside++;
                }
            p.Check($"highlight on page {h.PageIndex}: right place, text readable, rest untouched",
                yellow > area / 3 && dark > 10 && outside == 0, $"{yellow}/{area} coloured, {dark} dark, {outside} changed elsewhere");
        }
        string raw = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(copy));
        p.Check("saved highlight is a standard annotation", raw.Contains("/Highlight") && raw.Contains("/QuadPoints") && raw.Contains("Multiply"));
        p.Check("links and outline survive saving", (await saved.GetLinksAsync(0)).Count > 0 && (await saved.GetOutlineAsync()).Count == 3);
        using (var original = await doc.RenderAsync(new TileRequest(0, 2, 0, 0, 1224, 1584), RenderPriority.Visible))
            p.Check("the open document is not changed by saving", CountColour(original!, 0xFFD400) == 0);
        saved.Release();

        try
        {
            await doc.SaveCopyAsync(mainPdf.ToUpperInvariant(), marked);
            p.Check("refuses to overwrite the open file", false);
        }
        catch (IOException) { p.Check("refuses to overwrite the open file", true); }
        try
        {
            await doc.SaveCopyAsync(Path.Combine(workDir, "no-such-folder", "x.pdf"), marked);
            p.Check("unwritable target is reported", false);
        }
        catch (IOException) { p.Check("unwritable target is reported", true); }
        p.Check("no temporary files left", Directory.GetFiles(workDir, "*.tmp").Length == 0);
        doc.Release();

        // Cancelled while the copy is being written.
        string large = Path.Combine(workDir, "large.pdf"), cancelledCopy = Path.Combine(workDir, "cancelled-copy.pdf");
        File.Delete(cancelledCopy);
        Fixtures.WriteLines(large, [.. Enumerable.Range(0, 3000).Select(i => Enumerable.Range(0, 45).Select(l => $"Page {i} line {l}: the quick brown fox jumps over the lazy dog").ToArray())]);
        doc = await PdfDocument.OpenAsync(large);
        foreach (HighlightAnnotation[] marks in new[] { [], new[] { new HighlightAnnotation(0, [new PdfRect(72, 80, 100, 14)], 0xFFD400) } })
        {
            using var cancel = new CancellationTokenSource();
            var saving = doc.SaveCopyAsync(cancelledCopy, marks, cancel.Token);
            while (!saving.IsCompleted && Directory.GetFiles(workDir, "*.tmp").Length == 0) await Task.Yield();
            cancel.Cancel();
            try { await saving; } catch (OperationCanceledException) { }
            // A quick disk may have finished before the cancel got there; then the copy is whole.
            p.Check($"cancelling a copy with {marks.Length} highlights leaves nothing behind",
                Directory.GetFiles(workDir, "*.tmp").Length == 0 && File.Exists(cancelledCopy) == saving.IsCompletedSuccessfully
                    && (saving.IsCanceled || new FileInfo(cancelledCopy).Length >= new FileInfo(large).Length), $"{saving.Status}");
            File.Delete(cancelledCopy);
        }
        using (var holder = new FileStream(large, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            string id = doc.DocumentId;
            doc.Release();
            await Task.Delay(100);
#pragma warning disable CA1416 // the library is for Windows only, like this probe
            holder.Lock(holder.Length / 2, 1000);
            var partly = await PdfDocument.OpenAsync(large);
            p.Check("a file that is locked in part still opens", partly.PageCount == 3000 && partly.DocumentId == partly.LegacyDocumentId && partly.DocumentId != id);
            partly.Release();
            holder.Unlock(holder.Length / 2, 1000);
#pragma warning restore CA1416
        }

        // The original goes away, or is rewritten, while it is on screen.
        string source = Path.Combine(workDir, "original.pdf"), rescued = Path.Combine(workDir, "rescued.pdf");
        string[] first = ["Cover"], second = ["Second page"];
        Fixtures.WriteLines(source, first, second);
        byte[] content = File.ReadAllBytes(source);
        doc = await PdfDocument.OpenAsync(source);
        File.Delete(source);
        await doc.SaveCopyAsync(rescued, []);
        p.Check("a deleted original can still be saved", File.ReadAllBytes(rescued).AsSpan().SequenceEqual(content));
        await doc.SaveCopyAsync(rescued, [new HighlightAnnotation(1, [new PdfRect(72, 40, 100, 14)], 0xFFD400)]);
        p.Check("and with highlights", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(rescued)).Contains("/Highlight"));
        await doc.SaveCopyAsync(source, []);
        p.Check("and even to where it was", File.ReadAllBytes(source).AsSpan().SequenceEqual(content));
        doc.Release();
        await Task.Delay(100);

        Fixtures.WriteLines(source, first, second);
        doc = await PdfDocument.OpenAsync(source);
        using (var rewrite = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            rewrite.SetLength(0);
            rewrite.Write(content);
            rewrite.Write("\n% another build"u8);
        }
        foreach (HighlightAnnotation[] marks in new[] { [], new[] { new HighlightAnnotation(1, [new PdfRect(72, 40, 100, 14)], 0xFFD400) } })
        {
            try
            {
                await doc.SaveCopyAsync(rescued, marks);
                p.Check("a rewritten original is not mixed with old highlights", false);
            }
            catch (PdfFileChangedException) { p.Check("a rewritten original is not mixed with old highlights", true); }
        }
        doc.Release();

        var locked = await PdfDocument.OpenAsync(lockedPdf, Fixtures.UserPassword);
        var secret = await locked.GetPageTextAsync(0);
        string lockedCopy = Path.Combine(workDir, "locked-copy.pdf");
        await locked.SaveCopyAsync(lockedCopy, [new HighlightAnnotation(0, secret.GetRangeRects(0, 6), 0xFFD400)]);
        locked.Release();
        try
        {
            (await PdfDocument.OpenAsync(lockedCopy)).Release();
            p.Check("copy of a protected file stays protected", false);
        }
        catch (PdfPasswordRequiredException) { p.Check("copy of a protected file stays protected", true); }
        var reopened = await PdfDocument.OpenAsync(lockedCopy, Fixtures.UserPassword);
        p.Check("and opens with the same password", (await reopened.GetPageTextAsync(0)).Text.Contains("Secret"));
        reopened.Release();
    }

    private static int CountColour(RenderedTile t, uint rgb)
    {
        int n = 0;
        for (int y = 0; y < t.Height; y++)
            for (int x = 0; x < t.Width; x++)
                n += (Pixel(t, x, y) & 0xFFFFFF) == rgb ? 1 : 0;
        return n;
    }

    public static async Task Print(Checks p, string workDir, string mainPdf, string formPdf)
    {
        // A4 at 600 dpi with 1/6 inch margins.
        var a4 = new Printing.PrintPlacement.Sheet(4760, 6816, 4960, 7016, 100, 100, 600, 600);
        var small = Printing.PrintPlacement.Compute(new PdfSize(288, 432), a4, Printing.PrintScaling.ShrinkToFit);
        p.Check("placement: small page keeps its size, centred", small is { Width: 2400, Height: 3600, QuarterTurns: 0, X: 1180, Y: 1608 }, $"{small}");
        var letter = Printing.PrintPlacement.Compute(new PdfSize(612, 792), a4, Printing.PrintScaling.ShrinkToFit);
        p.Check("placement: larger page shrinks into the printable area", letter.Width == 4760 && letter.X == 0 && letter.Height < 6816, $"{letter}");
        var wide = Printing.PrintPlacement.Compute(new PdfSize(792, 612), a4, Printing.PrintScaling.Fit);
        p.Check("placement: landscape page is turned", wide.QuarterTurns == 1 && wide.Height > wide.Width, $"{wide}");
        var actual = Printing.PrintPlacement.Compute(new PdfSize(612, 792), a4, Printing.PrintScaling.ActualSize);
        p.Check("placement: actual size is exact", actual is { Width: 5100, Height: 6600 }, $"{actual}");
        var uneven = Printing.PrintPlacement.Compute(new PdfSize(72, 144), a4 with { DpiY = 300, PrintableHeight = 3408, PaperHeight = 3508, OffsetY = 50 }, Printing.PrintScaling.ShrinkToFit);
        p.Check("placement: different resolution in each direction", uneven is { Width: 600, Height: 600, QuarterTurns: 0 }, $"{uneven}");

        const string Printer = "Microsoft Print to PDF";
        var installed = Printing.PrinterDevice.Installed();
        if (!installed.Contains(Printer))
        {
            Console.WriteLine($"SKIP real print job: no \"{Printer}\" printer");
            return;
        }
        p.Check("printer: the default one is installed", Printing.PrinterDevice.DefaultName() is not { } standard || installed.Contains(standard));
        var device = Printing.PrinterDevice.Open(Printer);
        p.Check("printer: knows that it asks for a file", device.AsksForFile, device.Port);
        p.Check("printer: and of which kind", device.FileExtension == ".pdf", device.FileExtension);
        p.Check("printer: one copy is the pages themselves", device.PrepareCopies([0, 1, 2], 1).SequenceEqual([0, 1, 2]));
        int beyond = device.MaxCopies + 1;
        p.Check("printer: copies it cannot make are repeated, collated",
            beyond > 1000 || device.PrepareCopies([4, 7], beyond).SequenceEqual(Enumerable.Repeat(new[] { 4, 7 }, beyond).SelectMany(x => x)), $"max {device.MaxCopies}");
        device.PrepareCopies([0], 1);
        try { Printing.PrinterDevice.Open("no such printer"); p.Check("printer: a missing one is reported", false); }
        catch (IOException) { p.Check("printer: a missing one is reported", true); }

        nint hdc = device.CreateContext();
        try
        {
            string output = Path.Combine(workDir, "printed.pdf"), formOutput = Path.Combine(workDir, "printed-form.pdf");
            File.Delete(output);
            File.Delete(formOutput);
            var doc = await PdfDocument.OpenAsync(mainPdf);
            var reported = new List<int>();
            await doc.PrintAsync(new Printing.PrintJob(hdc, [0, 3, Printing.PrintJob.BlankPage, 5], "pdf-x probe", OutputFile: output), new Sync(reported.Add));
            p.Check("print: progress per page", reported is [1, 2, 3, 4], string.Join(",", reported));
            if (await Printed(output) is not { } printed)
            {
                p.Check("print: output is a PDF", false, "no readable file after 20 s");
                return;
            }
            p.Check("print: only the chosen pages", printed.PageCount == 4, $"{printed.PageCount}");
            using (var blank = await printed.RenderAsync(new TileRequest(2, 1, 0, 0, (int)printed.PageSizes[2].Width, (int)printed.PageSizes[2].Height), RenderPriority.Visible))
                p.Check("print: a blank side stays blank", CountDark(blank!) == 0);
            var words = await printed.GetPageTextAsync(0);
            using (var page = await printed.RenderAsync(new TileRequest(0, 1, 0, 0, (int)printed.PageSizes[0].Width, (int)printed.PageSizes[0].Height), RenderPriority.Visible))
            {
                Bmp.Write(Path.Combine(workDir, "printed0.bmp"), page!);
                p.Check("print: page has its content", CountDark(page!) > 1000, $"{CountDark(page!)} dark px, text \"{words.Text[..Math.Min(40, words.Text.Length)]}\"");
            }
            printed.Release();

            var form = await PdfDocument.OpenAsync(formPdf);
            await form.PrintAsync(new Printing.PrintJob(hdc, [0], "pdf-x form probe", Printing.PrintScaling.ActualSize, formOutput));
            if (await Printed(formOutput) is { } printedForm)
            {
                using var page = await printedForm.RenderAsync(new TileRequest(0, 1, 0, 0, (int)printedForm.PageSizes[0].Width, (int)printedForm.PageSizes[0].Height), RenderPriority.Visible);
                Bmp.Write(Path.Combine(workDir, "printed-form.bmp"), page!);
                // The black field is 200 x 20 pt and the ticked box 20 x 20 pt.
                p.Check("print: form fields are on the paper", CountDark(page!) > 4200, $"{CountDark(page!)} dark px");
                printedForm.Release();
            }
            using (var shown = await form.RenderAsync(new TileRequest(0, 1, 0, 0, 612, 792), RenderPriority.Visible))
                p.Check("print: the open form is untouched", IsDark(Pixel(shown!, 200, 82)));
            form.Release();
            await PrintFilledForm(p, workDir, hdc);

            using var cancelled = new CancellationTokenSource();
            try
            {
                await doc.PrintAsync(new Printing.PrintJob(hdc, [0, 1, 2, 3, 4, 5], "pdf-x cancel probe", OutputFile: Path.Combine(workDir, "cancelled.pdf")),
                    new Sync(_ => cancelled.Cancel()), cancelled.Token);
                p.Check("print: cancelling stops the job", false);
            }
            catch (OperationCanceledException) { p.Check("print: cancelling stops the job", true); }
            doc.Release();

            // In the middle of a page: PDFium must have let go of the device context before it is aborted.
            string heavyPdf = Path.Combine(workDir, "heavy.pdf");
            Fixtures.WriteHeavy(heavyPdf);
            var heavy = await PdfDocument.OpenAsync(heavyPdf);
            int stopped = 0;
            const int Rounds = 5;
            for (int i = 0; i < Rounds; i++)
            {
                nint context = device.CreateContext(); // one per job, as in the app
                using var cancel = new CancellationTokenSource(60 + 60 * i);
                try { await heavy.PrintAsync(new Printing.PrintJob(context, [0, 0, 0, 0], "pdf-x cancel probe", OutputFile: Path.Combine(workDir, $"cancelled{i}.pdf")), null, cancel.Token); }
                catch (OperationCanceledException) { stopped++; }
                finally { Printing.PrinterDevice.DeleteContext(context); }
            }
            p.Check("print: cancelling in the middle of a page is safe", stopped == Rounds, $"{stopped} of {Rounds} were stopped");
            var left = Directory.GetFiles(workDir, "cancelled*.pdf").Where(f => new FileInfo(f).Length == 0).ToArray();
            p.Check("print: a cancelled job leaves no empty file", left.Length == 0, string.Join(", ", left.Select(Path.GetFileName)));
            heavy.Release();
        }
        finally
        {
            Printing.PrinterDevice.DeleteContext(hdc);
        }
    }

    /// <summary>The spooler finishes the file a moment after the job is handed over.</summary>
    private static async Task<PdfDocument?> Printed(string path)
    {
        for (int i = 0; i < 80; i++)
        {
            try { return await PdfDocument.OpenAsync(path); }
            catch (PdfLoadException) { await Task.Delay(250); }
        }
        return null;
    }

    private sealed class Sync(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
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
            p.Check("the page knows where a hit is", text.GetRangeRects(h.CharIndex, h.Length).Count == 1);
        }

        var joined = (await All(new SearchQuery("experiment"))).Where(h => h.PageIndex == 0).ToList();
        var p0 = await doc.GetPageTextAsync(0);
        p.Check("match across hyphenated line break", joined.Count == 1 && p0.GetRangeRects(joined[0].CharIndex, joined[0].Length).Count == 2, $"{joined.Count}");
        var hyphenWord = p0.GetWordAt(p0.Text.IndexOf("experi", StringComparison.Ordinal));
        p.Check("PDFium hyphen marker exposed as soft hyphen", p0.Text.Substring(hyphenWord.Start, hyphenWord.Length) == $"experi{(char)0x00AD}ment");
        var acrossLine = await All(new SearchQuery("the numbers"));
        p.Check("match across soft line break", acrossLine.Count == 1
            && (await doc.GetPageTextAsync(acrossLine[0].PageIndex)).GetRangeRects(acrossLine[0].CharIndex, acrossLine[0].Length).Count == 2, $"{acrossLine.Count}");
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

    /// <summary>What a search has read is there for the next one, for Smart Jump and for finding highlights again.</summary>
    public static async Task DocumentText(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "document-text.pdf");
        Fixtures.WriteLines(path, ["see Figure 1 here"], ["Figure 1. A needle"], ["the end"]);
        var doc = await PdfDocument.OpenAsync(path);
        p.Check("no page is read before it is needed", Enumerable.Range(0, 3).All(i => doc.Text.TryGet(i) is null));
        await foreach (var _ in doc.SearchAsync(new SearchQuery("needle"))) { }
        var read = Enumerable.Range(0, 3).Select(doc.Text.TryGet).ToArray();
        p.Check("a search leaves the text of every page", read.All(r => r is not null));
        await foreach (var _ in doc.SearchAsync(new SearchQuery("end"))) { }
        var found = await doc.FindReferencesAsync(0);
        await doc.LocateAsync([new TextAnchor(0, 0, "nowhere to be found in these pages at all")]);
        p.Check("which is enough for Smart Jump", found is [{ Destination.PageIndex: 1 }], $"{found.Count}");
        // With the file out of reach only what has been read before can be found.
        using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            hold.Lock(0, hold.Length);
            int hits = 0;
            await foreach (var _ in doc.SearchAsync(new SearchQuery("the"))) hits++;
            var there = await doc.LocateAsync([new TextAnchor(0, 0, "nowhere to be found in these pages at all")]);
            p.Check("and is not read again", hits == 1 && there is [null], $"{hits}");
            hold.Unlock(0, hold.Length);
        }
        p.Check("a document with text is not taken for a scan", !doc.IsKnownToHaveNoText);
        doc.Release();

        string blank = Path.Combine(workDir, "document-blank.pdf");
        Fixtures.WriteLines(blank, [], []);
        var scan = await PdfDocument.OpenAsync(blank);
        bool before = scan.IsKnownToHaveNoText;
        await foreach (var _ in scan.SearchAsync(new SearchQuery("anything"))) { }
        p.Check("one without any is known as such once it has been searched", !before && scan.IsKnownToHaveNoText);
        scan.Release();
    }

    /// <summary>The compact mapping back to the page's own text against the obvious one, which remembers the place of every character.</summary>
    public static Task Normalizing(Checks p)
    {
        const string alphabet = "ab-\u2010\u00AD \t\r\n\n字";
        var random = new Random(20251223);
        string? wrong = null;
        for (int round = 0; round < 20_000 && wrong is null; round++)
        {
            string s = string.Concat(Enumerable.Range(0, random.Next(24)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            var (text, map) = Plainly(s);
            var normalized = Core.Text.NormalizedText.Create(s);
            bool same = normalized.Text == text;
            for (int from = 0; same && from < text.Length; from++)
                for (int length = 1; same && from + length <= text.Length; length++)
                    same = normalized.ToOriginal(from, length) == (map[from], map[from + length - 1] - map[from] + 1);
            if (!same) wrong = string.Join(' ', s.Select(c => ((int)c).ToString("X4")));
        }
        p.Check("text without its line breaks leads back to the page's own", wrong is null, wrong);
        return Task.CompletedTask;

        static (string, int[]) Plainly(string s)
        {
            var text = new System.Text.StringBuilder();
            var map = new List<int>();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\u00AD') continue;
                if (s[i] is '\r' or '\n')
                {
                    int next = i;
                    while (next < s.Length && s[next] is '\r' or '\n') next++;
                    bool joined = text.Length > 1 && text[^1] is '-' or '\u2010' && text.Length > 1 && char.IsLetter(text[^2]) && next < s.Length && char.IsLetter(s[next]);
                    if (joined) { text.Length--; map.RemoveAt(map.Count - 1); }
                    else if (text.Length > 0 && text[^1] != ' ') { text.Append(' '); map.Add(i); }
                    i = next - 1;
                }
                else if (!char.IsWhiteSpace(s[i])) { text.Append(s[i]); map.Add(i); }
                else if (text.Length > 0 && text[^1] != ' ') { text.Append(' '); map.Add(i); }
            }
            return (text.ToString(), [.. map]);
        }
    }

    /// <summary>One page of a long scan or an interrupted download can be broken: the others are still searched.</summary>
    public static async Task SearchDamaged(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "search-damaged.pdf");
        Fixtures.WriteLines(path, ["the first needle"], ["a needle nobody can read"], ["the last needle"]);
        AnchorTests.BreakPages(path, 1);
        var doc = await PdfDocument.OpenAsync(path);
        try
        {
            foreach (string round in new[] { "at first", "again" })
            {
                var pages = new List<int>();
                PdfSearchIncompleteException? incomplete = null;
                try { await foreach (var hit in doc.SearchAsync(new SearchQuery("needle"))) pages.Add(hit.PageIndex); }
                catch (PdfSearchIncompleteException ex) { incomplete = ex; }
                p.Check($"a damaged page costs only its own hits, {round}", pages.SequenceEqual([0, 2]), string.Join(",", pages));
                p.Check($"and the search says so, {round}", incomplete is { UnreadPages: 1, PageCount: 3 }, incomplete?.Message);
            }
        }
        finally { doc.Release(); }
    }

    /// <summary>PDFium takes what it cannot read for empty. A drive that is gone for a moment must not leave a document without text for good.</summary>
    public static async Task OutOfReach(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "out-of-reach.pdf");
        Fixtures.WriteLines(path, [.. Enumerable.Range(0, 40).Select(i => new[] { $"needle number {i}" })]);
        var doc = await PdfDocument.OpenAsync(path);
        try
        {
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                hold.Lock(0, hold.Length);
                PdfSearchIncompleteException? incomplete = null;
                int hits = 0;
                try { await foreach (var _ in doc.SearchAsync(new SearchQuery("needle"))) hits++; }
                catch (PdfSearchIncompleteException ex) { incomplete = ex; }
                p.Check("pages out of reach are not taken for empty ones", hits + (incomplete?.UnreadPages ?? 0) == 40 && incomplete is not null, $"{hits} hits, {incomplete?.Message}");
                p.Check("nor the document for a scan", !doc.IsKnownToHaveNoText);
                hold.Unlock(0, hold.Length);
            }
            int found = 0;
            await foreach (var _ in doc.SearchAsync(new SearchQuery("needle"))) found++;
            p.Check("and all of it is there again once the file is", found == 40 && (await doc.GetPageTextAsync(39)).Text.Contains("39"), $"{found}");
        }
        finally { doc.Release(); }
    }

    /// <summary>
    /// Whatever is asked for while the file cannot be read is an error, and one that says so: nothing is ever kept or saved
    /// with a part missing. All of it is there again afterwards.
    /// </summary>
    public static async Task NothingInParts(Checks p, string main, string form, string workDir)
    {
        await AnyPart(p, main, form, workDir);
        await GoneFromItsPlace(p, main, workDir);
        string path = Path.Combine(workDir, "in-parts.pdf"), copy = Path.Combine(workDir, "in-parts-copy.pdf");
        await Ask(main, "text", async doc => (await doc.GetPageTextAsync(0)).Text.Length > 100);
        await Ask(main, "a tile", async doc => { using var tile = await doc.RenderAsync(new TileRequest(0, 1, 0, 0, 612, 792), RenderPriority.Visible); return MemoryMarshal.Cast<byte, uint>(tile!.AsSpan()).ContainsAnyExcept(0xFFFFFFFF); });
        await Ask(main, "links", async doc => (await doc.GetLinksAsync(0)).Count == 3);
        await Ask(main, "the table of contents", async doc => (await doc.GetOutlineAsync()).Count == 3);
        await Ask(main, "what the text refers to", async doc => (await doc.FindReferencesAsync(0)).Count > 5);
        await Ask(main, "the place of a passage", async doc => (await doc.LocateAsync([new TextAnchor(0, 0, "Eq. (4)", "", "")])) is [{ PageIndex: 0 }]);
        await Ask(main, "a copy with a highlight", async doc => { await doc.SaveCopyAsync(copy, [new HighlightAnnotation(0, [new PdfRect(72, 40, 100, 14)], 0xFFD400)]); return new FileInfo(copy).Length > 1000; });
        await Ask(form, "the fields of a form", async doc => (await doc.GetFormFieldsAsync(0)).Count == 3);

        // A print job or a copy under way reads on while the document it was made from is opened anew.
        File.Copy(main, path, overwrite: true);
        var before = new FileSource(path);
        string id = before.ComputeContentId();
        var after = new FileSource(before);
        before.Dispose();
        before.Dispose();
        p.Check("another reader of the file goes on when the first is gone", after.ComputeContentId() == id);
        after.Dispose();
        bool closed = true;
        try { new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose(); } catch (IOException) { closed = false; }
        p.Check("and the last one closes it", closed);

        // The labels are read right after opening in the app, so they may well be the first to fail.
        Fixtures.WriteLines(path, [.. Enumerable.Range(0, 40).Select(i => new[] { "some words" })]);
        await Ask(path, "page names", async doc => (await doc.GetPageLabelsAsync()) is ["i", "ii", "1", ..]);

        async Task Ask(string source, string what, Func<PdfDocument, Task<bool>> ask)
        {
            if (source != path) File.Copy(source, path, overwrite: true);
            File.WriteAllText(copy, "what was there before");
            var doc = await PdfDocument.OpenAsync(path);
            try
            {
                PdfLoadException? failure = null;
                using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    hold.Lock(0, hold.Length);
                    try { await ask(doc); }
                    catch (PdfLoadException ex) { failure = ex; }
                    hold.Unlock(0, hold.Length);
                }
                p.Check($"{what}: an error while the file is out of reach", failure is { Problem: PdfLoadProblem.Unreadable }, failure?.Message);
                p.Check($"{what}: a file that is there already is left alone", File.ReadAllText(copy) == "what was there before");
                p.Check($"{what}: complete once it is there again", await ask(doc));
            }
            finally { doc.Release(); }
        }
    }

    /// <summary>
    /// Whichever part of a file cannot be read: every answer is an error or the whole of it. Only what the text refers to may
    /// be less, as a single bad spot on a disk must not cost all of that; it is looked for again later.
    /// </summary>
    private static async Task AnyPart(Checks p, string main, string form, string workDir)
    {
        string path = Path.Combine(workDir, "any-part.pdf");
        (string Name, Func<PdfDocument, Task<string>> Ask)[] questions =
        [
            ("text", async doc => string.Concat((await Task.WhenAll(Enumerable.Range(0, doc.PageCount).Select(i => doc.GetPageTextAsync(i)))).Select(t => t.Text))),
            ("tile", async doc => { using var tile = await doc.RenderAsync(new TileRequest(0, 1, 0, 0, 612, 792), RenderPriority.Visible); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(tile!.AsSpan())); }),
            ("links", async doc => string.Join(' ', (await doc.GetLinksAsync(0)).Select(l => $"{l.Bounds} {l.Target} {l.Uri}"))),
            ("contents", async doc => Titles(await doc.GetOutlineAsync())),
            ("fields", async doc => string.Join(' ', (await doc.GetFormFieldsAsync(0)).Select(f => $"{f.Name}={f.Value}"))),
            ("references", async doc => string.Join('|', (await doc.FindReferencesAsync(0)).Select(r => $"{r.Label}>{r.Destination}"))),
        ];
        foreach (string source in new[] { main, form })
        {
            var places = Fixtures.Spread(source, path);
            var whole = new Dictionary<string, string>();
            var first = await PdfDocument.OpenAsync(path);
            foreach (var (name, ask) in questions) whole[name] = await ask(first);
            first.Release();

            int errors = 0, answers = 0, fewer = 0;
            var wrong = new List<string>();
            foreach (var (at, length) in places)
            {
                var doc = await PdfDocument.OpenAsync(path);
                doc.ReferencesAgainAfter = 0;
                using var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                hold.Lock(at, length);
                foreach (var (name, ask) in questions)
                {
                    try
                    {
                        string answer = await ask(doc);
                        answers++;
                        if (name == "references" && answer != whole[name] && answer.Split('|').All(r => whole[name].Contains(r))) fewer++;
                        else if (answer != whole[name]) wrong.Add($"{name} without {at}: {string.Join('|', answer.Split('|').Except(whole[name].Split('|')))} instead of {string.Join('|', whole[name].Split('|').Except(answer.Split('|')))}");
                    }
                    catch (PdfLoadException ex) when (ex.Problem == PdfLoadProblem.Unreadable) { errors++; }
                }
                hold.Unlock(at, length);
                foreach (var (name, ask) in questions)
                    if (await ask(doc) is var later && later != whole[name]) wrong.Add($"{name} after {at}: {later}");
                doc.Release();
            }
            p.Check($"{Path.GetFileName(source)}: with any part of it out of reach, an answer is whole or an error", wrong.Count == 0 && errors > 0 && answers > 0,
                $"{answers} answers, {errors} errors, {fewer} with fewer references; {string.Join("; ", wrong.Take(3))}");
            if (source == main) p.Check("a page out of reach does not cost the references to all others", fewer > 0);
        }

        static string Titles(IReadOnlyList<OutlineNode> nodes) => string.Concat(nodes.Select(n => $"{n.Title}({Titles(n.Children)})"));
    }

    /// <summary>
    /// After a failed read a document is opened anew, which must lead to the same version even if its name does not any
    /// more, and as long as it leads nowhere there is no answer at all. PDFium by itself would go on with half a font.
    /// </summary>
    private static async Task GoneFromItsPlace(Checks p, string main, string workDir)
    {
        string source = Path.Combine(workDir, "spread.pdf"), path = Path.Combine(workDir, "moved.pdf"), elsewhere = Path.Combine(workDir, "moved-away.pdf");
        var places = Fixtures.Spread(main, source);
        var first = await PdfDocument.OpenAsync(source);
        var whole = await Pages(first);
        first.Release();
        foreach (bool replaced in new[] { false, true })
        {
            var wrong = new List<string>();
            int errors = 0;
            foreach (var (at, length) in places)
            {
                File.Copy(source, path, overwrite: true);
                File.Delete(elsewhere);
                var doc = await PdfDocument.OpenAsync(path);
                using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    hold.Lock(at, length);
                    Compare(await Pages(doc), "while", mayFail: true);
                    File.Move(path, elsewhere);
                    if (replaced) Fixtures.WriteLines(path, ["Another version"]);
                    Compare(await Pages(doc), "moved", mayFail: true);
                    hold.Unlock(at, length);
                }
                Compare(await Pages(doc), "after", mayFail: false);
                doc.Release();

                void Compare(string?[] now, string when, bool mayFail)
                {
                    errors += now.Count(n => n is null);
                    for (int i = 0; i < whole.Length; i++)
                        if (now[i] != whole[i] && !(mayFail && now[i] is null)) wrong.Add($"{when} {at}: {(i % 2 == 0 ? "text" : "tile")} of page {i / 2 + 1}{(now[i] is null ? " missing" : "")}");
                }
            }
            p.Check(replaced ? "and so is one with another version in its place" : "a file that has been moved away is read as before, or not at all",
                wrong.Count == 0 && errors > 0, $"{errors} errors; {wrong.Count} wrong: {string.Join(", ", wrong.Take(4))}");
        }

        // Text and picture of each page, or null for what could not be read.
        static async Task<string?[]> Pages(PdfDocument doc)
        {
            var all = new string?[doc.PageCount * 2];
            for (int i = 0; i < doc.PageCount; i++)
            {
                try
                {
                    var text = await doc.GetPageTextAsync(i);
                    all[2 * i] = text.Text + string.Join(' ', text.CharBounds); // a font without its descriptor shows only in the places
                }
                catch (PdfLoadException ex) when (ex.Problem == PdfLoadProblem.Unreadable) { }
                try
                {
                    using var tile = await doc.RenderAsync(new TileRequest(i, 1, 0, 0, 612, 792), RenderPriority.Visible);
                    all[2 * i + 1] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(tile!.AsSpan()));
                }
                catch (PdfLoadException ex) when (ex.Problem == PdfLoadProblem.Unreadable) { }
            }
            return all;
        }
    }

    /// <summary>A file cut off in the middle, by an interrupted download for example, is damaged: waiting for it will not help.</summary>
    public static async Task CutOff(Checks p, string main, string workDir)
    {
        string path = Path.Combine(workDir, "cut-off.pdf");
        byte[] whole = File.ReadAllBytes(main);
        foreach (int percent in new[] { 5, 30, 60, 90 })
        {
            File.WriteAllBytes(path, whole[..(whole.Length * percent / 100)]);
            PdfLoadException? failure = null;
            int pages = -1;
            try
            {
                var doc = await PdfDocument.OpenAsync(path);
                pages = doc.PageCount;
                for (int i = 0; i < pages && failure is null; i++)
                    try { await doc.GetPageTextAsync(i); }
                    catch (PdfLoadException ex) { failure = ex; }
                doc.Release();
            }
            catch (PdfLoadException ex) { failure = ex; }
            p.Check($"a file with {percent} % of it is damaged, not out of reach", failure is null or { Problem: PdfLoadProblem.Damaged }, $"{pages} pages, {failure?.Problem}: {failure?.Message}");
        }
    }

    /// <summary>An expression that takes its full time on every page, over pages that are all at hand.</summary>
    public static async Task SlowExpression(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "slow-expression.pdf");
        Fixtures.WriteLines(path, [.. Enumerable.Range(0, 60).Select(i => new[] { "first words " + new string('a', 60) + " and then some more words after them" })]);
        var doc = await PdfDocument.OpenAsync(path);
        try
        {
            await foreach (var _ in doc.SearchAsync(new SearchQuery("words"))) { }
            using var cts = new CancellationTokenSource();
            var sw = Stopwatch.StartNew();
            long first = -1;
            bool stopped = false;
            try
            {
                await foreach (var _ in doc.SearchAsync(new SearchQuery(@"first|(?!z)(?:\w+\s?)+%%%", UseRegex: true), 0, cts.Token))
                {
                    first = sw.ElapsedMilliseconds;
                    cts.Cancel();
                    sw.Restart();
                }
            }
            catch (OperationCanceledException) { stopped = true; }
            // 60 pages at a quarter of a second each, were they looked through together.
            p.Check("a slow expression shows what it finds as it goes", first is >= 0 and < 5000, $"{first} ms");
            p.Check("and can be stopped", stopped && sw.ElapsedMilliseconds < 5000, $"{sw.ElapsedMilliseconds} ms");

            using var late = new CancellationTokenSource();
            var search = Task.Run(async () => { await foreach (var _ in doc.SearchAsync(new SearchQuery(@"(?!z)(?:\w+\s?)+%%%", UseRegex: true), 0, late.Token)) { } });
            await Task.Delay(300);
            sw.Restart();
            late.Cancel();
            try { await search; stopped = false; } catch (OperationCanceledException) { }
            p.Check("also while it finds nothing", stopped && sw.ElapsedMilliseconds < 5000, $"{sw.ElapsedMilliseconds} ms");
        }
        finally { doc.Release(); }
    }

    /// <summary>Where a link leads is looked up ahead of the tiles still waiting to be drawn: the reader is about to leave them.</summary>
    public static async Task UrgentFirst(Checks p, string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        try
        {
            var target = (await doc.GetOutlineAsync())[0].Target!.Value;
            var tiles = new List<Task>();
            for (int i = 0; i < 24; i++)
                tiles.Add(doc.RenderAsync(new TileRequest(i % doc.PageCount, 6, 0, 0, 3000, 3000), RenderPriority.Visible).ContinueWith(t => t.Result?.Dispose()));
            await doc.ResolveAsync(target);
            int drawn = tiles.Count(t => t.IsCompleted);
            await doc.GetPageTextAsync(1, RenderPriority.Urgent, cache: false, CancellationToken.None);
            int then = tiles.Count(t => t.IsCompleted);
            p.Check("where a link leads does not wait for tiles", drawn < 12 && then < 20, $"{drawn}, {then} of {tiles.Count} drawn");
            await Task.WhenAll(tiles);
        }
        finally { doc.Release(); }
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
