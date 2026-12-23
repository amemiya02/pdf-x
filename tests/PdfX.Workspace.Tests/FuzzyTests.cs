using PdfX.Workspace.Commands;

namespace PdfX.Workspace.Tests;

internal static class FuzzyTests
{
    private static Command C(string id, string title, params string[] keywords) => new(id, title, "", () => { }) { Keywords = keywords };

    private static readonly Command[] Commands =
    [
        C("file.open", "Open File", "打开", "open"),
        C("tab.close", "Close Tab", "关闭标签"),
        C("view.fitPage", "Fit Page", "适合页面", "whole page"),
        C("view.fitWidth", "Fit Width", "适合宽度", "page width"),
        C("view.zoomIn", "Zoom In", "放大", "magnify"),
        C("view.zoomOut", "Zoom Out", "缩小"),
        C("view.fullScreen", "Toggle Full Screen", "全屏"),
        C("view.sidebar", "Toggle Sidebar", "侧栏", "panel"),
        C("view.ruler", "Toggle Reading Ruler", "标尺", "阅读标尺", "ruler", "line guide"),
        C("nav.goto", "Go to Page", "跳转", "jump"),
        C("nav.back", "Go Back", "后退", "history"),
        C("search.find", "Find in Document", "查找", "search"),
        C("notes.export", "Export Highlights to Markdown", "导出", "markdown"),
        C("notes.highlight", "Highlight Selection", "高亮"),
        C("view.splitH", "Split Horizontally", "左右分屏", "split"),
        C("view.splitV", "Split Vertically", "上下分屏", "split"),
        C("tab.next", "Next Tab", "下一个标签"),
        C("synctex.inverse", "Inverse Search (SyncTeX)", "反向搜索", "latex"),
        C("app.settings", "Settings", "设置", "preferences", "options"),
        C("links.hints", "Follow Link Hints", "链接", "links"),
    ];

    private static IReadOnlyList<Command> Rank(string q, int take = 50, int minimum = int.MinValue) =>
        PaletteRanker.Rank(q, Commands, c => c.Title, c => c.Keywords, take, minimum);

    private static int Score(string q, string candidate)
    {
        T.True(FuzzyMatcher.TryMatch(q, candidate, out int s), $"'{q}' should match '{candidate}'");
        return s;
    }

    public static void Register()
    {
        T.Add("fuzzy: tier order exact > prefix > boundary > substring > subsequence", () =>
        {
            int exact = Score("fit", "Fit"), prefix = Score("fit", "Fit Width"), boundary = Score("fit", "Best Fit"),
                hump = Score("bf", "Best Fit"), substring = Score("fit", "Outfit"), subseq = Score("fit", "Fruit");
            T.True(exact > prefix && prefix > boundary && boundary > substring && substring > subseq,
                $"{exact} {prefix} {boundary} {substring} {subseq}");
            T.True(hump > substring, "camel hump above substring");
            T.True(Score("ZOOM", "zoom in") == Score("zoom", "Zoom In"), "case-insensitive");
        });

        T.Add("fuzzy: bonuses and penalties", () =>
        {
            T.True(Score("fw", "Fit Width") > Score("fw", "Fit Page Width"), "shorter/fewer gaps wins");
            T.True(Score("zoom", "Zoom In") > Score("zoom", "Zoom Out"), "length penalty");
            T.True(Score("ab", "xab") > Score("ab", "xaxb"), "consecutive beats gap");
            T.True(Score("gtp", "GoToPage") > Score("gtp", "giant tape"), "camel humps");
        });

        T.Add("fuzzy: words of their own, together, and in Chinese", () =>
        {
            T.True(Score("tog side", "Toggle Sidebar") >= FuzzyMatcher.TierWordBoundary - 1500, "each word where it begins");
            T.True(Score("zoom in", "Zoom In") > Score("zoom in", "Zoom Page In"), "the name itself goes before its words one by one");
            T.True(Score("标尺", "阅读标尺") >= FuzzyMatcher.TierSubstring - 1500);
        });

        T.Add("fuzzy: no match / edge cases", () =>
        {
            T.True(!FuzzyMatcher.TryMatch("xyzzy", "Fit Width", out _));
            T.True(!FuzzyMatcher.TryMatch("toolongquery", "short", out _));
            T.True(FuzzyMatcher.TryMatch("   ", "anything", out int s) && s == 0);
            T.True(!FuzzyMatcher.TryMatch("tog zzz", "Toggle Sidebar", out _));
            T.True(FuzzyMatcher.TryMatch(new string('a', 300), new string('a', 300), out int big) && big >= FuzzyMatcher.TierExact - 1500);
        });

        T.Add("palette: realistic ranking", () =>
        {
            T.Eq("view.fitWidth", Rank("fw")[0].Id);

            var side = Rank("tog side");
            T.Eq("view.sidebar", side[0].Id);
            T.Eq(1, side.Count);

            var ruler = Rank("标尺");
            T.Eq("view.ruler", ruler[0].Id);

            T.Eq(0, Rank("qqqxj").Count);

            var zoom = Rank("zoom");
            T.Seq(["view.zoomIn", "view.zoomOut"], zoom.Take(2).Select(c => c.Id));

            T.Eq("app.settings", Rank("settings")[0].Id);
            T.Eq("app.settings", Rank("prefs")[0].Id); // keyword subsequence
            T.Eq("synctex.inverse", Rank("synctex")[0].Id);
            T.Eq("notes.export", Rank("md")[0].Id);
            T.Eq("nav.goto", Rank("gtp")[0].Id);
            T.Eq("view.ruler", Rank("ruler")[0].Id);
        });

        T.Add("palette: title beats equal keyword, stable ties, take, empty", () =>
        {
            string[] items = ["Split", "Alpha", "Alpha", "Beta"];
            var r = PaletteRanker.Rank("alpha", items, s => s, null, 10);
            T.Eq(2, r.Count);
            T.True(ReferenceEquals(items[1], r[0]) && ReferenceEquals(items[2], r[1]));

            var both = PaletteRanker.Rank("split", Commands, c => c.Title, c => c.Keywords, 10);
            T.Seq(["view.splitH", "view.splitV"], both.Select(c => c.Id), "equal scores keep input order");

            var kwOnly = PaletteRanker.Rank<string>("x", ["a", "b"], s => s, s => s == "b" ? ["x"] : [], 5);
            T.Seq(["b"], kwOnly);
            T.Eq(0, Rank("fw", minimum: FuzzyMatcher.TierSubstring + 100_000).Count, "a match weaker than asked for");
            T.Eq("notes.export", Rank("export", minimum: FuzzyMatcher.TierSubstring)[0].Id);

            var empty = PaletteRanker.Rank("", Commands, c => c.Title, null, 3);
            T.Seq(["file.open", "tab.close", "view.fitPage"], empty.Select(c => c.Id));
            T.Eq(5, PaletteRanker.Rank("e", Commands, c => c.Title, c => c.Keywords, 5).Count);
        });

        T.Add("palette query parsing", () =>
        {
            T.Eq(new PaletteQuery(PaletteQueryKind.Empty, "", 0), PaletteQuery.Parse("   "));
            T.Eq(new PaletteQuery(PaletteQueryKind.Empty, "", 0), PaletteQuery.Parse(null));
            T.Eq(new PaletteQuery(PaletteQueryKind.Page, "", 12), PaletteQuery.Parse("12"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Page, "", 12), PaletteQuery.Parse(" p12 "));
            T.Eq(new PaletteQuery(PaletteQueryKind.Page, "", 7), PaletteQuery.Parse("P 7"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Page, "", 12), PaletteQuery.Parse(":12"));
            T.Eq(new PaletteQuery(PaletteQueryKind.RelativePage, "", 5), PaletteQuery.Parse("+5"));
            T.Eq(new PaletteQuery(PaletteQueryKind.RelativePage, "", -3), PaletteQuery.Parse("-3"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Command, "fit", 0), PaletteQuery.Parse("> fit"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Command, "ruler", 0), PaletteQuery.Parse(":ruler"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Outline, "Introduction", 0), PaletteQuery.Parse("@Introduction"));
            T.Eq(new PaletteQuery(PaletteQueryKind.DocumentSearch, "attention heads", 0), PaletteQuery.Parse("#attention heads"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Mixed, "paper", 0), PaletteQuery.Parse("paper"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Mixed, "p", 0), PaletteQuery.Parse("p"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Mixed, "0", 0), PaletteQuery.Parse("0"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Mixed, "12abc", 0), PaletteQuery.Parse("12abc"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Mixed, "+", 0), PaletteQuery.Parse("+"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Mixed, "99999999999", 0), PaletteQuery.Parse("99999999999"));
            T.Eq(new PaletteQuery(PaletteQueryKind.Mixed, "页 12", 0), PaletteQuery.Parse("页 12"));
        });
    }
}
