using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfX.Controls;
using PdfX.Core;
using PdfX.ViewModels;
using PdfX.Viewer;
using Windows.Foundation;
using Windows.System;

namespace PdfX.Views;

public sealed record PortalRequest(DocumentTab Tab, PdfViewport Source, LinkEventArgs Link, bool FromHover);

/// <summary>
/// The surface for one tab: its viewport(s) plus the few things that float over the page —
/// find, the selection bar, the page indicator.
/// </summary>
public sealed partial class DocumentView : UserControl
{
    private readonly DispatcherTimer _pillTimer = new() { Interval = TimeSpan.FromMilliseconds(1300) };
    private readonly HashSet<PdfViewport> _wired = [];
    private int _pillPage = -1;
    private double _ratioOrigin;
    private bool _updatingFind;

    public DocumentView(DocumentTab tab)
    {
        Tab = tab;
        InitializeComponent();

        Motion.AttachEntrance(FindBar, new Vector2(0, -8));
        Motion.AttachEntrance(SelectionBar, new Vector2(0, 4), fromScale: 0.96f);
        Motion.AttachEntrance(KeyEcho, new Vector2(0, 4));
        KeyEcho.Depth = PagePill.Depth = 16;
        PagePill.IsHitTestVisible = false;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(PagePill).Opacity = 0f;

        foreach (var ink in Inks.All) InkRow.Children.Add(CreateInkButton(ink));

        PrimaryHost.Child = tab.Primary;
        Wire(tab.Primary);
        ArrangePanes();

        tab.LayoutChanged += (_, _) => ArrangePanes();
        tab.ViewStateChanged += (_, _) => OnViewStateChanged();
        tab.PropertyChanged += Tab_PropertyChanged;
        _pillTimer.Tick += (_, _) => HidePill();
    }

    public DocumentTab Tab { get; }

    public event EventHandler<PortalRequest>? PortalRequested;
    public event EventHandler? PortalHoverEnded;
    public event EventHandler<HighlightItem>? NoteRequested;
    public event EventHandler<string>? PaletteRequested;
    public event EventHandler? CopyAsParagraphRequested;
    public event EventHandler<(int PageIndex, PdfPoint Point)>? InverseSearchRequested;
    /// <summary>Pointer went down in a viewport: transient UI elsewhere should step aside.</summary>
    public event EventHandler? Interacted;

    public void FocusViewport() => Tab.Active.Focus(FocusState.Programmatic);

    // ───────────────────────── viewport wiring ─────────────────────────

    private void Wire(PdfViewport v)
    {
        if (!_wired.Add(v)) return;

        v.SelectionCompleted += (s, _) => ShowSelectionBar(s);
        v.SelectionChanged += (s, _) => { if (!s.HasSelection) HideSelectionBar(); };
        v.ViewChanged += (_, _) => HideSelectionBar();
        v.UserInteracted += (_, _) =>
        {
            HideSelectionBar();
            Interacted?.Invoke(this, EventArgs.Empty);
        };
        v.LinkHoverStarted += (s, e) =>
        {
            if (Services.Settings.Current.HoverPreviews) PortalRequested?.Invoke(this, new PortalRequest(Tab, s, e, FromHover: true));
        };
        v.LinkHoverEnded += (_, _) => PortalHoverEnded?.Invoke(this, EventArgs.Empty);
        v.PreviewRequested += (s, e) => PortalRequested?.Invoke(this, new PortalRequest(Tab, s, e, FromHover: false));
        v.ExternalLinkRequested += (_, uri) => OpenExternal(uri);
        v.InverseSearchRequested += (_, e) => InverseSearchRequested?.Invoke(this, e);
        v.FormNoticeRaised += (_, notice) => Tab.Shell.Notify(Strings.OfForm(notice));
        v.ContextRequested += Viewport_ContextRequested;
    }

    private static async void OpenExternal(Uri uri)
    {
        // Links inside a PDF are untrusted input: only ordinary web and mail schemes may leave the app.
        if (uri.Scheme is not ("http" or "https" or "mailto")) return;
        try { await Launcher.LaunchUriAsync(uri); }
        catch (Exception) { /* no handler registered */ }
    }

    // ───────────────────────── split panes ─────────────────────────

    private void ArrangePanes()
    {
        var mode = Tab.Split;
        var second = Tab.Secondary;

        if (mode == SplitMode.None || second is null)
        {
            // The closed pane must not be kept alive by this view.
            _wired.RemoveWhere(v => !ReferenceEquals(v, Tab.Primary));
            SecondaryHost.Child = null;
            SecondaryHost.Visibility = SplitSizer.Visibility = Visibility.Collapsed;
            PrimaryColumn.Width = PrimaryRow.Height = new GridLength(1, GridUnitType.Star);
            SecondaryColumn.Width = SecondaryRow.Height = new GridLength(0);
            return;
        }

        Wire(second);
        if (!ReferenceEquals(SecondaryHost.Child, second)) SecondaryHost.Child = second;
        SecondaryHost.Visibility = SplitSizer.Visibility = Visibility.Visible;

        bool columns = mode == SplitMode.Columns;
        double a = Tab.SplitRatio, b = 1 - Tab.SplitRatio;
        PrimaryColumn.Width = new GridLength(columns ? a : 1, GridUnitType.Star);
        SecondaryColumn.Width = columns ? new GridLength(b, GridUnitType.Star) : new GridLength(0);
        PrimaryRow.Height = new GridLength(columns ? 1 : a, GridUnitType.Star);
        SecondaryRow.Height = columns ? new GridLength(0) : new GridLength(b, GridUnitType.Star);

        Grid.SetColumn(SecondaryHost, columns ? 1 : 0);
        Grid.SetRow(SecondaryHost, columns ? 0 : 1);
        SecondaryHost.BorderThickness = columns ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);

        Grid.SetColumn(SplitSizer, columns ? 1 : 0);
        Grid.SetRow(SplitSizer, columns ? 0 : 1);
        SplitSizer.Direction = columns ? SizerDirection.Horizontal : SizerDirection.Vertical;
        SplitSizer.Width = columns ? 8 : double.NaN;
        SplitSizer.Height = columns ? double.NaN : 8;
        SplitSizer.HorizontalAlignment = columns ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        SplitSizer.VerticalAlignment = columns ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        SplitSizer.Margin = columns ? new Thickness(-4, 0, 0, 0) : new Thickness(0, -4, 0, 0);
    }

    private void SplitSizer_DragStarted(object? sender, EventArgs e) => _ratioOrigin = Tab.SplitRatio;

    private void SplitSizer_DragDelta(object? sender, Point delta)
    {
        bool columns = Tab.Split == SplitMode.Columns;
        double extent = columns ? Panes.ActualWidth : Panes.ActualHeight;
        if (extent <= 0) return;
        Tab.SplitRatio = Math.Clamp(_ratioOrigin + (columns ? delta.X : delta.Y) / extent, 0.15, 0.85);
        ArrangePanes();
    }

    private void SplitSizer_DoubleClicked(object? sender, EventArgs e)
    {
        Tab.SplitRatio = 0.5;
        ArrangePanes();
    }

    /// <summary>Shows only the pane being read, over the whole view, with nothing floating above it.</summary>
    public void SetPresenting(bool presenting)
    {
        _presenting = presenting;
        // The pane it began with, even if the other one has become the active one meanwhile.
        var viewport = _presented = presenting ? Tab.Active : _presented ?? Tab.Active;
        bool primary = ReferenceEquals(viewport, Tab.Primary);
        Border shown = primary ? PrimaryHost : SecondaryHost, hidden = primary ? SecondaryHost : PrimaryHost;
        int span = presenting ? 2 : 1;
        Grid.SetColumnSpan(shown, span);
        Grid.SetRowSpan(shown, span);
        if (presenting)
        {
            CloseFind();
            HideSelectionBar();
            HidePill();
            viewport.ClearSelection();
            Grid.SetColumn(shown, 0);
            Grid.SetRow(shown, 0);
            shown.BorderThickness = new Thickness(0);
            hidden.Visibility = SplitSizer.Visibility = Visibility.Collapsed;
        }
        else
        {
            PrimaryHost.Visibility = Visibility.Visible;
            ArrangePanes();
        }
        viewport.IsPresenting = presenting;
        if (!presenting) _presented = null;
    }

    private bool _presenting;
    private PdfViewport? _presented;

    // ───────────────────────── find ─────────────────────────

    public void ShowFind(string? seed)
    {
        Tab.IsFindOpen = true;
        FindBar.Visibility = Visibility.Visible;
        if (!string.IsNullOrEmpty(seed)) FindBox.Text = seed;
        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();
    }

    public void CloseFind()
    {
        if (!Tab.IsFindOpen) return;
        Tab.IsFindOpen = false;
        FindBar.Visibility = Visibility.Collapsed;
        FocusViewport();
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_updatingFind) Tab.FindQuery = FindBox.Text;
    }

    private void FindBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                Tab.StepHit(shift ? -1 : 1);
                break;
            case VirtualKey.Escape:
                CloseFind();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void FindOption_Click(object sender, RoutedEventArgs e)
    {
        Tab.FindMatchCase = CaseToggle.IsChecked == true;
        Tab.FindWholeWord = WordToggle.IsChecked == true;
        Tab.FindUseRegex = RegexToggle.IsChecked == true;
        FindBox.Focus(FocusState.Programmatic);
    }

    private void FindPrevious_Click(object sender, RoutedEventArgs e) => Tab.StepHit(-1);
    private void FindNext_Click(object sender, RoutedEventArgs e) => Tab.StepHit(1);
    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind();

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DocumentTab.FindCountText):
            case nameof(DocumentTab.FindFailed):
                FindCount.Text = Tab.FindFailed ? Strings.NoResults : Tab.FindCountText;
                FindCount.Foreground = Resource.Brush(Tab.FindFailed ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
                break;
            case nameof(DocumentTab.FindQuery) when FindBox.Text != Tab.FindQuery:
                _updatingFind = true;
                FindBox.Text = Tab.FindQuery;
                _updatingFind = false;
                break;
        }
    }

    // ───────────────────────── selection bar ─────────────────────────

    private Button CreateInkButton(HighlightColor ink)
    {
        var button = new Button
        {
            Style = Resource.Style("ChromeButton"),
            Width = 28,
            Height = 28,
            Content = new Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(Inks.Swatch(ink)) },
        };
        ToolTipService.SetToolTip(button, $"{Strings.Highlight} · {Inks.Name(ink)}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{Strings.Highlight} {Inks.Name(ink)}");
        button.Click += (_, _) =>
        {
            Tab.HighlightSelection(ink);
            HideSelectionBar();
        };
        return button;
    }

    private void ShowSelectionBar(PdfViewport viewport)
    {
        var spans = viewport.GetSelection();
        if (spans.Count == 0) return;
        var last = spans[^1];
        if (last.Rects.Count == 0 || viewport.PageToViewport(last.PageIndex, last.Rects[^1]) is not { } rect) return;

        var origin = viewport.TransformToVisual(Root).TransformPoint(new Point(0, 0));
        SelectionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = SelectionBar.DesiredSize;

        double x = origin.X + rect.Right - size.Width / 2;
        double y = origin.Y + rect.Bottom + 8;
        if (y + size.Height > Root.ActualHeight - 8) y = origin.Y + rect.Top - size.Height - 8; // flip above
        Canvas.SetLeft(SelectionBar, Math.Clamp(x, 8, Math.Max(8, Root.ActualWidth - size.Width - 8)));
        Canvas.SetTop(SelectionBar, Math.Clamp(y, 8, Math.Max(8, Root.ActualHeight - size.Height - 8)));
        SelectionBar.Visibility = Visibility.Visible;
    }

    private void HideSelectionBar() => SelectionBar.Visibility = Visibility.Collapsed;

    private void SelectionCopy_Click(object sender, RoutedEventArgs e)
    {
        Tab.Active.CopySelection();
        HideSelectionBar();
    }

    private void SelectionNote_Click(object sender, RoutedEventArgs e)
    {
        var item = Tab.HighlightSelection(HighlightColor.Yellow);
        HideSelectionBar();
        if (item is not null) NoteRequested?.Invoke(this, item);
    }

    private void SelectionSearch_Click(object sender, RoutedEventArgs e)
    {
        var text = MarkdownExporter.CollapseText(Tab.Active.GetSelectedText());
        HideSelectionBar();
        if (text.Length > 0) ShowFind(text.Length > 120 ? text[..120] : text);
    }

    private void Viewport_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not PdfViewport viewport || _presenting) return;
        bool hasPoint = args.TryGetPosition(viewport, out var point);
        var menu = new MenuFlyout();

        var hit = hasPoint && viewport.HitTestHighlight(point) is { } id ? Tab.FindHighlight(id) : null;
        if (hit is not null)
        {
            Add(hit.HasNote ? Strings.EditNote : Strings.AddNote, "", () => NoteRequested?.Invoke(this, hit));
            var inks = new MenuFlyoutSubItem { Text = Strings.Highlight, Icon = new FontIcon { Glyph = "" } };
            foreach (var ink in Inks.All)
            {
                var color = ink;
                var entry = new RadioMenuFlyoutItem { Text = Inks.Name(ink), GroupName = "ink", IsChecked = hit.Model.Color == ink };
                entry.Click += (_, _) => Tab.UpdateHighlight(hit, color: color);
                inks.Items.Add(entry);
            }
            menu.Items.Add(inks);
            Add(Strings.Delete, "", () => Tab.RemoveHighlight(hit));
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        if (viewport.HasSelection)
        {
            Add(Strings.Copy, "", () => viewport.CopySelection(), "Ctrl+C");
            Add(Strings.CopyAsParagraph, "\uE8C8", () => CopyAsParagraphRequested?.Invoke(this, EventArgs.Empty), "Ctrl+Shift+C");
            Add(Strings.Highlight, "", () => Tab.HighlightSelection(HighlightColor.Yellow), "Ctrl+H");
            Add(Strings.SearchSelection, "", () => SelectionSearch_Click(this, new RoutedEventArgs()));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        Add(Strings.SelectAll, "", viewport.SelectAll, "Ctrl+A");
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(Strings.FitWidth, "", viewport.FitWidth);
        Add(Strings.FitPage, "", viewport.FitPage);
        Add(Strings.ActualSize, "", viewport.ActualSize);

        HideSelectionBar();
        if (hasPoint) menu.ShowAt(viewport, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(viewport);
        args.Handled = true;

        void Add(string text, string glyph, Action action, string? accelerator = null)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            if (accelerator is not null) item.KeyboardAcceleratorTextOverride = accelerator;
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    // ───────────────────────── page indicator and key echo ─────────────────────────

    private void OnViewStateChanged()
    {
        int page = Tab.CurrentPage;
        PagePillText.Text = Tab.PageLabel;
        if (page == _pillPage) return;
        bool first = _pillPage < 0;
        _pillPage = page;
        if (first || _presenting) return; // do not announce the page a document simply opens on
        PagePill.IsHitTestVisible = true;
        Motion.FadeTo(PagePill, 1f, Motion.Fast);
        _pillTimer.Stop();
        _pillTimer.Start();
    }

    private void HidePill()
    {
        _pillTimer.Stop();
        PagePill.IsHitTestVisible = false;
        Motion.FadeTo(PagePill, 0f, TimeSpan.FromMilliseconds(400));
    }

    private void PagePill_Tapped(object sender, TappedRoutedEventArgs e) => PaletteRequested?.Invoke(this, ":");

    public void ShowKeyEcho(string text)
    {
        KeyEchoText.Text = text;
        KeyEcho.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
