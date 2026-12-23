using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfX.Core;
using PdfX.ViewModels;
using PdfX.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage;

namespace PdfX;

public sealed partial class MainWindow : Window, IShellHost
{
    private const double CollapsedToggleInset = 52; // room for the sidebar toggle when the sidebar is closed
    private const double OpenToggleInset = 6;
    private const double RoomForPage = 480; // with less than this left beside it, the sidebar lies over the page
    private static readonly SizeInt32 Smallest = new(500, 360); // in DIPs: the toolbar and one tab still fit

    private readonly Dictionary<DocumentTab, DocumentView> _views = [];
    private readonly DispatcherTimer _toastTimer = new();
    private readonly Notices _notices = new();
    private RectInt32[] _passthrough = [];
    private double _sidebarWidthOrigin;
    private bool _sidebarShown;
    private int _sidebarRun;
    private bool _fullScreen;
    private bool _closed;
    private bool _restartAfterClose;
    private WindowPlacement _placement = new();
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    public MainWindow()
    {
        ViewModel = new ShellViewModel(this);
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.Title = Strings.AppName;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "pdf-x.ico"));
        ApplyTheme();
        RestorePlacement();

        Motion.AttachEntrance(Toast, new Vector2(0, 8));
        Motion.AttachEntrance(DropOverlay, Vector2.Zero);
        _toastTimer.Tick += (_, _) => PutNoticeAway();

        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.TabOpened += (_, tab) => AttachView(tab);
        ViewModel.TabClosed += (_, tab) => DetachView(tab);
        ViewModel.ActiveTabChanged += (_, _) => OnActiveTabChanged();
        ViewModel.TabsChanged += (_, _) => { UpdateTabWidth(); QueueSessionSave(); };
        _sessionTimer.Tick += (_, _) => { _sessionTimer.Stop(); SaveSession(); };
        // Folders that report no changes (some network shares) are caught here.
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) ViewModel.ActiveTab?.CheckFile(); };
        Services.Settings.Changed += (_, _) => DispatcherQueue.TryEnqueue(OnSettingsChanged);
        Services.Saving.KeepsFailing += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!_closed) NotifyProblem(Strings.SavingKeepsFailing); });

        Sidebar.EditNoteRequested += (_, item) => { if (ViewModel.ActiveTab is { } tab) _ = EditNoteAsync(tab, item); };
        Palette.Provider = BuildPaletteRows;
        Palette.Closed += (_, _) => ActiveView?.FocusViewport();

        Root.Loaded += (_, _) =>
        {
            Root.XamlRoot.Changed += (_, _) => LimitSize(Scale); // moved to a screen with another scale, perhaps
            UpdateCompact();
            UpdateTitleBar();
            UpdateSidebar(animate: false);
            UpdatePassthrough();
            _ready.TrySetResult();
        };
        Root.SizeChanged += (_, _) =>
        {
            UpdateCompact();
            UpdateTitleBar();
            UpdatePassthrough();
        };
        Root.LayoutUpdated += (_, _) => UpdatePassthrough();
        Root.ActualThemeChanged += (_, _) => OnSettingsChanged();
        InitializeCommands();
        InitializeInput();
        InitializeUpdates();
        InitializeOutput();

        Closed += OnClosed;
    }

    public ShellViewModel ViewModel { get; }

    private DocumentView? ActiveView => ViewModel.ActiveTab is { } tab && _views.TryGetValue(tab, out var view) ? view : null;
    private double Scale => Root.XamlRoot?.RasterizationScale ?? 1.0;

    // ───────────────────────── IShellHost ─────────────────────────

    public bool IsDarkTheme => Root.ActualTheme == ElementTheme.Dark;

    public async Task<IReadOnlyList<string>> PickPdfFilesAsync()
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".pdf");
            var picked = await picker.PickMultipleFilesAsync();
            var paths = new List<string>(picked.Count);
            foreach (var file in picked) paths.Add(file.Path);
            return paths;
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<string?> AskPasswordAsync(string fileName, bool previousWasWrong)
    {
        var box = new PasswordBox { PlaceholderText = Strings.Password, Width = 320 };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = previousWasWrong ? Strings.PasswordWrong : fileName, TextWrapping = TextWrapping.Wrap,
            Style = Resource.Style(previousWasWrong ? "ProblemText" : "SecondaryText"),
        });
        panel.Children.Add(box);
        var dialog = NewDialog(Strings.PasswordTitle, panel, Strings.Unlock, Strings.Cancel);
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        bool entered = false;
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = entered = true; dialog.Hide(); } };
        return await ShowAsync(dialog) == ContentDialogResult.Primary || entered ? box.Password : null;
    }

    public void Notify(string message, string? action = null, Action? run = null)
    {
        _notices.Tell(message, action, run);
        ShowNotice();
    }

    public void NotifyProblem(string message)
    {
        _notices.Fail(message);
        ShowNotice();
    }

    private void ShowNotice()
    {
        _toastTimer.Stop();
        if (_notices.Shown is not { } notice)
        {
            Toast.Visibility = Visibility.Collapsed;
            return;
        }
        ToastText.Text = notice.Message;
        ToastAction.Content = notice.Action;
        ToastIcon.Visibility = ToastClose.Visibility = notice.IsFailure ? Visibility.Visible : Visibility.Collapsed;
        ToastAction.Visibility = notice.Action is not null ? Visibility.Visible : Visibility.Collapsed;
        Toast.Margin = Toast.Margin with { Bottom = JobCard.Visibility == Visibility.Visible ? 120 : 64 };
        Toast.Visibility = Visibility.Visible;
        Announce(ToastText);
        if (notice.IsFailure) return;
        // Long enough to read, and to reach the button.
        _toastTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(notice.Message.Length * (Strings.IsChinese ? 0.12 : 0.05), notice.Action is null ? 2.2 : 6, 7));
        _toastTimer.Start();
    }

    private void PutNoticeAway()
    {
        _notices.PutAway();
        ShowNotice();
    }

    private void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        var run = _notices.Shown?.Run;
        PutNoticeAway();
        run?.Invoke();
        ActiveView?.FocusViewport();
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e)
    {
        PutNoticeAway();
        ActiveView?.FocusViewport();
    }

    /// <summary>Has a screen reader read a text that appeared by itself.</summary>
    private static void Announce(TextBlock text) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    private void ShowFind(string? seed) => ActiveView?.ShowFind(seed);

    // WinUI allows one ContentDialog per window; a second ShowAsync throws. Dialogs take turns.
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly TaskCompletionSource _ready = new();

    private async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        await _dialogGate.WaitAsync();
        try
        {
            // A protected file named on the command line is read before the window has any content to show a dialog on.
            await _ready.Task;
            dialog.XamlRoot = Root.XamlRoot;
            dialog.RequestedTheme = Root.ActualTheme;
            return await dialog.ShowAsync();
        }
        finally { _dialogGate.Release(); }
    }

    private static ContentDialog NewDialog(string title, object content, string? primary, string close) => new()
    {
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? "",
        CloseButtonText = close,
        DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
    };

    // ───────────────────────── theme and title bar ─────────────────────────

    private void ApplyTheme()
    {
        var theme = Services.Settings.Current.Theme;
        Root.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            AppTheme.Light => TitleBarTheme.Light,
            AppTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }

    private void OnSettingsChanged()
    {
        if (_closed) return;
        ApplyTheme();
        ViewModel.ApplySettingsToTabs();
        foreach (var portal in _portals) portal.Card.Appearance = ViewModel.EffectiveAppearance;
    }

    private void UpdateCompact() => ViewModel.IsCompact = Root.ActualWidth - ViewModel.SidebarWidth < RoomForPage;

    /// <summary>Makes room for the window's own buttons, and leaves out what a narrow window has no room for.</summary>
    private void UpdateTitleBar()
    {
        // RightInset is in physical pixels; XAML wants DIPs.
        CaptionInset.Width = new GridLength(_fullScreen ? 8 : Math.Max(AppWindow.TitleBar.RightInset / Scale, 8) + 4);

        double width = Root.ActualWidth - (_sidebarShown && !ViewModel.IsCompact ? ViewModel.SidebarWidth : 0);
        ZoomOutButton.Visibility = ZoomInButton.Visibility = width >= 760 ? Visibility.Visible : Visibility.Collapsed;
        ZoomButton.Visibility = ZoomDivider.Visibility = width >= 640 ? Visibility.Visible : Visibility.Collapsed;
        PageCount.Visibility = width >= 560 ? Visibility.Visible : Visibility.Collapsed;
        NewTabButton.Visibility = ViewModel.HasDocument && width >= 560 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Everything interactive in the title strip is declared as a pass-through region so the
    /// rest of the strip keeps native window dragging, double-click maximize and snap layouts.
    /// </summary>
    private void UpdatePassthrough()
    {
        if (Root.XamlRoot is null || _closed) return;
        double scale = Scale;
        var rects = new List<RectInt32>(6);
        Add(SidebarToggle);
        Add(TabStrip);
        Add(TabsButton);
        Add(NewTabButton);
        Add(TitleControls);
        if (_sidebarShown) Add(Sidebar.PanelSwitcherElement);
        if (SidebarScrim.Visibility == Visibility.Visible) // a click anywhere but on the window's own buttons puts the sidebar away
            rects.Add(new RectInt32(0, 0, (int)((Root.ActualWidth - CaptionInset.Width.Value) * scale), (int)(TitleRow.ActualHeight * scale)));

        bool same = rects.Count == _passthrough.Length;
        for (int i = 0; same && i < rects.Count; i++) same = rects[i].Equals(_passthrough[i]);
        if (same) return;
        _passthrough = [.. rects];
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, _passthrough);

        void Add(FrameworkElement element)
        {
            if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
            Rect b;
            try { b = element.TransformToVisual(null).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight)); }
            catch (Exception) { return; }
            rects.Add(new RectInt32((int)Math.Floor(b.X * scale), (int)Math.Floor(b.Y * scale),
                (int)Math.Ceiling(b.Width * scale), (int)Math.Ceiling(b.Height * scale)));
        }
    }

    private void SaveSession()
    {
        if (_closed) return;
        // Half a restored session must not replace the whole one.
        if (ViewModel.IsRestoring) { QueueSessionSave(); return; }
        Services.Session.Save(ViewModel.CaptureSession(CapturePlacement()));
    }

    /// <summary>
    /// Keeps the saved session at most a few seconds behind, so a crash or a power cut costs nothing.
    /// A window opened beside the main one leaves the main one's session alone.
    /// </summary>
    private void QueueSessionSave()
    {
        if (!_closed && !Program.Launch.NewWindow && !_sessionTimer.IsEnabled) _sessionTimer.Start();
    }

    private void UpdateWindowTitle() =>
        AppWindow.Title = ViewModel.ActiveTab is { } tab ? $"{tab.Title} – {Strings.AppName}" : Strings.AppName;

    // ───────────────────────── sidebar ─────────────────────────

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ShellViewModel.IsSidebarOpen) or nameof(ShellViewModel.HasDocument):
                UpdateSidebar(animate: true);
                UpdateTitleBar();
                // It has covered the page, which has the keyboard again now, unless that has moved on already.
                if (ViewModel is { IsCompact: true, IsSidebarOpen: false } && !IsTextInputFocused) ActiveView?.FocusViewport();
                break;
            case nameof(ShellViewModel.IsCompact): UpdateSidebar(animate: false); break;
            case nameof(ShellViewModel.PageName) or nameof(ShellViewModel.PageTotal): ShowPageName(); break;
        }
    }

    private void UpdateSidebar(bool animate)
    {
        bool show = ViewModel.IsSidebarOpen && ViewModel.HasDocument && !_fullScreen;
        bool over = ViewModel.IsCompact;
        double closedInset = ViewModel.HasDocument ? CollapsedToggleInset : 12;
        if (show == _sidebarShown && animate)
        {
            // Nothing to animate, but the title row still has to make room for the sidebar toggle
            // when the first document opens with the sidebar closed.
            if (!show) ToggleInset.Width = new GridLength(closedInset);
            return;
        }
        _sidebarShown = show;
        int run = ++_sidebarRun; // a newer toggle supersedes an animation still in flight

        double width = over ? Math.Min(ViewModel.SidebarWidth, Root.ActualWidth - 64) : ViewModel.SidebarWidth;
        double from = over ? (Sidebar.Visibility == Visibility.Visible ? width + _sidebarSlide.X : 0) : SidebarColumn.ActualWidth;
        Sidebar.Width = width;
        Sidebar.RenderTransform = _sidebarSlide;
        Sidebar.HorizontalAlignment = over ? HorizontalAlignment.Left : HorizontalAlignment.Right; // slides with the seam instead of squashing
        Grid.SetColumnSpan(Sidebar, over ? 2 : 1);
        if (show) Sidebar.Visibility = Visibility.Visible;
        SidebarSizer.Visibility = show && !over ? Visibility.Visible : Visibility.Collapsed;
        SidebarScrim.Visibility = show && over ? Visibility.Visible : Visibility.Collapsed;

        void Apply(double shown)
        {
            if (run != _sidebarRun) return;
            double beside = over ? 0 : Math.Max(0, shown);
            SidebarColumn.Width = new GridLength(beside);
            _sidebarSlide.X = over ? shown - width : 0;
            SetDeskSeam(beside > 0.5);
            double t = width <= 0 ? 0 : Math.Clamp(beside / width, 0, 1);
            ToggleInset.Width = new GridLength(closedInset + (OpenToggleInset - closedInset) * t);
        }

        void Done()
        {
            if (run != _sidebarRun) return;
            if (!_sidebarShown) Sidebar.Visibility = Visibility.Collapsed;
            UpdateTitleBar();
            UpdateTabWidth();
        }

        if (animate) Motion.Tween(from, show ? width : 0, Apply, Done);
        else { Apply(show ? width : 0); Done(); }
    }

    private readonly Microsoft.UI.Xaml.Media.TranslateTransform _sidebarSlide = new();

    private void SidebarScrim_Tapped(object sender, TappedRoutedEventArgs e) => ViewModel.LeaveSidebar();

    /// <summary>With the sidebar open the desk has a left edge and a rounded corner; alone it is a plain sheet.</summary>
    private void SetDeskSeam(bool seam)
    {
        if (_deskSeam == seam && _deskSeamFullScreen == _fullScreen) return;
        _deskSeam = seam;
        _deskSeamFullScreen = _fullScreen;
        Desk.CornerRadius = seam ? new CornerRadius(((CornerRadius)Application.Current.Resources["RadiusCard"]).TopLeft, 0, 0, 0) : default;
        Desk.BorderThickness = new Thickness(seam ? 1 : 0, _fullScreen ? 0 : 1, 0, 0);
    }

    private bool _deskSeam;
    private bool _deskSeamFullScreen;

    private void SidebarSizer_DragDelta(object? sender, Point delta)
    {
        if (_sidebarWidthOrigin == 0) _sidebarWidthOrigin = ViewModel.SidebarWidth;
        double width = Math.Clamp(_sidebarWidthOrigin + delta.X, AppSettings.MinSidebarWidth,
            Math.Clamp(Root.ActualWidth - RoomForPage, AppSettings.MinSidebarWidth, AppSettings.MaxSidebarWidth));
        ViewModel.SidebarWidth = width;
        Sidebar.Width = width;
        SidebarColumn.Width = new GridLength(width);
    }

    private void SidebarSizer_DragCompleted(object? sender, EventArgs e)
    {
        _sidebarWidthOrigin = 0;
        Services.Settings.Update(s => s.SidebarWidth = ViewModel.SidebarWidth);
        UpdateTitleBar();
        UpdateTabWidth();
    }

    // ───────────────────────── tabs ─────────────────────────

    private void TitleRow_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTabWidth();

    /// <summary>Tabs shrink to share the strip, but not beyond a legible name: from there on the strip scrolls.</summary>
    private void UpdateTabWidth()
    {
        const double smallest = 96, largest = 208, gap = 4, button = 32;
        int count = ViewModel.Tabs.Count;
        if (count == 0) return;
        // Worked out from what is around the tabs. Their own area is no measure: it grows with them when there is too little room.
        double available = TitleRow.ActualWidth - ToggleInset.Width.Value - TitleControls.ActualWidth - CaptionInset.Width.Value
            - (NewTabButton.Visibility == Visibility.Visible ? button : 0) - 24 /* always leave a strip to drag */;
        bool overflows = available / count - gap < smallest;
        TabsButton.Visibility = overflows ? Visibility.Visible : Visibility.Collapsed;
        if (overflows)
        {
            available = Math.Max(0, available - button /* for the list of all of them */);
            count = Math.Max(1, (int)(available / (smallest + gap))); // as many as fit, none cut in half
        }
        double each = Math.Clamp(Math.Floor(available / count), 0, largest + gap);
        TabStrip.MaxWidth = each * ViewModel.Tabs.Count > available ? each * count : Math.Max(0, available);
        ViewModel.TabWidth = Math.Max(0, each - gap);
        KeepActiveTabInSight();
    }

    private void KeepActiveTabInSight() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (!_closed && TabsButton.Visibility == Visibility.Visible && ViewModel.ActiveTab is { } tab) TabStrip.ScrollIntoView(tab);
    });

    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    private static DocumentTab? TabOf(object sender) => (sender as FrameworkElement)?.DataContext as DocumentTab;

    private void Tab_PointerEntered(object sender, PointerRoutedEventArgs e) { if (TabOf(sender) is { } t) t.IsHovered = true; }
    private void Tab_PointerExited(object sender, PointerRoutedEventArgs e) { if (TabOf(sender) is { } t) t.IsHovered = false; }

    private void Tab_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab && e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed)
        {
            _ = CloseTabAsync(tab);
            e.Handled = true;
        }
    }

    private void TabClose_Click(object sender, RoutedEventArgs e) => _ = CloseTabAsync(TabOf(sender));

    private void Tab_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (ContextItem.Find<DocumentTab>(args) is not { } tab) return;
        var menu = new MenuFlyout();
        menu.Items.Add(Strings.CloseTab, "\uE8BB", () => _ = CloseTabAsync(tab));
        menu.Items.Add(Strings.CloseOtherTabs, "", () => _ = CloseOtherTabsAsync(tab)).IsEnabled = ViewModel.Tabs.Count > 1;
        menu.Items.Add(Commands["tab.reopen"]);
        menu.Items.AddSeparator();
        menu.Items.Add(Strings.ShowInExplorer, "\uE838", () => RevealInExplorer(tab.FilePath));
        menu.Items.Add(Strings.CopyPath, "\uE8C8", () => ViewModel.CopyPath(tab.FilePath));
        ContextItem.Show(menu, args);
    }

    private void AttachView(DocumentTab tab)
    {
        var view = new DocumentView(tab, Commands) { Visibility = Visibility.Collapsed, ShowsPageWhileMoving = _fullScreen };
        view.PortalRequested += (_, request) => ShowPortal(request);
        view.PortalHoverEnded += (_, _) => SchedulePortalDismiss();
        view.Interacted += (_, _) => DismissHoverPortals();
        view.NoteRequested += (_, item) => _ = EditNoteAsync(tab, item);
        view.InverseSearchRequested += (_, e) => _ = InverseSearchAsync(tab, e.PageIndex, e.Point);
        tab.ViewStateChanged += (_, _) => QueueSessionSave();
        tab.LayoutChanged += (_, _) => QueueSessionSave();
        tab.Reloaded += (_, result) => OnTabReloaded(tab, result);
        _views[tab] = view;
        DocumentHost.Children.Add(view);
    }

    private void OnTabReloaded(DocumentTab tab, ReloadResult result)
    {
        for (int i = _portals.Count - 1; i >= 0; i--)
        {
            var portal = _portals[i];
            if (!ReferenceEquals(portal.Tab, tab)) continue;
            if (portal.Card.IsPinned) portal.Card.ReplaceDocument(tab.Document);
            else ClosePortal(portal);
        }
        if (!result.ContentChanged || !ReferenceEquals(tab, ViewModel.ActiveTab) || IsPresenting) return;
        Notify(result.LostHighlights > 0
            ? Strings.ReloadedDetachedFormat(result.LostHighlights)
            : string.Format(Strings.ReloadedFormat, tab.Title));
    }

    private void DetachView(DocumentTab tab)
    {
        if (ReferenceEquals(tab, _presenting)) EndPresentation();
        ClosePortals(tab);
        if (_views.Remove(tab, out var view)) DocumentHost.Children.Remove(view);
    }

    private void OnActiveTabChanged()
    {
        var active = ViewModel.ActiveTab;
        // Reordering tabs by drag momentarily clears the selection; keep showing the document.
        if (active is null && ViewModel.Tabs.Count > 0) return;
        if (IsPresenting && !ReferenceEquals(active, _presenting)) EndPresentation();
        foreach (var (tab, view) in _views) view.Visibility = ReferenceEquals(tab, active) ? Visibility.Visible : Visibility.Collapsed;
        UpdateWindowTitle();
        SyncPortalVisibility();
        KeepActiveTabInSight();
        _vim.Reset();
        QueueSessionSave();
        active?.CheckFile();
        active?.CheckForm();
        // Focus after layout so keyboard navigation works immediately in the new tab.
        DispatcherQueue.TryEnqueue(() => ActiveView?.FocusViewport());
    }

    // ───────────────────────── drag and drop ─────────────────────────

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void Root_DragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var paths = new List<string>();
        var deferral = e.GetDeferral();
        try
        {
            foreach (var item in await e.DataView.GetStorageItemsAsync())
                if (item.IsOfType(StorageItemTypes.File) && item.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                    paths.Add(item.Path);
        }
        catch (Exception)
        {
            // A drop that cannot be read is simply ignored.
        }
        finally { deferral.Complete(); } // release Explorer before any slow open or password prompt

        for (int i = 0; i < paths.Count; i++) await ViewModel.OpenAsync(paths[i], activate: i == paths.Count - 1);
    }

    // ───────────────────────── launch, session, shutdown ─────────────────────────

    /// <summary>Handles the command line of this process or of a second instance that redirected here.</summary>
    public async Task HandleLaunchAsync(LaunchArguments args, bool isFirstLaunch)
    {
        // A document opened from Explorer joins the ones of last time rather than replacing them.
        if (isFirstLaunch && !args.NewWindow && Services.Settings.Current.RestoreSession && Services.Session.Load() is { Tabs.Count: > 0 } session)
            await ViewModel.RestoreSessionAsync(session, before: () => OpenAsync(args));
        else await OpenAsync(args);
    }

    private async Task OpenAsync(LaunchArguments args)
    {
        DocumentTab? last = null;
        for (int i = 0; i < args.Files.Count; i++)
        {
            // --page belongs to the first file named on the command line.
            int? startPage = i == 0 && args.Page is { } page ? page - 1 : null;
            last = await ViewModel.OpenAsync(args.Files[i], startPage: startPage) ?? last;
        }
        if (last is null) return;

        if (args.ForwardSearch is { } forward) await ForwardSearchAsync(last, forward);
        BringToFront();
    }

    /// <summary>The window's normal presenter, or null in full screen.</summary>
    private OverlappedPresenter? Overlapped
    {
        [DynamicWindowsRuntimeCast(typeof(OverlappedPresenter))]
        get => AppWindow.Presenter as OverlappedPresenter;
    }

    public void BringToFront()
    {
        if (Overlapped is { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        NativeMethods.SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void RestorePlacement()
    {
        var p = _placement = Services.Session.Load().Window;
        double scale = NativeMethods.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        LimitSize(scale);
        if (p.Width <= 0 || p.Height <= 0)
        {
            var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            AppWindow.Resize(new SizeInt32(Math.Min((int)(1200 * scale), screen.Width * 9 / 10), Math.Min((int)(860 * scale), screen.Height * 9 / 10)));
            return;
        }
        var area = DisplayArea.GetFromRect(new RectInt32(p.X, p.Y, p.Width, p.Height), DisplayAreaFallback.Nearest).WorkArea;
        int w = Math.Min(p.Width, area.Width), h = Math.Min(p.Height, area.Height);
        int x = Math.Clamp(p.X, area.X, area.X + area.Width - w), y = Math.Clamp(p.Y, area.Y, area.Y + area.Height - h);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        if (p.IsMaximized) Overlapped?.Maximize();
    }

    /// <summary>Keeps the window from getting smaller than what fits, which is so many pixels on this screen.</summary>
    private void LimitSize(double scale)
    {
        if (_closed || Overlapped is not { } window) return;
        window.PreferredMinimumWidth = (int)(Smallest.Width * scale);
        window.PreferredMinimumHeight = (int)(Smallest.Height * scale);
    }

    private WindowPlacement CapturePlacement()
    {
        var previous = _placement;
        var state = Overlapped?.State;
        bool normal = state == OverlappedPresenterState.Restored && !_fullScreen;
        // Remember the restored bounds even when closing maximized or full screen.
        return _placement = normal
            ? new WindowPlacement { X = AppWindow.Position.X, Y = AppWindow.Position.Y, Width = AppWindow.Size.Width, Height = AppWindow.Size.Height }
            : new WindowPlacement { X = previous.X, Y = previous.Y, Width = previous.Width, Height = previous.Height, IsMaximized = state == OverlappedPresenterState.Maximized };
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        var open = new List<string>();
        try
        {
            _sessionTimer.Stop();
            // Closed before everything was back: the saved session is still the complete one.
            if (!ViewModel.IsRestoring && !Program.Launch.NewWindow) Services.Session.Save(ViewModel.CaptureSession(CapturePlacement()));
            ClosePortals(null);
            foreach (var tab in ViewModel.Tabs.ToArray())
            {
                open.Add(tab.FilePath);
                tab.Close();
            }
            var limit = TimeSpan.FromSeconds(2);
            Task.Run(() => Services.FlushAsync(limit)).Wait(limit);
        }
        catch (Exception)
        {
            // Never let persistence problems keep the window from closing.
        }
        if (_restartAfterClose) Program.Restart(open);
    }
}

internal static partial class NativeMethods
{
    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(nint hWnd);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    internal static partial uint GetDpiForWindow(nint hWnd);
}
