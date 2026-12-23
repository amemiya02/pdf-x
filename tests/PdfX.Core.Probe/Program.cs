using System.Diagnostics;
using PdfX.Core;
using PdfX.Core.Probe;

// End-to-end probe of PdfX.Core: generates fixture PDFs, exercises every public member, prints
// PASS/FAIL per check and exits non-zero when anything fails.
// "--shard 2/4" runs the second of every four groups, so that several processes can share the work;
// "--only search" those with this in their name.
var (shard, shards) = (1, 1);
if (Array.IndexOf(args, "--shard") is >= 0 and var at && args[at + 1].Split('/') is [var i, var n]) (shard, shards) = (int.Parse(i), int.Parse(n));
var probe = new Checks(shard, shards, Array.IndexOf(args, "--only") is >= 0 and var name ? args[name + 1] : null);
string workDir = Path.Combine(AppContext.BaseDirectory, shard == 1 ? "probe-out" : $"probe-out-{shard}");
Directory.CreateDirectory(workDir);
string mainPdf = Path.Combine(workDir, "fixture.pdf");
string lockedPdf = Path.Combine(workDir, "locked.pdf");
Fixtures.WriteMain(mainPdf);
Fixtures.WriteEncrypted(lockedPdf);

if (Array.IndexOf(args, "--bench") is >= 0 and var bench)
{
    await Benchmarks.RunAsync(workDir, args.ElementAtOrDefault(bench + 1));
    return 0;
}

await probe.Run("open/basics", () => Tests.OpenAndShare(probe, mainPdf));
await probe.Run("outline", () => Tests.Outline(probe, mainPdf));
await probe.Run("text", () => Tests.TextLayer(probe, mainPdf));
await probe.Run("links", () => Tests.Links(probe, mainPdf));
await probe.Run("render", () => Tests.Render(probe, mainPdf, workDir));
string formPdf = Path.Combine(workDir, "form.pdf");
Fixtures.WriteForm(formPdf, needAppearances: false);
string bareFormPdf = Path.Combine(workDir, "form-bare.pdf");
Fixtures.WriteForm(bareFormPdf, needAppearances: true);
await probe.Run("form fields", () => Tests.FormFields(probe, formPdf, bareFormPdf));
await probe.Run("filled in, then out of reach", () => Tests.FilledInOutOfReach(probe, workDir));
await probe.Run("filling in forms", () => Tests.FillForm(probe, workDir));
await probe.Run("odd forms", () => Tests.OddForm(probe, workDir));
await probe.Run("long forms", () => Tests.LongForm(probe, workDir));
await probe.Run("rotation", () => Tests.Rotation(probe, mainPdf));
await probe.Run("identity and reload", () => Tests.IdentityAndReload(probe, workDir));
await probe.Run("finding passages again", () => Tests.Relocate(probe, workDir));
await probe.Run("finding passages again: damaged, foreign, long", () => AnchorTests.Run(probe, workDir));
await probe.Run("properties and labels", () => Tests.Properties(probe, workDir, mainPdf, lockedPdf));
await probe.Run("save a copy", () => Tests.SaveCopy(probe, workDir, mainPdf, lockedPdf));
await probe.Run("printing", () => Tests.Print(probe, workDir, mainPdf, formPdf));
await probe.Run("search", () => Tests.Search(probe, mainPdf));
await probe.Run("search in a damaged document", () => Tests.SearchDamaged(probe, workDir));
await probe.Run("a file out of reach", () => Tests.OutOfReach(probe, workDir));
await probe.Run("nothing in parts", () => Tests.NothingInParts(probe, mainPdf, formPdf, workDir));
await probe.Run("a file cut off", () => Tests.CutOff(probe, mainPdf, workDir));
await probe.Run("a slow expression", () => Tests.SlowExpression(probe, workDir));
await probe.Run("urgent work", () => Tests.UrgentFirst(probe, mainPdf));
await probe.Run("text of a whole document", () => Tests.DocumentText(probe, workDir));
await probe.Run("text without its line breaks", () => Tests.Normalizing(probe));
await probe.Run("smart jump", () => Tests.SmartJump(probe, mainPdf));
await probe.Run("stress", () => Tests.Stress(probe, mainPdf));
await probe.Run("password", () => Tests.Password(probe, lockedPdf));
string releasePdf = Path.Combine(workDir, "release.pdf");
File.Copy(mainPdf, releasePdf, overwrite: true);
await probe.Run("release", () => Tests.ReleaseClosesFile(probe, releasePdf));

// Optional: pass any PDF as the first argument to run the whole pipeline over a real document.
if (args.Length > 0 && File.Exists(args[0]))
    await probe.Run("real-world", () => Tests.RealWorld(probe, args[0], workDir));
else
    Console.WriteLine("SKIP real-world: pass a PDF path as the first argument to include it");

Console.WriteLine();
Console.WriteLine($"{probe.Passed} passed, {probe.Failed} failed");
foreach (var failure in probe.Failures)
    Console.WriteLine("  FAIL " + failure);
return probe.Failed == 0 ? 0 : 1;

internal sealed class Checks(int shard, int shards, string? only)
{
    private int _groups;
    public int Passed { get; private set; }
    public int Failed => Failures.Count;
    public List<string> Failures { get; } = [];

    public void Check(string name, bool ok, string? detail = null)
    {
        if (ok) Passed++;
        else Failures.Add(detail is null ? name : $"{name}: {detail}");
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(ok || detail is null ? "" : "  -- " + detail)}");
    }

    public async Task Run(string group, Func<Task> body)
    {
        if (_groups++ % shards != shard - 1 || only is not null && !group.Contains(only, StringComparison.OrdinalIgnoreCase)) return;
        Console.WriteLine($"--- {group}");
        var sw = Stopwatch.StartNew();
        try
        {
            await body();
        }
        catch (Exception ex)
        {
            Check($"{group} (unexpected exception)", false, ex.ToString());
        }
        Console.WriteLine($"    ({sw.ElapsedMilliseconds} ms)");
    }
}
