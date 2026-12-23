using System.Runtime.CompilerServices;

namespace PdfX.Workspace.Tests;

/// <summary>Minimal test runner: each test is a named delegate; failures are collected and summarised.</summary>
internal static class T
{
    private static readonly List<(string Name, Func<Task> Body)> Tests = [];

    public static void Add(string name, Action body) => Tests.Add((name, () => { body(); return Task.CompletedTask; }));
    public static void Add(string name, Func<Task> body) => Tests.Add((name, body));

    public static void True(bool condition, string? message = null, [CallerArgumentExpression(nameof(condition))] string? expr = null)
    {
        if (!condition) throw new TestFailure(message ?? $"expected true: {expr}");
    }

    public static void Eq<TV>(TV expected, TV actual, string? context = null)
    {
        if (!EqualityComparer<TV>.Default.Equals(expected, actual))
            throw new TestFailure($"{context}{(context is null ? "" : ": ")}expected <{expected}> but got <{actual}>");
    }

    public static void Seq<TV>(IEnumerable<TV> expected, IEnumerable<TV> actual, string? context = null)
    {
        var e = expected.ToList();
        var a = actual.ToList();
        if (!e.SequenceEqual(a))
            throw new TestFailure($"{context}{(context is null ? "" : ": ")}expected [{string.Join(", ", e)}] but got [{string.Join(", ", a)}]");
    }

    /// <summary>One for each run: it is deleted at the end, possibly while another run is still at work.</summary>
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "pdfx-ws-tests", Environment.ProcessId.ToString());

    public static string TempDir()
    {
        string d = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Runs every test, or with <c>--shard 2/4</c> the second of every four: several processes then share the waiting.</summary>
    public static async Task<int> RunAllAsync(string[] args)
    {
        int pass = 0, fail = 0;
        var (shard, shards) = (1, 1);
        if (Array.IndexOf(args, "--shard") is >= 0 and var at && args[at + 1].Split('/') is [var i, var n]) (shard, shards) = (int.Parse(i), int.Parse(n));
        foreach (var (name, body) in Tests.Where((_, index) => index % shards == shard - 1))
        {
            try
            {
                await body();
                pass++;
            }
            catch (Exception ex)
            {
                fail++;
                Console.WriteLine($"FAIL {name}: {(ex is TestFailure ? ex.Message : ex.ToString())}");
            }
        }
        Console.WriteLine($"{pass} passed, {fail} failed, {pass + fail} total");
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return fail == 0 ? 0 : 1;
    }
}

internal sealed class TestFailure(string message) : Exception(message);

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        StoreTests.Register();
        NotesTests.Register();
        RevisionTests.Register();
        HistoryTests.Register();
        FuzzyTests.Register();
        CommandTests.Register();
        InterfaceTests.Register();
        VimTests.Register();
        SyncTexTests.Register();
        LaunchTests.Register();
        UpdateTests.Register();
        return await T.RunAllAsync(args);
    }
}
