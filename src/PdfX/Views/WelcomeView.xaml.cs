using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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

    public ImageSource Icon { get; } = Resource.AppIcon(56);

    public CommandSet Commands
    {
        set
        {
            CommandUi.Attach(OpenButton, value["file.open"]);
            Hint(value["palette"]);
            Hint(value["help.keys"]);

            void Hint(Command command)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new Border { Style = Resource.Style("KeyCap"), Child = new TextBlock { Text = command.Shortcut, Style = Resource.Style("CaptionText") } });
                row.Children.Add(new TextBlock { Text = command.Title, Style = Resource.Style("CaptionText"), VerticalAlignment = VerticalAlignment.Center });
                Hints.Children.Add(row);
            }
        }
    }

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
        if (ContextItem.Find<RecentItem>(args) is not { } item || _viewModel is not { } viewModel) return;
        var menu = new MenuFlyout();
        menu.Items.Add(Strings.Open.TrimEnd('…'), "\uE8E5", () => _ = viewModel.OpenAsync(item.FilePath));
        menu.Items.Add(Strings.ShowInExplorer, "\uE838", () => MainWindow.RevealInExplorer(item.FilePath));
        menu.Items.AddSeparator();
        menu.Items.Add(Strings.RemoveFromRecent, "\uE738", () => viewModel.RemoveRecent(item.FilePath));
        menu.Items.Add(Strings.ClearRecent, "\uE74D", viewModel.ClearRecent);
        ContextItem.Show(menu, args);
    }
}
