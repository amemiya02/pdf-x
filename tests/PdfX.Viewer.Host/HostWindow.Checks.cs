using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfX.Core;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace PdfX.Viewer.Host;

// Checks in numbers, against the six pages of the core probe's fixture.pdf. Every line reads PASS or FAIL.
public sealed partial class HostWindow
{
    private static readonly PageRotation[] Rotations = [PageRotation.None, PageRotation.Quarter, PageRotation.Half, PageRotation.ThreeQuarter];

    // Filled boxes of the fixture in page points: a grey figure, a black box on the /Rotate 90 page and
    // one on the page with a crop box.
    private static readonly (int Page, PdfRect Box)[] Boxes =
    [
        (2, new PdfRect(72, 192, 468, 300)),
        (3, new PdfRect(700, 300, 50, 100)),
        (4, new PdfRect(49.5f, 300.95f, 100, 100)),
    ];

    private int _passed, _failed;

    private void Check(bool ok, string what)
    {
        if (ok) _passed++; else _failed++;
        Log((ok ? "PASS " : "FAIL ") + what);
    }

    private static bool Near(double a, double b, double tolerance = 1) => Math.Abs(a - b) <= tolerance;

    private static bool SamePlace(ViewAnchor a, ViewAnchor b, double tolerance = 0.5)
        => a.PageIndex == b.PageIndex && Near(a.X, b.X, tolerance) && Near(a.Y, b.Y, tolerance) && Near(a.Zoom, b.Zoom, 1e-3) && a.Mode == b.Mode;

    private double ViewWidth => _viewport.ActualWidth;
    private double ViewHeight => _viewport.ActualHeight;
    private Point Middle => new(ViewWidth / 2, ViewHeight / 2);

    private Rect PageOnScreen(int page, PdfViewport? view = null)
    {
        view ??= _viewport;
        var size = view.Document!.PageSizes[page];
        return view.PageToViewport(page, new PdfRect(0, 0, size.Width, size.Height))!.Value;
    }

    private bool InView(Rect r) => r.Right > 0.5 && r.Bottom > 0.5 && r.X < ViewWidth - 0.5 && r.Y < ViewHeight - 0.5;

    private async Task FeatureChecksAsync(string path)
    {
        await Step("layout", () => { CheckLayout(); return Task.CompletedTask; });
        await AccessibilityChecksAsync(path);
        await Step("wheel steps", () => { CheckWheelSteps(); return Task.CompletedTask; });
        await Step("rotation: pixels", CheckRotationPixelsAsync);
        await Step("rotation: place", CheckRotationPlaceAsync);
        await Step("rotation: navigation", CheckRotationNavigationAsync);
        await Step("rotation: overlays", CheckRotationOverlaysAsync);
        await Step("rotation: thumbnail", CheckThumbnailAsync);
        await Step("horizontal scrolling", CheckHorizontalAsync);
        await Step("panning", CheckPanAsync);
        await Step("smooth scrolling", CheckSmoothScrollingAsync);
        await Step("presentation", CheckPresentationAsync);
        await Step("presentation: book", CheckPresentationBookAsync);
        await Step("presentation: from the start", () => CheckPresentationFromStartAsync(path));
        await Step("replace", () => CheckReplaceAsync(path));
        await Step("hidden view", () => CheckHiddenAsync(path));
        await Step("glide interrupted", () => CheckInterruptedAsync(path));
        await Step("back to a view", CheckReturnAsync);
        await Step("turned while drawing", () => CheckTurnedWhileDrawingAsync(path));
        await Step("pinch after a jump", CheckPinchAfterJumpAsync);
        await Step("arrow keys", CheckArrowsAsync);
        await Step("slow to draw", () => CheckSlowRevisionAsync(path));
        await Step("sent before shown", () => CheckSentBeforeShownAsync(path));
        await Step("fitted page", () => CheckFittedPageAsync(path));
        await Step("few pages", () => CheckFewPagesAsync(path));
        await Step("forms: which tiles", () => { CheckTouchedTiles(); return Task.CompletedTask; });
        await Step("forms: keyboard", () => WithFormAsync(path, "blank-form.pdf", CheckFormKeysAsync));
        await Step("forms: mouse", () => WithFormAsync(path, "blank-form.pdf", CheckFormMouseAsync));
        await Step("forms: in a hurry", () => WithFormAsync(path, "blank-form.pdf", CheckFormHurryAsync));
        await Step("forms: odd ones", () => WithFormAsync(path, "odd-form.pdf", CheckOddFormAsync));
        await Step("forms: view", () => WithFormAsync(path, "blank-form.pdf", CheckFormViewAsync));
        await Step("forms: two views", () => WithFormAsync(path, "blank-form.pdf", CheckFormTwoViewsAsync));
        await Step("forms: not to be filled in", () => CheckFormNoticesAsync(path));
        await Step("long document", () => CheckLongAsync(path));
        await Step("links before references", CheckLinksFirstAsync);
        await Step("selection out of view", () => CheckSelectionOutOfViewAsync(path));
        await Step("hits", () => CheckHitsAsync(path));
        await Step("late moves", CheckLateMovesAsync);
        await Step("file out of reach", () => CheckOutOfReachAsync(path));
        Check(_lost == 0, $"the view always arrived where it was sent ({_lost} times not)");
    }

    /// <summary>What "Figure 1" refers to takes reading the whole document; where a link leads does not.</summary>
    private async Task CheckLinksFirstAsync()
    {
        await ShowAsync(TextFile("linked.pdf", 2500, 45, linkTo: 2000));
        await ResetAsync(1);
        var sw = Stopwatch.StartNew();
        while (!_viewport.BeginLinkHints(LinkHintAction.Navigate) && sw.ElapsedMilliseconds < 20_000) await Task.Delay(20);
        long there = sw.ElapsedMilliseconds;
        Check(_viewport.IsShowingLinkHints && _viewport.ReferencesOn(0) is not { Count: > 0 }, $"the links of a page can be followed ({there} ms) before its references are known");
        while (_viewport.ReferencesOn(0) is not { Count: > 0 } && sw.ElapsedMilliseconds < 20_000) await Task.Delay(20);
        Check(_viewport.ReferencesOn(0) is [{ Destination.PageIndex: 1999 }], $"which come later ({sw.ElapsedMilliseconds} ms)");
        _viewport.FeedLinkHintKey('a');
        await Task.Delay(100);
        await RestAsync();
        var at = _viewport.GetAnchor();
        Check(at.PageIndex == 1999 && Near(at.Y, 192, 20), $"and lead to their place: page {at.PageIndex + 1} at {at.Y:0}");
    }

    private async Task CheckSelectionOutOfViewAsync(string path)
    {
        await ShowAsync(BlankFile("before.pdf", 1));
        await ShowAsync(path);
        await ResetAsync(2);
        _viewport.SelectAll();
        var spans = await _viewport.ReadSelectionAsync();
        Check(spans.Count == _viewport.PageCount && spans.All(s => s.Span.Text.Length > 0 && s.Span.Rects.Count > 0 && s.PageText.Contains(s.Span.Text)), $"everything selected has a place on its page: {string.Join(", ", spans.Select(s => s.Span.Rects.Count))} lines");
        Check(await _viewport.ReadSelectedTextAsync() == string.Join('\n', spans.Select(s => s.Span.Text)), "and its text can be read without");
        _viewport.ClearSelection();
        Check((await _viewport.ReadSelectionAsync()).Count == 0 && await _viewport.ReadSelectedTextAsync() == "", "and nothing selected has none");
    }

    private async Task CheckHitsAsync(string path)
    {
        await ShowAsync(BlankFile("before.pdf", 1));
        var doc = await PdfDocument.OpenAsync(path);
        _viewport.Document = doc;
        await ResetAsync(1);
        var hits = new List<SearchHit>();
        await foreach (var h in doc.SearchAsync(new SearchQuery("accuracy"))) hits.Add(h);
        var last = hits[^1];
        var place = (await doc.GetPageTextAsync(last.PageIndex)).GetRangeRects(last.CharIndex, last.Length)[0];
        _viewport.SetSearchHits(hits, hits.Count - 1);
        _viewport.GoToText(last.PageIndex, last.CharIndex, last.Length);
        await RestAsync();
        await Settle(300);
        Check(_viewport.PageToViewport(last.PageIndex, place) is { } at && at.Y > 0 && at.Bottom < ViewHeight, "a hit is brought into view");
        Check(_viewport.DiagnosticsHitsDrawn(last.PageIndex) == hits.Count(h => h.PageIndex == last.PageIndex), $"and those on its page are drawn: {_viewport.DiagnosticsHitsDrawn(last.PageIndex)}");
        _viewport.SetSearchHits([], -1);
        doc.Release();
    }

    /// <summary>A place on another page takes a moment to look up. Whatever else moves the view meanwhile is what counts.</summary>
    private async Task CheckLateMovesAsync()
    {
        string path = TextFile("late.pdf", 60, 45, linkTo: 50);
        var moves = new (string Name, Action Move)[]
        {
            ("another page", () => _viewport.GoToPage(3)),
            ("going back", () => _viewport.ReturnTo(new ViewAnchor(3, 0, 0, 1, ZoomMode.Custom))),
            ("a restored view", () => _viewport.RestoreAnchor(new ViewAnchor(3, 0, 0, 1, ZoomMode.Custom))),
            ("the beginning", _viewport.ScrollToStart),
            ("scrolling", () => _viewport.ScrollByLines(3)),
            ("dragging the page", () => { _viewport.BeginPan(new(200, 200)); _viewport.PanTo(new(200, 190)); _viewport.PanTo(new(200, 150)); _viewport.EndPan(); }),
        };
        foreach (var (name, move) in moves)
        {
            await ShowAsync(BlankFile("before.pdf", 1));
            await ShowAsync(path); // nothing of it has been read
            await ResetAsync(1, page: 1);
            _viewport.GoToText(40, 10, 5);
            Check(_viewport.CurrentPage < 5, $"{name}: the page gone to has yet to be read");
            move();
            await _viewport.Document!.GetPageTextAsync(40);
            await RestAsync();
            Check(_viewport.CurrentPage < 5, $"{name} afterwards is what counts, not a search hit: page {_viewport.CurrentPage + 1}");
            _viewport.GoTo((await _viewport.Document!.GetLinksAsync(0))[0].Target!.Value); // to page 50
            move();
            await _viewport.Document!.GetPageTextAsync(49);
            await RestAsync();
            Check(_viewport.CurrentPage < 5, $"nor an entry of the contents: page {_viewport.CurrentPage + 1}");
        }
        _viewport.GoTo(new PageTarget(500));
        await Task.Delay(100);
        await RestAsync();
        Check(_viewport.CurrentPage == 59, $"an entry beyond the end leads to the last page: {_viewport.CurrentPage + 1}");
    }

    /// <summary>A drive that is gone for a moment: what could not be read meanwhile comes by itself once it is there again.</summary>
    private async Task CheckOutOfReachAsync(string fixture)
    {
        string path = TextFile("out-of-reach.pdf", 60, 45, linkTo: 50);
        await ShowAsync(BlankFile("before.pdf", 1));
        await ResetAsync(1);
        var doc = await PdfDocument.OpenAsync(path);
        var title = new PdfRect(72, 50, 250, 60);
        using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            hold.Lock(0, hold.Length);
            _viewport.Document = doc;
            await Settle(500);
            _viewport.SelectAll();
            Check(_viewport.GetSelection().Count == 0 && InkOnScreen(title) == 0, $"there is nothing of the page yet: {_viewport.DiagnosticsSummary()}");
            bool refused = false;
            try { await _viewport.ReadSelectedTextAsync(); } catch (PdfLoadException) { refused = true; }
            Check(refused, "and copying it is an error, not half of the text");
            await AsReaderAsync((_, text, _) => { text.GetDocumentRange().GetText(100); UiaReader.List(text.GetVisibleRanges()); });
            await Task.Delay(2500); // it has been asked for again meanwhile, in vain
            hold.Unlock(0, hold.Length);
        }
        var sw = Stopwatch.StartNew();
        bool Complete() => _viewport.GetSelection().Count > 0 && InkOnScreen(title) > 50 && _viewport.BeginLinkHints(LinkHintAction.Navigate);
        while (!Complete() && sw.ElapsedMilliseconds < 15_000) await Task.Delay(100);
        Check(_viewport.GetSelection().Count > 0, $"its text is there again after {sw.ElapsedMilliseconds} ms");
        Check(InkOnScreen(title) > 50, "and its picture");
        Check(_viewport.IsShowingLinkHints, "and its links");
        _viewport.CancelLinkHints();
        await AsReaderAsync((_, text, _) => Check(text.GetDocumentRange().GetText(100)!.Contains("See the chapter"), "and a screen reader can read it"));
        _viewport.ClearSelection();
        doc.Release();

        // Only the page that a figure is on cannot be read: a link to it that is not found now is found later.
        path = TextFile("figure-out-of-reach.pdf", 60, 45, linkTo: 50);
        long spot = File.ReadAllBytes(path).AsSpan().IndexOf("(Page 50, line 22 "u8);
        doc = await PdfDocument.OpenAsync(path);
        using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            hold.Lock(spot, 40);
            _viewport.Document = doc;
            await UntilAsync(() => _viewport.ReferencesOn(0) is not null, 5000);
            Check(_viewport.ReferencesOn(0) is { Count: 0 }, "a figure on a page out of reach is not found");
            hold.Unlock(spot, 40);
        }
        sw.Restart();
        Check(await UntilAsync(() => _viewport.ReferencesOn(0) is { Count: 1 }, 20_000), $"but it is once the page is there ({sw.ElapsedMilliseconds} ms)");
        doc.Release();

        string form = Path.Combine(_outDir, "form-out-of-reach.pdf");
        File.Copy(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(fixture))!, "blank-form.pdf"), form, overwrite: true);
        doc = await PdfDocument.OpenAsync(form);
        using (var hold = new FileStream(form, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            hold.Lock(0, hold.Length);
            _viewport.Document = doc;
            await Settle(500);
            hold.Unlock(0, hold.Length);
        }
        sw.Restart();
        bool hit = false;
        while (!hit && sw.ElapsedMilliseconds < 15_000) { await Task.Delay(100); hit = await ClickAsync("name"); }
        Check(hit, $"a form can be filled in as soon as it is there again ({sw.ElapsedMilliseconds} ms)");

        // Gone while something is being typed.
        var field = await FieldAsync("name");
        using (var hold = new FileStream(form, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            hold.Lock(0, hold.Length);
            try { await doc.GetPageTextAsync(2); } catch (PdfLoadException) { }
            ((TextBox)_viewport.FormInput!).Text = "Zhang Wei";
            Press(VirtualKey.Enter);
            await _viewport.CommitFormEntryAsync();
            Check(doc.HasUnsavedEntries, "what is typed while it is out of reach is not lost");
            await Settle(500);
            _viewport.ScrollByLines(1);
            await RestAsync();
            await Settle(300);
            Check(InkOnScreen(field.Bounds) > 50, "and can still be seen, also after scrolling");
            hold.Unlock(0, hold.Length);
        }
        sw.Restart();
        string? value = null;
        while (value is null && sw.ElapsedMilliseconds < 15_000)
        {
            await Task.Delay(100);
            try { value = (await FieldAsync("name")).Value; } catch (PdfLoadException) { }
        }
        Check(value == "Zhang Wei", $"and is in the field afterwards ({value}, {sw.ElapsedMilliseconds} ms)");
        Check(await UntilAsync(() => _viewport.FormInput is null && InkOnScreen(field.Bounds) > 50, 5000), "where it is drawn on the page");
        _viewport.Document = null;
        doc.Release();
        await ShowAsync(fixture);
    }

    private int _lost;

    /// <summary>Waits for the view to come to rest, which takes less time than having it drawn as well.</summary>
    private async Task RestAsync(PdfViewport? view = null)
    {
        var sw = Stopwatch.StartNew();
        do await Task.Delay(60); while ((view ?? _viewport).DiagnosticsSummary().Contains(" moving=True ") && sw.ElapsedMilliseconds < 2000);
        if (sw.ElapsedMilliseconds >= 2000) _lost++;
    }

    private async Task ResetAsync(double? zoom = null, int page = 0)
    {
        _viewport.IsPresenting = false;
        _viewport.Rotation = PageRotation.None;
        _viewport.Spread = PageSpread.Single;
        _viewport.SmoothScrolling = true;
        if (zoom is { } z) _viewport.RestoreAnchor(new ViewAnchor(page, 0, 0, z, ZoomMode.Custom));
        else _viewport.RestoreAnchor(new ViewAnchor(page, 0, 0, 1, ZoomMode.FitWidth));
        await Settle(200);
    }

    // ───────────────────────── geometry ─────────────────────────

    private void CheckLayout()
    {
        PdfSize[] sizes = [new(612, 792), new(300.9f, 440.7f), new(792, 612), new(612, 792), new(200, 1000)];
        foreach (var spread in new[] { PageSpread.Single, PageSpread.TwoPage, PageSpread.Book })
            foreach (var rotation in Rotations)
            {
                var layout = new PageLayout(sizes, 16, 12, spread, rotation);
                double worst = 0;
                bool inside = true, boxes = true;
                foreach (var l in new[] { layout, layout.Present(2, 1000, 700) })
                    for (int p = 0; p < sizes.Length; p++)
                        foreach (var (fx, fy) in new[] { (0f, 0f), (1f, 0f), (0f, 1f), (1f, 1f), (0.25f, 0.6f) })
                        {
                            float x = sizes[p].Width * fx, y = sizes[p].Height * fy;
                            var c = l.ToContent(p, x, y);
                            var back = l.ToPage(p, c);
                            worst = Math.Max(worst, Math.Max(Math.Abs(back.X - x), Math.Abs(back.Y - y)));
                            var page = l.PageRect(p);
                            inside &= c.X >= page.X - 1e-3 && c.X <= page.Right + 1e-3 && c.Y >= page.Y - 1e-3 && c.Y <= page.Bottom + 1e-3;
                            var r = l.ToContent(p, new PdfRect(x - 5, y - 10, 5, 10));
                            boxes &= r.Width >= 0 && r.Height >= 0 && Near(r.Width * r.Height, 50 * PageLayout.DipPerPt * PageLayout.DipPerPt, 1e-2)
                                && (Near(r.X, c.X, 1e-3) || Near(r.Right, c.X, 1e-3)) && (Near(r.Y, c.Y, 1e-3) || Near(r.Bottom, c.Y, 1e-3));
                        }
                Check(worst < 0.01 && inside && boxes, $"layout {spread}/{rotation}: round trip within {worst:0.#####} pt, points on their page={inside}, rects normalised={boxes}");
            }
    }

    private void CheckWheelSteps()
    {
        static int Feed(WheelSteps w, ref double ms, double gap, params int[] deltas)
        {
            int steps = 0;
            foreach (int d in deltas) steps += w.Add(d, ms += gap);
            return steps;
        }
        // Rises while the fingers move, then coasts for most of a second.
        int[] swipe = [2, 9, 21, 38, 55, 63, 66, 61, 57, 50, 45, 41, 37, 33, 30, 27, 24, 22, 20, 18, 16, 14, 13, 12, 10, 9, 8, 7, 7, 6, 5, 5, 4, 4, 3, 3, 3, 2, 2, 2, 1, 1, 1, 1];
        double t = 1000;
        Check(Feed(new(), ref t, 30, -120, -120, -120) == -3, "wheel: three notches are three steps");
        Check(Feed(new(), ref t, 30, -240, 120) == -1, "wheel: a double notch down and one up");
        Check(Feed(new(), ref t, 8, [.. Enumerable.Repeat(-15, 24)]) == -3, "wheel: 24 eighths of a notch are three steps");
        Check(Feed(new(), ref t, 8, [.. Enumerable.Repeat(-15, 7)]) == 0, "wheel: seven eighths are none");
        Check(Feed(new(), ref t, 16, swipe) == 1, "touchpad: a swipe and its inertia are one step");
        Check(Feed(new(), ref t, 16, [.. swipe.Select(d => d * 3)]) == 1, "touchpad: so is a hard swipe");
        Check(Feed(new(), ref t, 16, [.. swipe.Take(30), .. swipe]) == 2, "touchpad: a second swipe during the inertia is a second step");
        var w = new WheelSteps();
        int a = Feed(w, ref t, 16, swipe); t += 400; int b = Feed(w, ref t, 16, swipe), c = Feed(w, ref t, 16, [.. swipe.Select(d => -d)]);
        Check(a == 1 && b == 1 && c == -1, $"touchpad: swipe, pause, swipe, swipe back: {a}, {b}, {c}");
    }

    // ───────────────────────── rotation ─────────────────────────

    /// <summary>The box is where the viewport says it is: dark just inside its corners, white just outside.</summary>
    private bool BoxAt(Shot shot, int page, PdfRect box, out string detail)
    {
        var r = _viewport.PageToViewport(page, box)!.Value;
        const double d = 2.5;
        (double X, double Y)[] inside = [(r.X + d, r.Y + d), (r.Right - d, r.Y + d), (r.X + d, r.Bottom - d), (r.Right - d, r.Bottom - d), (r.X + r.Width / 2, r.Y + r.Height / 2)];
        (double X, double Y)[] outside = [(r.X - d, r.Y - d), (r.Right + d, r.Y - d), (r.X - d, r.Bottom + d), (r.Right + d, r.Bottom + d)];
        int[] dark = [.. inside.Select(p => shot.Grey(p.X, p.Y))], light = [.. outside.Select(p => shot.Grey(p.X, p.Y))];
        detail = $"({r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#}) inside={string.Join(',', dark)} outside={string.Join(',', light)}";
        return dark.All(g => g is >= 0 and < 150) && light.All(g => g > 240);
    }

    private async Task CheckRotationPixelsAsync()
    {
        await ResetAsync(0.6);
        foreach (var rotation in Rotations)
        {
            _viewport.Rotation = rotation;
            foreach (var (page, box) in Boxes)
            {
                _viewport.GoTo(new PdfDestination(page, box.X, box.Y), animate: false);
                await Settle(250);
                Check(BoxAt(Grab(), page, box, out string detail), $"{rotation}: box on page {page} {detail}");
            }
            double worst = 0;
            int points = 0;
            for (double x = 20; x < ViewWidth; x += 97)
                for (double y = 20; y < ViewHeight; y += 83)
                    if (_viewport.PointToPage(new Point(x, y)) is { } hit)
                    {
                        var r = _viewport.PageToViewport(hit.PageIndex, new PdfRect(hit.Point.X, hit.Point.Y, 0, 0))!.Value;
                        worst = Math.Max(worst, Math.Max(Math.Abs(r.X - x), Math.Abs(r.Y - y)));
                        points++;
                    }
            Check(points > 10 && worst < 0.05, $"{rotation}: PointToPage/PageToViewport agree within {worst:0.####} DIP at {points} points");
            Capture($"20-rotation-{rotation}");
        }

        // Back and forth without waiting: no frame may mix two rotations. On a busy machine the first may still be all of the
        // one before, which must not come back after that.
        var (p2, figure) = Boxes[0];
        await ResetAsync(0.6, p2);
        bool clean = true;
        int frames = 0;
        foreach (var rotation in new[] { PageRotation.Quarter, PageRotation.None, PageRotation.ThreeQuarter, PageRotation.Quarter, PageRotation.None })
        {
            Rect sheetBefore = _viewport.PageToViewport(p2, Sheet(p2))!.Value, figureBefore = _viewport.PageToViewport(p2, figure)!.Value;
            bool hasTurned = false;
            _viewport.Rotation = rotation;
            for (int i = 0; i < 4; i++)
            {
                await Task.Delay(20);
                var shot = Grab();
                var r = _viewport.PageToViewport(p2, figure)!.Value;
                bool isClean = true;
                foreach (var (x, y) in new[] { (r.X - 4, r.Y - 4), (r.Right + 4, r.Y - 4), (r.X - 4, r.Bottom + 4), (r.Right + 4, r.Bottom + 4), (r.X + r.Width / 2, r.Y - 4), (r.Right + 4, r.Y + r.Height / 2) })
                    isClean &= shot.Grey(x, y) is < 0 or > 200;
                if (isClean) hasTurned = true;
                else if (!hasTurned) isClean = IsAllOf(shot, sheetBefore, figureBefore);
                if (!isClean) WritePng(Path.Combine(_outDir, $"switching-{frames}.png"), shot.Bgra, shot.Width, shot.Height);
                if (!isClean) Log($"frame {frames}, {i} after turning to {rotation}, expected the figure at {r}: {_viewport.DiagnosticsSummary()}");
                clean &= isClean;
                frames++;
            }
        }
        await Settle(200);
        Check(clean && BoxAt(Grab(), p2, figure, out _), $"switching quickly shows no tile of another rotation ({frames} frames)");

        PdfRect Sheet(int page) => new(0, 0, _viewport.Document!.PageSizes[page].Width, _viewport.Document.PageSizes[page].Height);

        // The paper ends where it did, and the figure is where it was.
        static bool IsAllOf(Shot shot, Rect sheet, Rect figure)
        {
            double middle = figure.Y + figure.Height / 2;
            return shot.Grey(sheet.X - 6, middle) is > 200 and < 245 && shot.Grey(sheet.X + 6, middle) > 245
                && shot.Grey(sheet.Right + 6, middle) is > 200 and < 245 && shot.Grey(sheet.Right - 6, middle) > 245
                && shot.Grey(figure.X + 3, figure.Y + 3) is > 100 and < 150 && shot.Grey(figure.Right - 3, figure.Bottom - 3) is > 100 and < 150
                && shot.Grey(figure.X - 3, figure.Y - 3) > 245 && shot.Grey(figure.Right + 3, figure.Bottom + 3) > 245;
        }
    }

    private async Task CheckRotationPlaceAsync()
    {
        foreach (var mode in new[] { ZoomMode.Custom, ZoomMode.FitWidth, ZoomMode.FitPage })
        {
            await ResetAsync(mode == ZoomMode.Custom ? 1.6 : null, 2);
            if (mode == ZoomMode.FitPage) _viewport.FitPage();
            else { _viewport.ScrollByLines(9); _viewport.ScrollHorizontallyByLines(mode == ZoomMode.Custom ? 2 : 0); }
            await Settle(500);
            var start = _viewport.GetAnchor();
            var middle = _viewport.PointToPage(Middle)!.Value;
            foreach (var rotation in new[] { PageRotation.Quarter, PageRotation.Half, PageRotation.ThreeQuarter })
            {
                _viewport.Rotation = rotation;
                int pageAtOnce = _viewport.CurrentPage;
                var anchorAtOnce = _viewport.GetAnchor();
                await Settle(250);
                var now = _viewport.PointToPage(Middle);
                bool kept = now is { } n && n.PageIndex == middle.PageIndex
                    && (mode != ZoomMode.Custom || Near(n.Point.X, middle.Point.X, 2) && Near(n.Point.Y, middle.Point.Y, 2));
                Check(kept && _viewport.ZoomMode == mode, $"{mode}, turned {rotation}: middle {middle} -> {now}");
                Check(pageAtOnce == _viewport.CurrentPage && SamePlace(anchorAtOnce, _viewport.GetAnchor(), 1), $"{mode}, turned {rotation}: page and anchor are right at once ({pageAtOnce}, {anchorAtOnce} / {_viewport.GetAnchor()})");
            }
            _viewport.Rotation = PageRotation.None;
            await Settle(250);
            Check(SamePlace(start, _viewport.GetAnchor()), $"{mode}: all the way round {start} -> {_viewport.GetAnchor()}");

            _viewport.Rotation = PageRotation.ThreeQuarter;
            _viewport.Rotation = PageRotation.None;
            await Settle(250);
            Check(SamePlace(start, _viewport.GetAnchor()), $"{mode}: there and back in one go -> {_viewport.GetAnchor()}");

            // What a session does: the anchor of a turned view, restored on a turned view.
            _viewport.Rotation = PageRotation.Quarter;
            await Settle(250);
            var turned = _viewport.GetAnchor();
            _viewport.GoToPage(5, animate: false);
            await Settle(250);
            _viewport.RestoreAnchor(turned);
            await Settle(250);
            Check(SamePlace(turned, _viewport.GetAnchor()), $"{mode}: anchor of a turned view restored {turned} -> {_viewport.GetAnchor()}");
        }

        await ResetAsync(null, 1);
        _viewport.Rotation = PageRotation.Quarter;
        _viewport.Spread = PageSpread.TwoPage;
        await Settle(250);
        Check(PageOnScreen(0).Y == PageOnScreen(1).Y && Near(PageOnScreen(1).Y, 0, 2), $"turned, then made a spread: the page being read is at the top ({PageOnScreen(1).Y:0.#})");
        Capture("21-rotation-spread");
        await ResetAsync(1.5, 1);
        _viewport.Rotation = PageRotation.Half;
        _viewport.GoToPage(4, animate: false); // before the turn has been laid out
        await Settle(300);
        Check(_viewport.CurrentPage == 4 && Near(PageOnScreen(4).Y, 0, 14), $"going to a page straight after turning: page {_viewport.CurrentPage}, top at {PageOnScreen(4).Y:0.#}");
    }

    private async Task CheckRotationNavigationAsync()
    {
        foreach (double? zoom in new double?[] { null, 2.0 })
            foreach (var rotation in Rotations)
            {
                await ResetAsync(zoom);
                _viewport.Rotation = rotation;
                bool seen = true, onPage = true;
                string where = "";
                foreach (var (page, x, y) in new (int, float?, float?)[] { (1, null, 192), (2, null, null), (5, 72, 32), (2, 72, 492), (0, null, 760) })
                {
                    _viewport.GoTo(new PdfDestination(page, x, y), animate: false);
                    await Settle(120);
                    var target = y is { } yy ? _viewport.PageToViewport(page, new PdfRect(x ?? 0, yy, 1, 1))!.Value : PageOnScreen(page);
                    seen &= InView(target);
                    onPage &= _viewport.PointToPage(new Point(Math.Clamp(target.X, 1, ViewWidth - 1), Math.Clamp(target.Y, 1, ViewHeight - 1))) is { } hit && hit.PageIndex == page;
                    where += $" ({target.X:0},{target.Y:0})";
                }
                Check(seen && onPage, $"{rotation} at {(zoom is null ? "fit width" : zoom)}: every destination in view:{where}");

                if (zoom is not null) continue;
                // A search hit, which is found 140 pt down the page from where the view is sent.
                foreach (float hit in new[] { 160f, 400, 640 })
                {
                    _viewport.GoTo(new PdfDestination(2, null, hit - 140), animate: false);
                    await RestAsync();
                    var r = _viewport.PageToViewport(2, new PdfRect(300, hit, 60, 12))!.Value;
                    Check(InView(r), $"{rotation}: sent to 140 pt before {hit}, which is then at ({r.X:0},{r.Y:0})");
                }
                _viewport.GoTo(new PdfDestination(2, 100, 300), animate: false);
                _viewport.ScrollByLines(5);
                await Settle(500);
                var before = _viewport.GetAnchor();
                var top = PageOnScreen(2).Y;
                _viewport.GoToPage(5, animate: false);
                await Settle(120);
                _viewport.ReturnTo(before, animate: false);
                await Settle(120);
                Check(Near(PageOnScreen(2).Y, top), $"{rotation}: back to an earlier view, page 2 at {top:0.#} -> {PageOnScreen(2).Y:0.#}");
            }
    }

    private async Task CheckRotationOverlaysAsync()
    {
        foreach (var rotation in Rotations)
        {
            await ResetAsync(1.2);
            _viewport.Rotation = rotation;
            _viewport.GoTo(new PdfDestination(0, 72, 52), animate: false);
            await Settle(400);
            var link = new PdfRect(72, 128, 58, 14); // "Figure 2" on page 0, a link annotation
            var highlight = new PdfRect(300, 400, 120, 20);
            _viewport.SetHighlights(new[] { new ViewportHighlight("h", 0, new[] { highlight }, Windows.UI.Color.FromArgb(255, 0, 0, 0)) });
            _viewport.SelectAll();
            Check(_viewport.BeginLinkHints(LinkHintAction.Navigate), $"{rotation}: link hints");
            await Settle(300);
            Capture($"22-overlays-{rotation}");
            var r = _viewport.PageToViewport(0, highlight)!.Value;
            var p = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            Check(Grab().Grey(p.X, p.Y) is > 100 and < 200 && _viewport.HitTestHighlight(p) == "h", $"{rotation}: highlight drawn and hit at ({p.X:0},{p.Y:0})");
            var l = _viewport.PageToViewport(0, link)!.Value;
            Check(InView(l), $"{rotation}: link at ({l.X:0},{l.Y:0} {l.Width:0}x{l.Height:0})");
            _viewport.CancelLinkHints();
            _viewport.ClearSelection();
            _viewport.SetHighlights([]);

            _viewport.GoToPage(0, animate: false);
            await Settle(200);
            _viewport.RulerEnabled = true;
            await Task.Delay(300);
            double first = RulerBand();
            _viewport.MoveRuler(2);
            await Task.Delay(400);
            double second = RulerBand();
            bool sideways = rotation is PageRotation.Quarter or PageRotation.ThreeQuarter;
            double y = PageOnScreen(0).Y;
            _viewport.MoveRuler(3);
            await RestAsync();
            if (sideways) Check(Near(y - PageOnScreen(0).Y, 240), $"{rotation}: no ruler, so its keys scroll ({y - PageOnScreen(0).Y:0.#})");
            Check(sideways ? double.IsNaN(first) && double.IsNaN(second) : rotation == PageRotation.None ? second > first + 5 : second < first - 5, $"{rotation}: ruler at {first:0} pt, two lines down the screen at {second:0} pt");
            if (!sideways) Capture($"23-ruler-{rotation}");
            _viewport.RulerEnabled = false;
        }
    }

    /// <summary>Page y in the middle of the band that the ruler leaves undimmed, or NaN when nothing is dimmed.</summary>
    private double RulerBand()
    {
        var shot = Grab();
        // Undimmed, neither paper (255) nor the window's background (231) is darker than this.
        var clear = Enumerable.Range(0, shot.Height).Where(y => shot.Grey(3, y / shot.Scale) >= 225).ToList();
        if (clear.Count == 0 || clear.Count > shot.Height / 2) return double.NaN;
        return _viewport.PointToPage(new Point(ViewWidth / 2, clear.Average() / shot.Scale))?.Point.Y ?? double.NaN;
    }

    private async Task CheckThumbnailAsync()
    {
        var doc = _viewport.Document!;
        foreach (var rotation in Rotations)
        {
            var image = (WriteableBitmap)(await PageThumbnails.RenderAsync(doc, 4, 300, rotation))!;
            var (page, box) = Boxes[2];
            // The layout says where the box is on the turned page; the picture is that page, 300 pixels wide.
            var layout = new PageLayout(new[] { doc.PageSizes[page] }, 0, 0, PageSpread.Single, rotation);
            double k = 300 / layout.Width;
            var r = layout.ToContent(0, box);
            byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
            using (var stream = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(image.PixelBuffer)) stream.ReadExactly(pixels);
            int At(double x, double y) => pixels[((int)(y * k) * image.PixelWidth + (int)(x * k)) * 4];
            bool ok = image.PixelWidth == 300 && Near(image.PixelHeight, layout.Height * k, 1)
                && At(r.X + 3, r.Y + 3) < 100 && At(r.Right - 3, r.Bottom - 3) < 100 && At(r.X - 4, r.Y - 4) > 200 && At(r.Right + 4, r.Bottom + 4) > 200;
            Check(ok, $"{rotation}: thumbnail {image.PixelWidth}x{image.PixelHeight}");
        }
    }

    // ───────────────────────── scrolling ─────────────────────────

    private async Task CheckHorizontalAsync()
    {
        await ResetAsync(null, 1);
        Check(!_viewport.CanScrollHorizontally, "fit width: nothing to scroll sideways");
        _viewport.HandleKey(VirtualKey.Right, false, false, false);
        await Settle(500);
        Check(_viewport.CurrentPage == 2, $"fit width: Right goes to the next page ({_viewport.CurrentPage})");

        await ResetAsync(2, 1);
        Check(_viewport.CanScrollHorizontally, "200 %: something to scroll sideways");
        _viewport.ScrollHorizontallyByLines(-1000);
        await Settle(500);
        double left = PageOnScreen(1).X;
        _viewport.ScrollHorizontallyByLines(2);
        await Settle(500);
        Check(Near(left - PageOnScreen(1).X, 80), $"two lines to the right move the page by {left - PageOnScreen(1).X:0.#}");
        _viewport.ScrollHorizontallyByLines(-1000);
        await Settle(500);
        _viewport.HandleKey(VirtualKey.Right, false, false, false);
        await Settle(500);
        Check(Near(left - PageOnScreen(1).X, 120) && _viewport.CurrentPage == 1, $"200 %: Right scrolls by {left - PageOnScreen(1).X:0.#}");
        int presses = 1;
        while (_viewport.CurrentPage == 1 && presses < 30) { _viewport.HandleKey(VirtualKey.Right, false, false, false); presses++; await Settle(250); }
        Check(_viewport.CurrentPage == 2 && presses is > 5 and < 20 && PageOnScreen(2).Right <= ViewWidth + 40, $"200 %: Right at the edge goes on to page {_viewport.CurrentPage} after {presses} presses");
        _viewport.HandleKey(VirtualKey.Left, false, false, false);
        await Settle(400);
        Check(_viewport.CurrentPage == 2, "200 %: Left scrolls back first");
        _viewport.HandleKey(VirtualKey.Left, true, false, false);
        await Settle(400);
        Check(_viewport.CurrentPage == 1, "200 %: Ctrl+Left turns the page");
        _viewport.HandleKey(VirtualKey.Right, true, false, false);
        await Settle(400);
        _viewport.HandleKey(VirtualKey.Right, true, false, false);
        await Settle(400);
        Check(_viewport.CurrentPage == 3, $"200 %: Ctrl+Right twice turns two pages ({_viewport.CurrentPage})");
    }

    private async Task CheckPanAsync()
    {
        await ResetAsync(2, 1);
        _viewport.ScrollByLines(5);
        await Settle(500);
        var before = PageOnScreen(1);
        _viewport.BeginPan(new Point(500, 400));
        _viewport.PanTo(new Point(503, 398));
        await Task.Delay(80);
        Check(PageOnScreen(1) == before, "pan: a few pixels are still a click");
        _viewport.PanTo(new Point(510, 400));
        _viewport.PanTo(new Point(460, 330));
        await Task.Delay(80);
        var after = PageOnScreen(1);
        Check(Near(after.X - before.X, -50) && Near(after.Y - before.Y, -70), $"pan: page follows the pointer by ({after.X - before.X:0.#},{after.Y - before.Y:0.#})");
        _viewport.PanTo(new Point(99999, 99999));
        await Task.Delay(80);
        Check(PageOnScreen(0).Y >= 0 && PageOnScreen(0).X >= 0, "pan: stops at the corner of the document");
        _viewport.EndPan();
        _viewport.PanTo(new Point(0, 0));
        await Task.Delay(80);
        Check(PageOnScreen(0).Y >= 0, "pan: over once released");
    }

    private async Task CheckSmoothScrollingAsync()
    {
        await ResetAsync(1);
        double top = PageOnScreen(0).Y;
        _viewport.SmoothScrolling = false;
        _viewport.ScrollByLines(10);
        await Task.Delay(60);
        Check(Near(top - PageOnScreen(0).Y, 400), $"smooth scrolling off: there at once ({top - PageOnScreen(0).Y:0.#} of 400)");
        _viewport.ZoomIn();
        await Task.Delay(60);
        Check(Near(_viewport.Zoom, 1.1, 1e-3), $"smooth scrolling off: zoomed at once ({_viewport.Zoom:0.###})");
        _viewport.SmoothScrolling = true;
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            _viewport.SetZoom(1, animate: false);
            await Settle(300);
            top = PageOnScreen(0).Y;
            _viewport.ScrollByLines(10);
            await Task.Delay(50);
            double early = top - PageOnScreen(0).Y;
            await Settle(500);
            Check(early < 395 && Near(top - PageOnScreen(0).Y, 400), $"smooth scrolling on: glides ({early:0.#} after 50 ms, then {top - PageOnScreen(0).Y:0.#})");
        }
    }

    // ───────────────────────── presentation ─────────────────────────

    /// <summary>Exactly this row is shown: fitted, centred, on a plain background, with every other page out of view.</summary>
    private void CheckPresented(int first, int last, string when)
    {
        double left = double.MaxValue, top = double.MaxValue, right = 0, bottom = 0;
        bool alone = true, touching = true;
        for (int p = 0; p < _viewport.PageCount; p++)
        {
            var r = PageOnScreen(p);
            if (p < first || p > last) { alone &= !InView(r); continue; }
            if (p > first) touching &= Near(r.X, right, 0.1);
            left = Math.Min(left, r.X); top = Math.Min(top, r.Y); right = Math.Max(right, r.Right); bottom = Math.Max(bottom, r.Bottom);
        }
        bool centred = Near(left, ViewWidth - right, 0.2) && Near(top, ViewHeight - bottom, 0.2);
        bool fitted = left > -0.1 && top > -0.1 && (Near(left, 0, 0.1) || Near(top, 0, 0.1));
        bool page = _viewport.CurrentPage == first && _viewport.CurrentRowLastPage == last;

        var shot = Grab();
        bool plain = true, paper = true;
        for (int p = first; p <= last; p++)
        {
            var r = PageOnScreen(p);
            paper &= shot.Grey(r.X + 2, r.Y + 2) > 250 && shot.Grey(r.Right - 2, r.Bottom - 2) > 250;
        }
        for (double t = 0.05; t < 1; t += 0.1)
            foreach (double d in new[] { 1.5, 3, 6, 40 })
            {
                foreach (var (x, y) in new[] { (left - d, ViewHeight * t), (right + d, ViewHeight * t), (ViewWidth * t, top - d), (ViewWidth * t, bottom + d) })
                    plain &= shot.Grey(x, y) is < 0 or (> 228 and < 234);
            }
        Check(alone && touching && centred && fitted && page && plain && paper,
            $"presenting, {when}: pages {first}-{last} at ({left:0.#},{top:0.#})-({right:0.#},{bottom:0.#}) of {ViewWidth:0}x{ViewHeight:0}; alone={alone} touching={touching} centred={centred} fitted={fitted} current={page} plain={plain} paper={paper}");
    }

    private async Task ResizeAsync(int width, int height)
    {
        AppWindow.Resize(new SizeInt32(width, height));
        await Settle(400);
    }

    private async Task CheckPresentationAsync()
    {
        await ResetAsync(1.6, 2);
        _viewport.ScrollByLines(9);
        await Settle(500);
        var before = _viewport.GetAnchor();
        _viewport.IsPresenting = true;
        Check(_viewport.CurrentPage == 2 && SamePlace(before, _viewport.GetAnchor()), "presenting: page and anchor are right at once");
        await Settle(300);
        CheckPresented(2, 2, "entered on page 2");
        Check(BoxAt(Grab(), Boxes[0].Page, Boxes[0].Box, out string detail), "presenting: figure " + detail);
        Capture("30-presenting");
        Check(_viewport.ZoomMode == ZoomMode.FitPage && !_viewport.CanScrollHorizontally, "presenting: reports a fitted page");

        _viewport.IsPresenting = false;
        Check(SamePlace(before, _viewport.GetAnchor()), "presentation left: anchor is right at once");
        await Settle(300);
        Check(SamePlace(before, _viewport.GetAnchor()) && _viewport.CurrentPage == 2, $"presentation left without turning: {before} -> {_viewport.GetAnchor()}");

        _viewport.IsPresenting = true;
        _viewport.HandleKey(VirtualKey.PageDown, false, false, false);
        await Task.Delay(80);
        Check(_viewport.CurrentPage == 3 && BoxAt(Grab(), Boxes[1].Page, Boxes[1].Box, out detail), "presenting: the next page is there within 80 ms " + detail);

        // Back and forth between pages fitted at different zooms: never one page at the zoom of the other.
        await Settle(300);
        int turned = 0, still = 0, wrong = 0;
        for (int i = 0; i < 6; i++)
        {
            var (from, to) = i % 2 == 0 ? (Boxes[1], Boxes[0]) : (Boxes[0], Boxes[1]);
            var was = _viewport.PageToViewport(from.Page, from.Box)!.Value;
            _viewport.GoToPage(to.Page);
            for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < 150; await Task.Delay(1))
            {
                var shot = Grab();
                bool Corners(Rect r) => shot.Grey(r.X + 2, r.Y + 2) < 150 && shot.Grey(r.Right - 2, r.Bottom - 2) < 150 && shot.Grey(r.X - 2, r.Y - 2) > 240 && shot.Grey(r.Right + 2, r.Bottom + 2) > 240;
                if (Corners(_viewport.PageToViewport(to.Page, to.Box)!.Value)) turned++;
                else if (Corners(was)) still++;
                else wrong++;
            }
        }
        Check(wrong == 0 && turned > 0, $"presenting: turning pages, {still} frames of the page before, {turned} of the next, {wrong} of neither");

        var forward = new[] { VirtualKey.PageDown, VirtualKey.Space, VirtualKey.Right, VirtualKey.Down, VirtualKey.Enter, VirtualKey.N };
        var back = new[] { VirtualKey.PageUp, VirtualKey.Left, VirtualKey.Up, VirtualKey.Back, VirtualKey.P };
        _viewport.HandleKey(VirtualKey.Home, false, false, false);
        bool keys = _viewport.CurrentPage == 0;
        foreach (var key in forward)
        {
            int page = _viewport.CurrentPage;
            keys &= _viewport.HandleKey(key, false, false, false) && _viewport.CurrentPage == Math.Min(page + 1, 5);
        }
        keys &= _viewport.CurrentPage == 5; // six keys, five pages to go: the last one stays
        foreach (var key in back)
        {
            int page = _viewport.CurrentPage;
            keys &= _viewport.HandleKey(key, false, false, false) && _viewport.CurrentPage == page - 1;
        }
        keys &= _viewport.CurrentPage == 0 && _viewport.HandleKey(VirtualKey.End, false, false, false) && _viewport.CurrentPage == 5;
        keys &= _viewport.HandleKey(VirtualKey.Space, false, true, false) && _viewport.CurrentPage == 4;
        keys &= !_viewport.HandleKey(VirtualKey.Escape, false, false, false) && !_viewport.HandleKey(VirtualKey.Left, false, false, true);
        Check(keys, "presenting: every key turns the page its way; Escape and Alt+Left are left to the owner");

        _viewport.GoToPage(1);
        _viewport.NextPage(); _viewport.NextPage(); _viewport.PreviousPage();
        bool api = _viewport.CurrentPage == 2;
        _viewport.TurnByWheel(-120, 10_000); _viewport.TurnByWheel(-120, 10_050); _viewport.TurnByWheel(120, 10_100);
        api &= _viewport.CurrentPage == 3;
        _viewport.GoTo(new PdfDestination(4, 60, 100));
        api &= _viewport.CurrentPage == 4;
        _viewport.SetZoom(3); _viewport.ZoomIn(); _viewport.FitWidth();
        await Settle(300);
        Check(api, $"presenting: GoToPage, NextPage, PreviousPage, wheel, GoTo (page {_viewport.CurrentPage})");
        CheckPresented(4, 4, "after trying to zoom");

        foreach (var (w, h) in new[] { (1500, 420), (520, 940), (1100, 900) })
        {
            await ResizeAsync(w, h);
            CheckPresented(4, 4, $"window {w}x{h}");
        }
        foreach (var rotation in new[] { PageRotation.Quarter, PageRotation.Half, PageRotation.ThreeQuarter })
        {
            _viewport.Rotation = rotation;
            await Settle(300);
            CheckPresented(4, 4, $"turned {rotation}");
            Check(BoxAt(Grab(), Boxes[2].Page, Boxes[2].Box, out detail), $"presenting, turned {rotation}: box {detail}");
        }
        _viewport.Rotation = PageRotation.None;

        _viewport.IsPresenting = false;
        await Settle(400);
        Check(_viewport.CurrentPage == 4 && _viewport.ZoomMode == ZoomMode.Custom && Near(_viewport.Zoom, 1.6, 1e-3) && Near(PageOnScreen(4).Y, 0, 14),
            $"presentation left on another page: page {_viewport.CurrentPage}, zoom {_viewport.Zoom:0.###} {_viewport.ZoomMode}, page top at {PageOnScreen(4).Y:0.#}");

        // The window goes full screen just before or after, and back again.
        await ResetAsync(null, 3);
        double zoom = _viewport.Zoom;
        AppWindow.Resize(new SizeInt32(1600, 1000));
        _viewport.IsPresenting = true;
        await Settle(400);
        CheckPresented(3, 3, "window grown in the same moment");
        _viewport.IsPresenting = false;
        AppWindow.Resize(new SizeInt32(1100, 900));
        await Settle(400);
        Check(_viewport.CurrentPage == 3 && _viewport.ZoomMode == ZoomMode.FitWidth && Near(_viewport.Zoom, zoom, 1e-3) && Near(PageOnScreen(3).Y, 0, 14),
            $"presentation and full screen left together: page {_viewport.CurrentPage}, zoom {_viewport.Zoom:0.###} (was {zoom:0.###})");
        _viewport.ScrollByLines(1);
        await Settle(400);
        Check(Near(PageOnScreen(3).Y, -40, 14), $"scrolling works again ({PageOnScreen(3).Y:0.#})");
    }

    private async Task CheckPresentationBookAsync()
    {
        await ResetAsync(null, 0);
        _viewport.Spread = PageSpread.Book;
        _viewport.IsPresenting = true;
        (int First, int Last)[] rows = [(0, 0), (1, 2), (3, 4), (5, 5)];
        foreach (var (first, last) in rows)
        {
            await Settle(300);
            CheckPresented(first, last, "book");
            if (first == 1) Capture("31-presenting-book");
            _viewport.NextPage();
        }
        _viewport.PreviousPage();
        Check(_viewport.CurrentPage == 3, $"presenting, book: back to {_viewport.CurrentPage}");
        _viewport.GoToPage(2);
        Check(_viewport.CurrentPage == 1 && _viewport.CurrentRowLastPage == 2, "presenting, book: going to the right-hand page shows its spread");
        _viewport.Spread = PageSpread.TwoPage;
        await Settle(300);
        CheckPresented(2, 3, "book changed to facing pages");
        _viewport.Spread = PageSpread.Single;
        await Settle(300);
        CheckPresented(2, 2, "facing pages changed to single");
        _viewport.IsPresenting = false;
        await Settle(300);
        Check(_viewport.CurrentPage == 2, $"presentation left: page {_viewport.CurrentPage}");
    }

    private async Task CheckPresentationFromStartAsync(string path)
    {
        // Presenting is asked for before the view has ever been laid out.
        var doc = await PdfDocument.OpenAsync(path);
        var other = new PdfViewport { IsPresenting = true, Document = doc };
        other.RestoreAnchor(new ViewAnchor(3, 0, 0, 1.4, ZoomMode.Custom));
        doc.Release();
        var root = (Grid)Content;
        root.Children.Add(other);
        await Task.Delay(500);
        var page = other.PageToViewport(3, new PdfRect(0, 0, 792, 612))!.Value;
        Check(other.CurrentPage == 3 && Near(page.X, 0, 0.1) && Near(page.Width, other.ActualWidth, 0.2), $"presenting before the first layout: page {other.CurrentPage} at {page}");
        other.IsPresenting = false;
        await Task.Delay(300);
        Check(other.CurrentPage == 3 && Near(other.Zoom, 1.4, 1e-3), $"and left again: page {other.CurrentPage}, zoom {other.Zoom:0.###}");
        root.Children.Remove(other);
        other.Close();
    }

    // ───────────────────────── a new revision of the file ─────────────────────────

    // The fixture with its grey figure 100 pt further down, which leaves every byte offset valid.
    private static byte[] WithFigureMoved(byte[] pdf) => Patched(pdf, "72 300 468 300 re f", "72 200 468 300 re f");
    // Only the first three pages.
    private static byte[] WithThreePages(byte[] pdf)
        => Patched(pdf, "/Kids [6 0 R 7 0 R 8 0 R 9 0 R 10 0 R 11 0 R] /Count 6", "/Kids [6 0 R 7 0 R 8 0 R                    ] /Count 3");
    // The first page is a little taller, which moves everything after it.
    private static byte[] WithTallerPage(byte[] pdf) => Patched(pdf, "[0 0 612 792]", "[0 0 612 992]", onlyFirst: true);

    private static byte[] Patched(byte[] pdf, string from, string to, bool onlyFirst = false)
    {
        string text = Encoding.Latin1.GetString(pdf);
        int at = text.IndexOf(from, StringComparison.Ordinal);
        if (at < 0 || from.Length != to.Length || !onlyFirst && text.LastIndexOf(from, StringComparison.Ordinal) != at)
            throw new InvalidOperationException("this check needs the core probe's fixture.pdf");
        return Encoding.Latin1.GetBytes(text[..at] + to + text[(at + from.Length)..]);
    }

    private static async Task<bool> CanOpenExclusivelyAsync(string file, int withinMs)
    {
        for (var sw = Stopwatch.StartNew(); ;)
        {
            try { using var _ = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
            catch (IOException) when (sw.ElapsedMilliseconds < withinMs) { await Task.Delay(20); }
            catch (IOException) { return false; }
        }
    }

    /// <summary>Keeps the PDFium thread busy, so that the frames before the new tiles are there can be looked at.</summary>
    private static void Occupy(PdfDocument doc, int renders)
    {
        for (int i = 0; i < renders; i++)
            _ = doc.RenderAsync(new TileRequest(2, 6f, 0, 0, 3600, 4700), RenderPriority.Visible).ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result?.Dispose(); }, TaskScheduler.Default);
    }

    /// <summary>Watches page 2 change from the old figure to the moved one, counting frames.</summary>
    private async Task<(int Old, int New, int Blank, int Mixed)> WatchFigureAsync(int ms)
    {
        int old = 0, fresh = 0, blank = 0, mixed = 0;
        for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; await Task.Delay(5))
        {
            var shot = Grab();
            bool Dark(float y)
            {
                var r = _viewport.PageToViewport(2, new PdfRect(300, y, 1, 1))!.Value;
                return shot.Grey(r.X, r.Y) is >= 0 and < 200;
            }
            bool upper = Dark(240), both = Dark(400), lower = Dark(540);
            if (!both) blank++;
            else if (upper && !lower) old++;
            else if (lower && !upper) fresh++;
            else mixed++; // tile by tile, some old and some new
        }
        return (old, fresh, blank, mixed);
    }

    private async Task CheckReplaceAsync(string path)
    {
        byte[] original = await File.ReadAllBytesAsync(path);
        string Write(string name, byte[] bytes) { string f = Path.Combine(_outDir, name); File.WriteAllBytes(f, bytes); return f; }
        string a = Write("rev-a.pdf", original), b = Write("rev-b.pdf", WithFigureMoved(original)), c = Write("rev-c.pdf", WithThreePages(original)), d = Write("rev-d.pdf", WithTallerPage(original));

        async Task<PdfDocument> ShowAsync(string file)
        {
            var doc = await PdfDocument.OpenAsync(file);
            _viewport.Document = doc;
            doc.Release();
            return doc;
        }
        async Task<PdfDocument> ReplaceAsync(string file, int occupied = 0)
        {
            var doc = await PdfDocument.OpenAsync(file);
            _viewport.ReplaceDocument(doc);
            if (occupied > 0) Occupy(doc, occupied);
            doc.Release();
            return doc;
        }

        var first = await ShowAsync(a);
        await ResetAsync(0.8, 2);
        _viewport.ScrollByLines(1);
        _viewport.SelectAll();
        await Settle(500);
        var place = _viewport.GetAnchor();
        await ReplaceAsync(b, occupied: 6);
        var frames = await WatchFigureAsync(2500);
        Check(frames is { Blank: 0, Old: > 0, New: > 0 }, $"replaced: {frames.Old} frames of the old page, {frames.Mixed} between, {frames.New} of the new, {frames.Blank} blank");
        Check(await CanOpenExclusivelyAsync(a, 1000), "replaced: the old file is closed");
        Check(SamePlace(place, _viewport.GetAnchor(), 0.01) && !_viewport.HasSelection, $"replaced: {place} -> {_viewport.GetAnchor()}, selection gone");
        Check(_viewport.DiagnosticsSummary().Contains(" held=0 ") && !TileCache.Contains(new TileKey(first, 2, PageRotation.None, TileCache.PreviewScale, 0, 0)), "replaced: no old bitmap kept");
        Capture("40-replaced");

        // Again and again, faster than anything can be drawn.
        for (int i = 0; i < 5; i++) await ReplaceAsync(i % 2 == 0 ? a : b, occupied: 1);
        frames = await WatchFigureAsync(300);
        await ReplaceAsync(b, occupied: 3);
        var rest = await WatchFigureAsync(2500);
        Check(frames.Blank + rest.Blank == 0 && rest.New > 0 && _viewport.DiagnosticsSummary().Contains(" held=0 "), $"replaced six times in a row: {frames.Blank + rest.Blank} blank frames of {frames.Old + frames.New + frames.Mixed + rest.Old + rest.New + rest.Mixed}");
        Check(await CanOpenExclusivelyAsync(a, 1000), "replaced six times: the old file is closed");

        // The way it really happens: the same path, written over while it is open.
        string live = Write("live.pdf", original);
        await ShowAsync(live);
        await ResetAsync(null, 2);
        _viewport.Rotation = PageRotation.Quarter;
        _viewport.Spread = PageSpread.TwoPage;
        await Settle(400);
        place = _viewport.GetAnchor();
        await File.WriteAllBytesAsync(live, WithFigureMoved(original));
        var again = await _viewport.Document!.ReopenAsync();
        _viewport.ReplaceDocument(again);
        again.Release();
        await Settle(400);
        Check(SamePlace(place, _viewport.GetAnchor()) && _viewport is { Rotation: PageRotation.Quarter, Spread: PageSpread.TwoPage }
            && BoxAt(Grab(), 2, new PdfRect(72, 292, 468, 300), out _), $"reopened, turned, in a spread: {place} -> {_viewport.GetAnchor()}");

        // Other page sizes, fewer pages.
        await ShowAsync(a);
        await ResetAsync(1.3, 3);
        _viewport.ScrollByLines(4);
        await Settle(400);
        place = _viewport.GetAnchor();
        await ReplaceAsync(d);
        Check(SamePlace(place, _viewport.GetAnchor()), "replaced by one with a taller first page: anchor is right at once");
        await Settle(400);
        Check(SamePlace(place, _viewport.GetAnchor()), $"replaced by one with a taller first page: {place} -> {_viewport.GetAnchor()}");
        _viewport.GoToPage(5, animate: false);
        await Settle(300);
        await ReplaceAsync(c);
        await Settle(400);
        Check(_viewport.PageCount == 3 && _viewport.CurrentPage == 2 && Near(_viewport.Zoom, 1.3, 1e-3), $"replaced by one with three pages: page {_viewport.CurrentPage} of {_viewport.PageCount}, zoom {_viewport.Zoom:0.###}");

        // Before the view is ready: what is still to be restored has to survive.
        await ShowAsync(a);
        _viewport.RestoreAnchor(new ViewAnchor(4, 10, 120, 1.7, ZoomMode.Custom));
        await ReplaceAsync(d);
        await Settle(400);
        Check(SamePlace(new ViewAnchor(4, 10, 120, 1.7, ZoomMode.Custom), _viewport.GetAnchor()), $"replaced while still settling: {_viewport.GetAnchor()}");

        // While presenting.
        await ShowAsync(a);
        await ResetAsync(null, 2);
        _viewport.IsPresenting = true;
        await Settle(400);
        await ReplaceAsync(b, occupied: 3);
        frames = await WatchFigureAsync(1500);
        Check(frames is { Blank: 0, New: > 0 }, $"replaced while presenting: {frames.Old} old, {frames.Mixed} between, {frames.New} new, {frames.Blank} blank");
        CheckPresented(2, 2, "after a new revision");
        await ReplaceAsync(d);
        await Settle(300);
        CheckPresented(2, 2, "after one with other page sizes");
        _viewport.GoToPage(5);
        await ReplaceAsync(c);
        await Settle(300);
        CheckPresented(2, 2, "after one with fewer pages");
        _viewport.IsPresenting = false;
        await Settle(300);
        Check(_viewport.CurrentPage == 2 && _viewport.ZoomMode == ZoomMode.FitWidth, $"presentation left: page {_viewport.CurrentPage} {_viewport.ZoomMode}");
        await ShowAsync(path);
        Check(await CanOpenExclusivelyAsync(a, 1000) && await CanOpenExclusivelyAsync(b, 1000) && await CanOpenExclusivelyAsync(c, 1000) && await CanOpenExclusivelyAsync(d, 1000), "every revision is closed in the end");
    }

    private async Task CheckHiddenAsync(string path)
    {
        byte[] original = await File.ReadAllBytesAsync(path);
        string taller = Path.Combine(_outDir, "rev-e.pdf");
        await File.WriteAllBytesAsync(taller, WithTallerPage(original));
        var root = (Grid)Content;

        // A tab in the background: collapsed, and in the other round taken out of the tree.
        foreach (bool collapse in new[] { true, false })
        {
            await ResetAsync(1.5, 3);
            _viewport.ScrollByLines(4);
            await Settle(400);
            var place = _viewport.GetAnchor();
            if (collapse) _viewport.Visibility = Visibility.Collapsed; else root.Children.Remove(_viewport);
            await Task.Delay(200);
            string how = collapse ? "collapsed" : "out of the tree";
            Check(SamePlace(place, _viewport.GetAnchor()), $"{how}: anchor kept {_viewport.GetAnchor()}");
            var doc = await PdfDocument.OpenAsync(taller);
            _viewport.ReplaceDocument(doc);
            doc.Release();
            await Task.Delay(1200);
            Check(SamePlace(place, _viewport.GetAnchor()) && _viewport.CurrentPage == 3, $"{how}: and after a new revision, page {_viewport.CurrentPage}");
            if (collapse) _viewport.Visibility = Visibility.Visible; else root.Children.Add(_viewport);
            await Settle(500);
            Check(SamePlace(place, _viewport.GetAnchor()) && Near(PageOnScreen(3).Y, -place.Y * 4 / 3 * 1.5, 2), $"{how}: shown again {place} -> {_viewport.GetAnchor()}, page top at {PageOnScreen(3).Y:0.#}");

            if (collapse) _viewport.Visibility = Visibility.Collapsed; else root.Children.Remove(_viewport);
            await Task.Delay(100);
            _viewport.Spread = PageSpread.TwoPage;
            await Task.Delay(900);
            if (collapse) _viewport.Visibility = Visibility.Visible; else root.Children.Add(_viewport);
            await Settle(500);
            Check(_viewport.CurrentPage == 2 && _viewport.CurrentRowLastPage == 3, $"{how}: spread changed meanwhile, pages {_viewport.CurrentPage}-{_viewport.CurrentRowLastPage}");

            // Presenting the page being read, while the corner of the view still shows the one before.
            await ResetAsync(0.9, 2);
            _viewport.ScrollByLines(-3);
            await RestAsync();
            place = _viewport.GetAnchor();
            _viewport.IsPresenting = true;
            await RestAsync();
            if (collapse) _viewport.Visibility = Visibility.Collapsed; else root.Children.Remove(_viewport);
            await Task.Delay(150);
            int away = _viewport.CurrentPage;
            if (collapse) _viewport.Visibility = Visibility.Visible; else root.Children.Add(_viewport);
            await Settle(300);
            CheckPresented(2, 2, $"{how} and back");
            _viewport.IsPresenting = false;
            await RestAsync();
            Check(away == 2 && SamePlace(place, _viewport.GetAnchor()), $"{how} while presenting page {away}: afterwards {place} -> {_viewport.GetAnchor()}");

            var back = await PdfDocument.OpenAsync(path);
            _viewport.Document = back;
            back.Release();
        }
    }

    // ───────────────────────── files made for a check ─────────────────────────

    private static readonly PdfSize Letter = new(612, 792);

    /// <summary>A PDF of empty pages.</summary>
    private static byte[] Blank(params PdfSize[] pages)
    {
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        void Add(string body)
        {
            offsets.Add(pdf.Length);
            pdf.Append(offsets.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        Add("<< /Type /Catalog /Pages 2 0 R >>");
        Add($"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', Enumerable.Range(3, pages.Length).Select(i => $"{i} 0 R"))}] >>");
        foreach (var size in pages) Add(FormattableString.Invariant($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size.Width} {size.Height}] >>"));
        int table = pdf.Length;
        pdf.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (int at in offsets) pdf.Append($"{at:0000000000} 00000 n \n");
        pdf.Append($"trailer << /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    private string BlankFile(string name, int pages)
    {
        string file = Path.Combine(_outDir, name);
        File.WriteAllBytes(file, Blank([.. Enumerable.Repeat(Letter, pages)]));
        return file;
    }

    private async Task ShowAsync(string file)
    {
        var doc = await PdfDocument.OpenAsync(file);
        _viewport.Document = doc;
        doc.Release();
    }

    private async Task ReplaceAsync(string file)
    {
        var doc = await PdfDocument.OpenAsync(file);
        _viewport.ReplaceDocument(doc);
        doc.Release();
    }

    /// <summary>A view made as a tab or a preview card is: told what to show first, and shown afterwards.</summary>
    private async Task WithNewViewAsync(string file, PageRotation rotation, Action<PdfViewport> before, Action<PdfViewport> check)
    {
        var doc = await PdfDocument.OpenAsync(file);
        var view = new PdfViewport { Document = doc, Rotation = rotation };
        doc.Release();
        before(view);
        var root = (Grid)Content;
        root.Children.Add(view);
        await Task.Delay(200);
        await RestAsync(view);
        check(view);
        root.Children.Remove(view);
        view.Close();
    }

    // ───────────────────────── moving on from where the view is going ─────────────────────────

    private async Task CheckInterruptedAsync(string path)
    {
        string eight = BlankFile("eight.pdf", 8), two = BlankFile("two.pdf", 2);
        foreach (var (what, act) in new (string, Func<Task>)[]
        {
            ("turned", () => { _viewport.Rotation = PageRotation.Quarter; return Task.CompletedTask; }),
            ("made a spread", () => { _viewport.Spread = PageSpread.TwoPage; return Task.CompletedTask; }),
            ("made compact", () => { _viewport.IsCompact = true; return Task.CompletedTask; }),
            ("replaced", () => ReplaceAsync(two)),
            ("scrolled", () => { _viewport.ScrollByLines(1); return Task.CompletedTask; }),
            ("sent to another page", () => { _viewport.GoToPage(0); return Task.CompletedTask; }),
        })
        {
            await ShowAsync(eight);
            await ResetAsync(1, 1);
            _viewport.SetZoom(2);
            await Task.Delay(50);
            double early = _viewport.Zoom;
            await act();
            await RestAsync();
            Check(Near(_viewport.Zoom, 2, 1e-3), $"{what} while zooming to 200 % (at {early:0.##}): {_viewport.Zoom:0.###}");
            _viewport.IsCompact = false;
        }

        await ShowAsync(eight);
        await ResetAsync(1, 2);
        _viewport.ScrollByLines(-3); // the corner is on page 1, page 2 is being read
        await RestAsync();
        _viewport.SetZoom(1.5);
        await Task.Delay(50);
        _viewport.Spread = PageSpread.TwoPage;
        await RestAsync();
        Check(Near(_viewport.Zoom, 1.5, 1e-3) && _viewport.CurrentPage == 2, $"made a spread while zooming, the corner on another page: {_viewport.Zoom:0.###}, page {_viewport.CurrentPage}");

        await ResetAsync(1);
        double y = PageOnScreen(0).Y;
        _viewport.ScrollByLines(10);
        await Task.Delay(30);
        await ReplaceAsync(two);
        await RestAsync();
        Check(Near(y - PageOnScreen(0).Y, 400), $"replaced while scrolling: arrives all the same ({y - PageOnScreen(0).Y:0.#} of 400)");

        await ResetAsync(null, 1);
        _viewport.SetZoom(2);
        await Task.Delay(30);
        _viewport.FitWidth();
        double fit = _viewport.Zoom;
        await RestAsync();
        Check(_viewport.ZoomMode == ZoomMode.FitWidth && Near(_viewport.Zoom, fit, 1e-3) && Near(PageOnScreen(1).Right, ViewWidth, 40), $"fitted while zooming: {_viewport.Zoom:0.###}");

        // Steps that come faster than frames.
        await ShowAsync(path);
        foreach (bool smooth in new[] { false, true })
        {
            await ResetAsync(1);
            _viewport.SmoothScrolling = smooth;
            y = PageOnScreen(0).Y;
            _viewport.ScrollByLines(3); _viewport.ScrollByLines(3);
            double asked = y - PageOnScreen(0).Y;
            await RestAsync();
            Check(Near(y - PageOnScreen(0).Y, 240) && (smooth || Near(asked, 240)), $"two steps at once, smooth={smooth}: scrolled by {y - PageOnScreen(0).Y:0.#} of 240");
            await ResetAsync(1);
            _viewport.SmoothScrolling = smooth;
            _viewport.ZoomIn(); _viewport.ZoomIn();
            await RestAsync();
            double zoomedIn = _viewport.Zoom;
            _viewport.ZoomOut(); _viewport.ZoomOut(); _viewport.ZoomOut();
            await RestAsync();
            Check(Near(zoomedIn, 1.25, 1e-3) && Near(_viewport.Zoom, 0.9, 1e-3), $"two steps in and three out at once, smooth={smooth}: {zoomedIn:0.###}, {_viewport.Zoom:0.###}");
        }

        // The same moment as a change of layout, which the ScrollViewer hears of a layout pass later.
        string many = BlankFile("many.pdf", 1000);
        foreach (bool hidden in new[] { true, false })
        {
            await ShowAsync(eight);
            await ResetAsync(1, 7);
            _viewport.ScrollToEnd();
            await RestAsync();
            if (hidden) { _viewport.Visibility = Visibility.Collapsed; await Task.Delay(100); }
            await ReplaceAsync(many);
            if (hidden) { await Task.Delay(900); _viewport.Visibility = Visibility.Visible; }
            _viewport.GoTo(new PdfDestination(500, null, 300));
            await RestAsync();
            var target = _viewport.PageToViewport(500, new PdfRect(0, 300, 0, 0))!.Value;
            Check(_viewport.CurrentPage == 500 && Near(target.Y, 8, 2), $"replaced by a longer one{(hidden ? " while hidden, shown" : "")} and sent on at once: page {_viewport.CurrentPage}, target at {target.Y:0.#}");
        }
        await ShowAsync(path);
        await ResetAsync();
    }

    private async Task CheckReturnAsync()
    {
        // The corner of a view is not a point to be brought into view: going back puts it into the corner again.
        foreach (double zoom in new[] { 1.0, 3.0 })
            foreach (var rotation in Rotations)
                foreach (double lines in new[] { 0, 8.5, 48 })
                {
                    await ResetAsync(zoom, 1);
                    _viewport.SmoothScrolling = false;
                    _viewport.Rotation = rotation;
                    _viewport.GoToPage(1);
                    _viewport.ScrollByLines(lines);
                    _viewport.ScrollHorizontallyByLines(-1000);
                    _viewport.ScrollHorizontallyByLines(8);
                    await RestAsync();
                    var view = _viewport.GetAnchor();
                    var was = PageOnScreen(view.PageIndex);
                    _viewport.GoToPage(5);
                    _viewport.ScrollHorizontallyByLines(-1000);
                    await RestAsync();
                    _viewport.ReturnTo(view);
                    await RestAsync();
                    var now = PageOnScreen(view.PageIndex);
                    Check(Near(now.X, was.X) && Near(now.Y, was.Y) && SamePlace(view, _viewport.GetAnchor()),
                        $"{rotation} at {zoom:0%}, {lines} lines into page 1: back lands ({was.X - now.X:0.#},{was.Y - now.Y:0.#}) away from {view}");
                }
        _viewport.SmoothScrolling = true;

        // Turned in between, the corner is somewhere else on screen: what was being read must be in view.
        foreach (double zoom in new[] { 1.0, 2.0 })
            foreach (var rotation in new[] { PageRotation.Quarter, PageRotation.Half, PageRotation.ThreeQuarter })
            {
                await ResetAsync(zoom, 3);
                _viewport.ScrollByLines(5);
                await RestAsync();
                var view = _viewport.GetAnchor();
                _viewport.Rotation = rotation;
                _viewport.GoToPage(5, animate: false);
                await RestAsync();
                _viewport.ReturnTo(view, animate: false);
                await RestAsync();
                // The line below the old corner, and a little of what followed it.
                var text = _viewport.PageToViewport(view.PageIndex, new PdfRect(Math.Max(0, view.X) + 5, view.Y + 2, 60, 60))!.Value;
                bool shown = text.X >= -1 && text.Y >= -1 && text.Right <= ViewWidth + 1 && text.Bottom <= ViewHeight + 1;
                Check(shown, $"turned to {rotation} at {zoom:0%} and back: what followed the corner is at ({text.X:0},{text.Y:0}) {text.Width:0}x{text.Height:0}");
            }

        await ResetAsync(null, 2);
        _viewport.FitPage();
        await RestAsync();
        var fitted = _viewport.GetAnchor();
        double y = PageOnScreen(2).Y;
        _viewport.GoToPage(4);
        await RestAsync();
        _viewport.ReturnTo(fitted);
        await RestAsync();
        Check(Near(PageOnScreen(2).Y, y) && _viewport.ZoomMode == ZoomMode.FitPage, $"back to a fitted page: at {y:0.#} -> {PageOnScreen(2).Y:0.#}");
        _viewport.SetZoom(2, animate: false);
        _viewport.ReturnTo(fitted);
        await RestAsync();
        Check(Near(PageOnScreen(2).Y, 0) && Near(_viewport.Zoom, 2, 1e-3), $"back to it at 200 %: page top at {PageOnScreen(2).Y:0.#}, zoom {_viewport.Zoom:0.##}");
    }

    /// <summary>Tiles that were finished for the way the pages lay before arrive after the turn. An exception there ends the process.</summary>
    private async Task CheckTurnedWhileDrawingAsync(string path)
    {
        await ShowAsync(BlankFile("eight.pdf", 8));
        int turns = 0;
        foreach (int lead in new[] { 0, 8, 16, 24, 32, 48, 64, 96 })
        {
            await ResetAsync(2.0 + turns * 0.01, 0); // a scale of its own, so that nothing is drawn already
            _viewport.GoTo(new PdfDestination(1 + turns % 7, null, 780), animate: false);
            await Task.Delay(lead);
            Thread.Sleep(150); // the tiles get ready while nothing can take them
            _viewport.Rotation = PageRotation.Quarter;
            await RestAsync();
            turns++;
        }
        Check(turns == 8, $"turned while pages were being drawn, {turns} times");
        await ShowAsync(path);
        await ResetAsync();
    }

    private async Task CheckPinchAfterJumpAsync()
    {
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var scroller = (ScrollViewer)typeof(PdfViewport).GetField("_sv", Hidden)!.GetValue(_viewport)!;
        void Raise(string handler) => typeof(PdfViewport).GetMethod(handler, Hidden)!.Invoke(_viewport, [null, new object()]);
        foreach (int lead in new[] { 0, 10, 200 })
        {
            await ResetAsync(null, 1);
            _viewport.GoToPage(3, animate: false);
            await Task.Delay(lead);
            // What a touchpad does to the ScrollViewer: the announcement, then a view nobody asked for here.
            Raise("OnDirectManipulationStarted");
            await Task.Delay(150);
            float zoom = scroller.ZoomFactor;
            for (int i = 0; i < 12; i++)
            {
                scroller.ChangeView(null, null, zoom *= 1.03f, true);
                await Task.Delay(16);
            }
            await Task.Delay(50); // the next request would take the place of one that is still under way
            Raise("OnDirectManipulationCompleted");
            scroller.ChangeView(null, scroller.VerticalOffset + 1, null, true);
            await Task.Delay(400);
            Check(_viewport.ZoomMode == ZoomMode.Custom && Near(_viewport.Zoom, zoom, 1e-2),
                $"pinch {lead} ms after a jump: {_viewport.ZoomMode} at {_viewport.Zoom:0.###} of {zoom:0.###}");
        }
    }

    private async Task CheckArrowsAsync()
    {
        // Page 3 is wider than the others, which makes room to scroll beside every page.
        await ResetAsync(1.2, 1);
        var page = PageOnScreen(1);
        _viewport.HandleKey(VirtualKey.Right, false, false, false);
        await RestAsync();
        int next = _viewport.CurrentPage;
        _viewport.HandleKey(VirtualKey.Left, false, false, false);
        await RestAsync();
        _viewport.HandleKey(VirtualKey.Left, false, false, false);
        await RestAsync();
        Check(_viewport.CanScrollHorizontally && page.X >= -1 && page.Right <= ViewWidth + 1 && next == 2 && _viewport.CurrentPage == 0,
            $"arrows, page 1 in view from {page.X:0} to {page.Right:0} of {ViewWidth:0}: Right goes to page {next}, Left twice to {_viewport.CurrentPage}");

        // The wide page itself: over to its edge first.
        await ResetAsync(1.2, 3);
        _viewport.ScrollHorizontallyByLines(-1000);
        await RestAsync();
        int presses = 0;
        bool edge = false;
        for (; _viewport.CurrentPage == 3 && presses < 10; presses++)
        {
            edge = PageOnScreen(3).Right <= ViewWidth + 1;
            _viewport.HandleKey(VirtualKey.Right, false, false, false);
            await RestAsync();
        }
        Check(presses > 1 && edge && _viewport.CurrentPage == 4, $"arrows, the wide page: {presses} times Right to page {_viewport.CurrentPage}, its edge seen before={edge}");

        // A spread is read as a whole, however far the glide has got.
        await ResetAsync(1.2, 0);
        _viewport.Spread = PageSpread.TwoPage;
        await RestAsync();
        _viewport.ScrollHorizontallyByLines(-1000);
        for (presses = 0; _viewport.CurrentPage == 0 && presses < 20; presses++)
        {
            edge = PageOnScreen(1).Right <= ViewWidth + 1;
            _viewport.HandleKey(VirtualKey.Right, false, false, false);
            await RestAsync();
        }
        Check(presses > 3 && edge && _viewport.CurrentPage == 2, $"arrows, a spread: {presses} times Right to page {_viewport.CurrentPage}, its edge seen before={edge}");
        await ResetAsync();
    }

    private async Task CheckSlowRevisionAsync(string path)
    {
        byte[] original = await File.ReadAllBytesAsync(path);
        string moved = Path.Combine(_outDir, "rev-f.pdf");
        await File.WriteAllBytesAsync(moved, WithFigureMoved(original));
        await ResetAsync(0.8, 2);
        await Settle(300);
        var old = _viewport.Document!;
        bool Kept(int page) => TileCache.Contains(new TileKey(old, page, PageRotation.None, TileCache.PreviewScale, 0, 0));
        var doc = await PdfDocument.OpenAsync(moved);
        _viewport.ReplaceDocument(doc);
        using var stop = new CancellationTokenSource();
        for (int i = 0; i < 400; i++)
            _ = doc.RenderAsync(new TileRequest(2, 6f, 0, 0, 3600, 4700), RenderPriority.Visible, stop.Token)
                .ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result?.Dispose(); }, TaskScheduler.Default);
        doc.Release();
        var frames = await WatchFigureAsync(3000);
        bool kept = Kept(2);
        _viewport.GoToPage(5, animate: false);
        await RestAsync();
        bool gone = !Kept(2) && !Kept(1);
        stop.Cancel();
        _viewport.GoToPage(2, animate: false);
        await Settle(400);
        var after = await WatchFigureAsync(200);
        Check(frames is { Blank: 0, Old: > 0, New: 0 } && kept && after is { New: > 0, Old: 0, Blank: 0 } && _viewport.DiagnosticsSummary().Contains(" held=0 "),
            $"a revision that takes 3 s to draw: {frames.Old} frames of the old page, {frames.Blank} blank, then {after.New} of the new");
        Check(gone, "a revision that takes 3 s to draw: the old bitmaps of a page left behind are gone");
        await ShowAsync(path);
        await ResetAsync();
    }

    private async Task CheckSentBeforeShownAsync(string path)
    {
        string eight = BlankFile("eight.pdf", 8);
        foreach (var rotation in Rotations)
        {
            await WithNewViewAsync(eight, rotation, v => { v.RestoreAnchor(new ViewAnchor(1, 0, 0, 1.5, ZoomMode.Custom)); v.GoToPage(3); }, v =>
                Check(v.CurrentPage == 3 && Near(PageOnScreen(3, v).Y, 0, 14) && Near(v.Zoom, 1.5, 1e-3) && v.ZoomMode == ZoomMode.Custom,
                    $"{rotation}: sent to page 3 before it was shown: page {v.CurrentPage}, its top at {PageOnScreen(3, v).Y:0.#}, zoom {v.Zoom:0.##} {v.ZoomMode}"));
            await WithNewViewAsync(eight, rotation, v => v.RestoreAnchor(new ViewAnchor(3, 0, 0, 1, ZoomMode.FitWidth)), v =>
                Check(v.CurrentPage == 3 && Near(PageOnScreen(3, v).Y, 0, 2), $"{rotation}: opened on page 3: page {v.CurrentPage}, its top at {PageOnScreen(3, v).Y:0.#}"));
            await WithNewViewAsync(eight, rotation, v => { v.FitPage(); v.GoToPage(3); }, v =>
                Check(v.CurrentPage == 3 && v.ZoomMode == ZoomMode.FitPage && Near(PageOnScreen(3, v).Y, ViewHeight - PageOnScreen(3, v).Bottom), $"{rotation}: fitted and sent to page 3: at {PageOnScreen(3, v).Y:0.#}"));
            var layout = new PageLayout(Enumerable.Repeat(Letter, 8).ToArray(), 16, 12, PageSpread.Single, rotation);
            var corner = layout.ToPage(4, new Point(layout.Left(4) + 40, layout.Top(4) + 100));
            var view = new ViewAnchor(4, corner.X, corner.Y, 3, ZoomMode.Custom) { Rotation = rotation };
            await WithNewViewAsync(eight, rotation, v => { v.RestoreAnchor(new ViewAnchor(1, 0, 0, 2, ZoomMode.Custom)); v.ReturnTo(view); }, v =>
                Check(SamePlace(view with { Zoom = 2 }, v.GetAnchor()), $"{rotation}: back to a view before it was shown: {v.GetAnchor()}"));

            // As a preview card does it.
            foreach (var (x, y) in new (float?, float?)[] { (null, null), (0, 0), (72, 300), (72, 700) })
                await WithNewViewAsync(eight, rotation, v => { v.IsCompact = true; v.Width = 420; v.Height = 300; v.GoTo(new PdfDestination(3, x, y), animate: false); }, v =>
                {
                    // The point itself and two lines on: down the page, wherever that is on the screen.
                    var at = v.PageToViewport(3, new PdfRect(x ?? 0, y ?? 0, 0, 0))!.Value;
                    var on = v.PageToViewport(3, new PdfRect(x ?? 0, (y ?? 0) + 30, 0, 0))!.Value;
                    var page = PageOnScreen(3, v);
                    bool Seen(Rect r) => r.X > -1 && r.Y > -1 && r.X < v.ActualWidth + 1 && r.Y < v.ActualHeight + 1;
                    bool ok = y is null ? Near(page.Y, 0, 8) : Seen(at) && Seen(on);
                    Check(ok, $"{rotation}: preview of ({x},{y}) on page 3, which is at {page.Y:0} to {page.Bottom:0} of {v.ActualHeight:0}: the point at ({at.X:0},{at.Y:0}), what follows at ({on.X:0},{on.Y:0})");
                });
        }
    }

    private async Task CheckFittedPageAsync(string path)
    {
        await ShowAsync(BlankFile("eight.pdf", 8));
        // Panes with room for more than one page above another; in the second, for more than two.
        foreach (var (w, h) in new[] { (600, 1000), (330, 1000) })
        {
            await ResizeAsync(w, h);
            await ResetAsync(null, 0);
            _viewport.FitPage();
            await RestAsync();
            var down = new List<int> { _viewport.CurrentPage };
            while (PageOnScreen(7).Bottom > ViewHeight + 1 && down.Count < 12) { _viewport.NextPage(); await RestAsync(); down.Add(_viewport.CurrentPage); }
            var up = new List<int> { _viewport.CurrentPage };
            while (PageOnScreen(0).Y < -1 && up.Count < 12) { _viewport.PreviousPage(); await RestAsync(); up.Add(_viewport.CurrentPage); }
            // At either end the last press may only bring the rest of that page into view.
            bool Steady(List<int> pages, int step) => pages.Count is > 5 and < 12
                && pages.Zip(pages.Skip(1)).Select((p, i) => p.Second - p.First == step || i == pages.Count - 2 && p.Second == p.First).All(ok => ok);
            Check(Steady(down, 1) && Steady(up, -1), $"fitted page in a pane {ViewWidth:0}x{ViewHeight:0}: next {string.Join(' ', down)}, previous {string.Join(' ', up)}");
            _viewport.RestoreAnchor(new ViewAnchor(3, 0, 0, 1, ZoomMode.FitPage));
            await RestAsync();
            _viewport.NextPage();
            await RestAsync();
            int next = _viewport.CurrentPage;
            _viewport.PreviousPage();
            await RestAsync();
            Check(next == 4 && _viewport.CurrentPage == 3, $"page 3 fitted: next goes to {next}, previous back to {_viewport.CurrentPage}");
            _viewport.NextPage(); _viewport.NextPage(); _viewport.PreviousPage();
            await RestAsync();
            Check(_viewport.CurrentPage == 4 && Near(PageOnScreen(4).Y, ViewHeight - PageOnScreen(4).Bottom), $"fitted page: two on and one back at once, page {_viewport.CurrentPage} at {PageOnScreen(4).Y:0.#}");
        }
        await ResizeAsync(1100, 900);

        // A fitted page has no corner, which must not be taken for the point (0, 0): upside down that is its end.
        foreach (var rotation in Rotations)
        {
            await ResetAsync(null, 3);
            _viewport.Rotation = rotation;
            _viewport.FitPage();
            await RestAsync();
            _viewport.RestoreAnchor(_viewport.GetAnchor());
            _viewport.FitWidth();
            await RestAsync();
            int width = _viewport.CurrentPage;
            _viewport.FitPage();
            await RestAsync();
            _viewport.RestoreAnchor(_viewport.GetAnchor());
            _viewport.SetZoom(1);
            await RestAsync();
            Check(width == 3 && _viewport.CurrentPage == 3, $"{rotation}: a fitted page still being restored, then fit width: page {width}; then 100 %: page {_viewport.CurrentPage}");
        }
        await ShowAsync(path);
        await ResetAsync();
    }

    private async Task CheckFewPagesAsync(string path)
    {
        string eight = BlankFile("eight.pdf", 8), two = BlankFile("two.pdf", 2), one = BlankFile("one.pdf", 1), none = BlankFile("none.pdf", 0);
        await ShowAsync(two);
        await ResetAsync(0.3); // all of it in view, so nothing moves and the turns belong together
        _viewport.Rotation = PageRotation.Quarter; // around the second page, which will be gone
        await RestAsync();
        await ReplaceAsync(one);
        await RestAsync();
        _viewport.Rotation = PageRotation.Half;
        await RestAsync();
        Check(_viewport.CurrentPage == 0 && InView(PageOnScreen(0)), "turned, replaced by one with a single page, turned on");

        await ShowAsync(eight);
        await ResetAsync(null, 2);
        _viewport.IsPresenting = true;
        await RestAsync();
        await ReplaceAsync(none);
        foreach (var key in new[] { VirtualKey.PageDown, VirtualKey.PageUp, VirtualKey.Home, VirtualKey.End, VirtualKey.Space }) _viewport.HandleKey(key, false, false, false);
        _viewport.GoToPage(1);
        _viewport.MoveRuler(1);
        Check(_viewport.PageCount == 0 && _viewport.CurrentPage == 0, "presenting a file without pages: every key is harmless");
        await ReplaceAsync(eight);
        await Settle(300);
        CheckPresented(0, 0, "with pages again");
        _viewport.IsPresenting = false;
        await RestAsync();
        await ReplaceAsync(none);
        foreach (var key in new[] { VirtualKey.PageDown, VirtualKey.Right, VirtualKey.Left, VirtualKey.Home, VirtualKey.End }) _viewport.HandleKey(key, false, false, false);
        await ReplaceAsync(eight);
        await RestAsync();
        Check(_viewport.PageCount == 8 && InView(PageOnScreen(0)), "and the same without presenting");
        await ShowAsync(path);
        await ResetAsync();
    }

    // ───────────────────────── a surface near the limit ─────────────────────────

    private async Task CheckLongAsync(string path)
    {
        string long10 = BlankFile("long.pdf", 10_000), long2 = BlankFile("long2.pdf", 2_000);
        foreach (var (what, file, zoom, act) in new (string, string, double, Func<Task>)[]
        {
            ("10,000 pages, turned", long10, 4, () => { _viewport.Rotation = PageRotation.Quarter; return Task.CompletedTask; }),
            ("10,000 pages, made a spread", long10, 4, () => { _viewport.Spread = PageSpread.TwoPage; return Task.CompletedTask; }),
            ("10,000 pages, replaced by six", long10, 4, () => ReplaceAsync(path)),
            ("2,000 pages, made a spread", long2, 8, () => { _viewport.Spread = PageSpread.TwoPage; return Task.CompletedTask; }),
            ("six pages, replaced by 10,000", path, 4, () => ReplaceAsync(long10)),
            ("six pages, then another file of 10,000", path, 4, () => ShowAsync(long10)),
        })
        {
            await ShowAsync(file);
            await ResetAsync(zoom, 1);
            string outcome = "";
            try { await act(); }
            catch (Exception ex) { outcome = " " + ex.GetType().Name; }
            await RestAsync();
            await Task.Delay(200); // the sharper scale follows the layout
            // The scale is the zoom, or as much of it as fits the surface.
            var part = _viewport.DiagnosticsSummary().Split(' ').Select(p => p.Split('=')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
            double longest = part["layout"].Trim('(', ')').Split('x').Max(Number) * Number(part["rasterScale"]);
            double expected = Math.Min(_viewport.Zoom, 14_000_000 / longest);
            Check(outcome == "" && Near(Number(part["dpiScale"]) / expected, 1, 2e-3), $"{what} at {zoom:0%}:{outcome} drawn at {part["dpiScale"]} of {expected:0.####}");
        }

        // Offsets are floats, coarse this far down.
        await ResetAsync(4, 9_980);
        _viewport.SmoothScrolling = false;
        int steps = 0;
        for (int page = _viewport.CurrentPage; steps < 15; steps++)
        {
            _viewport.NextPage();
            await RestAsync();
            if (_viewport.CurrentPage != ++page) break;
        }
        for (int page = _viewport.CurrentPage; steps is >= 15 and < 30; steps++)
        {
            _viewport.PreviousPage();
            await RestAsync();
            if (_viewport.CurrentPage != --page) break;
        }
        Check(steps == 30, $"page by page near the end of 10,000 pages at 400 %: {steps} of 30 steps right");
        await ShowAsync(path);
        await ResetAsync();
    }
}
