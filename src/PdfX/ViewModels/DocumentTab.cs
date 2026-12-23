using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfX.Core;
using PdfX.Viewer;

namespace PdfX.ViewModels;

public enum SplitMode { None, Columns, Rows }

/// <param name="LostHighlights">Passages that were highlighted before and are not in the new version.</param>
public readonly record struct ReloadResult(bool ContentChanged, int LostHighlights);

/// <summary>
/// One open document: its viewports, navigation history, find session, highlights and the
/// data behind the sidebar. Purely state and behaviour; <see cref="Views.DocumentView"/> hosts it.
/// </summary>
public sealed partial class DocumentTab : ObservableObject
{
    private const int MaxHits = 2000;

    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private readonly List<SearchHit> _hits = [];
    private CancellationTokenSource? _findCts;
    private int _headHits; // hits on pages before the page the search started from
    private bool _closed;
    private bool _notesShown;
    private IReadOnlyList<string>? _pageLabels;
    private DocumentWatcher? _watcher;
    private Task<bool>? _checking;
    private bool _fileChangedAgain;

    private DocumentTab(ShellViewModel shell, PdfDocument document)
    {
        Shell = shell;
        Document = document;
        document.FormChanged += OnFormChanged;
        FilePath = document.FilePath;
        Title = Path.GetFileNameWithoutExtension(document.FileName);
        BuildThumbnails();

        Primary = CreateViewport();
        Active = Primary;
    }

    public ShellViewModel Shell { get; }
    /// <summary>The file as it was last read. Replaced by <see cref="ReloadAsync"/> when it changes on disk.</summary>
    public PdfDocument Document { get; private set; }
    public string FilePath { get; }
    public string Title { get; }
    public override string ToString() => Title; // what a screen reader calls the tab
    public int PageCount => Document.PageCount;

    public PdfViewport Primary { get; }
    public PdfViewport? Secondary { get; private set; }
    public PdfViewport Active { get; private set; }
    public NavigationHistory<ViewAnchor> History { get; } = new();
    public PageRotation Rotation { get; private set; }

    [ObservableProperty] public partial IReadOnlyList<ThumbnailItem> Thumbnails { get; private set; } = [];
    public ObservableCollection<HighlightItem> Highlights { get; } = [];
    public ObservableCollection<SearchHitItem> Hits { get; } = [];

    [ObservableProperty] public partial IReadOnlyList<OutlineItem> Outline { get; set; } = [];
    /// <summary>Why there is no table of contents to be seen.</summary>
    [ObservableProperty] public partial string OutlineNotice { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasHighlights))] public partial bool ShowHighlightsEmpty { get; set; } = true;
    public bool HasHighlights => !ShowHighlightsEmpty;
    [ObservableProperty] public partial string HighlightSummary { get; set; } = "";

    [ObservableProperty] public partial int CurrentPage { get; set; }

    partial void OnCurrentPageChanged(int oldValue, int newValue)
    {
        if ((uint)oldValue < (uint)Thumbnails.Count) Thumbnails[oldValue].IsCurrent = false;
        if ((uint)newValue < (uint)Thumbnails.Count) Thumbnails[newValue].IsCurrent = true;
    }
    [ObservableProperty] public partial string ZoomLabel { get; set; } = "100%";
    /// <summary>What the document calls the page being read: "12", "iv".</summary>
    [ObservableProperty] public partial string PageName { get; set; } = "";
    /// <summary>Where that is: "iv  ·  4 / 320".</summary>
    [ObservableProperty] public partial string PageLabel { get; set; } = "";
    /// <summary>The paper the pages, and with them the thumbnails, are shown on.</summary>
    public PageAppearance Appearance { get; private set; }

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
    [ObservableProperty] public partial bool FindWholeWord { get; set; }
    [ObservableProperty] public partial bool FindUseRegex { get; set; }
    [ObservableProperty] public partial int ActiveHitIndex { get; set; } = -1;
    [ObservableProperty] public partial string FindSummary { get; set; } = "";
    /// <summary>The place among the results, or in a word why there are none.</summary>
    [ObservableProperty] public partial string FindCountText { get; set; } = "";
    [ObservableProperty] public partial bool FindFailed { get; set; }
    public bool HasFindQuery => IsFindOpen && FindQuery.Length > 0;

    /// <summary>Raised when the active viewport changes (split focus) or its page/zoom moves.</summary>
    public event EventHandler? ViewStateChanged;
    /// <summary>Raised when a secondary viewport is created or destroyed.</summary>
    public event EventHandler? LayoutChanged;
    /// <summary>Raised after <see cref="Document"/> was replaced by a newer version of the file.</summary>
    public event EventHandler<ReloadResult>? Reloaded;

    public static async Task<DocumentTab> CreateAsync(ShellViewModel shell, PdfDocument document)
    {
        var tab = new DocumentTab(shell, document);
        tab.ApplySettings(Services.Settings.Current);
        tab.Primary.Document = document;
        tab.RefreshViewState();
        _ = tab.LoadStructureAsync();
        Services.Notes.Changed += tab.OnNotesChanged;
        // Normally there at once. Finding the highlights of a changed document again can take
        // longer, and must not keep the document itself from being shown.
        await Task.WhenAny(tab.LoadNotesAsync(), Task.Delay(300));
        tab.WatchFile();
        return tab;
    }

    // ───────────────────────── viewports ─────────────────────────

    private PdfViewport CreateViewport()
    {
        var v = new PdfViewport { AccessibilityStrings = Strings.ForScreenReaders(LabelOf) };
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
        int first = Active.CurrentPage, last = Active.CurrentRowLastPage;
        CurrentPage = first;
        ZoomLabel = $"{Math.Round(Active.Zoom * 100)}%";
        PageName = LabelOf(first);
        string position = Strings.PageOf(first + 1, PageCount, last + 1);
        PageLabel = _pageLabels is null ? position
            : Strings.LabelledPage(last > first ? $"{LabelOf(first)}–{LabelOf(last)}" : LabelOf(first), position);
        ViewStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplySettings(AppSettings settings)
    {
        if (Appearance != Shell.EffectiveAppearance)
        {
            Appearance = Shell.EffectiveAppearance;
            foreach (var thumb in Thumbnails) thumb.Refresh();
        }
        foreach (var v in Viewports())
        {
            v.Appearance = Appearance;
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
                _lateEntries = Task.WhenAll(_lateEntries, CloseAsync(old));
                ApplySettings(Services.Settings.Current); // hand the ruler back to the remaining pane
            }
        }
        else if (Secondary is null)
        {
            var second = CreateViewport();
            second.Appearance = Primary.Appearance;
            second.Spread = Primary.Spread;
            second.Rotation = Rotation;
            second.Document = Document;
            second.RestoreAnchor(Primary.GetAnchor());
            Secondary = second;
            PushOverlays(second);
        }
        Split = mode;
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        RefreshViewState();
    }

    /// <summary>Turns every page a quarter (or more) clockwise. Positions and highlights stay where they are on the page.</summary>
    public void Rotate(int quarterTurns) => SetRotation((PageRotation)(((int)Rotation + quarterTurns) & 3));

    public void SetRotation(PageRotation rotation)
    {
        if (rotation == Rotation) return;
        Rotation = rotation;
        foreach (var v in Viewports()) v.Rotation = rotation;
        BuildThumbnails();
        RefreshViewState();
    }

    // ───────────────────────── navigation ─────────────────────────

    public void GoTo(PdfDestination destination, bool record = true)
    {
        if (record) History.Push(Active.GetAnchor());
        Active.GoTo(destination);
    }

    /// <summary>Follows an entry of the table of contents.</summary>
    public void GoTo(PageTarget target) => Active.GoTo(target); // which tells the history where it leaves from

    /// <summary>Goes to something on a page and points it out.</summary>
    public void Show(int pageIndex, PdfRect passage)
    {
        History.Push(Active.GetAnchor());
        Active.GoToPassage(pageIndex, passage);
        Active.Flash(pageIndex, passage);
    }

    public void GoToPage(int pageIndex, bool record = true) =>
        GoTo(new PdfDestination(Math.Clamp(pageIndex, 0, Math.Max(0, PageCount - 1))), record);

    public bool Back()
    {
        if (!History.TryGoBack(Active.GetAnchor(), out var target)) return false;
        Active.ReturnTo(target);
        return true;
    }

    public bool Forward()
    {
        if (!History.TryGoForward(Active.GetAnchor(), out var target)) return false;
        Active.ReturnTo(target);
        return true;
    }

    public void SetMark(char mark)
    {
        var a = Active.GetAnchor();
        var position = new MarkPosition(a.PageIndex, a.X, a.Y, a.Zoom) { Rotation = (int)a.Rotation };
        if (char.IsUpper(mark)) Services.Notes.SetGlobalMark(mark, FilePath, Document.DocumentId, position);
        else if (NotesReady()) Services.Notes.SetMark(Document.DocumentId, mark, position, FilePath);
    }

    public bool JumpToMark(char mark)
    {
        if (!Services.Notes.TryGetMark(Document.DocumentId, mark, out var p)) return false;
        GoTo(p);
        return true;
    }

    /// <summary>A mark is the view it was set in, not a point to be brought into view.</summary>
    public void GoTo(MarkPosition mark)
    {
        History.Push(Active.GetAnchor());
        Active.ReturnTo(new ViewAnchor(mark.PageIndex, mark.X, mark.Y, mark.Zoom, ZoomMode.Custom)
        {
            Rotation = mark.Rotation is { } turns ? (PageRotation)(turns & 3) : Active.Rotation, // unknown: as if set the way the pages lie now
        });
    }

    // ───────────────────────── sidebar data ─────────────────────────

    private void BuildThumbnails()
    {
        foreach (var old in Thumbnails) old.Recycle();
        var thumbs = new ThumbnailItem[Document.PageCount];
        for (int i = 0; i < thumbs.Length; i++) thumbs[i] = new ThumbnailItem(this, i, Document.PageSizes[i], Rotation);
        if ((uint)CurrentPage < (uint)thumbs.Length) thumbs[CurrentPage].IsCurrent = true;
        Thumbnails = thumbs;
    }

    /// <summary>The page's printed name ("iv", "A-3") when the document defines one, otherwise its number.</summary>
    public string LabelOf(int pageIndex) =>
        _pageLabels is { } labels && (uint)pageIndex < (uint)labels.Count && labels[pageIndex].Length > 0
            ? labels[pageIndex] : (pageIndex + 1).ToString();

    /// <summary>The page with this printed name, or -1. Only for documents whose names differ from the page numbers.</summary>
    public int FindPageByLabel(string label)
    {
        if (_pageLabels is not { } labels || label.Length == 0) return -1;
        // "I" and "i" can both exist (a volume and its preface), so an exact match goes first.
        int found = -1;
        for (int i = 0; i < labels.Count; i++)
        {
            if (string.Equals(labels[i], label, StringComparison.Ordinal)) return i;
            if (found < 0 && string.Equals(labels[i], label, StringComparison.OrdinalIgnoreCase)) found = i;
        }
        return found;
    }

    /// <summary>
    /// The page meant by "iv", "12", "+5" or "-2", or null. In a book whose page 1 comes after a preface, 12 is the
    /// one with 12 printed on it; without printed names, the twelfth.
    /// </summary>
    public int? FindPage(string text)
    {
        if (FindPageByLabel(text.Trim()) is >= 0 and var named) return named;
        return PaletteQuery.Parse(text) switch
        {
            { Kind: PaletteQueryKind.Page, Number: var n } when n <= PageCount => n - 1,
            { Kind: PaletteQueryKind.RelativePage, Number: var n } => Math.Clamp(CurrentPage + n, 0, PageCount - 1),
            _ => null,
        };
    }

    /// <summary>Page names, then the table of contents, which shows them. While the file is out of reach, tries again now and then.</summary>
    private async Task LoadStructureAsync()
    {
        var document = Document;
        bool IsPast() => _closed || !ReferenceEquals(document, Document);
        for (int wait = 2; ; wait = Math.Min(wait * 2, 60))
        {
            try
            {
                var labels = await document.GetPageLabelsAsync(); // null, not an exception, when there are none
                if (IsPast()) return;
                if (labels is not null || _pageLabels is not null)
                {
                    _pageLabels = labels;
                    foreach (var thumb in Thumbnails) thumb.Label = LabelOf(thumb.PageIndex);
                    foreach (var h in Highlights) h.PageText = Strings.PageNamed(LabelOf(h.PageIndex));
                    RefreshViewState();
                }
                var nodes = await document.GetOutlineAsync();
                if (IsPast()) return;
                var outline = OutlineItem.Build(nodes, LabelOf);
                OutlineItem.KeepExpansion(Outline, outline);
                Outline = outline;
                OutlineNotice = outline.Count == 0 ? Strings.NoOutline : "";
                return;
            }
            catch (PdfLoadException)
            {
                if (IsPast()) return;
                OutlineNotice = Outline.Count == 0 ? Strings.OutlineUnreadable : ""; // or that of the version before
            }
            catch (OperationCanceledException) { return; }
            await Task.Delay(TimeSpan.FromSeconds(wait));
            if (IsPast()) return;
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
        var document = Document;
        try
        {
            var notes = await LoadNotesAsync(document);
            if (!_closed && ReferenceEquals(document, Document)) ShowNotes(Services.Notes.TryGetLoaded(document.DocumentId) ?? notes);
        }
        catch (Exception ex)
        {
            App.Log(ex); // an unreadable sidecar must never block reading
        }
    }

    /// <summary>
    /// False while the notes of this document are still being read, or could not be: then says so and
    /// tries again, rather than losing what the reader is about to add.
    /// </summary>
    public bool NotesReady()
    {
        if (Services.Notes.TryGetLoaded(Document.DocumentId) is not null) return true;
        Shell.Notify(Strings.NotesNotReady);
        _ = LoadNotesAsync();
        return false;
    }

    /// <summary>
    /// Reads the notes of a document. When the file is a changed version of one that has notes, its
    /// highlights are found again by their text, so they stay on the words they were made on.
    /// </summary>
    private Task<DocumentNotes> LoadNotesAsync(PdfDocument document, PdfDocument? replaces = null) =>
        Services.Notes.LoadAsync(document.DocumentId, FilePath, document.LegacyDocumentId, async highlights =>
        {
            try
            {
                var found = await RelocateAsync(document, highlights);
                _dispatcher.TryEnqueue(() => _notesWait = 0);
                return found;
            }
            catch (PdfLoadException ex) when (ex.Problem == PdfLoadProblem.Unreadable)
            {
                _dispatcher.TryEnqueue(() => _ = LoadNotesLaterAsync(document));
                throw; // the store keeps them for the next time
            }
        }, replaces?.DocumentId);

    /// <summary>The file was out of reach while its highlights were looked for: they are missing until it is there again.</summary>
    private async Task LoadNotesLaterAsync(PdfDocument document)
    {
        if (_closed) return;
        if (_notesWait == 0) Shell.NotifyProblem(Strings.OutOfReach);
        _notesWait = _notesWait == 0 ? 5 : Math.Min(_notesWait * 2, 300);
        await Task.Delay(TimeSpan.FromSeconds(_notesWait));
        // A version that is about to be replaced must not take the notes back from the next one.
        while (_checking is { IsCompleted: false } checking) await checking;
        if (_closed || !ReferenceEquals(document, Document)) return;
        await LoadNotesAsync();
    }

    private int _notesWait; // seconds, longer each time

    private static async Task<IReadOnlyList<Highlight>> RelocateAsync(PdfDocument document, IReadOnlyList<Highlight> highlights)
    {
        var anchors = new TextAnchor[highlights.Count];
        for (int i = 0; i < anchors.Length; i++)
            anchors[i] = new TextAnchor(highlights[i].PageIndex, highlights[i].CharIndex, highlights[i].Text, highlights[i].Before, highlights[i].After,
                NearbyOnly: highlights[i].Detached);
        var found = await document.LocateAsync(anchors);

        var moved = new Highlight[highlights.Count];
        for (int i = 0; i < moved.Length; i++)
        {
            if (found[i] is not { } at) { moved[i] = highlights[i] with { Detached = true }; continue; }
            moved[i] = highlights[i] with
            {
                PageIndex = at.PageIndex, CharIndex = at.CharIndex, Length = at.Length, Text = at.Text,
                Rects = ToRects(at.Rects), Detached = false,
            };
            // The words around it may have been edited: the next revision is compared with these.
            var page = await document.GetPageTextAsync(at.PageIndex);
            moved[i] = WithContext(moved[i], page.Text);
        }
        return moved;
    }

    /// <summary>Adds the words around a highlight, which tell it from the same words elsewhere if the file changes.</summary>
    private static Highlight WithContext(Highlight model, string page)
    {
        int start = Math.Clamp(model.CharIndex, 0, page.Length), end = Math.Clamp(start + model.Length, start, page.Length);
        return model with
        {
            Before = page[Math.Max(0, start - Highlight.MaxContext)..start],
            After = page[end..Math.Min(page.Length, end + Highlight.MaxContext)],
        };
    }

    private void ShowNotes(DocumentNotes notes)
    {
        _notesShown = true;
        Highlights.Clear();
        foreach (var h in notes.Highlights.OrderBy(h => h.PageIndex).ThenBy(h => h.CharIndex))
            Highlights.Add(NewItem(h));
        CountHighlights();
        PushHighlights();
    }

    private HighlightItem NewItem(Highlight model) => new(model, LabelOf(model.PageIndex));

    private static RectF[] ToRects(IReadOnlyList<PdfRect> rects)
    {
        var result = new RectF[rects.Count];
        for (int i = 0; i < result.Length; i++) result[i] = new RectF(rects[i].X, rects[i].Y, rects[i].Width, rects[i].Height);
        return result;
    }

    /// <summary>Turns the active selection into highlights (one per page). Returns the last one.</summary>
    public async Task<HighlightItem?> HighlightSelectionAsync(HighlightColor color)
    {
        // Reading a long selection takes a moment. Pressing the key again meanwhile asks for the same highlights, not for more.
        if (_highlighting) return null;
        if (!Active.HasSelection) { Shell.Notify(Strings.NothingSelected); return null; }
        var document = Document;
        var pane = Active;
        bool selectedAgain = false;
        void Reselected(PdfViewport sender, object? args) => selectedAgain = true;
        _highlighting = true;
        pane.SelectionChanged += Reselected;
        var models = new List<Highlight>();
        try
        {
            foreach (var (span, page) in await pane.ReadSelectionAsync())
                if (span.Rects.Count > 0)
                    models.Add(WithContext(Highlight.Create(span.PageIndex, span.CharIndex, span.Length, ToRects(span.Rects), span.Text, color), page));
        }
        catch (OperationCanceledException) { return null; } // closed meanwhile
        catch (PdfLoadException ex) { App.Log(ex); Shell.NotifyProblem(Strings.OutOfReach); return null; }
        finally
        {
            _highlighting = false;
            pane.SelectionChanged -= Reselected;
        }
        if (models.Count == 0 || _closed || !ReferenceEquals(document, Document) || !NotesReady()) return null;

        HighlightItem last = null!;
        var made = new HighlightChange[models.Count];
        for (int i = 0; i < made.Length; i++)
        {
            made[i] = new(null, Services.Notes.AddHighlight(document.DocumentId, models[i], FilePath));
            InsertSorted(last = NewItem(made[i].After!));
        }
        _history.Add(made);
        if (!selectedAgain) pane.ClearSelection();
        CountHighlights();
        PushHighlights();
        return last;
    }

    private bool _highlighting; // the selection is being read

    /// <summary>Copies all of the selected text, passed through <paramref name="edit"/> if given.</summary>
    public Task CopySelectionAsync(Func<string, string>? edit = null)
    {
        return Shell.CopyAsync(ReadAsync(Active));

        async Task<string> ReadAsync(PdfViewport pane)
        {
            string text = await pane.ReadSelectedTextAsync();
            return edit?.Invoke(text) ?? text;
        }
    }

    private readonly HighlightHistory _history = new();
    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;

    /// <summary>Takes back what was last done to the highlights here: made, removed, recoloured, or given another note.</summary>
    public void Undo() => Step(_history.Undo);
    public void Redo() => Step(_history.Redo);

    private void Step(Func<Func<HighlightChange, HighlightChange?>, bool> take)
    {
        if (!NotesReady()) return;
        if (!take(change => Services.Notes.Make(Document.DocumentId, change, FilePath))) Shell.Notify(Strings.HighlightGone);
        RefreshNotes();
    }

    private void CountHighlights()
    {
        ShowHighlightsEmpty = Highlights.Count == 0;
        HighlightSummary = Strings.HighlightCount(Highlights.Count);
    }

    private void InsertSorted(HighlightItem item)
    {
        int i = 0;
        while (i < Highlights.Count && (Highlights[i].PageIndex < item.PageIndex ||
               (Highlights[i].PageIndex == item.PageIndex && Highlights[i].Model.CharIndex <= item.Model.CharIndex))) i++;
        Highlights.Insert(i, item);
    }

    /// <summary>False, with a word to the reader, when the change could not be made.</summary>
    public bool UpdateHighlight(HighlightItem item, HighlightColor? color = null, string? note = null, bool setNote = false)
    {
        if (!NotesReady()) return false;
        // The file may have been reloaded while a menu or the note editor was open, which gives every
        // highlight a new item: writing this one's data back would undo its move.
        if (FindHighlight(item.Id) is not { } shown) { Shell.Notify(Strings.HighlightGone); return false; }
        // Only what the reader changed: the rest may have been edited in another tab or window since it was shown here.
        Highlight? was = null;
        var stored = Services.Notes.UpdateHighlight(Document.DocumentId, item.Id, h => (was = h) with
        {
            Color = color ?? h.Color,
            Note = setNote ? (string.IsNullOrWhiteSpace(note) ? null : note.Trim()) : h.Note,
        }, FilePath);
        if (stored is null) { Shell.Notify(Strings.HighlightGone); return false; }
        if (was!.Color != stored.Color || was.Note != stored.Note) _history.Add(new HighlightChange(was, stored));
        // The place stays: while a new version of the file is loading, the store has that of the new one already.
        shown.Apply(shown.Model with { Color = stored.Color, Note = stored.Note });
        PushHighlights();
        return true;
    }

    public void RemoveHighlight(HighlightItem item)
    {
        if (!NotesReady()) return;
        string id = Document.DocumentId;
        if (Services.Notes.Make(id, new HighlightChange(item.Model, null), FilePath) is { } removal)
        {
            _history.Add(removal);
            // This one, even if something else has been done by the time it is clicked; but not in another version of the file,
            // where its place means nothing.
            Shell.Notify(Strings.HighlightDeleted, Strings.Undo, () =>
            {
                if (!_closed && Document.DocumentId == id && _history.IsLast(removal)) { Undo(); return; }
                if (_closed || Document.DocumentId != id || !NotesReady() || Services.Notes.Make(id, removal.Reversed, FilePath) is not { } back) return;
                _history.Add(back);
                RefreshNotes();
            });
        }
        RefreshNotes();
    }

    private void OnNotesChanged(object? sender, NotesChangedEventArgs e)
    {
        if (e.Kind is NotesChangeKind.MarkSet or NotesChangeKind.GlobalMarkSet) return;
        _dispatcher.TryEnqueue(() =>
        {
            if (_closed || e.DocumentId != Document.DocumentId) return;
            if (e.Kind == NotesChangeKind.EarlierNotesRefused) Shell.Notify(string.Format(Strings.EarlierNotesKeptFormat, Title));
            else RefreshNotes();
        });
    }

    /// <summary>
    /// Shows what another tab, another window or the store itself has changed. Only reads, so that a tab never answers a change
    /// with another one; after an edit made here there is nothing left to do.
    /// </summary>
    private void RefreshNotes()
    {
        if (_closed || !_notesShown || Services.Notes.TryGetLoaded(Document.DocumentId) is not { } notes) return;
        var stored = notes.Highlights.ToDictionary(h => h.Id);
        bool changed = false;
        for (int i = Highlights.Count - 1; i >= 0; i--)
        {
            var item = Highlights[i];
            if (stored.TryGetValue(item.Id, out var model) && model.PageIndex == item.PageIndex && model.CharIndex == item.Model.CharIndex && model.Detached == item.IsDetached)
            {
                stored.Remove(item.Id);
                if (ReferenceEquals(model, item.Model)) continue;
                changed |= model.Color != item.Model.Color || model.Note != item.Model.Note;
                item.Apply(model);
            }
            else
            {
                Highlights.RemoveAt(i); // removed, or added again below at its new place
                changed = true;
            }
        }
        foreach (var model in stored.Values) InsertSorted(NewItem(model));
        if (!changed && stored.Count == 0) return;
        CountHighlights();
        PushHighlights();
    }

    public HighlightItem? FindHighlight(string id)
    {
        foreach (var h in Highlights) if (h.Id == id) return h;
        return null;
    }

    private void PushHighlights()
    {
        var list = new List<ViewportHighlight>(Highlights.Count);
        foreach (var item in Highlights)
        {
            var m = item.Model;
            if (m.Detached || m.PageIndex >= PageCount) continue;
            var rects = new PdfRect[m.Rects.Count];
            for (int r = 0; r < rects.Length; r++) rects[r] = new PdfRect(m.Rects[r].X, m.Rects[r].Y, m.Rects[r].W, m.Rects[r].H);
            list.Add(new ViewportHighlight(m.Id, m.PageIndex, rects, Inks.Swatch(m.Color)) { Text = m.Text, Note = m.Note });
        }
        foreach (var v in Viewports()) v.SetHighlights(list);
    }

    private void PushOverlays(PdfViewport viewport)
    {
        PushHighlights();
        viewport.SetSearchHits(_hits, ActiveHitIndex);
    }

    // ───────────────────────── forms ─────────────────────────

    private Task _lateEntries = Task.CompletedTask; // of a pane that has been closed

    private static async Task CloseAsync(PdfViewport pane)
    {
        await pane.CommitFormEntryAsync(); // what was being typed there
        pane.Close();
    }

    private int _givenUp = -1;                      // the number of entries when the reader agreed to lose them

    private bool HasPendingEntries => !_lateEntries.IsCompleted || Viewports().Any(v => v.HasPendingFormEntry);

    /// <summary>Something was filled in that no saved copy has, be it only half a word in the field being typed in.</summary>
    public bool HasUnsavedEntries => Document.HasUnsavedEntries || HasPendingEntries;

    /// <summary>The same, leaving out what the reader has agreed to lose. What they fill in after that counts again.</summary>
    public bool HasEntriesToLose => HasPendingEntries || Document.HasUnsavedEntries && Document.EntryCount != _givenUp;

    /// <summary>Has the document take what is being typed, so that it is saved and printed too.</summary>
    public Task CommitEntriesAsync() => Task.WhenAll(Viewports().Select(v => v.CommitFormEntryAsync()).Append(_lateEntries));

    /// <summary>The reader does not want what has been filled in so far.</summary>
    public async Task GiveUpEntriesAsync()
    {
        await CommitEntriesAsync();
        _givenUp = Document.EntryCount;
    }

    /// <summary>They are staying after all.</summary>
    public void KeepEntries() => _givenUp = -1;

    private bool _formChecked;

    /// <summary>Says so, once, when the document is a form that cannot be filled in and does not look it.</summary>
    public async void CheckForm()
    {
        if (_formChecked) return;
        _formChecked = true;
        try
        {
            if (await Document.GetFormSupportAsync() == FormSupport.Xfa && !_closed) Shell.Notify(Strings.OfForm(FormNotice.XfaCannotBeFilledIn));
        }
        catch (PdfLoadException) { _formChecked = false; } // out of reach: the next time this tab is looked at
        catch (Exception) { } // closed meanwhile
    }

    private void OnFormChanged(IReadOnlyList<FormArea> areas)
    {
        foreach (int page in areas.Select(a => a.PageIndex).Distinct())
            if (page < Thumbnails.Count) Thumbnails[page].Refresh();
    }

    // ───────────────────────── a file that changes ─────────────────────────

    private DateTime? _declined; // the version of the file that was not wanted in place of the entries

    private void WatchFile()
    {
        _watcher = new DocumentWatcher(FilePath);
        _watcher.Settled += () => _dispatcher.TryEnqueue(CheckFile);
    }

    /// <summary>Reloads if the file on disk is no longer the one on screen. Cheap to call; safe to call often.</summary>
    public void CheckFile()
    {
        if (!_closed) _ = MatchAsync();
    }

    /// <summary>
    /// Reloads if needed. False when the file on disk still differs from the
    /// one on screen, because it is incomplete or cannot be opened.
    /// </summary>
    public Task<bool> MatchFileAsync()
    {
        _declined = null; // needed now: worth asking again
        return MatchAsync();
    }

    private Task<bool> MatchAsync()
    {
        _fileChangedAgain = true; // also tells a check that is under way to look once more
        return _checking is { IsCompleted: false } running ? running : _checking = RunCheckAsync();
    }

    private async Task<bool> RunCheckAsync()
    {
        try
        {
            // A program may need a while to finish writing: keep trying, less and less often.
            for (int attempt = 0; !_closed && attempt < 8;)
            {
                _fileChangedAgain = false;
                var document = Document;
                var (changed, complete) = await Task.Run(() => (document.HasChangedOnDisk(), DocumentWatcher.IsComplete(FilePath)));
                if (_closed) break;
                if (!changed)
                {
                    if (_fileChangedAgain) continue;
                    return true;
                }
                if (complete || attempt >= 6) // a few old PDFs have no end marker at all
                {
                    if (!await MayDropEntriesAsync()) return false;
                    try
                    {
                        if (!await ReloadAsync()) continue; // something has been filled in meanwhile
                        attempt = 0;
                        if (_fileChangedAgain) continue;
                        return !_closed;
                    }
                    catch (PdfPasswordRequiredException) { return false; } // now protected with something else
                    catch (PdfLoadException) { }
                }
                await Task.Delay(200 << Math.Min(++attempt, 5));
                if (_fileChangedAgain) attempt = 0; // still being written, so give it more time
            }
        }
        catch (Exception ex)
        {
            App.Log(ex); // the version on screen stays
        }
        finally { KeepEntries(); }
        return false;
    }

    /// <summary>A newer version starts without what was filled in: the reader decides, once for each version.</summary>
    private async Task<bool> MayDropEntriesAsync()
    {
        if (!HasEntriesToLose) return true;
        var version = File.GetLastWriteTimeUtc(FilePath);
        if (_declined == version) return false;
        if (await Shell.AskToReloadAsync(this) is not { } reload) return false; // asked when the reader comes back to this tab
        if (reload) await GiveUpEntriesAsync();
        else _declined = version;
        return reload && !_closed;
    }

    /// <summary>
    /// Continues with the file as it is now: same place, same zoom, same search, and highlights on
    /// the passages they belong to. Throws, changing nothing, while the file is not readable. False, also
    /// changing nothing, when the reader has filled something in that they have not agreed to lose.
    /// </summary>
    private async Task<bool> ReloadAsync()
    {
        var old = Document;
        var fresh = await old.ReopenAsync();
        bool adopted = false;
        try
        {
            var before = new Dictionary<string, Highlight>(Highlights.Count);
            foreach (var h in Highlights) before[h.Id] = h.Model;

            DocumentNotes? notes = null;
            try { notes = await LoadNotesAsync(fresh, replaces: old); }
            catch (Exception ex) { App.Log(ex); } // the new version is still worth showing
            if (_closed) return true;
            if (HasEntriesToLose) return false;

            bool contentChanged = fresh.DocumentId != old.DocumentId;

            old.FormChanged -= OnFormChanged;
            fresh.FormChanged += OnFormChanged;
            Document = fresh;
            adopted = true;
            KeepEntries(); // counted in the version before
            if (contentChanged) _history.Clear(); // it speaks of places in the version before
            CurrentPage = Math.Clamp(CurrentPage, 0, Math.Max(0, PageCount - 1));
            foreach (var v in Viewports()) v.ReplaceDocument(fresh);
            BuildThumbnails();
            // Read again: a highlight made while the new version was loading has been added to it since.
            if (notes is not null) ShowNotes(Services.Notes.TryGetLoaded(fresh.DocumentId) ?? notes);
            else PushHighlights();
            RefreshViewState();
            _ = LoadStructureAsync();
            if (HasFindQuery) RunFind(scroll: false);

            int lost = 0;
            foreach (var h in Highlights)
                if (h.IsDetached && before.TryGetValue(h.Id, out var was) && !was.Detached) lost++;
            Reloaded?.Invoke(this, new ReloadResult(contentChanged, lost));
            _ = PlaceLateAsync(before);
            return true;
        }
        finally
        {
            (adopted ? old : fresh).Release();
        }
    }

    /// <summary>Highlights made while a new version was loading were made on the old one: finds their place in the new.</summary>
    private async Task PlaceLateAsync(Dictionary<string, Highlight> before)
    {
        var document = Document;
        var late = Highlights.Where(h => h.IsDetached && !before.ContainsKey(h.Id)).Select(h => h.Model with { Detached = false }).ToArray();
        if (late.Length == 0) return;
        try
        {
            var placed = await RelocateAsync(document, late);
            if (_closed || !ReferenceEquals(document, Document)) return;
            foreach (var model in placed)
            {
                if (model.Detached) continue;
                // Only the place is new: colour and note may have been edited meanwhile.
                Services.Notes.UpdateHighlight(document.DocumentId, model.Id, h => model with { Color = h.Color, Note = h.Note }, FilePath);
            }
        }
        catch (Exception ex)
        {
            App.Log(ex); // they stay in the sidebar, and the next version is searched for them again
        }
    }

    // ───────────────────────── find ─────────────────────────

    /// <summary>The reader has turned from the results of this search to another panel of the sidebar.</summary>
    internal bool HasLeftResults { get; set; }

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
    partial void OnFindWholeWordChanged(bool value) { if (IsFindOpen) RunFind(); }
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

    private async void RunFind(bool scroll = true)
    {
        ClearFind();
        var text = FindQuery;
        if (text.Length == 0) return;

        var cts = _findCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(60, cts.Token); // between the keys of fast typing
            int startPage = Active.CurrentPage;
            var query = new SearchQuery(text, FindMatchCase, FindUseRegex, FindWholeWord);
            FindSummary = Strings.Searching;
            long lastPush = Environment.TickCount64;
            bool capped = false;

            await foreach (var hit in Document.SearchAsync(query, startPage, cts.Token))
            {
                if (cts.IsCancellationRequested) return;
                if (hit.PageIndex < startPage)
                {
                    _hits.Insert(_headHits, hit);
                    Hits.Insert(_headHits, new SearchHitItem(hit, LabelOf(hit.PageIndex)));
                    // Only hits at or after the insertion point move down by one.
                    if (ActiveHitIndex >= _headHits) ActiveHitIndex++;
                    _headHits++;
                }
                else
                {
                    _hits.Add(hit);
                    Hits.Add(new SearchHitItem(hit, LabelOf(hit.PageIndex)));
                }

                if (ActiveHitIndex < 0) ActivateHit(_hits.IndexOf(hit), scroll);
                if (_hits.Count >= MaxHits) { capped = true; break; }

                if (Environment.TickCount64 - lastPush > 120)
                {
                    lastPush = Environment.TickCount64;
                    PublishHits(capped: false, done: false);
                }
            }
            if (cts.IsCancellationRequested) return;
            PublishHits(capped, done: true);
            if (_hits.Count == 0) FailFind(Document.IsKnownToHaveNoText ? (Strings.NoText, Strings.NoTextToSearch) : (Strings.NoResults, Strings.NoResults));
        }
        catch (OperationCanceledException) { }
        catch (PdfSearchIncompleteException ex) when (ex.UnreadPages < ex.PageCount) // the others have been searched
        {
            if (cts.IsCancellationRequested) return;
            PublishHits(capped: false, done: true);
            if (_hits.Count == 0) FailFind((Strings.NoResults, Strings.NoResults));
            FindSummary = $"{FindSummary} · {Strings.UnreadPages(ex.UnreadPages)}";
        }
        catch (ArgumentException) { FailFind((Strings.InvalidPattern, Strings.InvalidPatternBody)); } // of a regular expression, perhaps still being typed
        catch (Exception ex)
        {
            App.Log(ex);
            if (!cts.IsCancellationRequested) FailFind((Strings.SearchFailed, Strings.SearchFailedBody));
        }
    }

    private void FailFind((string InShort, string InFull) reason)
    {
        FindFailed = true;
        (FindCountText, FindSummary) = reason;
    }

    private void PublishHits(bool capped, bool done)
    {
        foreach (var v in Viewports()) v.SetSearchHits(_hits, ActiveHitIndex);
        FindCountText = Strings.MatchPosition(ActiveHitIndex + 1, _hits.Count);
        if (_hits.Count > 0) FindSummary = Strings.ResultCount(_hits.Count, capped || !done);
    }

    public void ActivateHit(int index, bool scroll)
    {
        if (index < 0 || index >= _hits.Count) return;
        ActiveHitIndex = index;
        var hit = _hits[index];
        foreach (var v in Viewports()) v.SetSearchHits(_hits, index);
        FindCountText = Strings.MatchPosition(index + 1, _hits.Count);
        if (scroll) Active.GoToText(hit.PageIndex, hit.CharIndex, hit.Length);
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
            Rotation = (int)Rotation,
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
        SetRotation((PageRotation)(state.Rotation & 3));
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
            ZoomMode = (SessionZoomMode)(int)a.Mode, Rotation = (int)Rotation, UpdatedUtc = DateTime.UtcNow,
        });
        Services.Recent.Touch(FilePath, Document.Title, PageCount, a.PageIndex);
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        Services.Notes.Changed -= OnNotesChanged;
        Document.FormChanged -= OnFormChanged;
        _watcher?.Dispose();
        RememberPosition();
        _findCts?.Cancel();
        foreach (var t in Thumbnails) t.Recycle();
        Secondary?.Close();
        Primary.Close();
        Document.Release();
    }
}
