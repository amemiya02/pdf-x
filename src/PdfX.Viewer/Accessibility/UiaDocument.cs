using System.Diagnostics;
using PdfX.Core;
using PdfX.Core.Engine;

namespace PdfX.Viewer.Accessibility;

/// <summary>
/// The pages of one document, as a single text, with the links and highlights near the view as elements in
/// it. It stands below the viewport's automation peer and lives as long as the viewport shows the document.
/// </summary>
[WinRT.WinRTExposedType(typeof(Interfaces))]
internal sealed class UiaDocument : UiaElement, ITextProvider2, IScrollProvider
{
    private sealed class Interfaces() : ExposedInterfaces(typeof(IRawElementProviderSimple), typeof(IRawElementProviderFragment),
        typeof(ITextProvider), typeof(ITextProvider2), typeof(IScrollProvider));

    // A page can wait behind the drawing of one that takes long. UI Automation itself gives up after 20 s.
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(10);
    private const int ManyPages = 20;

    private readonly PdfDocument _document;
    private readonly XamlFragment _parent;
    private readonly int[] _runtimeId;
    private readonly LruCache<int, AccessiblePage> _pages = new(16);
    private readonly LruCache<int, UiaMark[]> _marks = new(32);
    private readonly Dictionary<string, int> _highlightNumbers = [];
    private volatile IReadOnlyList<ViewportHighlight> _highlights;
    private volatile AccessibilityStrings _strings;
    private int _marksVersion;      // counts what makes the marks others
    private int _loadingMarks = -1; // the page whose marks were last asked for in passing
    private volatile PdfViewport? _view;
    private volatile NearPages _near = new(0, -1, 0);

    private sealed record NearPages(int First, int Last, long Ticks);

    public UiaDocument(PdfViewport view, int number, PdfDocument document, XamlFragment parent, IReadOnlyList<ViewportHighlight> highlights)
    {
        _view = view;
        _document = document;
        _parent = parent;
        _highlights = highlights;
        _strings = view.AccessibilityStrings;
        _runtimeId = [UiaId.AppendRuntimeId, 0x504446, number];
        Text = new AccessibleText(document.PageCount, ReadPage);
    }

    public AccessibleText Text { get; }
    public AccessibilityStrings Strings => _strings;

    public PdfViewport View => _view ?? throw Uia.NotAvailable();

    /// <summary>Asks the viewport on its thread, unless it has gone on to another document by then.</summary>
    public T OnUi<T>(Func<PdfViewport, T> ask) => View.OnUi(v => _view is null ? throw Uia.NotAvailable() : ask(v));

    /// <summary>
    /// From now on every request is refused. A client may hold on to this for long, so it lets go of what
    /// is large, or leads back to the tab. UI thread.
    /// </summary>
    public void Close()
    {
        _view = null;
        _strings = new AccessibilityStrings();
        _highlights = [];
        _pages.Clear();
        ForgetMarks();
    }

    public void SetHighlights(IReadOnlyList<ViewportHighlight> highlights)
    {
        _highlights = highlights;
        ForgetMarks();
    }

    /// <summary>To be called when the links or highlights of a page have become others.</summary>
    public void ForgetMarks()
    {
        Interlocked.Increment(ref _marksVersion);
        _marks.Clear();
    }

    // ───────────────────────────── pages ─────────────────────────────

    public AccessiblePage Page(int page) => ReadPage(page, false);

    private AccessiblePage ReadPage(int number, bool oneOfMany)
    {
        _ = View;
        if (_pages.TryGet(number, out var known)) return known;
        var priority = oneOfMany ? RenderPriority.Thumbnail : RenderPriority.Visible;
        var text = Await(() => _document.GetPageTextAsync(number, priority, cache: !oneOfMany, CancellationToken.None));
        var page = new AccessiblePage(text, Strings.PageWithoutText);
        if (!oneOfMany && text is not null) _pages.Add(number, page);
        return page;
    }

    /// <summary>What PDFium finds, or null if it fails at it. Waits, though never on the UI thread.</summary>
    private T? Await<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            var task = read();
            if (!task.IsCompleted && View.IsUiThread) throw Uia.TookTooLong();
            return task.Wait(PageTimeout) ? task.Result : throw Uia.TookTooLong();
        }
        catch (AggregateException e) when (e.InnerException is OperationCanceledException or ObjectDisposedException) { throw Uia.NotAvailable(); }
        catch (ObjectDisposedException) { throw Uia.NotAvailable(); }
        catch (AggregateException) { return null; } // a damaged page
    }

    // ───────────────────────────── links and highlights ─────────────────────────────

    /// <summary>The links and highlights of a page, in reading order.</summary>
    public UiaMark[] Marks(int number)
    {
        if (_marks.TryGet(number, out var known)) return known;

        int version = Volatile.Read(ref _marksVersion);
        var highlights = _highlights;
        var page = Page(number);
        var found = new List<UiaMark>();
        int count = 0;
        void AddLink(LinkTarget link)
        {
            var (start, end) = page.TextUnder((PdfRect[])[link.Bounds]);
            string text = Flatten(page.Source?.Text[start..end]);
            found.Add(new UiaMark(this, number, count++, start, end, (PdfRect[])[link.Bounds], text, link));
        }

        var links = Await(() => _document.GetLinksAsync(number));
        foreach (var link in links ?? [])
            if (link.Target is not null || !string.IsNullOrEmpty(link.Uri))
                AddLink(new LinkTarget { Page = number, Bounds = link.Bounds, Target = link.Target, Uri = link.Uri });
        // Those the viewport recognises by itself. That can take it a while: it calls ForgetMarks when it has some.
        foreach (var r in OnUi(v => v.ReferencesOn(number)) ?? [])
            AddLink(new LinkTarget { Page = number, Bounds = r.SourceBounds, Destination = r.Destination, Label = r.Label, Focus = r.FocusRect, Smart = true });

        foreach (var h in highlights)
        {
            if (h.PageIndex != number) continue;
            var (start, end) = page.TextUnder(h.Rects);
            found.Add(new UiaMark(this, number, -NumberOf(h.Id), start, end, h.Rects,
                Strings.Highlight(Flatten(h.Text ?? page.Source?.Text[start..end]), Flatten(h.Note)), null));
        }

        var marks = found.OrderBy(m => m.Start).ThenByDescending(m => m.End).ToArray();
        if (links is not null && _pages.TryGet(number, out _)) _marks.Add(number, marks); // or the file may be out of reach for now
        if (version != Volatile.Read(ref _marksVersion)) _marks.Clear(); // they may be the ones from before
        return marks;
    }

    private int NumberOf(string highlight)
    {
        lock (_highlightNumbers)
        {
            if (!_highlightNumbers.TryGetValue(highlight, out int number)) _highlightNumbers[highlight] = number = _highlightNumbers.Count + 1;
            return number;
        }
    }

    private static string Flatten(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// The elements in the tree: those of the pages in view and of the rows beside it. Clients like to walk
    /// the whole tree, which must not mean reading thousands of pages. Text ranges lead to the others.
    /// </summary>
    private IEnumerable<UiaMark> NearMarks(bool backwards = false)
    {
        var near = Near();
        for (int i = 0; i <= near.Last - near.First; i++)
        {
            var marks = Marks(backwards ? near.Last - i : near.First + i);
            for (int j = 0; j < marks.Length; j++) yield return marks[backwards ? marks.Length - 1 - j : j];
        }
    }

    private NearPages Near()
    {
        var near = _near;
        // A walk through the tree asks for this at every step.
        if (near.Ticks != 0 && Stopwatch.GetElapsedTime(near.Ticks).TotalMilliseconds < 250) return near;
        var (first, last) = OnUi(v => v.PagesNearView());
        return _near = new NearPages(first, last, Stopwatch.GetTimestamp());
    }

    /// <summary>The element before or after one of a page; null at the end of the tree.</summary>
    public UiaMark? Beside(UiaMark mark, bool next)
    {
        var near = Near();
        int page = mark.Page;
        var marks = Marks(page);
        int i = Array.FindIndex(marks, m => m.Number == mark.Number);
        if (i < 0) return null; // it has been removed
        i += next ? 1 : -1;
        while (i < 0 || i >= marks.Length)
        {
            page += next ? 1 : -1;
            if (page < near.First || page > near.Last) return null;
            marks = Marks(page);
            i = next ? 0 : marks.Length - 1;
        }
        return marks[i];
    }

    /// <summary>The links and highlights that share text with a range. For a long one only those that are in the tree.</summary>
    public List<UiaMark> MarksIn(TextPos start, TextPos end)
    {
        int first = start.Page, last = end.Index > 0 ? end.Page : end.Page - 1;
        if (last - first >= ManyPages)
        {
            var near = Near();
            first = Math.Max(first, near.First);
            last = Math.Min(last, near.Last);
        }
        var found = new List<UiaMark>();
        for (int p = first; p <= last; p++)
            foreach (var mark in Marks(p))
                if (mark.End > mark.Start && new TextPos(p, mark.Start).CompareTo(end) < 0 && new TextPos(p, mark.End).CompareTo(start) > 0)
                    found.Add(mark);
        return found;
    }

    /// <summary>The smallest element that all of a range lies in: a link, a highlight or the document.</summary>
    public UiaElement Around(TextPos start, TextPos end)
    {
        if (start.Page >= Text.End.Page) return this;
        return (UiaElement?)Marks(start.Page)
            .Where(m => m.End > m.Start && m.Start <= start.Index && end.CompareTo(new TextPos(m.Page, m.End)) <= 0 && start.Index < m.End)
            .MinBy(m => m.End - m.Start) ?? this;
    }

    /// <summary>
    /// The element at a point of the view. UI thread, which does not wait: the first time that anything
    /// comes to a page this is the document, while its links are being read.
    /// </summary>
    public UiaElement At(int page, PdfPoint point)
    {
        if (_marks.TryGet(page, out var marks))
        {
            foreach (var mark in marks)
                if (mark.Contains(point)) return mark;
        }
        else if (Interlocked.Exchange(ref _loadingMarks, page) != page)
            Task.Run(() =>
            {
                try { Marks(page); }
                catch (Exception) { } // closed meanwhile, or busy: the next one asks again
                finally { Interlocked.CompareExchange(ref _loadingMarks, -1, page); }
            });
        return this;
    }

    // ───────────────────────────── element ─────────────────────────────

    protected override int[] RuntimeId => _runtimeId;
    public int[] RuntimeIdOf(int page, int number) => [.. _runtimeId, page, number];
    protected override nint Root => _parent.GetRoot();
    public nint FragmentRoot => Root;
    protected override UiaRect Bounds => OnUi(v => v.BoundsOnScreen());
    protected override void Focus() => OnUi(v => v.Focus(Microsoft.UI.Xaml.FocusState.Programmatic));

    protected override nint Neighbour(int direction) => direction switch
    {
        UiaId.Parent => _parent.Resolve(),
        UiaId.FirstChild => Uia.Pointer<IRawElementProviderFragment>(NearMarks().FirstOrDefault()),
        UiaId.LastChild => Uia.Pointer<IRawElementProviderFragment>(NearMarks(backwards: true).FirstOrDefault()),
        UiaId.NextSibling => FieldInUse(),
        _ => 0,
    };

    private nint FieldInUse()
    {
        if (!OnUi(v => v.ReaderForm is not null)) return 0;
        nint last = _parent.LastChild();
        if (last == 0 || Uia.Object<UiaDocument>(last) is null) return last;
        System.Runtime.InteropServices.Marshal.Release(last); // the field has been left meanwhile, so this is it
        return 0;
    }

    protected override nint Pattern(int id) => id switch
    {
        UiaId.TextPattern => Uia.Pointer<ITextProvider>(this),
        UiaId.TextPattern2 => Uia.Pointer<ITextProvider2>(this),
        UiaId.ScrollPattern => Uia.Pointer<IScrollProvider>(this),
        _ => 0,
    };

    protected override UiaVariant Property(int id) => id switch
    {
        UiaId.ControlType => UiaVariant.Of(UiaId.Document),
        UiaId.Name => UiaVariant.Of(_document.Title ?? _document.FileName),
        UiaId.ClassName => UiaVariant.Of("PdfPages"),
        UiaId.IsControlElement or UiaId.IsContentElement or UiaId.IsEnabled => UiaVariant.Of(true),
        UiaId.ItemStatus => UiaVariant.Of(OnUi(v => v.PositionText())),
        UiaId.IsKeyboardFocusable => UiaVariant.Of(OnUi(v => v.IsTabStop)),
        UiaId.HasKeyboardFocus => UiaVariant.Of(OnUi(v => v.HasFocus)),
        _ => default,
    };

    // ───────────────────────────── text pattern ─────────────────────────────

    private nint Range(TextPos start, TextPos end) => Uia.Pointer<ITextRangeProvider>(new UiaTextRange(this, start, end));

    private static nint Ranges(IEnumerable<UiaTextRange> ranges) => Uia.Array<ITextRangeProvider>(ranges.ToArray());

    /// <summary>
    /// The selection, or where reading would begin: at the place last set by the screen reader while
    /// that is in view, otherwise at the top of the view.
    /// </summary>
    private (TextPos Start, TextPos End, TextPos Caret) Selection()
    {
        var (selection, caret) = OnUi(v => v.ReaderSelection());
        if (selection is { } s)
        {
            var (start, end) = (Text.Normalize(s.Start), Text.Normalize(s.End));
            return (start, end, s.Start == caret ? start : end);
        }
        var pages = OnUi(v => v.PagesInView());
        var visible = Visible(pages);
        var at = caret is { } c && (visible.Count > 0
            ? visible.Any(r => r.Start.CompareTo(c) <= 0 && c.CompareTo(r.End) <= 0)
            : pages.Any(p => p.Page == c.Page)) ? c : TopOfView(pages, visible);
        return (at, at, at);
    }

    /// <summary>The first text in view or, where only a figure or blank paper is, the text nearest to that.</summary>
    private TextPos TopOfView(List<(int Page, PdfRect Region)> pages, List<(TextPos Start, TextPos End)> visible) =>
        visible.Count > 0 ? visible[0].Start
        : pages.Count > 0 ? new TextPos(pages[0].Page, Page(pages[0].Page).NearestLine(pages[0].Region))
        : Text.Normalize(new TextPos(OnUi(v => v.CurrentPage), 0));

    /// <summary>The lines in view, as few ranges as possible per page.</summary>
    private List<(TextPos Start, TextPos End)> Visible(List<(int Page, PdfRect Region)> pages)
    {
        var ranges = new List<(TextPos, TextPos)>();
        foreach (var (page, region) in pages)
            foreach (var (start, end) in Page(page).LinesWithin(region))
                ranges.Add((new TextPos(page, start), Text.Normalize(new TextPos(page, end))));
        return ranges;
    }

    nint ITextProvider.GetSelection()
    {
        var (start, end, _) = Selection();
        return Ranges(new[] { new UiaTextRange(this, start, end) });
    }

    nint ITextProvider.GetVisibleRanges()
    {
        var pages = OnUi(v => v.PagesInView());
        var visible = Visible(pages);
        if (visible.Count == 0) visible.Add(TopOfView(pages, visible) is var at ? (at, at) : default);
        return Ranges(visible.Select(r => new UiaTextRange(this, r.Start, r.End)));
    }

    nint ITextProvider.RangeFromChild(nint childElement)
    {
        if (Uia.Object<UiaMark>(childElement) is not { } mark || mark.Document != this) throw new ArgumentException("Not an element of this document.");
        return Range(new TextPos(mark.Page, mark.Start), Text.Normalize(new TextPos(mark.Page, mark.End)));
    }

    nint ITextProvider.RangeFromPoint(UiaPoint point)
    {
        if (OnUi(v => v.PageAtScreen(point)) is not { } hit) throw new ArgumentException("There is no page here.");
        var page = Page(hit.Page);
        int index = page.Source is { } text ? text.HitTest(hit.Point) is >= 0 and var i ? i : text.NearestIndex(hit.Point) : 0;
        var at = Text.Normalize(new TextPos(hit.Page, index));
        return Range(at, at);
    }

    nint ITextProvider.GetDocumentRange() => Range(Text.Start, Text.End);
    int ITextProvider.GetSupportedTextSelection() => 1; // SupportedTextSelection_Single

    nint ITextProvider2.RangeFromAnnotation(nint annotationElement) => ((ITextProvider)this).RangeFromChild(annotationElement);

    void ITextProvider2.GetCaretRange(out int isActive, out nint range)
    {
        var caret = Selection().Caret;
        isActive = OnUi(v => v.HasFocus) ? 1 : 0;
        range = Range(caret, caret);
    }

    /// <summary>Makes a range the selection, or an empty one the place to go on reading from, and shows it.</summary>
    public void Select(TextPos start, TextPos end)
    {
        var from = ToViewport(start, false);
        var to = start == end ? from : ToViewport(end, true);
        OnUi(v => { v.SelectForReader(from, to, start); return true; });
        int last = end.Index > 0 || end == start ? end.Page : end.Page - 1;
        if (start == end || !OnUi(v => v.PagesInView()).Any(p => p.Page >= start.Page && p.Page <= last)) ScrollTo(start, end, true);
    }

    /// <summary>A position as the viewport counts: only in the page's own text, with an end at the end of its page.</summary>
    private TextPos ToViewport(TextPos p, bool isEnd)
    {
        if (p.Page > 0 && p.Index == 0 && (isEnd || p == Text.End)) p = new TextPos(p.Page - 1, int.MaxValue);
        return p with { Index = Math.Min(p.Index, Page(p.Page).Source?.Text.Length ?? 0) };
    }

    /// <summary>Moves the view if the first, or last, line of a range is not in it.</summary>
    public void ScrollTo(TextPos start, TextPos end, bool alignToTop)
    {
        if (Text.End.Page == 0) return;
        var at = alignToTop || start == end ? start : Text.Move(end, TextUnit.Character, -1, out _);
        var (lineStart, lineEnd) = Text.UnitAt(at, TextUnit.Line);
        var rects = Rects(lineStart.Page, lineStart.Index, lineEnd.Page > lineStart.Page ? int.MaxValue : lineEnd.Index);
        PdfRect? line = rects.Count > 0 ? rects[0] : null;
        OnUi(v => { v.ShowForReader(lineStart.Page, line, alignToTop); return true; });
    }

    /// <summary>Where some text of a page is on it. Nothing on a page without text: the whole page stands for it.</summary>
    private IReadOnlyList<PdfRect> Rects(int page, int start, int end) =>
        Page(page).Rects(start, end);

    /// <summary>One rectangle on the screen for each line, or part of a line, that is in view.</summary>
    public UiaRect[] RectsOnScreen(TextPos start, TextPos end)
    {
        var parts = new List<(int, IReadOnlyList<PdfRect>?)>();
        foreach (var (page, _) in OnUi(v => v.PagesInView()))
        {
            int from = page == start.Page ? start.Index : 0, to = page == end.Page ? end.Index : int.MaxValue;
            if (page < start.Page || page > end.Page || from >= to) continue;
            parts.Add((page, Page(page).Source is null ? null : Rects(page, from, to)));
        }
        return parts.Count == 0 ? [] : OnUi(v => v.ToScreen(parts));
    }

    // ───────────────────────────── scroll pattern ─────────────────────────────

    void IScrollProvider.Scroll(int horizontalAmount, int verticalAmount) =>
        OnUi(v => { v.ScrollForReader(horizontalAmount, verticalAmount); return true; });
    void IScrollProvider.SetScrollPercent(double horizontalPercent, double verticalPercent) =>
        OnUi(v => { v.ScrollToPercent(horizontalPercent, verticalPercent); return true; });
    double IScrollProvider.GetHorizontalScrollPercent() => OnUi(v => v.ScrollState().X.Percent);
    double IScrollProvider.GetVerticalScrollPercent() => OnUi(v => v.ScrollState().Y.Percent);
    double IScrollProvider.GetHorizontalViewSize() => OnUi(v => v.ScrollState().X.ViewSize);
    double IScrollProvider.GetVerticalViewSize() => OnUi(v => v.ScrollState().Y.ViewSize);
    int IScrollProvider.GetHorizontallyScrollable() => OnUi(v => v.ScrollState().X.Percent) >= 0 ? 1 : 0;
    int IScrollProvider.GetVerticallyScrollable() => OnUi(v => v.ScrollState().Y.Percent) >= 0 ? 1 : 0;
}
