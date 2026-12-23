using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PdfX.Core;
using PdfX.Viewer.Accessibility;
using Windows.Foundation;

namespace PdfX.Viewer.Host;

// What a screen reader is told, asked for as one asks: through the client side of UI Automation, on a
// thread that is not the window's.
public sealed partial class HostWindow
{
    private const string NoText = "This page has no text to read aloud. It may be a scanned image.\r\n";

    [StructLayout(LayoutKind.Sequential)]
    private struct Pixel { public int X, Y; }
    [LibraryImport("user32.dll")] private static partial int ClientToScreen(nint window, ref Pixel point);

    private nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    /// <summary>Runs a screen reader's part away from the UI thread, which stays free to answer it.</summary>
    private Task<T> AsReaderAsync<T>(Func<UiaReader, IUIAutomationTextPattern2, IUIAutomationElement, T> read)
    {
        nint window = Handle;
        return Task.Run(() =>
        {
            var reader = new UiaReader(window);
            var document = reader.Find(reader.Window, UiaReader.DocumentType) ?? throw new InvalidOperationException("no document element");
            return read(reader, UiaReader.TextOf(document), document);
        });
    }

    private Task AsReaderAsync(Action<UiaReader, IUIAutomationTextPattern2, IUIAutomationElement> read) =>
        AsReaderAsync((r, t, d) => { read(r, t, d); return true; });

    private async Task AccessibilityChecksAsync(string path)
    {
        await Step("reader: units", CheckReaderUnitsAsync);
        await Step("reader: search", CheckReaderSearchAsync);
        await Step("reader: rectangles", CheckReaderRectanglesAsync);
        await Step("reader: selection", CheckReaderSelectionAsync);
        await Step("reader: figures", CheckReaderFigureAsync);
        await Step("reader: elements", CheckReaderElementsAsync);
        await Step("reader: page turns", CheckReaderPageTurnsAsync);
        await Step("reader: scanned pages", () => CheckReaderScannedAsync(path));
        await Step("reader: another document", () => CheckReaderReplacedAsync(path));
        await Step("reader: late references", () => CheckReaderLateReferencesAsync(path));
        await Step("reader: closed views", () => CheckReaderClosedAsync(path));
        await Step("reader: form fields", () => WithFormAsync(path, "blank-form.pdf", CheckReaderFormAsync));
        await Step("reader: long document", () => CheckReaderLongAsync(path));
    }

    /// <summary>All the text as the engine has it, page by page, with the line break that ends each page.</summary>
    private async Task<string[]> EngineTextAsync()
    {
        var doc = _viewport.Document!;
        var pages = new string[doc.PageCount];
        for (int p = 0; p < pages.Length; p++)
        {
            string text = (await doc.GetPageTextAsync(p)).Text;
            pages[p] = text.Trim().Length == 0 ? NoText : text.EndsWith('\n') ? text : text + "\r\n";
        }
        return pages;
    }

    private async Task CheckReaderUnitsAsync()
    {
        await ResetAsync(1);
        string[] pages = await EngineTextAsync();
        string whole = string.Concat(pages);
        var lines = (await _viewport.Document!.GetPageTextAsync(0)).Lines;
        await AsReaderAsync((reader, text, document) =>
        {
            var all = text.GetDocumentRange();
            Check(all.GetText(-1) == whole, $"the document reads as its {pages.Length} pages do");
            Check(all.GetText(20) == whole[..20] && all.GetText(0) is null or "", "no more text than was asked for");
            Check(document.GetCurrentName() is { Length: > 0 } && document.GetCurrentPropertyValue(30026) is "Page 1 of 6", $"it is called \"{document.GetCurrentName()}\", at \"{document.GetCurrentPropertyValue(30026)}\"");

            foreach (var (unit, name) in new[] { (UiaReader.Character, "character"), (UiaReader.Word, "word"), (UiaReader.Line, "line"), (UiaReader.Paragraph, "paragraph"), (UiaReader.Page, "page") })
            {
                var range = all.Clone();
                range.ExpandToEnclosingUnit(unit);
                var on = new List<string> { range.GetText(-1) ?? "" };
                while (range.Move(unit, 1) == 1) on.Add(range.GetText(-1) ?? "");
                var back = new List<string> { range.GetText(-1) ?? "" };
                while (range.Move(unit, -1) == -1) back.Add(range.GetText(-1) ?? "");
                back.Reverse();
                Check(string.Concat(on) == whole && on.SequenceEqual(back) && on.TrueForAll(s => s.Length > 0), $"{on.Count} times a {name} make up the text, there and back");

                // All at once, or an end at a time, is the same as step by step.
                int moved = range.Move(unit, on.Count + 5);
                bool same = moved == on.Count - 1 && range.GetText(-1) == on[^1];
                var ends = all.Clone();
                ends.MoveEndpointByRange(UiaReader.End, all, UiaReader.Start);
                int half = on.Count / 2;
                same &= ends.MoveEndpointByUnit(UiaReader.End, unit, half) == half && (ends.GetText(-1) ?? "") == string.Concat(on.Take(half));
                same &= ends.MoveEndpointByUnit(UiaReader.End, unit, 100_000) == on.Count - half && ends.Compare(all);
                same &= ends.MoveEndpointByUnit(UiaReader.Start, unit, 100_000) == on.Count && ends.CompareEndpoints(UiaReader.Start, all, UiaReader.End) == 0;
                same &= ends.MoveEndpointByUnit(UiaReader.Start, unit, -100_000) == -on.Count && ends.Compare(all);
                Check(same, $"many {name}s at once come to the same");

                if (unit == UiaReader.Line)
                    Check(on.Take(lines.Length).SequenceEqual(lines.Select((l, i) => i < lines.Length - 1 ? pages[0].Substring(l.Start, l.Length) : pages[0][l.Start..])), "the lines are those of the page");
                if (unit == UiaReader.Word)
                    Check(on.Take(6).SequenceEqual(["1 ", "Introduction\r\n", "As ", "shown ", "in ", "Fig. "]), $"words: {string.Join('|', on.Take(6)).Replace("\r\n", "⏎")}");
                if (unit == UiaReader.Character)
                    Check(!on.Contains("\r") && !on.Contains("\n") && on.Contains("\r\n") && on.Contains("图"), "a line break is one character");
                if (unit == UiaReader.Paragraph)
                    Check(on[0] == "1 Introduction\r\n" && on[1].StartsWith("As shown") && on[1].Contains("problem, see"), $"paragraphs: {string.Join('|', on.Take(3)).Replace("\r\n", "⏎")}");
            }

            var word = all.Clone();
            word.ExpandToEnclosingUnit(UiaReader.Word);
            word.Move(UiaReader.Word, 3);
            word.MoveEndpointByUnit(UiaReader.Start, UiaReader.Character, 2); // from within a word
            word.ExpandToEnclosingUnit(UiaReader.Word);
            Check(word.GetText(-1) == "shown ", $"the word around a place is \"{word.GetText(-1)}\"");
            word.ExpandToEnclosingUnit(UiaReader.Document);
            Check(word.Compare(all), "the document around it is all of it");
            Check(all.GetAttributeValue(40015) is true && all.GetAttributeValue(40005) is not string, "the text cannot be edited, and its font is not known");
        });
    }

    private async Task CheckReaderSearchAsync()
    {
        await ResetAsync(1);
        await AsReaderAsync((_, text, _) =>
        {
            var all = text.GetDocumentRange();
            Check(all.FindText("ACCURACY improves", false, true)?.GetText(-1) == "accuracy improves", "found without regard to case");
            Check(all.FindText("ACCURACY improves", false, false) is null, "not found with regard to it");
            Check(all.FindText("for the numbers and", false, false)?.GetText(-1) == "for the\r\nnumbers and", "found across the end of a line");
            var first = all.FindText("Accuracy", false, true);
            var last = all.FindText("accuracy", true, true);
            Check(first is not null && last is not null && first.CompareEndpoints(0, last, 0) < 0, "the last one lies behind the first");
            all.MoveEndpointByRange(UiaReader.End, first!, UiaReader.Start);
            Check(all.FindText("accuracy", false, true) is null, "nothing is found outside of the range searched");
        });
    }

    /// <summary>A rectangle on a page in pixels of the screen, by way of the window rather than of UI Automation.</summary>
    private Rect OnScreen(int page, PdfRect r)
    {
        var origin = new Pixel();
        ClientToScreen(Handle, ref origin);
        double scale = Content.XamlRoot.RasterizationScale;
        var v = _viewport.PageToViewport(page, r)!.Value;
        return new Rect(origin.X + v.X * scale, origin.Y + v.Y * scale, v.Width * scale, v.Height * scale);
    }

    private static bool Same(double[]? a, int at, Rect b, double tolerance = 2) => a?.Length >= at + 4
        && Near(a[at], b.X, tolerance) && Near(a[at + 1], b.Y, tolerance) && Near(a[at] + a[at + 2], b.Right, tolerance) && Near(a[at + 1] + a[at + 3], b.Bottom, tolerance);

    private async Task CheckReaderRectanglesAsync()
    {
        foreach (var spread in new[] { PageSpread.Single, PageSpread.TwoPage, PageSpread.Book })
            foreach (var rotation in Rotations)
            {
                await ResetAsync(0.5);
                _viewport.Spread = spread;
                _viewport.Rotation = rotation;
                _viewport.GoToPage(2, animate: false);
                await RestAsync();

                // Every line of every page, and whether all of it can be seen.
                var doc = _viewport.Document!;
                var expected = new List<(int Page, int Line, string Text, Rect Box, bool Seen)>();
                for (int p = 0; p < doc.PageCount; p++)
                {
                    var t = await doc.GetPageTextAsync(p);
                    // The text of page 3 runs down the sheet: one line to read, though the engine has one for each letter.
                    var whole = new TextLine(0, t.Text.Length, t.CharBounds.Aggregate(PdfRect.Union));
                    var lines = p == 3 ? [whole] : t.Lines;
                    for (int l = 0; l < lines.Length; l++)
                    {
                        var v = _viewport.PageToViewport(p, lines[l].Bounds)!.Value;
                        bool all = v.X >= 0 && v.Y >= 0 && v.Right <= ViewWidth && v.Bottom <= ViewHeight;
                        bool some = v.X < ViewWidth && v.Y < ViewHeight && v.Right > 0 && v.Bottom > 0;
                        if (all || !some) expected.Add((p, l, t.Text.Substring(lines[l].Start, lines[l].Length).TrimEnd(), OnScreen(p, lines[l].Bounds), all));
                    }
                }
                Check(expected.Any(e => e.Seen) && expected.Any(e => !e.Seen), $"{spread}/{rotation}: {expected.Count(e => e.Seen)} lines in view, {expected.Count(e => !e.Seen)} not");

                await AsReaderAsync((_, text, document) =>
                {
                    int wrong = 0, missed = 0, points = 0;
                    string detail = "";
                    foreach (var e in expected)
                    {
                        var range = text.GetDocumentRange();
                        range.ExpandToEnclosingUnit(UiaReader.Page);
                        range.Move(UiaReader.Page, e.Page);
                        range.MoveEndpointByRange(UiaReader.End, range, UiaReader.Start);
                        range.Move(UiaReader.Line, e.Line);
                        range.ExpandToEnclosingUnit(UiaReader.Line);
                        var boxes = range.GetBoundingRectangles();
                        bool ok = range.GetText(-1)!.TrimEnd() == e.Text && (e.Seen ? boxes?.Length == 4 && Same(boxes, 0, e.Box) : boxes is null or []);
                        if (!ok) { wrong++; detail = $" (page {e.Page} \"{e.Text}\" at {string.Join(' ', boxes ?? [])}, not {e.Box})"; }
                        if (!e.Seen) continue;
                        // Back from the middle of the first and last letter to the line.
                        foreach (int end in new[] { UiaReader.Start, UiaReader.End })
                        {
                            var letter = range.Clone();
                            if (end == UiaReader.Start) letter.ExpandToEnclosingUnit(UiaReader.Character);
                            else
                            {
                                letter = range.FindText(e.Text[^1..], true, false)!;
                            }
                            var box = letter.GetBoundingRectangles();
                            if (box is not { Length: 4 }) { missed++; detail += $" (page {e.Page} \"{e.Text}\": no box for its letter)"; continue; }
                            points++;
                            var at = text.RangeFromPoint(new UiaPixel((int)(box[0] + box[2] / 2), (int)(box[1] + box[3] / 2)));
                            at?.ExpandToEnclosingUnit(UiaReader.Line);
                            if (at is null || !at.Compare(range)) { missed++; detail += $" (page {e.Page} \"{e.Text}\" found as \"{at?.GetText(30)}\")"; }
                        }
                    }
                    Check(wrong == 0, $"{spread}/{rotation}: rectangles where the lines are, none for the others: {wrong} wrong{detail}");
                    Check(missed == 0 && points == 2 * expected.Count(e => e.Seen), $"{spread}/{rotation}: {points} points in them lead back to the lines, {missed} do not{detail}");

                    string seen = string.Concat(UiaReader.List(text.GetVisibleRanges()).Select(r => r.GetText(-1)));
                    int absent = expected.Count(e => e.Seen && !seen.Contains(e.Text));
                    Check(absent == 0 && !expected.Any(e => !e.Seen && e.Text.Length > 12 && seen.Contains(e.Text)), $"{spread}/{rotation}: the visible ranges have just the lines in view, {absent} missing");
                });
            }
    }

    private async Task CheckReaderSelectionAsync()
    {
        await ResetAsync(1);
        string[] pages = await EngineTextAsync();
        await AsReaderAsync((_, text, _) =>
        {
            var none = UiaReader.List(text.GetSelection()).Single();
            Check(none.CompareEndpoints(0, none, 1) == 0 && text.GetSupportedTextSelection() == 1, "nothing is selected to begin with");
            none.ExpandToEnclosingUnit(UiaReader.Line);
            Check(none.GetText(-1) == "1 Introduction\r\n", "reading begins at the top of the view");
        });

        _viewport.SelectAll();
        await AsReaderAsync((_, text, _) => Check(UiaReader.List(text.GetSelection()) is [var all] && all.Compare(text.GetDocumentRange()), "everything is selected"));

        foreach (var rotation in new[] { PageRotation.None, PageRotation.Quarter })
        {
            _viewport.ClearSelection();
            _viewport.Rotation = rotation;
            await RestAsync();
            string wanted = await AsReaderAsync((_, text, _) =>
            {
                var range = text.GetDocumentRange().FindText("the accuracy improves", false, false)!;
                range.Select();
                return range.GetText(-1)!;
            });
            Check(_viewport.GetSelectedText() == wanted, $"{rotation}: a screen reader's selection is the view's: \"{_viewport.GetSelectedText()}\"");
            await AsReaderAsync((_, text, _) =>
            {
                var one = UiaReader.List(text.GetSelection()).Single();
                Check(one.GetText(-1) == wanted, $"{rotation}: and the other way round");
                var caret = text.GetCaretRange(out _);
                Check(caret is not null && caret.CompareEndpoints(0, one, 1) == 0, "with the caret at its end");
            });
        }

        // From the last line of one page to the end of the next, which is where the page after it begins.
        await ResetAsync(1);
        await AsReaderAsync((_, text, _) =>
        {
            var range = text.GetDocumentRange();
            range.ExpandToEnclosingUnit(UiaReader.Page);
            range.MoveEndpointByUnit(UiaReader.End, UiaReader.Page, 1);
            range.MoveEndpointByUnit(UiaReader.Start, UiaReader.Page, 1);
            range.MoveEndpointByUnit(UiaReader.Start, UiaReader.Line, -1);
            range.Select();
            var one = UiaReader.List(text.GetSelection()).Single();
            Check(one.CompareEndpoints(0, range, 0) == 0
                && one.GetText(-1)!.TrimEnd() == range.GetText(-1)!.TrimEnd(), $"a selection over two pages stays as it was made: {one.GetText(30)}…");
        });
        await Settle(300);
        var spans = _viewport.GetSelection();
        Check(spans.Count == 2 && spans[1].PageIndex == 1 && spans[1].Text.Length == pages[1].TrimEnd('\r', '\n').Length, "and ends with the second page");

        // An empty selection is the place where the screen reader is.
        await AsReaderAsync((_, text, _) =>
        {
            var place = text.GetDocumentRange();
            place.ExpandToEnclosingUnit(UiaReader.Page);
            place.Move(UiaReader.Page, 4);
            place.MoveEndpointByRange(UiaReader.End, place, UiaReader.Start);
            place.Select();
            Check(UiaReader.List(text.GetSelection()) is [var now] && now.Compare(place), "the place set by a screen reader is kept");
        });
        await RestAsync();
        Check(!_viewport.HasSelection && _viewport.PageToViewport(4, new PdfRect(0, 0, 1, 1)) is { } corner && corner.Y < ViewHeight, "and is in view, with nothing selected");
        _viewport.GoToPage(0, animate: false);
        await RestAsync();
        await AsReaderAsync((_, text, _) =>
        {
            var now = UiaReader.List(text.GetSelection())[0];
            now.ExpandToEnclosingUnit(UiaReader.Line);
            Check(now.GetText(-1) == "1 Introduction\r\n", "until the reader goes elsewhere");
        });
    }

    /// <summary>Zoomed in on a figure, with no line of text in view.</summary>
    private async Task CheckReaderFigureAsync()
    {
        string page = (await EngineTextAsync())[2];
        void ToFigure() => _viewport.RestoreAnchor(new ViewAnchor(2, 200, 300, 5, ZoomMode.Custom));
        ToFigure();
        await Settle(300);
        await AsReaderAsync((_, text, _) =>
        {
            foreach (var (what, place) in new[] { ("visible range", UiaReader.List(text.GetVisibleRanges()).Single()), ("selection", UiaReader.List(text.GetSelection()).Single()), ("caret", text.GetCaretRange(out _)!) })
            {
                bool empty = place.CompareEndpoints(0, place, 1) == 0;
                place.ExpandToEnclosingUnit(UiaReader.Line);
                string line = place.GetText(-1)!.TrimEnd();
                place.ExpandToEnclosingUnit(UiaReader.Page);
                Check(empty && place.GetText(-1) == page && line == "Figure 2. Accuracy over time.", $"in a figure on page 3 the {what} is empty, at \"{line}\"");
            }
        });

        // A place of the reader's own on that page stays, since there is no text to prefer to it.
        var set = await AsReaderAsync((_, text, _) =>
        {
            var place = text.GetDocumentRange();
            place.ExpandToEnclosingUnit(UiaReader.Page);
            place.Move(UiaReader.Page, 2);
            place.MoveEndpointByRange(UiaReader.End, place, UiaReader.Start);
            place.Move(UiaReader.Word, 1);
            place.Select();
            return place;
        });
        await RestAsync();
        ToFigure();
        await Settle(300);
        await AsReaderAsync((_, text, _) => Check(UiaReader.List(text.GetSelection()).Single().Compare(set), "a place set on that page before is kept"));
    }

    private async Task CheckReaderElementsAsync()
    {
        await ResetAsync(1);
        await Settle(300);
        var rect = (await _viewport.Document!.GetPageTextAsync(0)).GetRangeRects(18, 20);
        _viewport.SetHighlights([
            new ViewportHighlight("a", 0, rect, Microsoft.UI.Colors.Yellow) { Text = "shown in\r\nFig. 2", Note = "Check this." },
            new ViewportHighlight("b", 5, [new PdfRect(72, 40, 100, 14)], Microsoft.UI.Colors.Yellow) { Text = "far away" }]);
        var linkBox = OnScreen(0, (await _viewport.Document!.GetLinksAsync(0)).First(l => l.Uri == "https://example.org/").Bounds);

        Uri? opened = null;
        void Opened(PdfViewport s, Uri u) => opened = u;
        _viewport.ExternalLinkRequested += Opened;
        await AsReaderAsync((reader, text, document) =>
        {
            var children = reader.Children(document);
            var links = children.Where(c => c.GetCurrentControlType() == UiaReader.LinkType).ToList();
            var names = links.Select(l => $"{l.GetCurrentName()} → {l.GetCurrentHelpText()}").ToList();
            Check(names.Contains("Example Org homepage → https://example.org/") && names.Contains("http://example.com/auto → http://example.com/auto") && names.Contains("Fig. 2 → Page 3"), $"links: {string.Join("; ", names)}");
            var ids = children.Select(c => string.Join('.', c.GetRuntimeId())).ToList();
            Check(ids.Distinct().Count() == ids.Count, "each element has an id of its own");
            var walker = reader.Automation.GetControlViewWalker();
            var backwards = new List<string>();
            for (var e = walker.GetLastChildElement(document); e is not null; e = walker.GetPreviousSiblingElement(e)) backwards.Add(string.Join('.', e.GetRuntimeId()));
            backwards.Reverse();
            Check(backwards.SequenceEqual(ids), "the way back through them is the same");

            var notes = children.Where(c => c.GetCurrentControlType() == UiaReader.TextType).ToList();
            Check(notes is [var note] && note.GetCurrentName() == "Highlight: shown in Fig. 2; note: Check this.", $"highlights: {string.Join("; ", notes.Select(n => n.GetCurrentName()))}");

            var org = links.First(l => l.GetCurrentHelpText() == "https://example.org/");
            var b = org.GetCurrentBoundingRectangle();
            Check(Same([b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top], 0, linkBox) && !org.GetCurrentIsOffscreen(), $"a link is where it is drawn: {b}, {linkBox}");
            var range = text.RangeFromChild(org)!;
            string? noted = text.RangeFromAnnotation(notes[0])?.GetText(-1);
            Check(noted?.Trim().StartsWith("shown in Fig. 2") == true, $"the text of the highlight is \"{noted}\"");
            Check(range.GetText(-1) == "Example Org homepage", $"its text is \"{range.GetText(-1)}\"");
            Check(range.GetEnclosingElement() is { } around && reader.Automation.CompareElements(around, org), "which lies in it");
            range.ExpandToEnclosingUnit(UiaReader.Line);
            Check(UiaReader.List(range.GetChildren()) is [var child] && reader.Automation.CompareElements(child, org), "its line has it as the only element");
            Check(reader.Automation.CompareElements(walker.GetParentElement(org)!, document), "the document is what it belongs to");

            UiaReader.Pattern<IUIAutomationInvokePattern>(org, 10000)!.Invoke();

            // Links further on are not in the tree, but the text leads to them.
            var second = text.GetDocumentRange();
            second.ExpandToEnclosingUnit(UiaReader.Page);
            second.Move(UiaReader.Page, 5);
            Check(!children.Any(c => c.GetCurrentName()!.Contains("far away")), "the tree only has what is near");
            Check(second.GetChildren() is not null, "the text of page 6 can be asked for its links");
        });
        await Task.Delay(100);
        _viewport.ExternalLinkRequested -= Opened;

        // What is at a point, asked as a client does and then as XAML does, for the first time on a page.
        await AsReaderAsync((reader, _, document) => CheckAt(reader, linkBox, "Example Org homepage", "the link"));
        var corner = default(Pixel);
        ClientToScreen(Handle, ref corner);
        var middle = new Windows.Foundation.Point(linkBox.X + linkBox.Width / 2 - corner.X, linkBox.Y + linkBox.Height / 2 - corner.Y);
        _viewport.ReaderDocument!.ForgetMarks();
        bool waited = _viewport.ReaderElementAt(middle) is Accessibility.UiaMark;
        for (var sw = Stopwatch.StartNew(); _viewport.ReaderElementAt(middle) is not Accessibility.UiaMark && sw.ElapsedMilliseconds < 5000; ) await Task.Delay(20);
        var there = _viewport.ReaderElementAt(middle) as Accessibility.UiaMark;
        var box = there is null ? default : await Task.Run(((Accessibility.IRawElementProviderFragment)there).GetBoundingRectangle);
        Check(!waited && Same([box.Left, box.Top, box.Width, box.Height], 0, linkBox), $"the link is found at its middle, once its page has been read for that: {box}");
        Check(opened?.AbsoluteUri == "https://example.org/", $"a link can be followed: {opened}");

        await AsReaderAsync((reader, _, document) =>
        {
            var figure = reader.Children(document).First(c => c.GetCurrentName() == "Fig. 2");
            UiaReader.Pattern<IUIAutomationInvokePattern>(figure, 10000)!.Invoke();
        });
        await RestAsync();
        await RestAsync();
        Check(_viewport.CurrentPage == 2, $"and so can one within the document, to page {_viewport.CurrentPage + 1}");

        _viewport.SetHighlights([]);
        await AsReaderAsync((reader, _, document) =>
            Check(reader.Children(document).All(c => c.GetCurrentControlType() == UiaReader.LinkType), "a removed highlight is gone"));

        // An element out of view can be brought into it.
        await ResetAsync(1);
        await AsReaderAsync((reader, _, document) =>
        {
            var far = reader.Children(document).Last();
            bool before = far.GetCurrentIsOffscreen();
            UiaReader.Pattern<IUIAutomationScrollItemPattern>(far, 10017)!.ScrollIntoView();
            Thread.Sleep(300);
            Check(before && !far.GetCurrentIsOffscreen(), $"\"{far.GetCurrentName()}\" comes into view when asked");
        });

        // The focus, which XAML takes to be on its own peer.
        _viewport.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        await AsReaderAsync((reader, _, document) =>
        {
            Check(document.GetCurrentHasKeyboardFocus(), "the document has the focus");
            var scroll = UiaReader.Pattern<IUIAutomationScrollPattern>(document, 10004)!;
            scroll.SetScrollPercent(-1, 100);
            Check(Near(scroll.GetCurrentVerticalScrollPercent(), 100, 0.1), $"it scrolls to {scroll.GetCurrentVerticalScrollPercent():0.#} %");
        });
        await RestAsync();
        Check(_viewport.CurrentPage == 5, "which is the last page");
    }

    /// <summary>Another process that writes down what is announced, as a screen reader hears it.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly Process _process;
        private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> Heard { get; } = new();
        public Task Listening => _listening.Task.WaitAsync(TimeSpan.FromSeconds(20));

        public Listener(nint window)
        {
            _process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--uia-listen", $"{window}"])
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true,
            })!;
            _process.OutputDataReceived += (_, e) => { if (e.Data == "listening") _listening.SetResult(); else if (e.Data is not null) Heard.Enqueue(e.Data); };
            _process.BeginOutputReadLine();
        }

        /// <param name="command">"document" has it come to that, as a screen reader does with the focus; until then it only
        /// knows the window. "focus" has it listen for that as well, "ask" has it look at what it is told of right away.</param>
        public async Task DoAsync(string command)
        {
            _process.StandardInput.WriteLine(command);
            for (var sw = Stopwatch.StartNew(); !Heard.Contains("done: " + command) && sw.ElapsedMilliseconds < 5000; ) await Task.Delay(20);
        }

        public void Dispose()
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(5000)) _process.Kill(); // it is this one's own
            _process.Dispose();
        }
    }

    private async Task CheckReaderPageTurnsAsync()
    {
        await ResetAsync(1);
        await Settle(400);
        using var listener = new Listener(Handle);
        await listener.Listening;
        async Task Expect(string what, Func<Task> act, params string[] expected)
        {
            listener.Heard.Clear();
            await act();
            await RestAsync();
            string[] Said() => [.. listener.Heard.Where(h => h != "elements" && !h.StartsWith("focus") && !h.StartsWith("done"))];
            for (var sw = Stopwatch.StartNew(); Said().Length < expected.Length && sw.ElapsedMilliseconds < 5000; ) await Task.Delay(20);
            await Task.Delay(700); // for what should not come
            var heard = Said();
            Check(heard.SequenceEqual(expected), $"{what}: heard \"{string.Join("\", \"", heard)}\", and {listener.Heard.Count(h => h == "elements")} times that the elements are others");
        }

        await Expect("scrolling within a page", async () => { for (int i = 0; i < 3; i++) { _viewport.ScrollByLines(1); await Task.Delay(30); } });
        await Expect("scrolling over three pages in steps", async () =>
        {
            while (_viewport.CurrentPage < 3) { _viewport.ScrollByLines(3); await Task.Delay(16); }
        }, "Page 4 of 6");
        await listener.DoAsync("document");
        await Expect("a jump", () => { _viewport.GoToPage(1); return Task.CompletedTask; }, "Page 2 of 6");
        await Expect("turning the page back and forth", () => { _viewport.NextPage(); _viewport.PreviousPage(); return Task.CompletedTask; });
        await Expect("two pages side by side", () => { _viewport.Spread = PageSpread.TwoPage; return Task.CompletedTask; }, "Pages 1 to 2 of 6");
        await Expect("the next two", () => { _viewport.NextPage(); return Task.CompletedTask; }, "Pages 3 to 4 of 6");
        _viewport.Spread = PageSpread.Single;
        await Task.Delay(700);
        await Expect("a presentation", async () => { _viewport.IsPresenting = true; _viewport.GoToPage(0); await Task.Delay(500); _viewport.NextPage(); }, "Page 1 of 6", "Page 2 of 6");
        _viewport.IsPresenting = false;
        await Task.Delay(700);
        await Expect("a view that follows the screen reader", () => AsReaderAsync((_, text, _) =>
        {
            var last = text.GetDocumentRange();
            last.MoveEndpointByRange(UiaReader.Start, last, UiaReader.End);
            last.Move(UiaReader.Page, -1);
            last.ScrollIntoView(true);
        }));
        Check(_viewport.CurrentPage == 5, "which has come to the last page");
        await Expect("the last page shown to it again", () => AsReaderAsync((_, text, _) => UiaReader.List(text.GetVisibleRanges())[0].ScrollIntoView(true)));
        await Expect("a page turned after that", () => { _viewport.GoToPage(4); return Task.CompletedTask; }, "Page 5 of 6");

        // In a tab behind another, where nothing can be scrolled: it only gets there when it is in front.
        listener.Heard.Clear();
        _viewport.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        _viewport.UpdateLayout();
        _viewport.GoToPage(1, animate: false);
        await Task.Delay(1500);
        Check(!listener.Heard.Any(h => h.StartsWith("Page")), $"a page turned in a tab that is behind: heard \"{string.Join("\", \"", listener.Heard)}\"");
        await Expect("the tab in front again", () => { _viewport.Visibility = Microsoft.UI.Xaml.Visibility.Visible; return Task.CompletedTask; }, "Page 2 of 6");
        await Expect("a page turned just before its tab goes behind", async () =>
        {
            _viewport.GoToPage(3, animate: false);
            for (var sw = Stopwatch.StartNew(); _viewport.DiagnosticsSummary().Contains(" moving=True ") && sw.ElapsedMilliseconds < 250; ) await Task.Delay(10);
            _viewport.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            _viewport.UpdateLayout();
            await Task.Delay(800);
        });
        var front = new Microsoft.UI.Xaml.Controls.Button();
        ((Microsoft.UI.Xaml.Controls.Grid)Content).Children.Add(front); // has the focus until then
        await Task.Delay(100);
        front.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        await Expect("and comes to the front again", async () =>
        {
            _viewport.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            _viewport.UpdateLayout();
            await Task.Delay(50);
            _viewport.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        }, "Page 4 of 6");
        ((Microsoft.UI.Xaml.Controls.Grid)Content).Children.Remove(front);
        await Expect("a selection dragged on", async () => { for (int i = 0; i < 5; i++) { _viewport.SelectAll(); await Task.Yield(); } }, "selection"); // well within the 100 ms that are told of at once
        _viewport.ClearSelection();

        var other = new Microsoft.UI.Xaml.Controls.Button { Content = "Other" };
        ((Microsoft.UI.Xaml.Controls.Grid)Content).Children.Add(other);
        await Task.Delay(200);
        other.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        await listener.DoAsync("focus");
        await Task.Delay(400);
        listener.Heard.Clear();
        _viewport.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        await HearFocusAsync(listener, "the focus", "Probe Fixture");
        ((Microsoft.UI.Xaml.Controls.Grid)Content).Children.Remove(other);
    }

    /// <summary>One thing, and nothing else, is to be announced as having the focus.</summary>
    private async Task HearFocusAsync(Listener listener, string what, string expected)
    {
        // WinUI first has its window say so, whichever control it is.
        string[] Heard() => [.. listener.Heard.Where(h => h.StartsWith("focus") && !h.EndsWith("InputSiteWindowClass"))];
        // It hears every program, so what comes from here can take a while.
        for (var sw = Stopwatch.StartNew(); !Heard().Contains("focus on " + expected) && sw.ElapsedMilliseconds < 5000; ) await Task.Delay(20);
        await Task.Delay(500); // for what should not come after it
        var heard = Heard();
        Check(heard.Length > 0 && heard.All(h => h == "focus on " + expected), $"{what}: heard \"{string.Join("\", \"", heard)}\"");
    }

    /// <summary>What Windows finds in the middle of a place on the screen.</summary>
    private void CheckAt(UiaReader reader, Rect place, string name, string what)
    {
        var middle = new UiaPixel((int)(place.X + place.Width / 2), (int)(place.Y + place.Height / 2));
        var at = reader.Automation.ElementFromPoint(middle);
        // Asking for the first time has the links of a page read.
        for (var sw = Stopwatch.StartNew(); at.GetCurrentName() != name && sw.ElapsedMilliseconds < 3000; Thread.Sleep(50)) at = reader.Automation.ElementFromPoint(middle);
        Check(at.GetCurrentName() == name, $"{what} is found at its place: {UiaReader.Describe(at)}");
    }

    /// <summary>The field being filled in is a control on the page. It has the focus then, not the document.</summary>
    private async Task CheckReaderFormAsync()
    {
        await Settle(300);
        _viewport.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        using var listener = new Listener(Handle);
        await listener.Listening;
        await listener.DoAsync("document");
        await listener.DoAsync("focus");
        async Task FocusAsync(string what, string expected, Func<Task> act)
        {
            await Task.Delay(400);
            listener.Heard.Clear();
            await act();
            await HearFocusAsync(listener, what, expected);
        }

        Check(await AsReaderAsync((reader, _, document) => reader.Automation.GetRawViewWalker().GetNextSiblingElement(document) is null), "without a field in use there is only the document");

        await FocusAsync("a field", "Full name", async () => Check(await ClickAsync("name"), "the field is being filled in"));

        var box = OnScreen(0, (await FieldAsync("name")).Bounds);
        await AsReaderAsync((reader, _, document) =>
        {
            const int Edit = 50004;
            Check(!document.GetCurrentHasKeyboardFocus(), "the document does not have the focus");
            var field = reader.Find(reader.Window, Edit);
            Check(field?.GetCurrentName() == "Full name", $"the field is in the tree: {(field is null ? "no" : UiaReader.Describe(field))}");
            CheckAt(reader, box, "Full name", "the field");
            if (field is null) return;

            // Every way through the tree has to come by the same elements.
            bool Same(IUIAutomationElement? a, IUIAutomationElement? b) => a is not null && b is not null && reader.Automation.CompareElements(a, b);
            var raw = reader.Automation.GetRawViewWalker();
            var pane = raw.GetParentElement(document)!;
            var layer = raw.GetNextSiblingElement(document);
            Check(layer is not null && Same(raw.GetFirstChildElement(pane), document) && Same(raw.GetLastChildElement(pane), layer), "the pane has the document and the field's layer");
            Check(layer is not null && raw.GetNextSiblingElement(layer) is null && Same(raw.GetPreviousSiblingElement(layer), document), "which know each other");
            Check(layer is not null && Same(raw.GetFirstChildElement(layer), field) && Same(raw.GetParentElement(field), layer), "and the field is in the layer");
            var controls = reader.Automation.GetControlViewWalker();
            Check(Same(controls.GetNextSiblingElement(document), field) && Same(controls.GetPreviousSiblingElement(field), document) && Same(controls.GetParentElement(field), controls.GetParentElement(document)),
                "among the controls it comes right after the document");
        });

        Check(await ClickAsync("agree"), "a check box is in use");
        box = OnScreen(0, (await FieldAsync("agree")).Bounds);
        await AsReaderAsync((reader, _, _) => CheckAt(reader, box, "agree", "the check box"));
        await ClickAsync("name");

        await FocusAsync("the next field", "notes", async () => { Press(Windows.System.VirtualKey.Tab); await OnFieldAsync("notes"); });
        await FocusAsync("back to reading", "blank-form.pdf", async () => { Press(Windows.System.VirtualKey.Escape); await UntilAsync(() => !_viewport.IsFillingIn); });
        Check(await AsReaderAsync((reader, _, document) => reader.Automation.GetRawViewWalker().GetNextSiblingElement(document) is null), "and the document is the only one again");
    }

    private async Task CheckReaderScannedAsync(string path)
    {
        await ShowAsync(BlankFile("scanned.pdf", 3));
        await ResetAsync(1);
        await AsReaderAsync((_, text, document) =>
        {
            var all = text.GetDocumentRange();
            Check(all.GetText(-1) == NoText + NoText + NoText, $"each page without text says so: \"{all.GetText(80)}…\"");
            Check(text.GetVisibleRanges() is { } v && UiaReader.List(v)[0].GetText(-1) == NoText, "also as what is in view");
            all.ExpandToEnclosingUnit(UiaReader.Line);
            Check(all.GetBoundingRectangles() is [_, _, > 100, > 100], "with the page as its place");
            all.Select();
            Check(UiaReader.List(text.GetSelection()) is [var none] && none.CompareEndpoints(0, none, 1) == 0, "there is nothing in it to select");
            var place = text.GetDocumentRange();
            place.MoveEndpointByRange(UiaReader.End, place, UiaReader.Start);
            place.Move(UiaReader.Word, 3);
            place.Select();
            Check(UiaReader.List(text.GetSelection()).Single().Compare(place), "but a place in it can be kept");
            place.MoveEndpointByRange(UiaReader.Start, text.GetDocumentRange(), UiaReader.End);
            place.Select();
            Check(UiaReader.List(text.GetSelection()).Single().Compare(place), "and so can the end of the document");
        });
        await ShowAsync(path);
    }

    /// <summary>The longest time that the window did not react, until this is disposed of.</summary>
    private sealed class Pulse : IDisposable
    {
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
        private readonly Stopwatch _beat = Stopwatch.StartNew();
        private double _longest;
        public double Longest => Math.Max(_longest, _beat.Elapsed.TotalMilliseconds);

        public Pulse(Microsoft.UI.Dispatching.DispatcherQueue queue)
        {
            _timer = queue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(5);
            _timer.Tick += (_, _) => { _longest = Longest; _beat.Restart(); };
            _timer.Start();
        }

        public void Dispose() => _timer.Stop();
    }

    private async Task CheckReaderReplacedAsync(string path)
    {
        await ResetAsync(1);
        using var listener = new Listener(Handle);
        await listener.Listening;
        await listener.DoAsync("document");
        await listener.DoAsync("ask");
        var old = await AsReaderAsync((_, text, _) => text.GetDocumentRange());
        using (var pulse = new Pulse(DispatcherQueue))
        {
            listener.Heard.Clear();
            await ReplaceAsync(BlankFile("replaced.pdf", 2));
            for (var sw = Stopwatch.StartNew(); listener.Heard.IsEmpty && sw.ElapsedMilliseconds < 5000; ) await Task.Delay(20);
            Check(listener.Heard.Contains("elements") && pulse.Longest < 1000, $"a reader is told of another document, which takes the window {pulse.Longest:0} ms at most");
        }
        await Task.Run(() =>
        {
            string outcome = "";
            try { outcome = "read \"" + old.GetText(20) + "\""; }
            catch (COMException e) { outcome = $"0x{e.HResult:X8}"; }
            Check(outcome is "0x80040201" or "0x80010108", $"text of the document before is no longer available: {outcome}");
        });
        await AsReaderAsync((_, text, _) => Check(text.GetDocumentRange().GetText(-1) == NoText + NoText, "the one after it is there"));
        await ShowAsync(path);
        await ResetAsync(1);
        await AsReaderAsync((_, text, _) => Check(text.GetDocumentRange().GetText(14) == "1 Introduction", "and the first one again"));
    }

    /// <summary>
    /// "Fig. 2" is no link of the file's, but recognised in its text. Where that takes long, a reader has been told
    /// of the page before, and has to be told again.
    /// </summary>
    private async Task CheckReaderLateReferencesAsync(string path)
    {
        await ShowAsync(BlankFile("before.pdf", 1)); // an open file is one object, and setting it again does nothing
        await ResetAsync(1);
        using var listener = new Listener(Handle);
        await listener.Listening;
        await listener.DoAsync("document");
        int Told() => listener.Heard.Count(h => h == "elements");

        // PDFium does one thing after the other. This is work for several seconds, or until it is called off.
        var other = await PdfDocument.OpenAsync(TextFile("busy.pdf", 3000, 40));
        using var enough = new CancellationTokenSource();
        var doc = await PdfDocument.OpenAsync(path);
        var busy = Enumerable.Range(0, 3000).Select(i => other.GetPageTextAsync(i, enough.Token)).ToArray();
        listener.Heard.Clear();
        _viewport.Document = doc;
        doc.Release();
        await Task.Delay(1200);
        int before = Told();
        bool waiting = !busy[^1].IsCompleted;
        enough.Cancel();
        await Task.WhenAll(busy.Select(b => b.ContinueWith(_ => { })));
        other.Release();
        for (var sw = Stopwatch.StartNew(); Told() == before && sw.ElapsedMilliseconds < 5000; ) await Task.Delay(20);
        Check(waiting && before > 0 && Told() > before, $"told {before} times of the document, and {Told() - before} times of what is recognised in it later");
        var names = await AsReaderAsync((reader, _, document) => reader.Children(document).Select(c => c.GetCurrentName() ?? "").ToArray());
        Check(names.Contains("Fig. 2"), $"which is there then: {string.Join(", ", names.Take(4))}");
    }

    /// <summary>
    /// A client may hold on to what it was given after the tab is closed. That must not keep the tab, which
    /// the wording leads to; and when the client lets go, all that was made for it must go.
    /// </summary>
    private async Task CheckReaderClosedAsync(string path)
    {
        const int views = 5;
        var made = new List<WeakReference>();
        var tabs = new List<WeakReference>();
        var held = new List<IUIAutomationTextRange>();
        for (int i = 0; i < views; i++) held.Add(await ReadAndCloseAsync(path, made, tabs));
        Check(await LeftAsync(tabs) == 0 && made.Any(m => m.IsAlive), $"{views} views read and closed, with a range of each still held: {tabs.Count(t => t.IsAlive)} tabs are kept by that");
        held.Clear();
        Check(await LeftAsync(made) == 0, $"with the ranges let go, what was made for the reader is still there for {made.Count(m => m.IsAlive)}");
    }

    private static async Task<int> LeftAsync(List<WeakReference> all)
    {
        for (int i = 0; i < 40 && all.Any(o => o.IsAlive); i++)
        {
            await Task.Delay(50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return all.Count(o => o.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private async Task<IUIAutomationTextRange> ReadAndCloseAsync(string path, List<WeakReference> made, List<WeakReference> tabs)
    {
        var doc = await PdfDocument.OpenAsync(path);
        var view = new PdfViewport { AccessibilityStrings = WordsOf(tabs), Document = doc };
        doc.Release();
        var root = (Microsoft.UI.Xaml.Controls.Grid)Content;
        _viewport.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        root.Children.Add(view);
        await Task.Delay(200);
        await RestAsync(view);
        var range = await AsReaderAsync((reader, text, document) =>
        {
            reader.Children(document);
            text.GetVisibleRanges();
            return text.GetDocumentRange();
        });
        made.Add(new WeakReference(view.ReaderDocument));
        Check(made[^1].IsAlive && await Task.Run(() => range.GetText(14)) == "1 Introduction", "read in a view of its own");
        root.Children.Remove(view);
        view.Close();
        view.AccessibilityStrings = new AccessibilityStrings(); // the view itself is not what this is about
        _viewport.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        return range;
    }

    /// <summary>Wording that leads to an object, as the application's leads to its tab.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static AccessibilityStrings WordsOf(List<WeakReference> tabs)
    {
        var tab = new StringBuilder("Page ");
        tabs.Add(new WeakReference(tab));
        return new AccessibilityStrings { PageName = page => $"{tab}{page + 1}" };
    }

    /// <summary>Pages of text lines, all of which look alike.</summary>
    /// <param name="linkTo">The first page then opens with a link to this one (from 1), and with a mention of the figure on it.</param>
    private string TextFile(string name, int pages, int lines, int linkTo = 0)
    {
        string file = Path.Combine(_outDir, name);
        using var stream = File.Create(file);
        var at = new long[pages * 2 + 4];
        void Add(int number, string body) { at[number] = stream.Position; stream.Write(Encoding.Latin1.GetBytes($"{number} 0 obj\n{body}\nendobj\n")); }
        stream.Write("%PDF-1.7\n"u8);
        Add(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Add(2, $"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(p => $"{4 + 2 * p} 0 R"))}] >>");
        Add(3, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (int p = 0; p < pages; p++)
        {
            var c = new StringBuilder("BT /F1 10 Tf 13 TL 72 740 Td\n");
            if (linkTo > 0 && p == 0) c.Append("(See the chapter on this, and Figure 1.) Tj T*\n");
            if (linkTo > 0 && p == linkTo - 1) c.Append("(Figure 1. What the first page speaks of.) Tj T*\n");
            for (int l = 0; l < lines; l++) c.Append($"(Page {p + 1}, line {l + 1} of the text that is here to be read aloud by somebody.) Tj T*\n");
            c.Append("ET");
            Add(4 + 2 * p, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + 2 * p} 0 R " +
                (linkTo > 0 && p == 0 ? $"/Annots [<< /Type /Annot /Subtype /Link /Rect [70 736 150 752] /Border [0 0 0] /Dest [{2 + 2 * linkTo} 0 R /XYZ 0 600 0] >>] >>" : ">>"));
            Add(5 + 2 * p, $"<< /Length {c.Length} >>\nstream\n{c}\nendstream");
        }
        long xref = stream.Position;
        stream.Write(Encoding.Latin1.GetBytes($"xref\n0 {at.Length}\n0000000000 65535 f \n" + string.Concat(at.Skip(1).Select(o => $"{o:0000000000} 00000 n \n"))
            + $"trailer\n<< /Size {at.Length} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF"));
        return file;
    }

    private async Task CheckReaderLongAsync(string path)
    {
        const int pages = 3000, lines = 45;
        await ShowAsync(TextFile("long-text.pdf", pages, lines));
        await ResetAsync(1);
        await Settle(400);

        using var pulse = new Pulse(DispatcherQueue);
        await AsReaderAsync((reader, text, document) =>
        {
            var clock = Stopwatch.StartNew();
            double Lap() { double ms = clock.Elapsed.TotalMilliseconds; clock.Restart(); return ms; }
            var range = text.GetDocumentRange();
            range.ExpandToEnclosingUnit(UiaReader.Line);
            string first = range.GetText(-1)!;
            double took = Lap();
            Check(first.StartsWith("Page 1, line 1 of") && took < 1000, $"{pages} pages: the first line after {took:0} ms");
            range.Move(UiaReader.Page, pages - 1);
            string last = range.GetText($"Page {pages}, line 1 of".Length)!;
            took = Lap();
            Check(last == $"Page {pages}, line 1 of" && took < 1000, $"the last page after {took:0} ms");
            range = text.GetDocumentRange();
            range.ExpandToEnclosingUnit(UiaReader.Line);
            bool right = true;
            for (int i = 1; i < 400; i++) right &= range.Move(UiaReader.Line, 1) == 1 && range.GetText(-1)!.StartsWith($"Page {i / lines + 1}, line {i % lines + 1} of");
            took = Lap() / 400;
            Check(right && took < 50, $"400 lines read one by one, {took:0.00} ms each");
            int count = reader.Children(document).Count;
            took = Lap();
            Check(count == 0 && took < 5000, $"the tree walked through in {took:0} ms");
            var found = text.GetDocumentRange().FindText($"Page {pages}, line {lines} of", false, false);
            Check(found is not null, $"text on the last page found in {Lap():0} ms");
            string all = text.GetDocumentRange().GetText(-1)!;
            Check(all.Split('\n').Length == pages * lines + 1, $"all {all.Length:N0} characters read in {Lap():0} ms");
        });
        Check(pulse.Longest < 500, $"meanwhile the window never took more than {pulse.Longest:0} ms to react");
        pulse.Dispose();

        // Text that has been read before is there even while the window is busy.
        using var held = new ManualResetEventSlim();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = AsReaderAsync((_, text, _) =>
        {
            var range = text.GetDocumentRange();
            range.ExpandToEnclosingUnit(UiaReader.Line);
            ready.SetResult();
            held.Wait();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) range.Move(UiaReader.Line, 1);
            string? s = range.GetText(-1);
            return (s, clock.Elapsed.TotalMilliseconds);
        });
        await ready.Task;
        held.Set();
        Thread.Sleep(600); // the UI thread, on purpose
        var (line, took) = await task;
        Check(line!.StartsWith("Page 3, line 11 of") && took < 500, $"100 lines on in {took:0} ms while the window hangs");
        await ShowAsync(path);
        await ResetAsync(1);
    }
}
