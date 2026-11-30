using PdfX.Workspace.Commands;

namespace PdfX.Workspace.Tests;

internal static class FuzzyTests
{
    private static CommandDescriptor C(string id, string title, string category, string? shortcut, params string[] kw) =>
        new() { Id = id, Title = title, Category = category, Shortcut = shortcut, Keywords = kw };

    private static readonly CommandDescriptor[] Commands =
    [
        C("file.open", "Open File", "File", "Ctrl+O", "打开", "open"),
        C("tab.close", "Close Tab", "File", "Ctrl+W", "关闭标签"),
        C("view.fitPage", "Fit Page", "View", "Ctrl+0", "适合页面", "whole page"),
        C("view.fitWidth", "Fit Width", "View", "Ctrl+2", "适合宽度", "page width"),
        C("view.zoomIn", "Zoom In", "View", "Ctrl++", "放大", "magnify"),
        C("view.zoomOut", "Zoom Out", "View", "Ctrl+-", "缩小"),
        C("view.fullScreen", "Toggle Full Screen", "View", "F11", "全屏"),
        C("view.sidebar", "Toggle Sidebar", "View", "Ctrl+B", "侧栏", "panel"),
        C("view.ruler", "Toggle Reading Ruler", "View", "R", "标尺", "阅读标尺", "ruler", "line guide"),
        C("nav.goto", "Go to Page", "Navigate", "Ctrl+G", "跳转", "jump"),
        C("nav.back", "Go Back", "Navigate", "Alt+Left", "后退", "history"),
        C("search.find", "Find in Document", "Search", "Ctrl+F", "查找", "search"),
        C("notes.export", "Export Highlights to Markdown", "Notes", null, "导出", "markdown"),
        C("notes.highlight", "Highlight Selection", "Notes", "I", "高亮"),
        C("view.splitH", "Split Horizontally", "View", null, "左右分屏", "split"),
        C("view.splitV", "Split Vertically", "View", null, "上下分屏", "split"),
        C("tab.next", "Next Tab", "File", "Ctrl+Tab", "下一个标签"),
        C("synctex.inverse", "Inverse Search (SyncTeX)", "TeX", "Ctrl+DoubleClick", "反向搜索", "latex"),
        C("app.settings", "Settings", "App", "Ctrl+,", "设置", "preferences", "options"),
        C("links.hints", "Follow Link Hints", "Navigate", "F", "链接", "links"),
    ];

    private static IReadOnlyList<PaletteMatch<CommandDescriptor>> Rank(string q, int take = 50) =>
        PaletteRanker.Rank(q, Commands, c => c.Title, c => c.Keywords, take);

    private static List<int> Indices(string q, string candidate)
    {
        var list = new List<int>();
        T.True(FuzzyMatcher.TryMatch(q, candidate, out _, list), $"'{q}' should match '{candidate}'");
        return list;
    }

    private static int Score(string q, string candidate)
    {
        T.True(FuzzyMatcher.TryMatch(q, candidate, out int s, null), $"'{q}' should match '{candidate}'");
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

        T.Add("fuzzy: matched indices", () =>
        {
            T.Seq([0, 4], Indices("fw", "Fit Width"));
            T.Seq([0, 1, 2, 3], Indices("zoom", "Zoom In"));
            T.Seq([0, 1, 2, 7, 8, 9, 10], Indices("tog side", "Toggle Sidebar"));
            T.Seq([2, 3], Indices("标尺", "阅读标尺"));
            T.Seq([0, 2, 4], Indices("GTP", "GoToPage"));
            T.Seq([1, 2, 4], Indices("rut", "Fruit"));
            T.Seq([6, 7, 8, 9, 10, 11, 12], Indices("zoom in", "Hello Zoom In"));
        });

        T.Add("fuzzy: no match / edge cases", () =>
        {
            var list = new List<int> { 42 };
            T.True(!FuzzyMatcher.TryMatch("xyzzy", "Fit Width", out _, list));
            T.Eq(0, list.Count, "indices cleared on failure");
            T.True(!FuzzyMatcher.TryMatch("toolongquery", "short", out _, null));
            T.True(FuzzyMatcher.TryMatch("   ", "anything", out int s, list) && s == 0 && list.Count == 0);
            T.True(!FuzzyMatcher.TryMatch("tog zzz", "Toggle Sidebar", out _, null));
            T.True(FuzzyMatcher.TryMatch(new string('a', 300), new string('a', 300), out int big, null) && big >= FuzzyMatcher.TierExact - 1500);
        });

        T.Add("palette: realistic ranking", () =>
        {
            T.Eq("view.fitWidth", Rank("fw")[0].Item.Id);
            T.Seq([0, 4], Rank("fw")[0].TitleMatches);

            var side = Rank("tog side");
            T.Eq("view.sidebar", side[0].Item.Id);
            T.Eq(1, side.Count);

            var ruler = Rank("标尺");
            T.Eq("view.ruler", ruler[0].Item.Id);
            T.Eq("标尺", ruler[0].MatchedKeyword);
            T.Eq(0, ruler[0].TitleMatches.Count);

            T.Eq(0, Rank("qqqxj").Count);

            var zoom = Rank("zoom");
            T.Seq(["view.zoomIn", "view.zoomOut"], zoom.Take(2).Select(m => m.Item.Id));

            T.Eq("app.settings", Rank("settings")[0].Item.Id);
            T.Eq("app.settings", Rank("prefs")[0].Item.Id); // keyword subsequence
            T.Eq("synctex.inverse", Rank("synctex")[0].Item.Id);
            T.Eq("notes.export", Rank("md")[0].Item.Id);
            T.Eq("nav.goto", Rank("gtp")[0].Item.Id);
            T.Eq("view.ruler", Rank("ruler")[0].Item.Id);
        });

        T.Add("palette: title beats equal keyword, stable ties, take, empty", () =>
        {
            string[] items = ["Split", "Alpha", "Alpha", "Beta"];
            var r = PaletteRanker.Rank("alpha", items, s => s, _ => null, 10);
            T.Eq(2, r.Count);
            T.True(ReferenceEquals(items[1], r[0].Item) && ReferenceEquals(items[2], r[1].Item));

            var both = PaletteRanker.Rank("split", Commands, c => c.Title, c => c.Keywords, 10);
            T.Seq(["view.splitH", "view.splitV"], both.Select(m => m.Item.Id), "equal scores keep input order");

            var kwOnly = PaletteRanker.Rank<string>("x", ["a", "b"], s => s, s => s == "b" ? ["x"] : null, 5);
            FuzzyMatcher.TryMatch("x", "x", out int exactX, null);
            T.Eq("b", kwOnly[0].Item);
            T.Eq(exactX - PaletteRanker.KeywordPenalty, kwOnly[0].Score);
            T.Eq("x", kwOnly[0].MatchedKeyword);

            var empty = PaletteRanker.Rank("", Commands, c => c.Title, null, 3);
            T.Seq(["file.open", "tab.close", "view.fitPage"], empty.Select(m => m.Item.Id));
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
