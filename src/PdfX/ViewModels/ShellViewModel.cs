using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfX.Core;
using PdfX.Viewer;

namespace PdfX.ViewModels;

/// <summary>What the view model needs from the window: pickers, prompts and brief notices.</summary>
public interface IShellHost
{
    Task<IReadOnlyList<string>> PickPdfFilesAsync();
    Task<string?> AskPasswordAsync(string fileName, bool previousWasWrong);
    void Notify(string message);
    void ShowFind(string? seed);
    bool IsDarkTheme { get; }
}

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IShellHost _host;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private readonly Dictionary<string, Task<DocumentTab?>> _opening = new(StringComparer.OrdinalIgnoreCase);
    private DocumentTab? _observed;

    public ShellViewModel(IShellHost host)
    {
        _host = host;
        var s = Services.Settings.Current;
        IsSidebarOpen = s.SidebarOpen;
        SidebarWidth = s.SidebarWidth;
        Panel = s.SidebarPanel == SidebarPanel.Search ? SidebarPanel.Thumbnails : s.SidebarPanel;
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

    [ObservableProperty] public partial DocumentTab? ActiveTab { get; set; }
    [ObservableProperty] public partial bool HasDocument { get; set; }
    [ObservableProperty] public partial bool ShowWelcome { get; set; } = true;
    [ObservableProperty] public partial bool HasRecent { get; set; }
    [ObservableProperty] public partial double TabWidth { get; set; } = 180;
    [ObservableProperty] public partial string ZoomLabel { get; set; } = "100%";

    /// <summary>The newer version waiting to be installed ("0.2.0"), or empty.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasUpdate))] public partial string UpdateVersion { get; set; } = "";
    public bool HasUpdate => UpdateVersion.Length > 0;

    [ObservableProperty] public partial bool IsSidebarOpen { get; set; }
    [ObservableProperty] public partial double SidebarWidth { get; set; }
    [ObservableProperty] public partial SidebarPanel Panel { get; set; }

    public bool IsThumbnailsPanel => Panel == SidebarPanel.Thumbnails;
    public bool IsOutlinePanel => Panel == SidebarPanel.Outline;
    public bool IsHighlightsPanel => Panel == SidebarPanel.Highlights;

    // While a find query is active its results take over the sidebar, as in Preview.
    public bool ShowSearchResults => ActiveTab?.HasFindQuery == true;
    public bool ShowThumbnails => !ShowSearchResults && IsThumbnailsPanel;
    public bool ShowOutline => !ShowSearchResults && IsOutlinePanel;
    public bool ShowHighlights => !ShowSearchResults && IsHighlightsPanel;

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
            if (s.PageAppearance == PaperTone.Original && s.NightPaperFollowsDarkTheme && _host.IsDarkTheme)
                return PageAppearance.Night;
            return (PageAppearance)(int)s.PageAppearance;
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
        ZoomLabel = newValue?.ZoomLabel ?? "100%";
        RaisePanelVisibility();
        ActiveTabChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ActiveTab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentTab.ZoomLabel)) ZoomLabel = ActiveTab?.ZoomLabel ?? "100%";
    }

    internal void OnFindStateChanged(DocumentTab tab)
    {
        if (ReferenceEquals(tab, ActiveTab)) RaisePanelVisibility();
    }

    partial void OnPanelChanged(SidebarPanel value)
    {
        OnPropertyChanged(nameof(IsThumbnailsPanel));
        OnPropertyChanged(nameof(IsOutlinePanel));
        OnPropertyChanged(nameof(IsHighlightsPanel));
        RaisePanelVisibility();
        Services.Settings.Update(s => s.SidebarPanel = value);
    }

    private void RaisePanelVisibility()
    {
        OnPropertyChanged(nameof(ShowSearchResults));
        OnPropertyChanged(nameof(ShowThumbnails));
        OnPropertyChanged(nameof(ShowOutline));
        OnPropertyChanged(nameof(ShowHighlights));
    }

    partial void OnIsSidebarOpenChanged(bool value) => Services.Settings.Update(s => s.SidebarOpen = value);

    public void ShowPanel(SidebarPanel panel)
    {
        if (IsSidebarOpen && Panel == panel && !ShowSearchResults) { IsSidebarOpen = false; return; }
        Panel = panel;
        IsSidebarOpen = true;
    }

    /// <param name="startPage">0-based page to open at (a command-line <c>--page</c>); wins over the remembered position.</param>
    public async Task<DocumentTab?> OpenAsync(string path, bool activate = true, TabState? restore = null, int? startPage = null)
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

        var opening = OpenCoreAsync(full, activate, restore, startPage);
        _opening[full] = opening;
        try { return await opening; }
        finally { _opening.Remove(full); }
    }

    private async Task<DocumentTab?> OpenCoreAsync(string full, bool activate, TabState? restore, int? startPage)
    {
        if (!File.Exists(full))
        {
            Services.Recent.Remove(full);
            _host.Notify(string.Format(Strings.FileMissingFormat, Path.GetFileName(full)));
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
                try { password = await _host.AskPasswordAsync(Path.GetFileName(full), wrong); }
                catch (Exception) { password = null; }
                if (password is null) return null;
                wrong = true;
            }
            catch (Exception)
            {
                _host.Notify(string.Format(Strings.OpenFailedFormat, Path.GetFileName(full)));
                return null;
            }
        }

        var tab = await DocumentTab.CreateAsync(this, document);
        // Exactly one initial view is handed to the viewport: a second one racing the first
        // layout is how a requested page used to lose to the remembered position.
        if (restore is not null) tab.RestoreState(restore);
        else if (startPage is { } page && tab.PageCount > 0)
            tab.Primary.RestoreAnchor(new ViewAnchor(Math.Clamp(page, 0, tab.PageCount - 1), 0, 0, 1.0, ZoomMode.FitWidth));
        else if (Services.Recent.TryGetPosition(full, out var p))
            tab.Primary.RestoreAnchor(new ViewAnchor(p.PageIndex, p.X, p.Y, p.Zoom, (ZoomMode)(int)p.ZoomMode));
        else ApplyDefaultZoom(tab.Primary);

        Tabs.Add(tab);
        TabOpened?.Invoke(this, tab);
        if (activate || ActiveTab is null) ActiveTab = tab;
        Services.Recent.Touch(full, document.Title, document.PageCount, tab.Primary.CurrentPage);
        return tab;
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

    public void CycleTab(int delta)
    {
        if (Tabs.Count < 2 || ActiveTab is null) return;
        int i = (Tabs.IndexOf(ActiveTab) + delta + Tabs.Count) % Tabs.Count;
        ActiveTab = Tabs[i];
    }

    // ───────────────────────── commands bound from XAML ─────────────────────────

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        var files = await _host.PickPdfFilesAsync();
        for (int i = 0; i < files.Count; i++) await OpenAsync(files[i], activate: i == files.Count - 1);
    }

    [RelayCommand] private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;
    [RelayCommand] private void Find() => _host.ShowFind(null);
    [RelayCommand] private void ZoomIn() => ActiveTab?.Active.ZoomIn();
    [RelayCommand] private void ZoomOut() => ActiveTab?.Active.ZoomOut();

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
        foreach (var tab in Tabs)
        {
            state.Tabs.Add(tab.CaptureState());
            tab.RememberPosition();
        }
        return state;
    }

    public async Task RestoreSessionAsync(SessionState state)
    {
        DocumentTab? active = null;
        for (int i = 0; i < state.Tabs.Count; i++)
        {
            var t = state.Tabs[i];
            if (!File.Exists(t.FilePath)) continue;
            var tab = await OpenAsync(t.FilePath, activate: false, restore: t);
            if (i == state.ActiveTabIndex) active = tab;
        }
        if (active is not null) ActiveTab = active;
        else if (Tabs.Count > 0) ActiveTab ??= Tabs[0];
    }
}
