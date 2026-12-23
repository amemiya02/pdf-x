using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace PdfX.Core.Probe;

/// <summary>
/// Times the paths a reader waits for, on a generated book, always from a cold document unless the name says otherwise.
/// Run with <c>dotnet run -c Release --project tests/PdfX.Core.Probe -- --bench</c>, with nothing else at work;
/// <c>--bench search</c> takes only what has that in its name.
/// </summary>
internal static class Benchmarks
{
    private const int Pages = 1200;
    private static string s_only = "";

    /// <param name="only">Just the measurements with this in their name.</param>
    public static async Task RunAsync(string workDir, string? only)
    {
        s_only = only ?? "";
        string book = Path.Combine(workDir, $"book-{Pages}.pdf");
        if (!File.Exists(book)) Fixtures.WriteBook(book, Pages);
        Console.WriteLine($"{Pages} pages, {new FileInfo(book).Length / 1024.0 / 1024:0.0} MB");
        var warm = await PdfDocument.OpenAsync(book); // so that loading PDFium itself is not counted
        await warm.GetPageTextAsync(0);
        warm.Release();
        await Closed();

        await Time("open", 9, () => PdfDocument.OpenAsync(book), _ => Task.CompletedTask, timeOpen: true);
        await Time("outline (1,200 entries)", 5, () => PdfDocument.OpenAsync(book), async d => await d.GetOutlineAsync());
        await Time("first tile, outline requested just before", 5, () => PdfDocument.OpenAsync(book), async d =>
        {
            _ = d.GetOutlineAsync();
            await Task.Delay(1); // it has begun
            using (await d.RenderAsync(new TileRequest(40, 2, 0, 0, 512, 512), RenderPriority.Visible)) { }
        });
        await Time("links of a contents page", 9, () => PdfDocument.OpenAsync(book), async d => await d.GetLinksAsync(2));
        await Time("references of a page, first time", 3, () => PdfDocument.OpenAsync(book), async d => await d.FindReferencesAsync(600));
        await Time("search, first query: first hit", 3, () => PdfDocument.OpenAsync(book), async d =>
        {
            await foreach (var _ in d.SearchAsync(new SearchQuery("hypothesis"))) break;
        });
        int hits = 0;
        await Time("search, first query: all pages", 3, () => PdfDocument.OpenAsync(book), async d => hits = await Count(d, "hypothesis"));
        Console.WriteLine($"    {hits} hits");

        // Someone types a word, then looks for another one.
        var open = await PdfDocument.OpenAsync(book);
        await Count(open, "hypothesis");
        await Time("search, next query: all pages", 5, () => Task.FromResult(open.AddRef()), async d => hits = await Count(d, "measurement"));
        await Time("search, next query: common word", 3, () => Task.FromResult(open.AddRef()), async d => hits = await Count(d, "the"));
        await Time("search, regular expression", 3, () => Task.FromResult(open.AddRef()), async d => hits = await Count(d, @"fig(ure|\.) \d+", regex: true));
        await Time("search, nothing found", 5, () => Task.FromResult(open.AddRef()), async d => hits = await Count(d, "zyxwvut"));
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        using (var self = Process.GetCurrentProcess())
            Console.WriteLine($"{"memory after searching",-46} managed {GC.GetTotalMemory(true) / 1048576.0,7:0.0} MB, private {self.PrivateMemorySize64 / 1048576.0,7:0.0} MB");
        open.Release();

        // Highlights looked for in a new revision of the file: all where they were, and some that are gone.
        var source = await PdfDocument.OpenAsync(book);
        var anchors = new List<TextAnchor>();
        for (int i = 0; i < 40; i++)
        {
            var text = await source.GetPageTextAsync(20 + i * 25);
            anchors.Add(new TextAnchor(20 + i * 25, 300, text.Text.Substring(300, 60), text.Text.Substring(268, 32), text.Text.Substring(360, 32)));
        }
        source.Release();
        await Time("find 40 highlights again", 3, () => PdfDocument.OpenAsync(book), async d => await d.LocateAsync(anchors));
        var lost = anchors.Append(new TextAnchor(5, 10, "This sentence was taken out of the document before it was published.")).ToList();
        await Time("find 40 highlights again, one is gone", 3, () => PdfDocument.OpenAsync(book), async d => await d.LocateAsync(lost));

        await Tiles("text page", book, 40, 9);
        string heavy = Path.Combine(workDir, "drawing.pdf");
        if (!File.Exists(heavy)) Fixtures.WriteHeavy(heavy);
        await Tiles("page of 60,000 strokes", heavy, 0, 2);
    }

    /// <summary>A window full of tiles, 1536 × 1536 pixels, as the viewer asks for them.</summary>
    private static async Task Tiles(string name, string path, int page, int runs)
    {
        if (!$"9 tiles, {name}".Contains(s_only, StringComparison.OrdinalIgnoreCase)) return;
        var d = await PdfDocument.OpenAsync(path);
        (await d.RenderAsync(new TileRequest(page, 0.2f, 0, 0, 64, 64), RenderPriority.Visible))?.Dispose(); // the page is loaded
        var all = new List<double>();
        for (int run = 0; run < runs; run++)
        {
            var sw = Stopwatch.StartNew();
            await Task.WhenAll(Enumerable.Range(0, 9).Select(async i =>
            {
                using var tile = await d.RenderAsync(new TileRequest(page, 2.5f, i % 3 * 512, i / 3 * 512, 512, 512), RenderPriority.Visible);
            }));
            all.Add(sw.Elapsed.TotalMilliseconds);
        }
        Report($"9 tiles, {name}", all);
        d.Release();
    }

    private static async Task<int> Count(PdfDocument d, string pattern, bool regex = false)
    {
        int n = 0;
        await foreach (var _ in d.SearchAsync(new SearchQuery(pattern, UseRegex: regex))) n++;
        return n;
    }

    private static async Task Time(string name, int runs, Func<Task<PdfDocument>> open, Func<PdfDocument, Task> work, bool timeOpen = false)
    {
        if (!name.Contains(s_only, StringComparison.OrdinalIgnoreCase)) return;
        var all = new List<double>();
        for (int i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            var d = await open();
            if (!timeOpen) sw.Restart();
            await work(d);
            all.Add(sw.Elapsed.TotalMilliseconds);
            d.Release();
            await Closed();
        }
        Report(name, all);
    }

    /// <summary>Releasing only queues the close: wait for it, or the next run would pay for it.</summary>
    private static async Task Closed()
    {
        string probe = Path.Combine(AppContext.BaseDirectory, "probe-out", "fixture.pdf");
        (await PdfDocument.OpenAsync(probe)).Release();
    }

    private static void Report(string name, List<double> ms)
    {
        ms.Sort();
        Console.WriteLine($"{name,-46} median {ms[ms.Count / 2],9:0.00} ms   worst {ms[^1],9:0.00} ms   ({ms.Count} runs)");
    }
}

internal static partial class Fixtures
{
    /// <summary>
    /// A book as LaTeX or Word would write it: compressed pages full of text with captions, equations, sections and citations,
    /// a table of contents whose lines are links, an outline entry for every page, and a crop box that does not start at zero.
    /// </summary>
    public static void WriteBook(string path, int count)
    {
        string[] words = ("the of and to in is that for it as was with be by on not he his but at are this have from or had an they which one you were all her she " +
            "there would their we him been has when who will no more if out so up said what its about than into them can only other time new some could these two may first " +
            "then do any like my now over such our man me even most made after also did many off before must well back through years much where your way down should because " +
            "long each just state those people too mr how little good world make very year still see own work men day get here old between both life being under three never " +
            "know same last another while us might great against without part come since right used take himself few house use place during high every small found accuracy " +
            "algorithm hypothesis measurement experiment gradient manifold boundary probability distribution convergence estimate parameter observation statistical").Split(' ');
        var random = new Random(7);
        var w = new PdfWriter();
        int catalog = w.Reserve(), pages = w.Reserve(), font = w.Reserve(), outlines = w.Reserve();
        w.Set(font, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /WinAnsiEncoding >>");
        int[] page = [.. Enumerable.Range(0, count).Select(_ => w.Reserve())];
        int[] item = [.. Enumerable.Range(0, count).Select(_ => w.Reserve())];
        const int Contents = 12;
        for (int i = 0; i < count; i++)
        {
            var text = new StringBuilder();
            var links = new List<int>();
            if (i < Contents)
            {
                for (int line = 0; line < 44; line++)
                {
                    int target = Contents + (i * 44 + line) * 2;
                    if (target >= count) break;
                    int y = 720 - 15 * line;
                    text.Append(Text(72, y, $"{target / 40 + 1}.{target % 40} Section about {words[target % words.Length]} {words[target * 7 % words.Length]} . . . . . . {target}", 10));
                    links.Add(w.Add($"<< /Type /Annot /Subtype /Link /Rect [70 {y - 3} 540 {y + 10}] /Border [0 0 0] /Dest [{page[target]} 0 R /XYZ 72 {700 - target % 300} 0] >>"));
                }
            }
            else
            {
                text.Append(Text(72, 740, $"{i / 40 + 1}.{i % 40} Section about {words[i % words.Length]}", 14));
                for (int line = 0; line < 46; line++)
                {
                    var s = new StringBuilder();
                    if (line == 20) s.Append($"Figure {i}. ");
                    while (s.Length < 84) s.Append(words[random.Next(words.Length)]).Append(random.Next(12) == 0 ? ", " : " ");
                    if (line % 15 == 3) s.Append($"see Figure {random.Next(Contents, count)} and [{random.Next(1, 200)}]");
                    text.Append(Text(72, 715 - 14 * line, s.ToString(), 10));
                }
            }
            byte[] raw = Encoding.Latin1.GetBytes(text.ToString());
            using var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
            int stream = w.AddStream("/Filter /FlateDecode", packed.ToArray());
            string annots = links.Count == 0 ? "" : $"/Annots [{string.Join(" ", links.Select(l => $"{l} 0 R"))}]";
            w.Set(page[i], $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /CropBox [10 20 602 782] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R {annots} >>");
            string neighbours = (i > 0 ? $"/Prev {item[i - 1]} 0 R " : "") + (i < count - 1 ? $"/Next {item[i + 1]} 0 R " : "");
            w.Set(item[i], $"<< /Title (Section {i}) /Parent {outlines} 0 R {neighbours}/Dest [{page[i]} 0 R /XYZ 72 {740 - i % 300} 0] >>");
        }
        w.Set(pages, $"<< /Type /Pages /Kids [{string.Join(" ", page.Select(p => $"{p} 0 R"))}] /Count {count} >>");
        w.Set(outlines, $"<< /Type /Outlines /First {item[0]} 0 R /Last {item[^1]} 0 R /Count {count} >>");
        w.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R /Outlines {outlines} 0 R >>");
        w.Save(path, catalog, info: null);
    }
}
