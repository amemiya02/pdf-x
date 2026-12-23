using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PdfX.Core;
using PdfX.Viewer;
using Windows.ApplicationModel.DataTransfer;

namespace PdfX.ViewModels;

/// <summary>What the view model needs from the window: pickers, prompts and brief notices.</summary>
public interface IShellHost
{
    Task<IReadOnlyList<string>> PickPdfFilesAsync();
    Task<string?> AskPasswordAsync(string fileName, bool previousWasWrong);
    /// <param name="action">Something to offer with the message, e.g. "Undo", which does <paramref name="run"/>.</param>
    void Notify(string message, string? action = null, Action? run = null);
    /// <summary>Says what went wrong. Stays until it is put away.</summary>
    void NotifyProblem(string message);
    /// <summary>Whether a newer version of the file is worth losing what was filled in. Null when it cannot be asked now.</summary>
    Task<bool?> AskToReloadAsync(DocumentTab tab);
    bool IsDarkTheme { get; }
}

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IShellHost _host;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private readonly Dictionary<string, Task<DocumentTab?>> _opening = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<(TabState State, int Index)> _closedTabs = [];
    private DocumentTab? _observed;

    public ShellViewModel(IShellHost host)
    {
        _host = host;
        var s = Services.Settings.Current;
        IsSidebarOpen = s.SidebarOpen;
        SidebarWidth = s.SidebarWidth;
        Panel = _chosenPanel = s.SidebarPanel;
        Tabs.CollectionChanged += (_, _) =>
        {
            HasDocument = Tabs.Count > 0;
            ShowWelcome = Tabs.Count == 0;
            TabsChanged?.Invoke(this, EventArgs.Empty);
        };
        // The store raises Changed on whichever thread mutated it (pruning runs on the pool).
        Services.Recent.Changed += (_, _) => _dispatcher.TryEnqueue(RefreshRecent);
        RefreshRecent();
        _ = PruneRecentAsync();
    }

    public ObservableCollection<DocumentTab> Tabs { get; } = [];
    public ObservableCollection<RecentItem> Recent { get; } = [];
    public bool HasClosedTabs => _closedTabs.Count > 0;
    /// <summary>Tabs of the previous session are still being opened: what is open now is not the whole picture.</summary>
    public bool IsRestoring { get; private set; }
    private SessionState? _restoring;

    [ObservableProperty] public partial DocumentTab? ActiveTab { get; set; }
    [ObservableProperty] public partial bool HasDocument { get; set; }
    [ObservableProperty] public partial bool ShowWelcome { get; set; } = true;
    [ObservableProperty] public partial bool HasRecent { get; set; }
    [ObservableProperty] public partial double TabWidth { get; set; } = 180;
    [ObservableProperty] public partial string ZoomLabel { get; set; } = "100%";
    /// <summary>What the document calls the page being read, and how many there are.</summary>
    [ObservableProperty] public partial string PageName { get; set; } = "";
    [ObservableProperty] public partial string PageTotal { get; set; } = "";

    /// <summary>The newer version waiting to be installed ("0.2.0"), or empty.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasUpdate))] public partial string UpdateVersion { get; set; } = "";
    public bool HasUpdate => UpdateVersion.Length > 0;

    /// <summary>
    /// The window is too narrow for a sidebar beside the page. It then lies over the page while it is needed, and
    /// whether it is open says nothing about what the reader wants in a wide window.
    /// </summary>
    [ObservableProperty] public partial bool IsCompact { get; set; }
    partial void OnIsCompactChanged(bool value) => IsSidebarOpen = !value && Services.Settings.Current.SidebarOpen;

    [ObservableProperty] public partial bool IsSidebarOpen { get; set; }
    [ObservableProperty] public partial double SidebarWidth { get; set; }
    [ObservableProperty] public partial SidebarPanel Panel { get; set; }

    public bool IsThumbnailsPanel => Panel == SidebarPanel.Thumbnails;
    public bool IsOutlinePanel => Panel == SidebarPanel.Outline;
    public bool IsHighlightsPanel => Panel == SidebarPanel.Highlights;
    public bool IsSearchPanel => Panel == SidebarPanel.Search;

    /// <summary>Something is being searched for. Its results are a panel of their own, there only meanwhile.</summary>
    [ObservableProperty] public partial bool IsSearching { get; set; }
    private SidebarPanel _chosenPanel; // to go back to after a search

    public event EventHandler? ActiveTabChanged;
    public event EventHandler? TabsChanged;
    public event EventHandler<DocumentTab>? TabOpened;
    public event EventHandler<DocumentTab>? TabClosed;

    /// <summary>The paper tone to draw with: the user's choice, or Night when it follows a dark app.</summary>
    public PageAppearance EffectiveAppearance
    {
        get
        {
            var s = Services.Settings.Current;
            return s.PageAppearance == PaperTone.Automatic
                ? _host.IsDarkTheme ? PageAppearance.Night : PageAppearance.Original
                : (PageAppearance)(int)s.PageAppearance;
        }
    }

    // ───────────────────────── tabs ─────────────────────────

    partial void OnActiveTabChanged(DocumentTab? oldValue, DocumentTab? newValue)
    {
        if (_observed is not null) _observed.PropertyChanged -= ActiveTab_PropertyChanged;
        _observed = newValue;
        if (newValue is not null) newValue.PropertyChanged += ActiveTab_PropertyChanged;

        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        ShowPosition();
        ShowSearchState();
        ActiveTabChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ActiveTab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTab.ZoomLabel) or nameof(DocumentTab.PageLabel)) ShowPosition();
    }

    private void ShowPosition()
    {
        if (ActiveTab is not { } tab) return;
        ZoomLabel = tab.ZoomLabel;
        PageName = tab.PageName;
        PageTotal = $"/ {tab.PageCount}";
    }

    internal void OnFindStateChanged(DocumentTab tab)
    {
        if (ReferenceEquals(tab, ActiveTab)) ShowSearchState();
    }

    /// <summary>
    /// The results of a search come up with it, and again with its tab, unless the reader has turned to another panel there.
    /// </summary>
    private void ShowSearchState()
    {
        IsSearching = ActiveTab?.HasFindQuery == true;
        if (ActiveTab is { } tab && !IsSearching) tab.HasLeftResults = false;
        Panel = IsSearching && !ActiveTab!.HasLeftResults ? SidebarPanel.Search : _chosenPanel;
    }

    partial void OnPanelChanged(SidebarPanel value)
    {
        OnPropertyChanged(nameof(IsThumbnailsPanel));
        OnPropertyChanged(nameof(IsOutlinePanel));
        OnPropertyChanged(nameof(IsHighlightsPanel));
        OnPropertyChanged(nameof(IsSearchPanel));
        if (IsSearching && ActiveTab is { } tab) tab.HasLeftResults = value != SidebarPanel.Search;
        if (value == SidebarPanel.Search) return;
        _chosenPanel = value;
        Services.Settings.Update(s => s.SidebarPanel = value);
    }

    partial void OnIsSidebarOpenChanged(bool value)
    {
        if (!IsCompact) Services.Settings.Update(s => s.SidebarOpen = value);
    }

    /// <summary>In a narrow window the sidebar covers the page: it has done its work once something in it was chosen.</summary>
    public void LeaveSidebar()
    {
        if (IsCompact) IsSidebarOpen = false;
    }

    public void ShowPanel(SidebarPanel panel)
    {
        if (IsSidebarOpen && Panel == panel) { IsSidebarOpen = false; return; }
        Panel = panel;
        IsSidebarOpen = true;
    }

    /// <param name="startPage">0-based page to open at (a command-line <c>--page</c>); wins over the remembered position.</param>
    /// <param name="index">Where to put the tab; at the end when null.</param>
    public async Task<DocumentTab?> OpenAsync(string path, bool activate = true, TabState? restore = null, int? startPage = null, int? index = null)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception) { return null; }

        foreach (var open in Tabs)
        {
            if (!string.Equals(open.FilePath, full, StringComparison.OrdinalIgnoreCase)) continue;
            if (activate) ActiveTab = open;
            if (startPage is { } page && open.PageCount > 0) open.GoToPage(Math.Clamp(page, 0, open.PageCount - 1));
            return open;
        }

        // Two requests for the same file (a forwarded launch during session restore, a drop
        // while a password prompt is up) must share one open instead of producing two tabs.
        if (_opening.TryGetValue(full, out var pending))
        {
            var same = await pending;
            if (same is not null && activate) ActiveTab = same;
            if (same is { PageCount: > 0 } && startPage is { } page) same.GoToPage(Math.Clamp(page, 0, same.PageCount - 1));
            return same;
        }

        var opening = OpenCoreAsync(full, activate, restore, startPage, index);
        _opening[full] = opening;
        try { return await opening; }
        finally { _opening.Remove(full); }
    }

    private async Task<DocumentTab?> OpenCoreAsync(string full, bool activate, TabState? restore, int? startPage, int? index)
    {
        if (!File.Exists(full))
        {
            Services.Recent.Remove(full);
            _host.NotifyProblem(string.Format(Strings.FileMissingFormat, Path.GetFileName(full)));
            return null;
        }

        PdfDocument? document = null;
        string? password = null;
        bool wrong = false;
        while (document is null)
        {
            try
            {
                document = await PdfDocument.OpenAsync(full, password);
            }
            catch (PdfPasswordRequiredException)
            {
                password = await _host.AskPasswordAsync(Path.GetFileName(full), wrong);
                if (password is null) return null;
                wrong = true;
            }
            catch (Exception ex)
            {
                _host.NotifyProblem(string.Format(ReasonFor(ex), Path.GetFileName(full)));
                // Only for the moment, being locked or half written: it stays in the session for next time.
                if (restore is not null && IsRestoring && (ex is PdfLoadException { Problem: PdfLoadProblem.Unreadable } || !await Task.Run(() => DocumentWatcher.IsComplete(full))))
                    _unopened.Add(restore);
                return null;
            }
        }

        var tab = await DocumentTab.CreateAsync(this, document);
        // Exactly one initial view is handed to the viewport: a second one racing the first
        // layout is how a requested page used to lose to the remembered position.
        // Asked for by name, but also open last time: it comes back as it was, split view and all.
        if (startPage is null) restore ??= _restoring?.Tabs.Find(t => string.Equals(t.FilePath, full, StringComparison.OrdinalIgnoreCase));
        bool known = Services.Recent.TryGetPosition(full, out var p);
        if (known && restore is null) tab.SetRotation((PageRotation)(p!.Rotation & 3));
        if (restore is not null) tab.RestoreState(restore);
        else if (startPage is { } page && tab.PageCount > 0)
            tab.Primary.RestoreAnchor(new ViewAnchor(Math.Clamp(page, 0, tab.PageCount - 1), 0, 0, 1.0, ZoomMode.FitWidth));
        else if (known)
            tab.Primary.RestoreAnchor(new ViewAnchor(p!.PageIndex, p.X, p.Y, p.Zoom, (ZoomMode)(int)p.ZoomMode));
        else ApplyDefaultZoom(tab.Primary);

        if (index is { } at) Tabs.Insert(Math.Clamp(at, 0, Tabs.Count), tab);
        else Tabs.Add(tab);
        _unopened.RemoveAll(t => string.Equals(t.FilePath, full, StringComparison.OrdinalIgnoreCase));
        TabOpened?.Invoke(this, tab);
        if (activate || ActiveTab is null) ActiveTab = tab;
        Services.Recent.Touch(full, document.Title, document.PageCount, tab.Primary.CurrentPage);
        return tab;
    }

    private static string ReasonFor(Exception problem) => problem switch
    {
        { InnerException: UnauthorizedAccessException } => Strings.OpenDeniedFormat,
        { InnerException: IOException { HResult: SharingViolation or LockViolation } } => Strings.OpenInUseFormat,
        PdfLoadException { Problem: PdfLoadProblem.Damaged } => Strings.OpenDamagedFormat,
        PdfLoadException { Problem: PdfLoadProblem.UnsupportedProtection } => Strings.OpenProtectionFormat,
        PdfLoadException { Problem: PdfLoadProblem.TooLarge } => Strings.OpenTooLargeFormat,
        _ => Strings.OpenFailedFormat,
    };

    private const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);

    /// <summary>Fits the pages the way the reader asks for, and new documents from now on too.</summary>
    public void Fit(DefaultZoomMode mode)
    {
        if (ActiveTab?.Active is not { IsPresenting: false } viewport) return;
        switch (mode)
        {
            case DefaultZoomMode.FitPage: viewport.FitPage(); break;
            case DefaultZoomMode.ActualSize: viewport.ActualSize(); break;
            default: viewport.FitWidth(); break;
        }
        if (Services.Settings.Current.DefaultZoom != mode) Services.Settings.Update(s => s.DefaultZoom = mode);
    }

    private static void ApplyDefaultZoom(PdfViewport viewport)
    {
        switch (Services.Settings.Current.DefaultZoom)
        {
            case DefaultZoomMode.FitPage: viewport.FitPage(); break;
            case DefaultZoomMode.ActualSize: viewport.ActualSize(); break;
        }
    }

    public void CloseTab(DocumentTab? tab)
    {
        if (tab is null) return;
        int index = Tabs.IndexOf(tab);
        if (index < 0) return;
        _closedTabs.Push((tab.CaptureState(), index));

        if (ReferenceEquals(ActiveTab, tab))
            ActiveTab = Tabs.Count == 1 ? null : Tabs[index == Tabs.Count - 1 ? index - 1 : index + 1];
        Tabs.RemoveAt(index);
        TabClosed?.Invoke(this, tab);
        tab.Close();
    }

    public void CloseOtherTabs(DocumentTab keep)
    {
        ActiveTab = keep;
        for (int i = Tabs.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(Tabs[i], keep)) CloseTab(Tabs[i]);
    }

    /// <summary>Brings back the tab closed last, where it was, at the page it showed. Does nothing when there is none.</summary>
    public async Task ReopenClosedTabAsync()
    {
        while (_closedTabs.TryPop(out var closed))
        {
            // One that has been opened again by hand, or whose file is gone, is not worth a message.
            bool open = false;
            foreach (var t in Tabs) open |= string.Equals(t.FilePath, closed.State.FilePath, StringComparison.OrdinalIgnoreCase);
            if (open || !File.Exists(closed.State.FilePath)) continue;
            await OpenAsync(closed.State.FilePath, restore: closed.State, index: closed.Index);
            return;
        }
    }

    public void CycleTab(int delta)
    {
        if (Tabs.Count < 2 || ActiveTab is null) return;
        int i = (Tabs.IndexOf(ActiveTab) + delta + Tabs.Count) % Tabs.Count;
        ActiveTab = Tabs[i];
    }

    public async Task OpenFileAsync()
    {
        var files = await _host.PickPdfFilesAsync();
        for (int i = 0; i < files.Count; i++) await OpenAsync(files[i], activate: i == files.Count - 1);
    }

    public void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    // ───────────────────────── settings fan-out ─────────────────────────

    public void ApplySettingsToTabs()
    {
        var s = Services.Settings.Current;
        foreach (var tab in Tabs) tab.ApplySettings(s);
    }

    // ───────────────────────── recents and session ─────────────────────────

    private void RefreshRecent()
    {
        // Rows whose record did not change are kept, so their covers do not blink on every update.
        var previous = new Dictionary<string, RecentItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Recent) previous[item.FilePath] = item;

        var next = new List<RecentItem>(10);
        foreach (var file in Services.Recent.Items.Take(10))
        {
            int page = Services.Recent.TryGetPosition(file.FilePath, out var position) ? position.PageIndex : file.LastPageIndex;
            next.Add(previous.TryGetValue(file.FilePath, out var kept) && kept.File == file && kept.PageIndex == page
                ? kept
                : new RecentItem(file, page));
        }

        bool same = next.Count == Recent.Count;
        for (int i = 0; same && i < next.Count; i++) same = ReferenceEquals(next[i], Recent[i]);
        if (!same)
        {
            Recent.Clear();
            foreach (var item in next) Recent.Add(item);
        }
        HasRecent = Recent.Count > 0;
    }

    public void RemoveRecent(string filePath)
    {
        Services.Recent.Remove(filePath);
        CoverCache.Remove(filePath);
    }

    public void ClearRecent()
    {
        Services.Recent.Clear();
        CoverCache.Clear();
    }

    private static async Task PruneRecentAsync()
    {
        try { await Services.Recent.PruneMissingAsync(); }
        catch (Exception) { /* best effort */ }
    }

    public SessionState CaptureSession(WindowPlacement placement)
    {
        var state = new SessionState { Window = placement, ActiveTabIndex = ActiveTab is null ? -1 : Tabs.IndexOf(ActiveTab) };
        foreach (var tab in Tabs) state.Tabs.Add(tab.CaptureState());
        state.Tabs.AddRange(_unopened);
        return state;
    }

    // Documents of the last session that could not be opened for the moment, their drive or share not
    // being connected for example: they are kept for the next one, not forgotten.
    private readonly List<TabState> _unopened = [];

    /// <summary>Says something to the reader in passing.</summary>
    public void Notify(string message, string? action = null, Action? run = null) => _host.Notify(message, action, run);
    public void NotifyProblem(string message) => _host.NotifyProblem(message);
    internal Task<bool?> AskToReloadAsync(DocumentTab tab) => _host.AskToReloadAsync(tab);

    private int _copies;

    /// <summary>
    /// Puts text on the clipboard once it has been read. For a whole book that takes a moment, and what is copied in the
    /// meantime counts instead.
    /// </summary>
    public async Task CopyAsync(Task<string> reading, string? confirmation = null)
    {
        int copy = ++_copies;
        try
        {
            string text = await reading;
            if (copy != _copies) return;
            if (text.Length == 0) { Notify(Strings.NothingSelected); return; }
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush(); // so that it outlives the app
            if (confirmation is not null) Notify(confirmation);
        }
        catch (OperationCanceledException) { } // closed meanwhile
        catch (Exception ex)
        {
            App.Log(ex);
            NotifyProblem(ex is PdfLoadException ? Strings.OutOfReach : Strings.CopyFailed); // another program is holding the clipboard
        }
    }

    public void CopyPath(string path) => _ = CopyAsync(Task.FromResult(path), Strings.CopiedPath);

    /// <summary>
    /// Opens the document that was being read first, so it is there at once however many others there
    /// are; the rest fill in around it. <paramref name="before"/> opens what was asked for by name.
    /// </summary>
    public async Task RestoreSessionAsync(SessionState state, Func<Task> before)
    {
        IsRestoring = true;
        _restoring = state;
        try
        {
            await Attempt(before);
            int first = Math.Clamp(state.ActiveTabIndex, 0, Math.Max(0, state.Tabs.Count - 1));
            var opened = new List<(DocumentTab Tab, int Order)>(state.Tabs.Count);
            foreach (var tab in Tabs)
                if (state.Tabs.FindIndex(t => string.Equals(t.FilePath, tab.FilePath, StringComparison.OrdinalIgnoreCase)) is >= 0 and var order)
                    opened.Add((tab, order));
            if (state.Tabs.Count > 0) await Attempt(() => Restore(first));
            for (int i = 0; i < state.Tabs.Count; i++)
                if (i != first) await Attempt(() => Restore(i));

            // One document must not cost the others.
            static async Task Attempt(Func<Task> open)
            {
                try { await open(); }
                catch (Exception ex) { App.Log(ex); }
            }

            async Task Restore(int order)
            {
                var t = state.Tabs[order];
                var (exists, reachable) = await Task.Run(() => (File.Exists(t.FilePath), Directory.Exists(Path.GetPathRoot(t.FilePath))));
                if (!exists)
                {
                    if (!reachable) _unopened.Add(t);
                    return;
                }
                // Next to its left neighbour of last time, wherever the user has moved that since.
                int index = 0;
                foreach (var (tab, other) in opened)
                    if (other < order && Tabs.IndexOf(tab) is >= 0 and var at) index = Math.Max(index, at + 1);
                if (await OpenAsync(t.FilePath, activate: false, restore: t, index: index) is { } restored) opened.Add((restored, order));
            }
        }
        finally
        {
            IsRestoring = false;
            _restoring = null;
        }
        if (Tabs.Count > 0) ActiveTab ??= Tabs[0];
    }
}
