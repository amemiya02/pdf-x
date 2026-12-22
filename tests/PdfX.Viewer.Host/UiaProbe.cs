using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PdfX.Viewer.Host;

/// <summary>
/// Reads the document shown by another process as a screen reader would:
/// <c>PdfX.Viewer.Host.exe --uia pid [--out dir]</c>. For the published application, whose Native AOT
/// build cannot be told from the others by anything but trying it. The document has to have five pages or
/// more. The window needs not be in front; no key or mouse button is pressed.
/// </summary>
internal static partial class UiaProbe
{
    public static int Run(string[] args)
    {
        int pid = int.Parse(args[Array.IndexOf(args, "--uia") + 1]);
        int at = Array.IndexOf(args, "--out");
        string dir = at >= 0 ? args[at + 1] : AppContext.BaseDirectory;
        Directory.CreateDirectory(dir);
        using var log = new StreamWriter(Path.Combine(dir, "uia.log"), false, Encoding.UTF8) { AutoFlush = true };
        var probe = new Probe(line => log.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {line}"));
        try { Task.Run(() => probe.Check(WindowOf(pid))).GetAwaiter().GetResult(); }
        catch (Exception e) { probe.Fail("stopped: " + e); }
        log.WriteLine($"RESULT {probe.Passed} passed, {probe.Failed} failed");
        return probe.Failed;
    }

    /// <summary>
    /// Prints what is announced from a window, until the input ends: <c>--uia-listen window</c>. Another
    /// process than the window's, since events do not take the same way within one.
    /// </summary>
    public static int Listen(string[] args)
    {
        var window = (nint)long.Parse(args[Array.IndexOf(args, "--uia-listen") + 1]);
        Console.OutputEncoding = Encoding.UTF8;
        Task.Run(() =>
        {
            var reader = new UiaReader(window);
            void Say(string what) { lock (reader) { Console.Out.WriteLine(what.ReplaceLineEndings(" ")); Console.Out.Flush(); } }
            var ear = new Ear(reader.Window.GetCurrentProcessId(), Say);
            ((IUIAutomation5)reader.Automation).AddNotificationEventHandler(reader.Window, 7 /* TreeScope_Subtree */, 0, ear);
            reader.Automation.AddAutomationEventHandler(20014, reader.Window, 7, 0, ear);
            reader.Automation.AddStructureChangedEventHandler(reader.Window, 7, 0, ear);
            Say("listening");
            IUIAutomationElement? held = null; // as long as it is, so is what stands for it in the other process
            while (Console.In.ReadLine() is { } command)
            {
                if (command == "document") held = reader.Find(reader.Window, UiaReader.DocumentType);
                if (command == "ask") ear.Walker = reader.Automation.GetRawViewWalker();
                // Only on request: these come from every program, and one that is slow to answer holds up the rest.
                if (command == "focus") reader.Automation.AddFocusChangedEventHandler(0, ear);
                Say("done: " + command);
            }
            GC.KeepAlive(held);
            reader.Automation.RemoveAllEventHandlers();
        }).GetAwaiter().GetResult();
        return 0;
    }

    private sealed class Ear(int process, Action<string> say) : IUIAutomationNotificationEventHandler, IUIAutomationEventHandler, IUIAutomationStructureChangedEventHandler, IUIAutomationFocusChangedEventHandler
    {
        /// <summary>If set, what is below an element is asked for as soon as it is said to be another.</summary>
        public IUIAutomationTreeWalker? Walker;

        public void HandleNotificationEvent(IUIAutomationElement sender, int kind, int processing, string? displayString, string? activityId) => say(displayString ?? "");
        public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) => say("selection");
        public void HandleStructureChangedEvent(IUIAutomationElement sender, int change, int[]? runtimeId)
        {
            try { Walker?.GetFirstChildElement(sender)?.GetCurrentName(); }
            catch (COMException) { } // gone again
            say("elements");
        }
        public void HandleFocusChangedEvent(IUIAutomationElement sender)
        {
            // Told of every program. NVDA passes over an element that says it does not have the focus, so that is said here.
            try
            {
                if (sender.GetCurrentProcessId() != process) return;
                say($"focus {(sender.GetCurrentHasKeyboardFocus() ? "on" : "not on")} {(sender.GetCurrentName() is { Length: > 0 } name ? name : sender.GetCurrentClassName())}");
            }
            catch (COMException) { }
        }
    }

    private sealed class Probe(Action<string> log)
    {
        public int Passed, Failed;
        public void Fail(string what) => Check(false, what);

        private void Check(bool ok, string what)
        {
            if (ok) Passed++; else Failed++;
            log((ok ? "PASS " : "FAIL ") + what);
        }

        public void Check(nint window)
        {
            var reader = new UiaReader(window);
            var clock = Stopwatch.StartNew();
            var document = reader.Find(reader.Window, UiaReader.DocumentType);
            Check(document is not null, $"the window has a document ({clock.ElapsedMilliseconds} ms)");
            if (document is null) return;
            log(UiaReader.Describe(document));

            var raw = reader.Automation.GetRawViewWalker();
            int levels = 0;
            var top = document;
            for (var e = document; e is not null; e = raw.GetParentElement(e)) { levels++; top = e; }
            Check(reader.Automation.CompareElements(top, reader.Automation.GetRootElement()), $"the way up from it ends at the desktop, {levels} levels");

            var children = reader.Children(document);
            foreach (var child in children) log("  " + UiaReader.Describe(child));

            var text = UiaReader.TextOf(document);
            var all = text.GetDocumentRange();
            log("begins: " + all.GetText(120));
            var visible = UiaReader.List(text.GetVisibleRanges());
            Check(visible.Count > 0 && visible[0].GetText(-1) is { Length: > 0 }, $"{visible.Count} visible ranges, the first \"{Short(visible[0].GetText(80))}\"");
            var b = document.GetCurrentBoundingRectangle();
            var boxes = visible[0].GetBoundingRectangles() ?? [];
            bool inside = boxes.Length > 0;
            for (int i = 0; i < boxes.Length; i += 4)
                inside &= boxes[i] >= b.Left - 1 && boxes[i + 1] >= b.Top - 1 && boxes[i] + boxes[i + 2] <= b.Right + 1 && boxes[i + 1] + boxes[i + 3] <= b.Bottom + 1;
            Check(inside, $"its {boxes.Length / 4} rectangles lie in the document's");

            foreach (var (unit, name) in new[] { (UiaReader.Character, "character"), (UiaReader.Word, "word"), (UiaReader.Line, "line"), (UiaReader.Paragraph, "paragraph"), (UiaReader.Page, "page") })
            {
                var range = all.Clone();
                range.ExpandToEnclosingUnit(unit);
                var read = new StringBuilder(range.GetText(-1));
                clock.Restart();
                int steps = 0;
                while (steps < 200 && range.Move(unit, 1) == 1) { read.Append(range.GetText(-1)); steps++; }
                double each = clock.Elapsed.TotalMilliseconds / Math.Max(1, steps);
                Check(read.Length > 0 && all.GetText(read.Length) == read.ToString(), $"{steps + 1} times one {name} is the text from the start, {each:0.0} ms a step");
            }

            // To the fifth page and back, as reading on would.
            var fifth = all.Clone();
            fifth.ExpandToEnclosingUnit(UiaReader.Page);
            Check(fifth.Move(UiaReader.Page, 4) == 4, "four pages on");
            fifth.ScrollIntoView(true);
            Thread.Sleep(400);
            string? line = Short(fifth.GetText(40));
            Check(UiaReader.List(text.GetVisibleRanges()).Any(r => Short(r.GetText(40)) == line), $"the fifth page is in view: \"{line}\"");

            var word = fifth.Clone();
            word.ExpandToEnclosingUnit(UiaReader.Word);
            word.Select();
            var selected = UiaReader.List(text.GetSelection()).Single();
            // On a page without text the first word is one of the sentence that says so. It is not on the page.
            bool scanned = (word.GetBoundingRectangles() is [_, _, > 200, > 200]);
            Check(scanned ? selected.CompareEndpoints(0, selected, 1) == 0 : selected.Compare(word), $"the selection is \"{Short(selected.GetText(-1))}\"");
            all.MoveEndpointByRange(UiaReader.End, all, UiaReader.Start);
            all.Select();
            Thread.Sleep(400);
            Check(UiaReader.List(text.GetSelection()) is [var none] && none.CompareEndpoints(0, none, 1) == 0, "nothing is selected any more");

            if (children.Find(c => c.GetCurrentControlType() == UiaReader.LinkType && c.GetCurrentHelpText() is { Length: > 0 } to && !to.Contains(':')) is not { } link) return;
            var heard = new System.Collections.Concurrent.ConcurrentQueue<string>();
            ((IUIAutomation5)reader.Automation).AddNotificationEventHandler(reader.Window, 7, 0, new Ear(reader.Window.GetCurrentProcessId(), heard.Enqueue));
            UiaReader.Pattern<IUIAutomationInvokePattern>(link, 10000)!.Invoke();
            Thread.Sleep(1500);
            Check(heard.Count == 1, $"following \"{link.GetCurrentName()}\" to \"{link.GetCurrentHelpText()}\" is announced once: \"{string.Join("\", \"", heard)}\"");
            reader.Automation.RemoveAllEventHandlers();
        }
    }

    private static string Short(string? s) => (s ?? "").Replace("\r\n", "⏎");

    private static nint WindowOf(int pid)
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int owner);
            if (owner != pid || !IsWindowVisible(window) || GetWindow(window, 4 /* GW_OWNER */) != 0) return true;
            found = window;
            return false;
        }, 0);
        return found != 0 ? found : throw new InvalidOperationException("no window of that process");
    }

    private delegate bool WindowVisitor(nint window, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visit, nint state);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, int which);
}
