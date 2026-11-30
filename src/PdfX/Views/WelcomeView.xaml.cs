using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfX.ViewModels;

namespace PdfX.Views;

public sealed partial class WelcomeView : UserControl
{
    private ShellViewModel? _viewModel;

    public WelcomeView()
    {
        InitializeComponent();
        // Take the window's initial focus quietly; otherwise WinUI parks it, with a keyboard
        // focus ring, on the first button in the title bar.
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Loaded += (_, _) => TakeFocus();
        // Closing the last tab brings this page back; without this the focus ring jumps to a title-bar button.
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => DispatcherQueue.TryEnqueue(TakeFocus));
    }

    private void TakeFocus()
    {
        if (Visibility == Visibility.Visible && IsLoaded) Focus(FocusState.Programmatic);
    }

    public ShellViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            _viewModel = value;
            Bindings.Update();
        }
    }

    /// <summary>The app icon, decoded at the size it is shown.</summary>
    public ImageSource Icon { get; } = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")))
    {
        DecodePixelWidth = 168,
        DecodePixelType = DecodePixelType.Physical,
    };

    /// <summary>A full shelf lines up on the left of its column; an empty page gathers in the middle.</summary>
    public HorizontalAlignment Align(bool hasRecent) => hasRecent ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;

    private async void Recent_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecentItem item && _viewModel is not null) await _viewModel.OpenAsync(item.FilePath);
    }

    private void Shelf_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is RecentItem item && !args.InRecycleQueue) item.LoadCover(XamlRoot?.RasterizationScale ?? 1.0);
    }

    private void Recent_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: RecentItem item } element || _viewModel is not { } viewModel) return;
        var menu = new MenuFlyout();
        Add(Strings.Open.TrimEnd('…'), "", () => _ = viewModel.OpenAsync(item.FilePath));
        Add(Strings.ShowInExplorer, "", () => MainWindow.RevealInExplorer(item.FilePath));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(Strings.RemoveFromRecent, "", () => viewModel.RemoveRecent(item.FilePath));
        Add(Strings.ClearRecent, "", viewModel.ClearRecent);

        if (args.TryGetPosition(element, out var point)) menu.ShowAt(element, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(element);
        args.Handled = true;

        void Add(string text, string glyph, Action action)
        {
            var entry = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }
}
