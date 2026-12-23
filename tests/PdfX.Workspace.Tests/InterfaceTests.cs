using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using PdfX.Workspace.Commands;

namespace PdfX.Workspace.Tests;

/// <summary>
/// Rules for the interface, checked in its source: the shell itself needs a window and cannot be loaded here. They keep out what
/// had crept in before: sizes and colours written down where they are used, texts and styles nothing uses any more, and names
/// that lead nowhere until someone opens that menu.
/// </summary>
internal static class InterfaceTests
{
    private static readonly string Root = FindRoot();
    private static readonly string Shell = Path.Combine(Root, "src", "PdfX");
    private static readonly string Tokens = File.ReadAllText(Path.Combine(Shell, "Themes", "Tokens.xaml"));

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PdfX.slnx"))) folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("The source is not around the tests.");
    }

    private static IEnumerable<(string Name, string Text)> Sources(string pattern) =>
        from path in Directory.EnumerateFiles(Shell, pattern, SearchOption.AllDirectories)
        let name = Path.GetRelativePath(Shell, path)
        where !name.StartsWith("bin", StringComparison.Ordinal) && !name.StartsWith("obj", StringComparison.Ordinal)
        select (name, File.ReadAllText(path));

    private static IEnumerable<string> Matches(string text, [StringSyntax(StringSyntaxAttribute.Regex)] string pattern) =>
        Regex.Matches(text, pattern).Select(m => m.Groups[^1].Value);

    private static void None(IEnumerable<string> wrong, string what)
    {
        var all = wrong.Distinct().ToList();
        T.True(all.Count == 0, $"{what}: {string.Join("; ", all)}");
    }

    public static void Register()
    {
        T.Add("interface: sizes, colours and corners have names", () =>
        {
            const string literal = """\b((?:FontSize|CornerRadius|FontFamily|LineHeight)="[^"{]+"|(?:Foreground|Background|BorderBrush|Fill|Stroke|Color)="#[^"]+")""";
            None(from file in Sources("*.xaml") where !file.Name.StartsWith("Themes", StringComparison.Ordinal)
                 from use in Matches(file.Text, literal) select $"{file.Name} {use}", "written down where it is used");
            None(from file in Sources("*.cs") from use in Matches(file.Text, @"(FontSize = [\d.]+|FontFamily = new|new CornerRadius\(\d)") select $"{file.Name} {use}",
                "written down where it is used");
        });

        T.Add("interface: every name for a style leads to one, and every one is used", () =>
        {
            var defined = Matches(Tokens, @"x:Key=""(\w+)""").Where(k => k is not ("Light" or "Default" or "HighContrast")).ToHashSet();
            string xaml = string.Concat(Sources("*.xaml").Select(f => f.Text)), code = string.Concat(Sources("*.cs").Select(f => f.Text));
            None(Matches(code, @"Resource\.Style\((?:[^()]*\? )?""(\w+)""").Concat(Matches(code, @"Resource\.Style\([^()]*\? ""\w+"" : ""(\w+)""")).Where(k => !defined.Contains(k)), "no such style");
            // Those of WinUI are known by its own names; ours are the ones a typo could be meant for.
            var ofWinUI = new Regex("Brush$|^AccentButtonStyle$|^DefaultTextBoxStyle$|^SystemColor|^TextFillColor|FontFamily$");
            None(Matches(xaml, @"\{(?:StaticResource|ThemeResource) (\w+)\}").Where(k => !defined.Contains(k) && !ofWinUI.IsMatch(k)
                && !Regex.IsMatch(xaml, $@"x:Key=""{k}""")), "no such resource");
            // Colours that replace WinUI's own by name are used by its controls.
            None(defined.Where(k => !Regex.IsMatch(xaml, $@"Resource {k}\}}") && !code.Contains($"\"{k}\"") && !OverridesWinUI(k)), "used by nothing");

            static bool OverridesWinUI(string key) => Regex.IsMatch(key, "^(SystemAccent|AccentFill|AccentText|TextFill|TextControl|ToggleButton|SystemControl|ContentDialog|MenuFlyout|TreeView|ListView|GridView)");
        });

        T.Add("interface: every text is shown somewhere", () =>
        {
            string strings = File.ReadAllText(Path.Combine(Shell, "Strings.cs"));
            string code = Regex.Replace(strings, @"""(?:[^""\\]|\\.)*""", "\"\""); // a text that reads like its own name does not use itself
            string rest = string.Concat(Sources("*.xaml").Concat(Sources("*.cs").Where(f => f.Name != "Strings.cs")).Select(f => f.Text));
            var names = Matches(strings, @"public static string (\w+)(?: =>|\()").ToList();
            T.True(names.Count > 100, "the texts were not found");
            None(names.Where(n => !Regex.IsMatch(rest, $@"\bStrings\.{n}\b") && Regex.Count(code, $@"\b{n}\b") < 2), "shown nowhere");
        });

        T.Add("interface: dialogs are shown in one place, which waits for the window", () =>
        {
            string code = string.Concat(Sources("*.cs").Select(f => f.Text));
            T.Eq(1, Regex.Count(code, @"\bdialog\.ShowAsync\(\)"));
            T.Eq(1, Regex.Count(code, @"\bnew ContentDialog\b|\bContentDialog NewDialog\("));
            int show = code.IndexOf("return await dialog.ShowAsync()", StringComparison.Ordinal), ready = code.LastIndexOf("await _ready.Task;", show, StringComparison.Ordinal);
            // Without its content the window has no XamlRoot, and WinUI refuses the dialog: a protected file did not ask for its password.
            T.True(ready > 0 && code.IndexOf("dialog.XamlRoot = Root.XamlRoot;", ready, show - ready, StringComparison.Ordinal) > 0, "a dialog does not wait");
        });

        T.Add("interface: every command that is referred to exists, once, with keys of its own", () =>
        {
            string table = Sources("MainWindow.Commands.cs").Single().Text;
            // As the table is written: a name, and the keys before the next name.
            var rows = Regex.Matches(table, @"(?:new|OfDocument|Layout|OfPaper|Theme|Split|Setting)\(""([a-z.]+)"",").ToList();
            T.True(rows.Count > 40, "the table was not found");
            var commands = rows.Select((row, i) =>
            {
                string text = table[row.Index..(i + 1 < rows.Count ? rows[i + 1].Index : table.IndexOf("Command OfDocument(", StringComparison.Ordinal))];
                string keys = Regex.Match(text, @"Keys = \[(.*?)\][,\s}]").Groups[1].Value;
                return new Command(row.Groups[1].Value, "", "", () => { }) { Keys = [.. Matches(keys, @"""((?:[^""\\]|\\.)+)""").Select(k => k.Replace(@"\\", @"\"))] };
            }).ToList();
            var set = new CommandSet(commands); // refuses two with the same name or keys, and keys that are none
            T.Eq("find", set.Find(Shortcut.Parse("Ctrl+F"))?.Id);
            T.Eq("split.columns", set.Find(Shortcut.Parse("Ctrl+\\"))?.Id);

            var known = commands.Select(c => c.Id).ToHashSet();
            var used = from file in Sources("*.cs")
                       from id in Matches(file.Text, @"[cC]ommands\[""([^""]+)""\]").Concat(Matches(file.Text, @"\bvalue\[""([^""]+)""\]"))
                           .Concat(Matches(file.Text, @"\bAdd\(items, ([^;]+)\);").SelectMany(ids => Matches(ids, @"""([^""]+)""")))
                           .Concat(Matches(file.Text, @"ReadOnlySpan<string>\)\[([^\]]+)\]").SelectMany(ids => Matches(ids, @"""([^""]+)""")))
                       select id;
            var list = used.ToList();
            T.True(list.Count > 20, "the uses were not found");
            None(list.Where(id => !known.Contains(id)), "no such command");
        });
    }
}
