using PdfX.Workspace.SyncTex;

namespace PdfX.Workspace.Tests;

internal static class SyncTexTests
{
    private const string EditOutput = """
        This is SyncTeX command line utility, version 1.5
        SyncTeX result begin
        Output:C:/Users/me/My Papers/main.pdf
        Input:C:/Users/me/My Papers/./sections/intro.tex
        Line:42
        Column:-1
        Offset:0
        Context:
        SyncTeX result end
        """;

    private const string EditOutputRelative = "SyncTeX result begin\r\nOutput:main.pdf\r\nInput:./chapter 2.tex\r\nLine:7\r\nColumn:15\r\nOffset:0\r\nContext:\r\nSyncTeX result end\r\n";

    private const string ViewOutput = """
        This is SyncTeX command line utility, version 1.5
        SyncTeX result begin
        Output:C:/Users/me/My Papers/main.pdf
        Page:3
        x:133.768356
        y:134.764618
        h:133.768356
        v:137.753433
        W:343.711060
        H:9.962640
        before:
        offset:0
        middle:
        after:
        Output:C:/Users/me/My Papers/main.pdf
        Page:4
        x:72.000000
        y:90.500000
        h:72.000000
        v:100.000000
        W:200.000000
        H:12.000000
        before:
        offset:0
        middle:
        after:
        SyncTeX result end
        """;

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-3f;

    public static void Register()
    {
        T.Add("synctex: parse edit output", () =>
        {
            var r = SyncTexBridge.ParseEditOutput(EditOutput);
            T.Eq(1, r.Count);
            T.Eq(@"C:\Users\me\My Papers\sections\intro.tex", r[0].FilePath);
            T.Eq(42, r[0].Line);
            T.Eq(-1, r[0].Column);

            var rel = SyncTexBridge.ParseEditOutput(EditOutputRelative, @"D:\thesis");
            T.Eq(new SyncTexSource(@"D:\thesis\chapter 2.tex", 7, 15), rel[0]);

            T.Eq(0, SyncTexBridge.ParseEditOutput("").Count);
            T.Eq(0, SyncTexBridge.ParseEditOutput("SyncTeX result begin\nSyncTeX result end\n").Count);
            T.Eq(0, SyncTexBridge.ParseEditOutput("SyncTeX Warning: No tag for pdf\n").Count);
        });

        T.Add("synctex: parse view output", () =>
        {
            var r = SyncTexBridge.ParseViewOutput(ViewOutput);
            T.Eq(2, r.Count);
            T.Eq(2, r[0].PageIndex);
            T.True(Near(133.768356f, r[0].X) && Near(137.753433f - 9.962640f, r[0].Y), r[0].ToString());
            T.True(Near(343.71106f, r[0].Width) && Near(9.96264f, r[0].Height), r[0].ToString());
            T.Eq(new SyncTexTarget(3, 72, 88, 200, 12), r[1]);

            var pointOnly = SyncTexBridge.ParseViewOutput("SyncTeX result begin\nPage:1\nx:10.5\ny:20\nSyncTeX result end\n");
            T.Eq(new SyncTexTarget(0, 10.5f, 20, 0, 0), pointOnly[0]);
            T.Eq(0, SyncTexBridge.ParseViewOutput("garbage\nPage:abc\n").Count);
        });

        T.Add("synctex: editor template expansion", () =>
        {
            var src = new SyncTexSource(@"C:\My Docs\a b.tex", 12, -1);
            var vs = SyncTexBridge.ExpandEditorTemplate("code -g \"%f\":%l:%c", src);
            T.Eq("code", vs.FileName);
            T.Seq(["-g", @"C:\My Docs\a b.tex:12:1"], vs.Arguments);

            var sumatra = SyncTexBridge.ExpandEditorTemplate("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -n%l \"%f\"", src with { Column = 5 });
            T.Eq(@"C:\Program Files\Notepad++\notepad++.exe", sumatra.FileName);
            T.Seq(["-n12", @"C:\My Docs\a b.tex"], sumatra.Arguments);

            var misc = SyncTexBridge.ExpandEditorTemplate("  emacsclient   --no-wait +%l:%c %f 100%% \"say \"\"hi\"\"\"  ", src with { Column = 3 });
            T.Eq("emacsclient", misc.FileName);
            T.Seq(["--no-wait", "+12:3", @"C:\My Docs\a b.tex", "100%", "say \"hi\""], misc.Arguments);

            T.Seq(["a", "", "b"], SyncTexBridge.SplitCommandLine("a \"\" b"));
            bool threw = false;
            try { SyncTexBridge.ExpandEditorTemplate("   ", src); } catch (ArgumentException) { threw = true; }
            T.True(threw);
        });

        T.Add("synctex: launch editor guards", () =>
        {
            string dir = T.TempDir();
            T.Eq(null, SyncTexBridge.LaunchEditor("pdfx-no-such-editor-xyz %f", new SyncTexSource(Path.Combine(dir, "a.tex"), 1, 1)));

            string cmd = Path.Combine(dir, "my editor.cmd");
            File.WriteAllText(cmd, "@exit /b 0\r\n");
            string template = $"\"{cmd}\" \"%f\" %l";
            T.Eq(null, SyncTexBridge.LaunchEditor(template, new SyncTexSource(Path.Combine(dir, "a&calc.tex"), 1, 1)), "metachar refused for batch");
            using var p = SyncTexBridge.LaunchEditor(template, new SyncTexSource(Path.Combine(dir, "with space.tex"), 3, 1));
            T.True(p is not null, "plain path with spaces is launched");
            T.True(p!.WaitForExit(10_000) && p.ExitCode == 0);
        });

        T.Add("synctex: HasSyncTexFile and availability", () =>
        {
            string dir = T.TempDir();
            string pdf = Path.Combine(dir, "main.pdf");
            T.True(!SyncTexBridge.HasSyncTexFile(pdf));
            File.WriteAllText(Path.Combine(dir, "main.synctex.gz"), "");
            T.True(SyncTexBridge.HasSyncTexFile(pdf));
            string pdf2 = Path.Combine(dir, "other.pdf");
            File.WriteAllText(Path.Combine(dir, "other.synctex"), "");
            T.True(SyncTexBridge.HasSyncTexFile(pdf2));

            var bridge = new SyncTexBridge(Path.Combine(dir, "nope.exe"));
            _ = bridge.IsAvailable; // must not throw whether or not TeX is installed
        });

        T.Add("synctex: missing tool returns null", async () =>
        {
            var bridge = new SyncTexBridge();
            if (bridge.IsAvailable) return; // only meaningful when not installed
            T.Eq(null, await bridge.InverseAsync(@"C:\x\main.pdf", 0, 10, 10));
            T.Eq(null, await bridge.ForwardAsync(@"C:\x\main.pdf", @"C:\x\main.tex", 1, 0));
        });
    }
}
