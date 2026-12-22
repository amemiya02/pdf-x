using System.Text;

namespace PdfX.Core.Probe;

/// <summary>Finding passages again when the document is damaged, a different one, or very long.</summary>
internal static class AnchorTests
{
    private static readonly string[] Intro = ["Introduction", "The model is trained on public data gathered over ten years."];
    private static readonly string[] Method = ["Method", "We compare the two estimators under identical laboratory conditions here."];
    private static readonly string[] Results = ["Results", "Accuracy improves by a wide margin on every benchmark that we tried."];

    public static async Task Run(Checks p, string workDir)
    {
        await DamagedPages(p, Path.Combine(workDir, "anchors-damaged.pdf"));
        await Surroundings(p, Path.Combine(workDir, "anchors-surroundings.pdf"));
        await Edited(p, Path.Combine(workDir, "anchors-edited.pdf"));
        await LongDocument(p, Path.Combine(workDir, "anchors-long.pdf"));
    }

    private static async Task DamagedPages(Checks p, string path)
    {
        Fixtures.WriteLines(path, Intro, Method, Results);
        var before = await PdfDocument.OpenAsync(path);
        TextAnchor[] anchors = [await AnchorAsync(before, 0, "public data"), await AnchorAsync(before, 1, "identical"), await AnchorAsync(before, 2, "every benchmark")];
        before.Release();

        Fixtures.WriteLines(path, ["Cover"], Intro, Method, Results);
        BreakPages(path, 2);
        var damaged = await PdfDocument.OpenAsync(path);
        var found = await damaged.LocateAsync(anchors);
        p.Check("anchors: a damaged page costs only the passages on it",
            damaged.PageCount == 4 && found is [{ PageIndex: 1 }, null, { PageIndex: 3 }], string.Join(" ", found));
        damaged.Release();

        BreakPages(path, 0, 1, 2, 3);
        var unreadable = await PdfDocument.OpenAsync(path);
        try
        {
            await unreadable.LocateAsync(anchors);
            p.Check("anchors: a document that cannot be read says nothing about its passages", false);
        }
        catch (PdfLoadException) { p.Check("anchors: a document that cannot be read says nothing about its passages", true); }
        unreadable.Release();
    }

    private static async Task Edited(Checks p, string path)
    {
        const string low = "We compare the two estimators at low noise and see no gap in the report.";
        const string high = "We compare the two estimators at high noise and find a clear gap as shown below.";
        const string veryHigh = "We compare the two estimators at very high noise and find a clear gap as shown below.";
        const string other = "Nothing else in this section begins like that, but it ends with a clear gap as shown below.";
        Fixtures.WriteLines(path, ["Findings", low, "Another line.", high, other]);
        var before = await PdfDocument.OpenAsync(path);
        TextAnchor[] anchors = [await AnchorAsync(before, 0, high), await AnchorAsync(before, 0, low)];
        before.Release();
        foreach (var (name, lines) in new (string, string[])[]
        {
            ("after", ["Findings", low, "Another line.", veryHigh, other]),
            ("before", ["Findings", other, veryHigh, "Another line.", low]),
        })
        {
            Fixtures.WriteLines(path, lines);
            var after = await PdfDocument.OpenAsync(path);
            var found = await after.LocateAsync(anchors);
            p.Check($"anchors: an edited passage {name} one that begins alike", found[0]?.Text == veryHigh && found[1]?.Text == low, $"{found[0]?.Text}");
            after.Release();
        }
    }

    private static async Task Surroundings(Checks p, string path)
    {
        Fixtures.WriteLines(path, Intro, Method, Results, ["Preface"]);
        var paper = await PdfDocument.OpenAsync(path);
        var data = await AnchorAsync(paper, 0, "data");
        var heading = await AnchorAsync(paper, 2, "Results");
        var phrase = await AnchorAsync(paper, 1, "We compare the two estimators under identical laboratory conditions");
        var alone = await AnchorAsync(paper, 3, "Preface");
        paper.Release();

        Fixtures.WriteLines(path, ["Invoice 4711"], ["Please send your bank data to the office by Friday."], ["Other results", "Results may vary."], ["Preface"]);
        var invoice = await PdfDocument.OpenAsync(path);
        var found = await invoice.LocateAsync([data, heading, data with { Before = null, After = null }, alone]);
        p.Check("anchors: a common word between other words is not the passage", found[0] is null && found[1] is null, $"{found[0]} {found[1]}");
        p.Check("anchors: without known surroundings any occurrence counts", found[2] is { PageIndex: 1, Text: "data" } && found[3] is { PageIndex: 3 }, $"{found[2]} {found[3]}");
        invoice.Release();

        // The same word nearby, the passage itself far away; and a long passage that has got other neighbours.
        string[][] pages = [["Some of the data gathered elsewhere"], ["We compare the two estimators under identical", "laboratory conditions in this appendix"], .. Enumerable.Repeat<string[]>(["Filler"], 40), Intro];
        Fixtures.WriteLines(path, pages);
        var longer = await PdfDocument.OpenAsync(path);
        found = await longer.LocateAsync([data, phrase]);
        p.Check("anchors: the right surroundings far away win over the word nearby", found[0] is { PageIndex: 42 }, $"{found[0]}");
        p.Check("anchors: a long passage needs no surroundings", found[1] is { PageIndex: 1, Rects.Count: 2 }, $"{found[1]}");
        longer.Release();
    }

    private static async Task LongDocument(Checks p, string path)
    {
        const int Count = 300;
        string[][] pages = [.. Enumerable.Range(0, Count).Select(i => Enumerable.Range(0, 40).Select(l => $"Line {l} of page {i} speaks about topic {(i * 31 + l * 7) % 977} in plain words").ToArray())];
        pages[6] = Method;
        pages[200] = Results;
        Fixtures.WriteLines(path, pages);
        var document = await PdfDocument.OpenAsync(path);
        var near = new TextAnchor(2, 10, "identical laboratory conditions", "two estimators under ", " here.", NearbyOnly: true);
        var far = new TextAnchor(2, 10, "every benchmark that we tried", "by a wide margin on ", ".", NearbyOnly: true);
        var gone = new TextAnchor(2, 10, "a sentence that has been deleted from the text since", "the words before it were these", "and the words after it were these");

        p.Check("anchors: a passage lost before is looked for near its old place", await document.LocateAsync([near, far]) is [{ PageIndex: 6 }, null]);
        p.Check("anchors: and everywhere if the document is read anyway", await document.LocateAsync([near, far, gone]) is [{ PageIndex: 6 }, { PageIndex: 200 }, null]);

        async Task<long> AllocatedAsync(int anchors)
        {
            long start = GC.GetTotalAllocatedBytes(precise: true);
            await document.LocateAsync([.. Enumerable.Range(0, anchors).Select(i => gone with { PageIndex = i * 101 % Count, Text = $"{gone.Text} {i}" })]);
            return GC.GetTotalAllocatedBytes(precise: true) - start;
        }
        await AllocatedAsync(1);
        long one = await AllocatedAsync(1), many = await AllocatedAsync(300);
        p.Check("anchors: hundreds of lost passages cost little more than one", many < one * 3, $"{one >> 20} MB, {many >> 20} MB");
        document.Release();
    }

    private static async Task<TextAnchor> AnchorAsync(PdfDocument document, int page, string words)
    {
        string text = (await document.GetPageTextAsync(page)).Text;
        int at = text.IndexOf(words, StringComparison.Ordinal), end = at + words.Length;
        return new TextAnchor(page, at, words, text[Math.Max(0, at - 32)..at], text[end..Math.Min(text.Length, end + 32)]);
    }

    /// <summary>Lets the page tree refer to objects that do not exist, without changing any offset.</summary>
    internal static void BreakPages(string path, params int[] pages)
    {
        string pdf = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        int start = pdf.IndexOf("/Kids [", StringComparison.Ordinal) + 7, end = pdf.IndexOf(']', start);
        string[] kids = pdf[start..end].Split(" R", StringSplitOptions.RemoveEmptyEntries);
        foreach (int page in pages)
            kids[page] = string.Concat(kids[page].Select(c => char.IsAsciiDigit(c) ? '0' : c));
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf[..start] + string.Concat(kids.Select(k => k + " R")) + pdf[end..]));
    }
}
