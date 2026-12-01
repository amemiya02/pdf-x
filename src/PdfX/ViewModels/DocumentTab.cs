using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfX.Core;
using PdfX.Viewer;

namespace PdfX.ViewModels;

public enum SplitMode { None, Columns, Rows }

/// <summary>
/// One open document: its viewports, navigation history, find session, highlights and the
/// data behind the sidebar. Purely state and behaviour; <see cref="Views.DocumentView"/> hosts it.
/// </summary>
public sealed partial class DocumentTab : ObservableObject
{
    private const int MaxHits = 2000;

    private readonly List<SearchHit> _hits = [];
    private CancellationTokenSource? _findCts;
    private int _headHits; // hits on pages before the page the search started from
    private bool _closed;

    private DocumentTab(ShellViewModel shell, PdfDocument document)
    {
        Shell = shell;
        Document = document;
        FilePath = document.FilePath;
        Title = Path.GetFileNameWithoutExtension(document.FileName);

        var thumbs = new ThumbnailItem[document.PageCount];
        for (int i = 0; i < thumbs.Length; i++) thumbs[i] = new ThumbnailItem(this, i, document.PageSizes[i]);
        Thumbnails = thumbs;
        if (thumbs.Length > 0) thumbs[0].IsCurrent = true;

        Primary = CreateViewport();
        Active = Primary;
    }

    public ShellViewModel Shell { get; }
    public PdfDocument Document { get; }
    public string FilePath { get; }
    public string Title { get; }
    public int PageCount => Document.PageCount;

    public PdfViewport Primary { get; }
    public PdfViewport? Secondary { get; private set; }
    public PdfViewport Active { get; private set; }
    public NavigationHistory<ViewAnchor> History { get; } = new();

    public IReadOnlyList<ThumbnailItem> Thumbnails { get; }
    public ObservableCollection<HighlightItem> Highlights { get; } = [];
    public ObservableCollection<SearchHitItem> Hits { get; } = [];

    [ObservableProperty] public partial IReadOnlyList<OutlineItem> Outline { get; set; } = [];
    [ObservableProperty] public partial bool ShowOutlineEmpty { get; set; }
    [ObservableProperty] public partial bool ShowHighlightsEmpty { get; set; } = true;

    [ObservableProperty] public partial int CurrentPage { get; set; }

    partial void OnCurrentPageChanged(int oldValue, int newValue)
    {
        if ((uint)oldValue < (uint)Thumbnails.Count) Thumbnails[oldValue].IsCurrent = false;
        if ((uint)newValue < (uint)Thumbnails.Count) Thumbnails[newValue].IsCurrent = true;
    }
    [ObservableProperty] public partial string ZoomLabel { get; set; } = "100%";
    [ObservableProperty] public partial string PageLabel { get; set; } = "";

    [ObservableProperty] public partial SplitMode Split { get; set; }
    public double SplitRatio { get; set; } = 0.5;

    // Tab strip
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CloseAffordance))] public partial bool IsSelected { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CloseAffordance))] public partial bool IsHovered { get; set; }
    public double CloseAffordance => IsSelected || IsHovered ? 1 : 0;

    // Find
    [ObservableProperty] public partial bool IsFindOpen { get; set; }
    [ObservableProperty] public partial string FindQuery { get; set; } = "";
    [ObservableProperty] public partial bool FindMatchCase { get; set; }
    [ObservableProperty] public partial bool FindUseRegex { get; set; }
    [ObservableProperty] public partial int ActiveHitIndex { get; set; } = -1;
    [ObservableProperty] public partial string FindSummary { get; set; } = "";
    [ObservableProperty] public partial string FindCountText { get; set; } = "";
    [ObservableProperty] public partial bool FindFailed { get; set; }
    public bool HasFindQuery => IsFindOpen && FindQuery.Length > 0;

    /// <summary>Raised when the active viewport changes (split focus) or its page/zoom moves.</summary>
    public event EventHandler? ViewStateChanged;
    /// <summary>Raised when a secondary viewport is created or destroyed.</summary>
    public event EventHandler? LayoutChanged;

    public static async Task<DocumentTab> CreateAsync(ShellViewModel shell, PdfDocument document)
    {
        var tab = new DocumentTab(shell, document);
        tab.ApplySettings(Services.Settings.Current);
        tab.Primary.Document = document;
        tab.RefreshViewState();
        _ = tab.LoadOutlineAsync();
        await tab.LoadNotesAsync();
        return tab;
    }

    // ───────────────────────── viewports ─────────────────────────

    private PdfViewport CreateViewport()
    {
        var v = new PdfViewport();
        v.ViewChanged += (s, _) => { if (ReferenceEquals(s, Active)) RefreshViewState(); };
        v.UserInteracted += (s, _) => Activate(s);
        v.Navigating += (_, from) => History.Push(from);
        return v;
    }

    public void Activate(PdfViewport viewport)
    {
        if (ReferenceEquals(Active, viewport)) return;
        Active = viewport;
        ApplySettings(Services.Settings.Current); // the reading ruler follows the focused pane
        RefreshViewState();
    }

    private void RefreshViewState()
    {
        CurrentPage = Active.CurrentPage;
        ZoomLabel = $"{Math.Round(Active.Zoom * 100)}%";
        PageLabel = Strings.PageOf(Active.CurrentPage + 1, PageCount, Active.CurrentRowLastPage + 1);
        ViewStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplySettings(AppSettings settings)
    {
        foreach (var v in Viewports())
        {
            v.Appearance = Shell.EffectiveAppearance;
            v.Spread = (PageSpread)(int)settings.PageSpread;
            v.RulerEnabled = settings.RulerEnabled && ReferenceEquals(v, Active);
        }
    }

    public IEnumerable<PdfViewport> Viewports()
    {
        yield return Primary;
        if (Secondary is not null) yield return Secondary;
    }

    public void SetSplit(SplitMode mode)
    {
        if (mode == Split) return;
        if (mode == SplitMode.None)
        {
            if (Secondary is { } old)
            {
                Secondary = null;
                Active = Primary;
                old.Close();
                ApplySettings(Services.Settings.Current); // hand the ruler back to the remaining pane
            }
        }
        else if (Secondary is null)
        {
            var second = CreateViewport();
            second.Appearance = Primary.Appearance;
            second.Spread = Primary.Spread;
            second.Document = Document;
            second.RestoreAnchor(Primary.GetAnchor());
            Secondary = second;
            PushOverlays(second);
        }
        Split = mode;
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        RefreshViewState();
    }

    // ───────────────────────── navigation ─────────────────────────

    public void GoTo(PdfDestination destination, bool record = true)
    {
        if (record) History.Push(Active.GetAnchor());
        Active.GoTo(destination);
    }

    public void GoToPage(int pageIndex, bool record = true) =>
        GoTo(new PdfDestination(Math.Clamp(pageIndex, 0, Math.Max(0, PageCount - 1))), record);

    public bool Back()
    {
        if (!History.TryGoBack(Active.GetAnchor(), out var target)) return false;
        Active.GoTo(new PdfDestination(target.PageIndex, target.X, target.Y));
        return true;
    }

    public bool Forward()
    {
        if (!History.TryGoForward(Active.GetAnchor(), out var target)) return false;
        Active.GoTo(new PdfDestination(target.PageIndex, target.X, target.Y));
        return true;
    }

    public void SetMark(char mark)
    {
        var a = Active.GetAnchor();
        var position = new MarkPosition(a.PageIndex, a.X, a.Y, a.Zoom);
        if (char.IsUpper(mark)) Services.Notes.SetGlobalMark(mark, FilePath, Document.DocumentId, position);
        else Services.Notes.SetMark(Document.DocumentId, mark, position);
    }

    public bool JumpToMark(char mark)
    {
        if (!Services.Notes.TryGetMark(Document.DocumentId, mark, out var p)) return false;
        GoTo(new PdfDestination(p.PageIndex, p.X, p.Y));
        return true;
    }

    // ───────────────────────── sidebar data ─────────────────────────

    private async Task LoadOutlineAsync()
    {
        try
        {
            var nodes = await Document.GetOutlineAsync();
            if (_closed) return;
            Outline = OutlineItem.Build(nodes);
            ShowOutlineEmpty = Outline.Count == 0;
        }
        catch (Exception)
        {
            ShowOutlineEmpty = true;
        }
    }

    /// <summary>The deepest outline entry that starts at or before the given page.</summary>
    public OutlineItem? FindOutlineEntry(int pageIndex)
    {
        OutlineItem? best = null;
        Walk(Outline);
        return best;

        void Walk(IReadOnlyList<OutlineItem> items)
        {
            foreach (var item in items)
            {
                if (item.PageIndex >= 0 && item.PageIndex <= pageIndex && (best is null || item.PageIndex >= best.PageIndex))
                    best = item;
                if (item.Children.Count > 0) Walk(item.Children);
            }
        }
    }

    public IEnumerable<OutlineItem> FlattenOutline()
    {
        var stack = new Stack<OutlineItem>();
        for (int i = Outline.Count - 1; i >= 0; i--) stack.Push(Outline[i]);
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            yield return item;
            for (int i = item.Children.Count - 1; i >= 0; i--) stack.Push(item.Children[i]);
        }
    }

    // ───────────────────────── highlights ─────────────────────────

    private async Task LoadNotesAsync()
    {
        try
        {
            var notes = await Services.Notes.LoadAsync(Document.DocumentId, FilePath);
            if (_closed) return;
            foreach (var h in notes.Highlights.OrderBy(h => h.PageIndex).ThenBy(h => h.CharIndex))
                Highlights.Add(new HighlightItem(h));
            ShowHighlightsEmpty = Highlights.Count == 0;
            PushHighlights();
        }
        catch (Exception)
        {
            // Notes are optional; an unreadable sidecar must never block reading.
        }
    }

    /// <summary>Turns the active selection into highlights (one per page). Returns the last one.</summary>
    public HighlightItem? HighlightSelection(HighlightColor color, string? note = null)
    {
        HighlightItem? last = null;
        foreach (var span in Active.GetSelection())
        {
            if (span.Length <= 0 || span.Rects.Count == 0) continue;
            var rects = new RectF[span.Rects.Count];
            for (int i = 0; i < rects.Length; i++)
            {
                var r = span.Rects[i];
                rects[i] = new RectF(r.X, r.Y, r.Width, r.Height);
            }
            var model = Services.Notes.AddHighlight(Document.DocumentId,
                Highlight.Create(span.PageIndex, span.CharIndex, span.Length, rects, span.Text, color, note));
            last = new HighlightItem(model);
            InsertSorted(last);
        }
        if (last is null) return null;
        Active.ClearSelection();
        ShowHighlightsEmpty = false;
        PushHighlights();
        return last;
    }

    private void InsertSorted(HighlightItem item)
    {
        int i = 0;
        while (i < Highlights.Count && (Highlights[i].PageIndex < item.PageIndex ||
               (Highlights[i].PageIndex == item.PageIndex && Highlights[i].Model.CharIndex <= item.Model.CharIndex))) i++;
        Highlights.Insert(i, item);
    }

    public void UpdateHighlight(HighlightItem item, HighlightColor? color = null, string? note = null, bool setNote = false)
    {
        var model = item.Model with
        {
            Color = color ?? item.Model.Color,
            Note = setNote ? (string.IsNullOrWhiteSpace(note) ? null : note.Trim()) : item.Model.Note,
            ModifiedUtc = DateTime.UtcNow,
        };
        if (!Services.Notes.UpdateHighlight(Document.DocumentId, model)) return;
        item.Apply(model);
        PushHighlights();
    }

    public void RemoveHighlight(HighlightItem item)
    {
        Services.Notes.RemoveHighlight(Document.DocumentId, item.Id);
        Highlights.Remove(item);
        ShowHighlightsEmpty = Highlights.Count == 0;
        PushHighlights();
    }

    public HighlightItem? FindHighlight(string id)
    {
        foreach (var h in Highlights) if (h.Id == id) return h;
        return null;
    }

    private void PushHighlights()
    {
        var list = new ViewportHighlight[Highlights.Count];
        for (int i = 0; i < list.Length; i++)
        {
            var m = Highlights[i].Model;
            var rects = new PdfRect[m.Rects.Count];
            for (int r = 0; r < rects.Length; r++) rects[r] = new PdfRect(m.Rects[r].X, m.Rects[r].Y, m.Rects[r].W, m.Rects[r].H);
            list[i] = new ViewportHighlight(m.Id, m.PageIndex, rects, Inks.Swatch(m.Color));
        }
        foreach (var v in Viewports()) v.SetHighlights(list);
    }

    private void PushOverlays(PdfViewport viewport)
    {
        PushHighlights();
        viewport.SetSearchHits(_hits, ActiveHitIndex);
    }

    // ───────────────────────── find ─────────────────────────

    partial void OnIsFindOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(HasFindQuery));
        if (!value) ClearFind();
        else if (FindQuery.Length > 0) RunFind();
        Shell.OnFindStateChanged(this);
    }

    partial void OnFindQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasFindQuery));
        if (IsFindOpen) RunFind();
        Shell.OnFindStateChanged(this);
    }

    partial void OnFindMatchCaseChanged(bool value) { if (IsFindOpen) RunFind(); }
    partial void OnFindUseRegexChanged(bool value) { if (IsFindOpen) RunFind(); }

    private void ClearFind()
    {
        _findCts?.Cancel();
        _findCts = null;
        _hits.Clear();
        _headHits = 0;
        Hits.Clear();
        ActiveHitIndex = -1;
        FindSummary = FindCountText = "";
        FindFailed = false;
        foreach (var v in Viewports()) v.SetSearchHits([], -1);
    }

    private async void RunFind()
    {
        ClearFind();
        var text = FindQuery;
        if (text.Length == 0) return;

        var cts = _findCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(140, cts.Token); // let fast typing settle
            int startPage = Active.CurrentPage;
            var query = new SearchQuery(text, FindMatchCase, FindUseRegex);
            FindSummary = Strings.Searching;
            long lastPush = Environment.TickCount64;
            bool capped = false;

            await foreach (var hit in Document.SearchAsync(query, startPage, cts.Token))
            {
                if (cts.IsCancellationRequested) return;
                if (hit.PageIndex < startPage)
                {
                    _hits.Insert(_headHits, hit);
                    Hits.Insert(_headHits, new SearchHitItem(hit));
                    // Only hits at or after the insertion point move down by one.
                    if (ActiveHitIndex >= _headHits) ActiveHitIndex++;
                    _headHits++;
                }
                else
                {
                    _hits.Add(hit);
                    Hits.Add(new SearchHitItem(hit));
                }

                if (ActiveHitIndex < 0) ActivateHit(_hits.IndexOf(hit), scroll: true);
                if (_hits.Count >= MaxHits) { capped = true; break; }

                if (Environment.TickCount64 - lastPush > 120)
                {
                    lastPush = Environment.TickCount64;
                    PublishHits(capped: false, done: false);
                }
            }
            if (cts.IsCancellationRequested) return;
            PublishHits(capped, done: true);
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException)
        {
            // Invalid regular expression: keep the text, show the field in its error state.
            FindFailed = true;
            FindSummary = Strings.NoResults;
            FindCountText = "";
        }
        catch (Exception)
        {
            FindSummary = Strings.NoResults;
        }
    }

    private void PublishHits(bool capped, bool done)
    {
        foreach (var v in Viewports()) v.SetSearchHits(_hits, ActiveHitIndex);
        FindCountText = Strings.MatchPosition(ActiveHitIndex + 1, _hits.Count);
        if (done) FindSummary = _hits.Count == 0 ? Strings.NoResults : Strings.ResultCount(_hits.Count, capped);
        else if (_hits.Count > 0) FindSummary = Strings.ResultCount(_hits.Count, capped: true);
        FindFailed = done && _hits.Count == 0;
    }

    public void ActivateHit(int index, bool scroll)
    {
        if (index < 0 || index >= _hits.Count) return;
        ActiveHitIndex = index;
        var hit = _hits[index];
        foreach (var v in Viewports()) v.SetSearchHits(_hits, index);
        FindCountText = Strings.MatchPosition(index + 1, _hits.Count);
        if (scroll && hit.Rects.Count > 0)
        {
            var r = hit.Rects[0];
            Active.GoTo(new PdfDestination(hit.PageIndex, null, MathF.Max(0, r.Y - 140)));
        }
    }

    public void StepHit(int delta)
    {
        if (_hits.Count == 0) return;
        int next = ActiveHitIndex < 0 ? 0 : (ActiveHitIndex + delta + _hits.Count) % _hits.Count;
        ActivateHit(next, scroll: true);
    }

    // ───────────────────────── persistence ─────────────────────────

    public TabState CaptureState()
    {
        var a = Primary.GetAnchor();
        var state = new TabState
        {
            FilePath = FilePath,
            PageIndex = a.PageIndex,
            X = a.X,
            Y = a.Y,
            Zoom = a.Zoom,
            ZoomMode = (SessionZoomMode)(int)a.Mode,
            SplitRatio = SplitRatio,
            SplitOrientation = Split == SplitMode.Rows ? SplitOrientation.Vertical : SplitOrientation.Horizontal,
        };
        if (Secondary is { } second && Split != SplitMode.None)
        {
            var b = second.GetAnchor();
            state.SplitFilePath = FilePath;
            state.SplitAnchor = new SessionAnchor
            {
                PageIndex = b.PageIndex, X = b.X, Y = b.Y, Zoom = b.Zoom, ZoomMode = (SessionZoomMode)(int)b.Mode,
            };
        }
        return state;
    }

    public void RestoreState(TabState state)
    {
        Primary.RestoreAnchor(new ViewAnchor(state.PageIndex, state.X, state.Y, state.Zoom, (ZoomMode)(int)state.ZoomMode));
        if (state.SplitAnchor is { } b && state.SplitFilePath is not null)
        {
            SplitRatio = Math.Clamp(state.SplitRatio, 0.15, 0.85);
            SetSplit(state.SplitOrientation == SplitOrientation.Vertical ? SplitMode.Rows : SplitMode.Columns);
            Secondary?.RestoreAnchor(new ViewAnchor(b.PageIndex, b.X, b.Y, b.Zoom, (ZoomMode)(int)b.ZoomMode));
        }
        RefreshViewState();
    }

    public void RememberPosition()
    {
        var a = Primary.GetAnchor();
        Services.Recent.SetPosition(FilePath, new ReadingPosition
        {
            PageIndex = a.PageIndex, X = a.X, Y = a.Y, Zoom = a.Zoom,
            ZoomMode = (SessionZoomMode)(int)a.Mode, UpdatedUtc = DateTime.UtcNow,
        });
        Services.Recent.Touch(FilePath, Document.Title, PageCount, a.PageIndex);
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        RememberPosition();
        _findCts?.Cancel();
        foreach (var t in Thumbnails) t.Recycle();
        Secondary?.Close();
        Primary.Close();
        Document.Release();
    }
}
