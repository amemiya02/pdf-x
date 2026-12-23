using System.Diagnostics;
using PdfX.Core.Engine;

namespace PdfX.Core.Probe;

// Filling in forms: every kind of field is set, drawn, saved, opened again and printed.
internal static partial class Tests
{
    private static async Task<FormField> Field(PdfDocument doc, string name, int page = 0, int nth = 0) =>
        (await doc.GetFormFieldsAsync(page)).Where(f => f.Name == name).ElementAt(nth);

    private static async Task<int> Ink(PdfDocument doc, FormField field)
    {
        const float Scale = 2;
        var b = field.Bounds;
        using var tile = await doc.RenderAsync(new TileRequest(field.PageIndex, Scale, (int)((b.X + 2) * Scale), (int)((b.Y + 2) * Scale),
            (int)((b.Width - 4) * Scale), (int)((b.Height - 4) * Scale)), RenderPriority.Visible);
        int ink = 0;
        for (int y = 0; y < tile!.Height; y++)
            for (int x = 0; x < tile.Width; x++)
                ink += (Pixel(tile, x, y) & 0xFF) < 128 ? 1 : 0;
        return ink;
    }

    private static async Task Picture(PdfDocument doc, int page, string file)
    {
        using var tile = await doc.RenderAsync(new TileRequest(page, 1.5f, 0, 0, (int)(doc.PageSizes[page].Width * 1.5f), (int)(doc.PageSizes[page].Height * 1.5f)), RenderPriority.Visible);
        Bmp.Write(file, tile!);
    }

    /// <summary>
    /// A document is opened anew after a failed read: what was filled in has to go with it, also what is filled in while the
    /// file is out of reach, and on every page that shows the field.
    /// </summary>
    public static async Task FilledInOutOfReach(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "form-out-of-reach.pdf");
        Fixtures.WriteBlankForm(path);
        var doc = await PdfDocument.OpenAsync(path);
        try
        {
            int blank = await Ink(doc, await Field(doc, "name"));
            await doc.SetFieldTextAsync(await Field(doc, "name"), "Ada Lovelace");
            await doc.SetFieldTextAsync(await Field(doc, "shared"), "both");
            int filled = await Ink(doc, await Field(doc, "name")), shared = await Ink(doc, await Field(doc, "shared"));
            var code = await Field(doc, "code");
            bool refused = false;
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                hold.Lock(0, hold.Length);
                try { await doc.GetPageTextAsync(2); } catch (PdfLoadException ex) { refused = ex.Problem == PdfLoadProblem.Unreadable; }
                try { await Ink(doc, await Field(doc, "name")); refused = false; } catch (PdfLoadException) { } // not without the entry, either
                p.Check("fill: what is entered while the file is out of reach is taken", await doc.SetFieldTextAsync(code, "12345") && doc.EntryCount == 3);
                hold.Unlock(0, hold.Length);
            }
            int again = await Ink(doc, await Field(doc, "name")), sharedAgain = await Ink(doc, await Field(doc, "shared"));
            p.Check("fill: entries are kept while the file is out of reach", refused && filled > blank && again == filled && sharedAgain == shared && doc.HasUnsavedEntries,
                $"{blank} dark, {filled} filled in, {again} afterwards; {shared}, {sharedAgain}");
            p.Check("fill: and is there afterwards", (await Field(doc, "code")).Value == "12345" && await Ink(doc, code) > 50, (await Field(doc, "code")).Value);
            p.Check("fill: and more can be filled in", await doc.PressFieldAsync(await Field(doc, "agree")) && (await Field(doc, "agree")).IsChecked);
        }
        finally { doc.Release(); }

        // The entry itself is what finds the file out of reach: the page it is on is still there, another that shows it is not.
        doc = await PdfDocument.OpenAsync(path);
        try
        {
            var field = await Field(doc, "shared");
            var areas = new List<FormArea>();
            doc.FormChanged += areas.AddRange;
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                // For the second time: opened anew, PDFium has not come across the other page yet.
                hold.Lock(0, hold.Length);
                try { await doc.GetPageTextAsync(2); } catch (PdfLoadException) { }
                hold.Unlock(0, hold.Length);
                await doc.GetPageTextAsync(0);
                hold.Lock(0, hold.Length);
                await doc.SetFieldTextAsync(field, "both");
                hold.Unlock(0, hold.Length);
            }
            var other = await Field(doc, "shared", 1);
            p.Check("fill: a page that shows the entry and is out of reach is drawn again", areas.Any(a => a.PageIndex == 1) && other.Value == "both" && await Ink(doc, other) > 100,
                $"{string.Join(' ', areas)}: {other.Value}, {await Ink(doc, other)} dark");
        }
        finally { doc.Release(); }

        // The file is gone for a moment and has lost a spot when it is back. Pages that can be read in a document opened now can
        // be read in this one too, with a field filled in that they share. None is ever shown without it, or half.
        string spread = Path.Combine(workDir, "form-bad-spot.pdf");
        Fixtures.WriteBlankForm(path, FormVariant.SharedByThree);
        var (againAfter, slowAttempt) = (NativeDocument.OpenedAgainAfter, PdfDocument.SlowAttempt);
        NativeDocument.OpenedAgainAfter = 50;
        var places = Fixtures.Spread(path, spread);
        var healthy = await PdfDocument.OpenAsync(spread);
        await healthy.SetFieldTextAsync(await Field(healthy, "shared"), "both");
        string?[] whole = await Pages(healthy);
        healthy.Release();
        var lost = new List<string>();
        var wrong = new List<string>();
        int failures = 0;
        foreach (var (at, length) in places)
        // Visited while the spot is bad, or only the last page is and the others after that. And with a disk that takes long to fail.
        foreach (var (visited, slow) in new[] { (true, false), (false, false), (true, true) })
        {
            PdfDocument.SlowAttempt = slow ? -1 : int.MaxValue; // whatever else the machine is doing
            var mine = await PdfDocument.OpenAsync(spread);
            await mine.SetFieldTextAsync(await Field(mine, "shared"), "both");
            using (var hold = new FileStream(spread, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                hold.Lock(0, hold.Length);
                await Pages(mine);
                hold.Unlock(0, hold.Length);
                hold.Lock(at, length);
                int from = visited ? 0 : whole.Length - 1;
                string?[] first = await Pages(mine, from), then = await Pages(mine, from); // the second time after pages that failed
                failures += first.Count(f => f is null);
                for (int page = 0; page < whole.Length; page++)
                    if (first[page] is { } a && a != whole[page] || then[page] is { } b && b != whole[page]) wrong.Add($"page {page + 1} without {at}");
                PdfDocument? now = null;
                try { if (visited && !slow) now = await PdfDocument.OpenAsync(@"\\?\" + Path.GetFullPath(spread)); } catch (PdfLoadException) { } // another name, another document
                if (now is not null)
                {
                    if (await HasFields(now))
                        foreach (int page in Enumerable.Range(0, whole.Length))
                            if ((await Pages(now))[page] is not null && first[page] is null) lost.Add($"page {page + 1} without {at}");
                    now.Release();
                }
                hold.Unlock(at, length);
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string?[] after;
            while (!(after = await Pages(mine)).SequenceEqual(whole) && after.Contains(null) && clock.ElapsedMilliseconds < 5000) await Task.Delay(100);
            for (int page = 0; page < whole.Length; page++)
                if (after[page] != whole[page]) wrong.Add($"page {page + 1} {(after[page] is null ? $"missing {clock.ElapsedMilliseconds} ms" : "other")} after {at}{(visited ? "" : ", not visited before")}{(slow ? ", slow" : "")}");
            mine.Release();
        }
        (NativeDocument.OpenedAgainAfter, PdfDocument.SlowAttempt) = (againAfter, slowAttempt);
        p.Check("fill: a bad spot costs no more than the pages it is on", lost.Count == 0 && failures > 0, $"{failures} failures; {string.Join(", ", lost)}");
        p.Check("fill: and no page is ever shown without what was filled in, or half", wrong.Count == 0, string.Join(", ", wrong));

        static async Task<bool> HasFields(PdfDocument doc)
        {
            try { return (await doc.GetFormFieldsAsync(0)).Count > 0; } catch (PdfLoadException) { return false; }
        }

        // What each page looks like, or null if it cannot be read.
        static async Task<string?[]> Pages(PdfDocument doc, int from = 0)
        {
            var all = new string?[doc.PageCount];
            for (int i = from; i < all.Length; i++)
            {
                try
                {
                    using var tile = await doc.RenderAsync(new TileRequest(i, 1, 0, 0, 792, 792), RenderPriority.Visible);
                    all[i] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(tile!.AsSpan()));
                }
                catch (PdfLoadException) { }
            }
            return all;
        }
    }

    public static async Task FillForm(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "blank-form.pdf"), copy = Path.Combine(workDir, "filled-form.pdf");
        Fixtures.WriteBlankForm(path);
        byte[] original = File.ReadAllBytes(path);
        var doc = await PdfDocument.OpenAsync(path);
        p.Check("fill: a plain form can be filled in", await doc.GetFormSupportAsync() == FormSupport.Fillable);

        var fields = await doc.GetFormFieldsAsync(0);
        p.Check("fields: what a reader can fill in, in order", string.Join(' ', fields.Select(f => f.Name))
            == "name notes code secret agree size size size country city colour toppings fixed total shared", string.Join(' ', fields.Select(f => f.Name)));
        var name = await Field(doc, "name");
        p.Check("fields: place and label", name is { Kind: FormFieldKind.Text, Label: "Full name", FontSize: 12, IsMultiline: false }
            && Near(name.Bounds.X, 100) && Near(name.Bounds.Y, 72) && Near(name.Bounds.Width, 200) && Near(name.Bounds.Height, 20), $"{name}");
        p.Check("fields: flags", (await Field(doc, "notes")).IsMultiline && (await Field(doc, "secret")).IsPassword && (await Field(doc, "city")).IsEditable
            && !(await Field(doc, "country")).IsEditable && (await Field(doc, "toppings")).IsMultiSelect && !(await Field(doc, "colour")).IsMultiSelect
            && (await Field(doc, "fixed")).IsReadOnly && (await Field(doc, "total")).IsScripted && fields.Count(f => f.IsReadOnly) == 1 && fields.Count(f => f.IsScripted) == 1);
        p.Check("fields: options", (await Field(doc, "country")).Options.SequenceEqual(["China", "France", "Spain"]), string.Join(',', (await Field(doc, "country")).Options));
        p.Check("fields: longest text", await doc.GetMaxLengthAsync(await Field(doc, "code")) == 5 && await doc.GetMaxLengthAsync(await Field(doc, "shared")) == 8
            && await doc.GetMaxLengthAsync(name) == 0, $"{await doc.GetMaxLengthAsync(await Field(doc, "code"))} {await doc.GetMaxLengthAsync(await Field(doc, "shared"))} {await doc.GetMaxLengthAsync(name)}");
        var rows = await doc.GetFormFieldsAsync(2);
        p.Check("fields: the page's own tab order", string.Join(' ', rows.Select(f => f.Name)) == "a b c d", string.Join(' ', rows.Select(f => f.Name)));
        p.Check("fields: asking changes nothing", !doc.HasUnsavedEntries && (await Field(doc, "shared")).Value == "");

        var areas = new List<FormArea>();
        doc.FormChanged += changed => areas.AddRange(changed);
        async Task Enter(string what, FormField field, Func<FormField, Task<bool>> enter, Func<FormField, bool> expected, bool moreInk = true)
        {
            int before = await Ink(doc, field);
            areas.Clear();
            bool changed = await enter(field);
            var now = (await doc.GetFormFieldsAsync(field.PageIndex)).Single(f => f.Index == field.Index);
            int after = await Ink(doc, now);
            p.Check($"fill: {what}", changed && expected(now), $"changed {changed}, now {now}");
            p.Check($"fill: {what} is drawn", moreInk ? after > before + 20 : after < before - 20, $"{before} → {after}");
            var b = field.Bounds;
            p.Check($"fill: {what} says where", areas.Any(a => a.PageIndex == field.PageIndex && a.Bounds.X <= b.X && a.Bounds.Y <= b.Y && a.Bounds.Right >= b.Right && a.Bounds.Bottom >= b.Bottom), string.Join(' ', areas));
        }
        await Enter("text", name, f => doc.SetFieldTextAsync(f, "Ada Lovelace"), f => f.Value == "Ada Lovelace");
        p.Check("fill: counts as unsaved", doc.HasUnsavedEntries);
        p.Check("fill: the same text again is no change", !await doc.SetFieldTextAsync(name, "Ada Lovelace"));
        int latin = await Ink(doc, name);
        p.Check("fill: Chinese text replaces it", await doc.SetFieldTextAsync(name, "张伟 Zhang Wei") && (await Field(doc, "name")).Value == "张伟 Zhang Wei"
            && await Ink(doc, name) is > 100 and var chinese && chinese != latin, $"{await Ink(doc, name)}");
        await Enter("several lines", await Field(doc, "notes"), f => doc.SetFieldTextAsync(f, "first line\rsecond line\r第三行"), f => f.Value.ReplaceLineEndings("|") == "first line|second line|第三行");
        await Enter("text at its limit", await Field(doc, "code"), f => doc.SetFieldTextAsync(f, "ABCDEFGH"), f => f.Value == "ABCDE");
        await Enter("a password", await Field(doc, "secret"), f => doc.SetFieldTextAsync(f, "hush"), f => f.Value == "hush");
        await Enter("a check box", await Field(doc, "agree"), doc.PressFieldAsync, f => f.IsChecked);
        await Enter("a check box, off", await Field(doc, "agree"), doc.PressFieldAsync, f => !f.IsChecked, moreInk: false);
        await Enter("a check box, on again", await Field(doc, "agree"), doc.PressFieldAsync, f => f.IsChecked);
        await Enter("a radio button", await Field(doc, "size", nth: 0), doc.PressFieldAsync, f => f.IsChecked);
        await Enter("another radio button", await Field(doc, "size", nth: 2), doc.PressFieldAsync, f => f.IsChecked);
        p.Check("fill: only one radio button is on", !(await Field(doc, "size", nth: 0)).IsChecked && await Ink(doc, await Field(doc, "size", nth: 0)) == 0);
        p.Check("fill: and stays on", !await doc.PressFieldAsync(await Field(doc, "size", nth: 2)) && (await Field(doc, "size", nth: 2)).IsChecked);
        await Enter("a combo box", await Field(doc, "country"), f => doc.SetFieldSelectionAsync(f, [1]), f => f.Selected is [1]);
        await Enter("own text in a combo box", await Field(doc, "city"), f => doc.SetFieldTextAsync(f, "上海 Shanghai"), f => f.Value == "上海 Shanghai" && f.Selected.Count == 0);
        // List boxes have ink from the start and mark the choice with a dark bar.
        await Enter("a list box", await Field(doc, "colour"), f => doc.SetFieldSelectionAsync(f, [2]), f => f.Selected is [2]);
        await Enter("several choices", await Field(doc, "toppings"), f => doc.SetFieldSelectionAsync(f, [0, 2]), f => f.Selected is [0, 2]);
        p.Check("fill: other choices replace them", await doc.SetFieldSelectionAsync(await Field(doc, "toppings"), [1, 2]) && (await Field(doc, "toppings")).Selected is [1, 2], string.Join(',', (await Field(doc, "toppings")).Selected));
        await Enter("a field on a turned page", await Field(doc, "upper", 1), f => doc.SetFieldTextAsync(f, "sideways"), f => f.Value == "sideways");

        // The other widget is on a page that is not loaded, in a fresh instance.
        await Enter("a field in two places", await Field(doc, "shared"), f => doc.SetFieldTextAsync(f, "both"), f => f.Value == "both");
        p.Check("fill: the other place is announced", areas.Any(a => a.PageIndex == 1), string.Join(' ', areas));
        p.Check("fill: the other place is drawn", (await Field(doc, "shared", 1)).Value == "both" && await Ink(doc, await Field(doc, "shared", 1)) > 20, $"{await Ink(doc, await Field(doc, "shared", 1))}");
        p.Check("fill: a read-only field stays", !await doc.SetFieldTextAsync(await Field(doc, "fixed"), "x") && (await Field(doc, "fixed")).Value == "Set");
        await Picture(doc, 0, Path.Combine(workDir, "filled0.bmp"));
        await Picture(doc, 1, Path.Combine(workDir, "filled1.bmp"));

        await doc.SaveCopyAsync(copy, [new HighlightAnnotation(0, [new PdfRect(72, 40, 100, 14)], 0xFFD400)]);
        p.Check("save: nothing is left unsaved", !doc.HasUnsavedEntries);
        await doc.SaveCopyAsync(copy, []);
        p.Check("save: the original is untouched", File.ReadAllBytes(path).AsSpan().SequenceEqual(original));
        var saved = await PdfDocument.OpenAsync(copy);
        for (int page = 0; page < 2; page++)
        {
            var here = await doc.GetFormFieldsAsync(page);
            var there = await saved.GetFormFieldsAsync(page);
            foreach (var (mine, theirs) in here.Zip(there))
                p.Check($"save: {mine.Name} on page {page + 1} is in the copy", mine with { Options = [], Selected = [] } == theirs with { Options = [], Selected = [] }
                    && mine.Selected.SequenceEqual(theirs.Selected) && await Ink(doc, mine) == await Ink(saved, theirs), $"{mine}\n  {theirs}\n  ink {await Ink(doc, mine)} {await Ink(saved, theirs)}");
        }
        p.Check("save: a filled copy can be filled in further", await saved.SetFieldTextAsync(await Field(saved, "name"), "Someone else"));
        saved.Release();
        p.Check("save: more entries count again", await doc.PressFieldAsync(await Field(doc, "agree")) && doc.HasUnsavedEntries);
        await doc.SaveCopyAsync(copy, []);
        saved = await PdfDocument.OpenAsync(copy);
        p.Check("save: the second copy has them", !(await Field(saved, "agree")).IsChecked && (await Field(saved, "name")).Value == "张伟 Zhang Wei");
        saved.Release();
        doc.Release();

        // The field on page 2 first, with page 1 never loaded.
        doc = await PdfDocument.OpenAsync(path);
        await doc.SetFieldTextAsync(await Field(doc, "shared", 1), "unseen");
        p.Check("fill: a place never shown before is drawn too", (await Field(doc, "shared")).Value == "unseen" && await Ink(doc, await Field(doc, "shared")) > 20, $"{await Ink(doc, await Field(doc, "shared"))}");
        doc.Release();
        doc = await PdfDocument.OpenAsync(path);
        p.Check("fill: entries do not outlive the document", !doc.HasUnsavedEntries && (await Field(doc, "shared")).Value == "");
        doc.Release();

        foreach (var (variant, expected) in new[] { (FormVariant.Xfa, FormSupport.Xfa), (FormVariant.Signed, FormSupport.Signed), (FormVariant.Unsigned, FormSupport.Fillable), (FormVariant.Restricted, FormSupport.Restricted) })
        {
            string other = Path.Combine(workDir, $"form-{variant}.pdf");
            Fixtures.WriteBlankForm(other, variant);
            doc = await PdfDocument.OpenAsync(other);
            var support = await doc.GetFormSupportAsync();
            var first = (await doc.GetFormFieldsAsync(0))[0];
            bool taken = await doc.SetFieldTextAsync(first, "x");
            using var page = await doc.RenderAsync(new TileRequest(0, 1, 0, 0, 612, 792), RenderPriority.Visible);
            p.Check($"form ({variant}): {expected}, and readable", support == expected && taken == (expected == FormSupport.Fillable) && CountDark(page!) > 100, $"{support}, taken {taken}, {CountDark(page!)} dark");
            doc.Release();
        }
    }

    /// <summary>What was filled in is on the paper, and printing it neither saves nor changes anything.</summary>
    private static async Task PrintFilledForm(Checks p, string workDir, nint hdc)
    {
        string path = Path.Combine(workDir, "print-form.pdf"), output = Path.Combine(workDir, "printed-filled.pdf");
        Fixtures.WriteBlankForm(path);
        byte[] original = await File.ReadAllBytesAsync(path);
        File.Delete(output);
        var doc = await PdfDocument.OpenAsync(path);
        var sheet = new TileRequest(0, 1, 0, 0, 612, 792);
        int blank, filled;
        using (var page = await doc.RenderAsync(sheet, RenderPriority.Visible)) blank = CountDark(page!);
        await doc.SetFieldTextAsync(await Field(doc, "notes"), string.Join('\n', Enumerable.Repeat("WWWWWWWWWW", 5)));
        await doc.PressFieldAsync(await Field(doc, "agree"));
        using (var page = await doc.RenderAsync(sheet, RenderPriority.Visible)) filled = CountDark(page!);
        await doc.PrintAsync(new Printing.PrintJob(hdc, [0], "pdf-x filled form probe", Printing.PrintScaling.ActualSize, output));
        if (await Printed(output) is { } printed)
        {
            using var page = await printed.RenderAsync(new TileRequest(0, 1, 0, 0, (int)printed.PageSizes[0].Width, (int)printed.PageSizes[0].Height), RenderPriority.Visible);
            Bmp.Write(Path.Combine(workDir, "printed-filled.bmp"), page!);
            p.Check("print: what was filled in is on the paper", filled > blank + 500 && CountDark(page!) > (blank + filled) / 2, $"blank {blank}, filled in {filled}, printed {CountDark(page!)} dark px");
            printed.Release();
        }
        else p.Check("print: a filled-in form", false, "no readable file");
        p.Check("print: the entries are still unsaved and the file is as it was", doc.HasUnsavedEntries && original.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
        doc.Release();
    }

    /// <summary>Lists that do not begin with their first option, choices taken back, and a page that cannot be read.</summary>
    public static async Task OddForm(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "odd-form.pdf"), copy = Path.Combine(workDir, "odd-form-copy.pdf");
        Fixtures.WriteOddForm(path);
        AnchorTests.BreakPages(path, 1);
        var doc = await PdfDocument.OpenAsync(path);
        await Picture(doc, 0, Path.Combine(workDir, "odd0.bmp"));
        p.Check("odd form: where a list begins", (await Field(doc, "many")).TopOption == 3 && (await Field(doc, "several")) is { TopOption: 2, Selected: [3, 5] });
        bool failed = false;
        try { await doc.GetFormFieldsAsync(1); }
        catch (PdfLoadException) { failed = true; }
        p.Check("odd form: the damaged page says so", failed);
        p.Check("odd form: the pages around it can be filled in", await doc.SetFieldTextAsync(await Field(doc, "after", 2), "x") && await doc.SetFieldTextAsync(await Field(doc, "before"), "y"));

        p.Check("fill: an option is chosen", await doc.SetFieldSelectionAsync(await Field(doc, "many"), [4]) && (await Field(doc, "many")).Selected is [4]);
        await doc.SaveCopyAsync(copy, []);
        p.Check("fill: and taken back", await doc.SetFieldSelectionAsync(await Field(doc, "many"), []) && (await Field(doc, "many")).Selected is [] && doc.HasUnsavedEntries);
        p.Check("fill: so are several", await doc.SetFieldSelectionAsync(await Field(doc, "several"), []) && (await Field(doc, "several")).Selected is []);
        await doc.SaveCopyAsync(copy, []);
        var saved = await PdfDocument.OpenAsync(copy);
        p.Check("save: options taken back are not in the copy", (await Field(saved, "many")).Selected is [] && (await Field(saved, "several")).Selected is [] && (await Field(saved, "before")).Value == "y");
        saved.Release();
        doc.Release();
    }

    /// <summary>Many fields on many pages: reading them must not hold up the pages on screen.</summary>
    public static async Task LongForm(Checks p, string workDir)
    {
        string path = Path.Combine(workDir, "long-form.pdf");
        Fixtures.WriteLongForm(path, pages: 40, fields: 200);
        var doc = await PdfDocument.OpenAsync(path);
        await doc.RenderAsync(new TileRequest(0, 1, 0, 0, 10, 10), RenderPriority.Visible);
        var sw = Stopwatch.StartNew();
        var fields = await doc.GetFormFieldsAsync(0);
        var read = sw.Elapsed;
        sw.Restart();
        for (int i = 0; i < 20; i++)
            await doc.SetFieldTextAsync(fields[i], $"value {i}");
        var fill = sw.Elapsed / 20;
        sw.Restart();
        await doc.SetFieldTextAsync(fields.Single(f => f.Name == "everywhere"), "same");
        var everywhere = sw.Elapsed;
        Console.WriteLine($"    200 fields read in {read.TotalMilliseconds:F1} ms, one filled in {fill.TotalMilliseconds:F2} ms, one on 40 pages in {everywhere.TotalMilliseconds:F1} ms");
        p.Check("long form: fast enough", fields.Count == 200 && read.TotalMilliseconds < 250 && fill.TotalMilliseconds < 20 && everywhere.TotalMilliseconds < 1000);
        bool all = true;
        for (int i = 0; i < doc.PageCount; i++)
            all &= (await Field(doc, "everywhere", i)) is { Value: "same" } field && await Ink(doc, field) > 20;
        p.Check("long form: a field on every page is filled in on every page", all);
        doc.Release();
    }
}
