using PdfX.Workspace.Launch;

namespace PdfX.Workspace.Tests;

internal static class LaunchTests
{
    private const string Base = @"D:\work";

    private static void SameAs(LaunchArguments expected, LaunchArguments actual, string ctx)
    {
        T.Seq(expected.Files, actual.Files, ctx + " files");
        T.Eq(expected.Page, actual.Page, ctx + " page");
        T.Eq(expected.ForwardSearch, actual.ForwardSearch, ctx + " forward");
        T.Eq(expected.NewWindow, actual.NewWindow, ctx + " newWindow");
    }

    public static void Register()
    {
        T.Add("launch: parse forms", () =>
        {
            var a = LaunchArguments.Parse(["paper.pdf", @"C:\abs\b c.pdf"], Base);
            T.Seq([@"D:\work\paper.pdf", @"C:\abs\b c.pdf"], a.Files);
            T.Eq(null, a.Page);
            T.Eq(false, a.NewWindow);

            T.Eq(5, LaunchArguments.Parse(["--page", "5", "a.pdf"], Base).Page);
            T.Eq(3, LaunchArguments.Parse(["a.pdf", "-p", "3"], Base).Page);
            T.Eq(9, LaunchArguments.Parse(["--page=9", "a.pdf"], Base).Page);
            T.Eq(null, LaunchArguments.Parse(["--page", "zero", "a.pdf"], Base).Page);

            var frag = LaunchArguments.Parse([@"..\x\a.pdf#page=7"], Base);
            T.Seq([@"D:\x\a.pdf"], frag.Files);
            T.Eq(7, frag.Page);

            var fw = LaunchArguments.Parse(["--synctex-forward", @"12:3:C:\tex\main.tex", "main.pdf"], Base);
            T.Eq(new ForwardSearchRequest(@"C:\tex\main.tex", 12, 3), fw.ForwardSearch);
            T.Seq([@"D:\work\main.pdf"], fw.Files);

            T.Eq(new ForwardSearchRequest(@"D:\work\ch 1.tex", 8, 0),
                LaunchArguments.Parse(["--synctex-forward=8:ch 1.tex", "m.pdf"], Base).ForwardSearch);

            var sumatra = LaunchArguments.Parse(["main.pdf", "-forward-search", "main.tex", "42"], Base);
            T.Eq(new ForwardSearchRequest(@"D:\work\main.tex", 42, 0), sumatra.ForwardSearch);
            T.Seq([@"D:\work\main.pdf"], sumatra.Files);

            var misc = LaunchArguments.Parse(["--new-window", "--bogus", "--", "-odd.pdf", "--page"], Base);
            T.True(misc.NewWindow);
            T.Seq(["--bogus"], misc.Unrecognized);
            T.Seq([@"D:\work\-odd.pdf", @"D:\work\--page"], misc.Files);

            T.Eq(0, LaunchArguments.Parse([], Base).Files.Count);
            T.Eq(null, LaunchArguments.Parse(["--synctex-forward", "nonsense"], Base).ForwardSearch);
        });

        T.Add("launch: round-trip", () =>
        {
            string[][] cases =
            [
                [],
                ["a.pdf"],
                ["--new-window", @"C:\with space\a.pdf", "b.pdf#page=4"],
                ["--synctex-forward", @"12:3:C:\tex dir\main.tex", "--page", "2", "main.pdf"],
                ["-forward-search", "main.tex", "42", "-p", "1", "--", "-dash.pdf"],
            ];
            foreach (var c in cases)
            {
                var first = LaunchArguments.Parse(c, Base);
                var second = LaunchArguments.Parse(first.ToArguments(), @"E:\elsewhere");
                SameAs(first, second, string.Join(' ', c));
            }
        });
    }
}
