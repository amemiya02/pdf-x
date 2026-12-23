using System.Text;
using PdfX.Workspace.Notes;
using PdfX.Workspace.Recent;
using PdfX.Workspace.Session;
using PdfX.Workspace.Settings;

namespace PdfX.Workspace.Tests;

internal static class StoreTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(30);

    public static void Register()
    {
        T.Add("settings: defaults", () =>
        {
            var s = new SettingsStore(T.TempDir()).Current;
            T.Eq(AppTheme.System, s.Theme);
            T.True(s.VimKeys && s.SidebarOpen && s.RestoreSession && s.HoverPreviews);
            T.True(!s.RulerEnabled);
            T.Eq(PaperTone.Original, s.PageAppearance);
            T.Eq(240.0, s.SidebarWidth);
            T.Eq("code -g \"%f\":%l:%c", s.EditorCommand);
            T.Eq(DefaultZoomMode.FitWidth, s.DefaultZoom);
            T.Eq(PrintSize.ShrinkToFit, s.PrintSize);
        });

        T.Add("settings: print size round-trips; undefined values and a passing sidebar panel are repaired", async () =>
        {
            string root = T.TempDir();
            var store = new SettingsStore(root, Fast);
            store.Update(s => { s.PrintSize = PrintSize.ActualSize; s.SidebarPanel = SidebarPanel.Search; });
            await store.FlushAsync();
            var r = new SettingsStore(root, Fast);
            T.Eq(PrintSize.ActualSize, r.Current.PrintSize);
            T.Eq(SidebarPanel.Thumbnails, r.Current.SidebarPanel);
            r.Update(s => s.PrintSize = (PrintSize)9);
            T.Eq(PrintSize.ShrinkToFit, r.Current.PrintSize);
        });

        T.Add("settings: those of 0.1.3 are carried over, and what is gone since is left out", async () =>
        {
            foreach (var (paper, follows, expected) in new[]
            {
                ("Original", true, PaperTone.Automatic), ("Original", false, PaperTone.Original), ("Sepia", true, PaperTone.Sepia), ("Night", true, PaperTone.Night),
            })
            {
                string root = T.TempDir();
                File.WriteAllText(Path.Combine(root, "settings.json"), $$"""
                    { "schemaVersion": 1, "theme": "Dark", "pageAppearance": "{{paper}}", "nightPaperFollowsDarkTheme": {{(follows ? "true" : "false")}},
                      "smoothScrolling": false, "reloadChangedFiles": false, "defaultZoom": "FitPage", "vimKeys": false }
                    """);
                var store = new SettingsStore(root, Fast);
                T.Eq(expected, store.Current.PageAppearance);
                T.Eq(DefaultZoomMode.FitPage, store.Current.DefaultZoom);
                T.True(store.Current.Theme == AppTheme.Dark && !store.Current.VimKeys);
                store.Update(s => s.RulerEnabled = true);
                await store.FlushAsync();
                string written = File.ReadAllText(store.FilePath);
                foreach (string gone in new[] { "nightPaper", "smoothScrolling", "reloadChangedFiles" }) T.True(!written.Contains(gone), gone);
                T.Eq(expected, new SettingsStore(root).Current.PageAppearance);
                store.Update(s => s.PageAppearance = PaperTone.Original);
                T.Eq(PaperTone.Original, store.Current.PageAppearance, "chosen by hand later");
            }
        });

        T.Add("session + recent: rotation round-trips, defaults to 0 and is normalised", async () =>
        {
            string root = T.TempDir();
            var session = new SessionStore(root, Fast);
            session.Save(new SessionState { Tabs = [new TabState { FilePath = "a.pdf", Rotation = 1, SplitFilePath = "a.pdf", SplitAnchor = new ViewAnchor { Rotation = 3 } }] });
            await session.FlushAsync();
            var tab = session.Load().Tabs[0];
            T.Eq(1, tab.Rotation);
            T.Eq(3, tab.SplitAnchor!.Rotation);
            File.WriteAllText(session.FilePath, """{"tabs":[{"filePath":"a.pdf"},{"filePath":"b.pdf","rotation":-1,"splitFilePath":"b.pdf","splitAnchor":{"rotation":6}}]}""");
            var tabs = session.Load().Tabs;
            T.Eq(0, tabs[0].Rotation);
            T.Eq(3, tabs[1].Rotation);
            T.Eq(2, tabs[1].SplitAnchor!.Rotation);

            var recent = new RecentFilesStore(root, Fast);
            recent.SetPosition(@"C:\a.pdf", new ReadingPosition { PageIndex = 1, Rotation = 2 });
            await recent.FlushAsync();
            T.True(new RecentFilesStore(root).TryGetPosition(@"C:\a.pdf", out var a) && a.Rotation == 2);
            File.WriteAllText(recent.FilePath, """{"positions":{"C:\\a.pdf":{"pageIndex":1},"C:\\b.pdf":{"pageIndex":1,"rotation":5}}}""");
            var loaded = new RecentFilesStore(root);
            T.True(loaded.TryGetPosition(@"C:\a.pdf", out a) && a.Rotation == 0);
            T.True(loaded.TryGetPosition(@"C:\b.pdf", out var b) && b.Rotation == 1);
        });

        T.Add("settings: round-trip, debounce, event", async () =>
        {
            string root = T.TempDir();
            var store = new SettingsStore(root, Fast);
            int events = 0;
            AppSettings? seenOld = null;
            store.Changed += (_, e) => { events++; seenOld = e.OldSettings; };
            var before = store.Current;
            store.Update(s => { s.Theme = AppTheme.Dark; s.PageAppearance = PaperTone.Sepia; s.SidebarPanel = SidebarPanel.Outline; });
            store.Update(s => { s.VimKeys = false; s.EditorCommand = "notepad++ -n%l \"%f\""; s.DefaultZoom = DefaultZoomMode.ActualSize; });
            T.Eq(2, events);
            T.True(before.Theme == AppTheme.System, "snapshot must not change");
            await store.FlushAsync();
            T.True(File.Exists(store.FilePath));
            T.Eq(0, Directory.GetFiles(root, "*.tmp").Length, "tmp files");
            var reloaded = new SettingsStore(root).Current;
            T.Eq(AppTheme.Dark, reloaded.Theme);
            T.Eq(PaperTone.Sepia, reloaded.PageAppearance);
            T.Eq(SidebarPanel.Outline, reloaded.SidebarPanel);
            T.Eq(false, reloaded.VimKeys);
            T.Eq(DefaultZoomMode.ActualSize, reloaded.DefaultZoom);
            T.Eq("notepad++ -n%l \"%f\"", reloaded.EditorCommand);
            T.True(File.ReadAllText(store.FilePath).Contains("\"theme\": \"Dark\""), "enums as strings, camelCase");
        });

        T.Add("settings: debounced write happens without flush", async () =>
        {
            string root = T.TempDir();
            var store = new SettingsStore(root, Fast);
            store.Update(s => s.RulerEnabled = true);
            for (int i = 0; i < 100 && !File.Exists(store.FilePath); i++) await Task.Delay(20);
            T.True(File.Exists(store.FilePath));
        });

        T.Add("settings: clamp", () =>
        {
            var store = new SettingsStore(T.TempDir(), Fast);
            store.Update(s => s.SidebarWidth = 50);
            T.Eq(180.0, store.Current.SidebarWidth);
            store.Update(s => s.SidebarWidth = 9999);
            T.Eq(480.0, store.Current.SidebarWidth);
            store.Update(s => s.SidebarWidth = double.NaN);
            T.Eq(240.0, store.Current.SidebarWidth);
            store.Update(s => s.EditorCommand = "  ");
            T.Eq(AppSettings.DefaultEditorCommand, store.Current.EditorCommand);
        });

        T.Add("settings: clamp on load", () =>
        {
            string root = T.TempDir();
            File.WriteAllText(Path.Combine(root, "settings.json"), """{ "schemaVersion": 1, "sidebarWidth": 10, "theme": "Light", }""");
            var s = new SettingsStore(root).Current;
            T.Eq(180.0, s.SidebarWidth);
            T.Eq(AppTheme.Light, s.Theme);
        });

        T.Add("settings: corrupt file -> defaults + .bak", () =>
        {
            string root = T.TempDir();
            string path = Path.Combine(root, "settings.json");
            File.WriteAllText(path, "{ \"theme\": \"Dark\", oops");
            var store = new SettingsStore(root);
            T.Eq(AppTheme.System, store.Current.Theme);
            T.True(File.Exists(path + ".bak"));
            T.True(!File.Exists(path));
        });

        // Encoding.UTF8 and Encoding.Unicode write a byte-order mark first, as some editors and Windows PowerShell do.
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
        {
            T.Add($"files saved with a byte-order mark are read like any other: {encoding.WebName}", async () =>
            {
                string root = T.TempDir();
                string Save(string name, string json)
                {
                    string path = Path.Combine(root, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, json, encoding);
                    return path;
                }

                string settings = Save("settings.json", """{ "schemaVersion": 1, "theme": "Dark", "editorCommand": "编辑 %f" }""");
                Save("session.json", """{ "schemaVersion": 1, "tabs": [ { "filePath": "C:\\论文.pdf", "pageIndex": 3 } ] }""");
                Save("recent.json", """{ "positions": { "C:\\a.pdf": { "pageIndex": 7 } } }""");
                Save("notes/d.json", """{ "schemaVersion": 1, "documentId": "d", "highlights": [ { "id": "1", "text": "中文" } ] }""");

                var store = new SettingsStore(root, Fast);
                T.Eq(AppTheme.Dark, store.Current.Theme);
                T.Eq("编辑 %f", store.Current.EditorCommand);
                T.Eq(@"C:\论文.pdf", new SessionStore(root).Load().Tabs.Single().FilePath);
                T.True(new RecentFilesStore(root).TryGetPosition(@"C:\a.pdf", out var position) && position.PageIndex == 7);
                T.Eq("中文", (await new NotesStore(root).LoadAsync("d", "d.pdf")).Highlights.Single().Text);
                T.Eq(0, Directory.GetFiles(root, "*.bak", SearchOption.AllDirectories).Length, "nothing was wrong with the files");

                store.Update(s => s.VimKeys = false);
                await store.FlushAsync();
                T.Eq((byte)'{', File.ReadAllBytes(settings)[0], "written without a mark");
                T.Eq(AppTheme.Dark, new SettingsStore(root).Current.Theme);

                // What is wrong behind the mark is still noticed, and kept as it was.
                Save("settings.json", "{ \"theme\": \"Dark\", oops");
                byte[] damaged = File.ReadAllBytes(settings);
                T.Eq(AppTheme.System, new SettingsStore(root).Current.Theme);
                T.Seq(damaged, File.ReadAllBytes(settings + ".bak"));
                Save("settings.json", """{ "schemaVersion": 99, "theme": "Dark" }""");
                T.Eq(AppTheme.System, new SettingsStore(root).Current.Theme);
                T.True(File.Exists(settings + ".v99.bak"));
                File.WriteAllBytes(settings, encoding.GetPreamble());
                T.Eq(AppTheme.System, new SettingsStore(root).Current.Theme);
            });
        }

        T.Add("settings: a value it does not know costs that setting, not all of them", async () =>
        {
            string root = T.TempDir();
            string path = Path.Combine(root, "settings.json");
            File.WriteAllText(path, """
                { "schemaVersion": 1, "theme": "Neon", "pageSpread": 77, "language": ["English"], "pageAppearance": "sepia",
                  "sidebarPanel": 1, "vimKeys": false, "editorCommand": "vim %f" }
                """);
            var store = new SettingsStore(root, Fast);
            var s = store.Current;
            T.Eq(AppTheme.System, s.Theme);
            T.Eq(PageSpreadMode.Single, s.PageSpread);
            T.Eq(AppLanguage.System, s.Language);
            T.Eq(PaperTone.Sepia, s.PageAppearance);
            T.Eq(SidebarPanel.Outline, s.SidebarPanel);
            T.Eq(false, s.VimKeys);
            T.Eq("vim %f", s.EditorCommand);
            T.True(!File.Exists(path + ".bak"), "nothing was wrong with the file");
            store.Update(x => x.Theme = AppTheme.Dark);
            await store.FlushAsync();
            T.Eq(AppTheme.Dark, new SettingsStore(root).Current.Theme);
        });

        T.Add("session: a value it does not know costs no tab", () =>
        {
            string root = T.TempDir();
            File.WriteAllText(Path.Combine(root, "session.json"), """
                { "schemaVersion": 1, "activeTabIndex": 1, "tabs": [
                  { "filePath": "C:\\a.pdf", "pageIndex": 3, "zoomMode": "FitHeart" }, { "filePath": "C:\\b.pdf", "zoomMode": "FitPage" } ] }
                """);
            var r = new SessionStore(root, Fast).Load();
            T.Eq(2, r.Tabs.Count);
            T.Eq(3, r.Tabs[0].PageIndex);
            T.Eq(ZoomMode.FitPage, r.Tabs[1].ZoomMode);
        });

        T.Add("settings: unknown enum value -> defaults; missing version = v1; version 0 -> defaults", () =>
        {
            string root = T.TempDir();
            File.WriteAllText(Path.Combine(root, "settings.json"), """{ "schemaVersion": 1, "theme": "Neon" }""");
            T.Eq(AppTheme.System, new SettingsStore(root).Current.Theme);
            File.WriteAllText(Path.Combine(root, "settings.json"), """{ "theme": "Dark" }""");
            T.Eq(AppTheme.Dark, new SettingsStore(root).Current.Theme);
            File.WriteAllText(Path.Combine(root, "settings.json"), """{ "schemaVersion": 0, "theme": "Dark" }""");
            T.Eq(AppTheme.System, new SettingsStore(root).Current.Theme);
            File.WriteAllText(Path.Combine(root, "settings.json"), "null");
            T.Eq(AppTheme.System, new SettingsStore(root).Current.Theme);
        });

        T.Add("settings: newer schema -> defaults, file preserved as .v99.bak", () =>
        {
            string root = T.TempDir();
            string path = Path.Combine(root, "settings.json");
            File.WriteAllText(path, """{ "schemaVersion": 99, "theme": "Dark" }""");
            T.Eq(AppTheme.System, new SettingsStore(root).Current.Theme);
            T.True(File.Exists(path + ".v99.bak"));
        });

        T.Add("session: round-trip", async () =>
        {
            string root = T.TempDir();
            var store = new SessionStore(root, Fast);
            T.Eq(0, store.Load().Tabs.Count);
            T.Eq(-1, store.Load().ActiveTabIndex);
            var state = new SessionState
            {
                Window = new WindowPlacement { X = -1900, Y = 20, Width = 1600, Height = 1000, IsMaximized = true },
                Tabs =
                [
                    new TabState { FilePath = @"C:\papers\a b.pdf", PageIndex = 4, X = 12.5f, Y = 300.25f, Zoom = 1.25, ZoomMode = ZoomMode.Custom },
                    new TabState
                    {
                        FilePath = @"C:\papers\c.pdf", ZoomMode = ZoomMode.FitPage,
                        SplitFilePath = @"C:\papers\c.pdf", SplitRatio = 0.3, SplitOrientation = SplitOrientation.Vertical,
                        SplitAnchor = new ViewAnchor { PageIndex = 20, Y = 77, Zoom = 2, ZoomMode = ZoomMode.Custom },
                    },
                ],
                ActiveTabIndex = 1,
            };
            store.Save(state);
            state.Tabs.Clear(); // caller mutation after Save must not leak
            await store.FlushAsync();
            var r = store.Load();
            T.Eq(2, r.Tabs.Count);
            T.Eq(1, r.ActiveTabIndex);
            T.True(r.Window.IsMaximized && r.Window.X == -1900 && r.Window.Width == 1600);
            T.Eq(@"C:\papers\a b.pdf", r.Tabs[0].FilePath);
            T.Eq(300.25f, r.Tabs[0].Y);
            T.Eq(ZoomMode.Custom, r.Tabs[0].ZoomMode);
            T.Eq(null, r.Tabs[0].SplitFilePath);
            T.Eq(SplitOrientation.Vertical, r.Tabs[1].SplitOrientation);
            T.Eq(0.3, r.Tabs[1].SplitRatio);
            T.Eq(20, r.Tabs[1].SplitAnchor!.PageIndex);
            T.Eq(0, Directory.GetFiles(root, "*.tmp").Length);
        });

        T.Add("session: corrupt -> empty", () =>
        {
            string root = T.TempDir();
            File.WriteAllText(Path.Combine(root, "session.json"), "\0\0garbage");
            T.Eq(0, new SessionStore(root).Load().Tabs.Count);
            T.True(File.Exists(Path.Combine(root, "session.json.bak")));
        });

        T.Add("session: normalise bad values", () =>
        {
            string root = T.TempDir();
            File.WriteAllText(Path.Combine(root, "session.json"),
                """{"schemaVersion":1,"tabs":[{"filePath":"a.pdf","zoom":-3,"splitRatio":5},{"filePath":""}],"activeTabIndex":7}""");
            var s = new SessionStore(root).Load();
            T.Eq(1, s.Tabs.Count);
            T.Eq(0, s.ActiveTabIndex);
            T.Eq(1.0, s.Tabs[0].Zoom);
            T.Eq(0.9, s.Tabs[0].SplitRatio);
        });

        T.Add("recent: order, dedupe, cap, positions, persistence", async () =>
        {
            string root = T.TempDir();
            var store = new RecentFilesStore(root, Fast);
            int changes = 0;
            store.Changed += (_, _) => changes++;
            for (int i = 0; i < 35; i++)
                store.Touch(Path.Combine(root, $"doc{i}.pdf"), $"Doc {i}", 10 + i);
            T.Eq(RecentFilesStore.MaxItems, store.Items.Count);
            T.Eq(Path.Combine(root, "doc34.pdf"), store.Items[0].FilePath);
            T.Eq(Path.Combine(root, "doc5.pdf"), store.Items[^1].FilePath);

            store.Touch(Path.Combine(root, "DOC10.pdf")); // case-insensitive re-touch keeps metadata
            T.Eq(RecentFilesStore.MaxItems, store.Items.Count);
            T.Eq("Doc 10", store.Items[0].Title);
            T.Eq(20, store.Items[0].PageCount);

            store.SetPosition(Path.Combine(root, "doc10.pdf"), new ReadingPosition { PageIndex = 7, X = 1, Y = 2, Zoom = 1.5, ZoomMode = ZoomMode.Custom });
            store.SetPosition(Path.Combine(root, "gone.pdf"), new ReadingPosition { PageIndex = 3 });
            T.True(store.TryGetPosition(Path.Combine(root, "doc10.pdf"), out var pos));
            T.Eq(7, pos.PageIndex);
            T.Eq(7, store.Items[0].LastPageIndex);
            T.True(!store.TryGetPosition(Path.Combine(root, "never.pdf"), out _));

            T.True(store.Remove(Path.Combine(root, "doc34.pdf")));
            T.True(!store.Remove(Path.Combine(root, "doc34.pdf")));
            T.Eq(29, store.Items.Count);
            T.Eq(36 + 1, changes);
            await store.FlushAsync();

            var reloaded = new RecentFilesStore(root);
            T.Seq(store.Items.Select(i => i.FilePath), reloaded.Items.Select(i => i.FilePath), "order after reload");
            T.True(reloaded.TryGetPosition(Path.Combine(root, "gone.pdf"), out var p2) && p2.PageIndex == 3);
            T.True(reloaded.TryGetPosition(Path.Combine(root, "doc10.pdf"), out var p3) && p3.ZoomMode == ZoomMode.Custom && p3.Zoom == 1.5);

            reloaded.Clear();
            T.Eq(0, reloaded.Items.Count);
            T.True(!reloaded.TryGetPosition(Path.Combine(root, "gone.pdf"), out _));
        });

        T.Add("recent: prune missing", async () =>
        {
            string root = T.TempDir();
            string exists = Path.Combine(root, "real.pdf");
            File.WriteAllText(exists, "%PDF-1.7");
            var store = new RecentFilesStore(root, Fast);
            store.Touch(Path.Combine(root, "missing1.pdf"));
            store.Touch(exists);
            store.Touch(Path.Combine(root, "missing2.pdf"));
            await store.FlushAsync();
            var reloaded = new RecentFilesStore(root, Fast);
            T.Eq(3, reloaded.Items.Count, "constructor must not stat files");
            T.Eq(2, await reloaded.PruneMissingAsync());
            T.Eq(1, reloaded.Items.Count);
            T.Eq(exists, reloaded.Items[0].FilePath);
        });
    }
}
