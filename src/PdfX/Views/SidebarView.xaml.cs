using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfX.Core;
using PdfX.ViewModels;

namespace PdfX.Views;

public sealed partial class SidebarView : UserControl
{
    private ShellViewModel? _viewModel;
    private DocumentTab? _tab;
    private bool _syncing;

    public SidebarView()
    {
        InitializeComponent();
        // A restored session sets the page before these lists exist; catch up once they do.
        ThumbnailGrid.Loaded += (_, _) => QueueSync();
        OutlineTree.Loaded += (_, _) => QueueSync();
    }

    private void QueueSync() =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => SyncCurrentPage(bringIntoView: true));

    public event EventHandler<HighlightItem>? EditNoteRequested;

    /// <summary>The panel switcher, exposed so the window can keep it clickable inside the title strip.</summary>
    public FrameworkElement PanelSwitcherElement => PanelSwitcher;

    public ShellViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            if (_viewModel is not null)
            {
                _viewModel.ActiveTabChanged -= OnActiveTabChanged;
                _viewModel.PropertyChanged -= OnShellPropertyChanged;
            }
            _viewModel = value;
            if (value is not null)
            {
                value.ActiveTabChanged += OnActiveTabChanged;
                value.PropertyChanged += OnShellPropertyChanged;
            }
            Bindings.Update();
            OnActiveTabChanged(this, EventArgs.Empty);
        }
    }

    private void OnActiveTabChanged(object? sender, EventArgs e)
    {
        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
        _tab = _viewModel?.ActiveTab;
        if (_tab is not null) _tab.PropertyChanged += OnTabPropertyChanged;
        SyncCurrentPage(bringIntoView: true);
        QueueSync(); // again after the new tab's items have been realized
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A panel that just became visible should already be showing the current page.
        if (e.PropertyName is nameof(ShellViewModel.ShowThumbnails) or nameof(ShellViewModel.ShowOutline)
            or nameof(ShellViewModel.IsSidebarOpen))
            SyncCurrentPage(bringIntoView: true);
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTab.CurrentPage)) SyncCurrentPage(bringIntoView: true);
        else if (e.PropertyName is nameof(DocumentTab.Outline)) SyncCurrentPage(bringIntoView: false);
        else if (e.PropertyName is nameof(DocumentTab.Thumbnails)) QueueSync(); // rebuilt: turned pages, or a new version of the file
        else if (e.PropertyName is nameof(DocumentTab.ActiveHitIndex) && _tab is { ActiveHitIndex: >= 0 } t
                 && t.ActiveHitIndex < t.Hits.Count)
            ResultList.ScrollIntoView(t.Hits[t.ActiveHitIndex]);
    }

    private void SyncCurrentPage(bool bringIntoView)
    {
        if (_tab is null || _viewModel is null || !_viewModel.IsSidebarOpen) return;
        _syncing = true;
        try
        {
            int page = _tab.CurrentPage;
            if (_viewModel.ShowThumbnails && page >= 0 && page < _tab.Thumbnails.Count)
            {
                ThumbnailGrid.SelectedIndex = page;
                if (bringIntoView) ThumbnailGrid.ScrollIntoView(_tab.Thumbnails[page]);
            }
            else if (_viewModel.ShowOutline && _tab.FindOutlineEntry(page) is { } entry)
            {
                // Only realized nodes can be selected; an entry inside a collapsed branch is skipped.
                if (OutlineTree.ContainerFromItem(entry) is not null) OutlineTree.SelectedItem = entry;
            }
        }
        catch (Exception)
        {
            // Selection sync is cosmetic.
        }
        finally { _syncing = false; }
    }

    private void Thumbnails_Click(object sender, RoutedEventArgs e) => SelectPanel(SidebarPanel.Thumbnails);
    private void Outline_Click(object sender, RoutedEventArgs e) => SelectPanel(SidebarPanel.Outline);
    private void Highlights_Click(object sender, RoutedEventArgs e) => SelectPanel(SidebarPanel.Highlights);

    private void SelectPanel(SidebarPanel panel)
    {
        if (_viewModel is null) return;
        _viewModel.Panel = panel;
        Bindings.Update(); // re-assert IsChecked: clicking the checked toggle must not uncheck it
    }

    private void Thumbnail_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (!_syncing && e.ClickedItem is ThumbnailItem item) _tab?.GoToPage(item.PageIndex);
    }

    private void Thumbnail_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not ThumbnailItem item) return;
        if (args.InRecycleQueue) item.Recycle();
        else item.Realize(XamlRoot?.RasterizationScale ?? 1.0);
    }

    private void Outline_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is OutlineItem { Destination: { } destination }) _tab?.GoTo(destination);
    }

    private void Highlight_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not HighlightItem item || _tab is null) return;
        var model = item.Model;
        // Of a passage that is gone only the page it was on is left.
        if (item.IsDetached || model.Rects.Count == 0) { _tab.GoToPage(model.PageIndex); return; }
        var r = model.Rects[0];
        _tab.GoTo(new PdfDestination(model.PageIndex, null, MathF.Max(0, r.Y - 120)));
        _tab.Active.Flash(model.PageIndex, new PdfRect(r.X, r.Y, r.W, r.H));
    }

    private void Highlight_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (ContextItem.Find<HighlightItem>(args) is not { } item || _tab is not { } tab) return;
        var menu = new MenuFlyout();
        foreach (var ink in Inks.All)
        {
            var color = ink;
            var entry = new RadioMenuFlyoutItem { Text = Inks.Name(ink), GroupName = "ink", IsChecked = item.Model.Color == ink };
            entry.Click += (_, _) => tab.UpdateHighlight(item, color: color);
            menu.Items.Add(entry);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var note = new MenuFlyoutItem { Text = item.HasNote ? Strings.EditNote : Strings.AddNote };
        note.Click += (_, _) => EditNoteRequested?.Invoke(this, item);
        menu.Items.Add(note);
        var delete = new MenuFlyoutItem { Text = Strings.Delete };
        delete.Click += (_, _) => tab.RemoveHighlight(item);
        menu.Items.Add(delete);

        ContextItem.Show(menu, args);
    }

    private void Result_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchHitItem item && _tab is { } tab)
            tab.ActivateHit(tab.Hits.IndexOf(item), scroll: true);
    }
}
