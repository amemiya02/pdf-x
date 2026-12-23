using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfX.ViewModels;
using Windows.System;

namespace PdfX.Views;

/// <summary>
/// Ctrl+K. One field that finds commands, open documents, recent files, table-of-contents
/// entries and page numbers. The window supplies the rows; this control only filters keys.
/// </summary>
public sealed partial class CommandPalette : UserControl
{
    private IReadOnlyList<PaletteItem> _items = [];

    public CommandPalette()
    {
        InitializeComponent();
        Motion.AttachEntrance(Card, new Vector2(0, -10), fromScale: 0.98f);
        Card.Visibility = Visibility.Collapsed;
        SizeChanged += (_, e) =>
        {
            // A tenth of the way down, and never longer than the window.
            double top = Math.Clamp(e.NewSize.Height / 10, 12, 88);
            Card.Margin = Card.Margin with { Top = top };
            Results.MaxHeight = Math.Clamp(e.NewSize.Height - top - 52 /* the field */ - 24, 80, 392);
        };
    }

    /// <summary>Returns the rows for a query, best first.</summary>
    public Func<string, IReadOnlyList<PaletteItem>>? Provider { get; set; }

    public event EventHandler? Closed;

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Show(string seed = "")
    {
        Visibility = Visibility.Visible;
        Card.Visibility = Visibility.Visible;
        QueryBox.Text = seed;
        QueryBox.SelectionStart = seed.Length;
        Refresh();
        QueryBox.Focus(FocusState.Programmatic);
    }

    public void Hide()
    {
        if (!IsOpen) return;
        Card.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Collapsed;
        Results.ItemsSource = null;
        _items = [];
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        _items = Provider?.Invoke(QueryBox.Text) ?? [];
        Results.ItemsSource = _items;
        Results.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Results.SelectedIndex = NextCommand(-1, 1);
    }

    /// <summary>Index of the next runnable row from <paramref name="from"/>, skipping headers; wraps.</summary>
    private int NextCommand(int from, int step)
    {
        for (int n = 0, i = from; n < _items.Count; n++)
        {
            i = (i + step + _items.Count) % _items.Count;
            if (_items[i].IsCommand) return i;
        }
        return -1;
    }

    private void Results_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is PaletteItem item) args.ItemContainer.IsHitTestVisible = item.IsCommand;
    }

    private void Run(PaletteItem item)
    {
        Hide();
        item.Invoke?.Invoke();
    }

    private void Move(int delta)
    {
        int i = Results.SelectedIndex;
        for (int n = Math.Abs(delta); n > 0 && i >= 0; n--) i = NextCommand(i, Math.Sign(delta));
        if (i < 0) return;
        Results.SelectedIndex = i;
        // Keep the section header in view when landing on the first row under it.
        Results.ScrollIntoView(_items[i > 0 && _items[i - 1].IsHeader ? i - 1 : i]);
    }

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsOpen) Refresh();
    }

    private void QueryBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Down: Move(1); break;
            case VirtualKey.Up: Move(-1); break;
            case VirtualKey.PageDown: Move(8); break;
            case VirtualKey.PageUp: Move(-8); break;
            case VirtualKey.Escape: Hide(); break;
            case VirtualKey.Enter:
                if (Results.SelectedItem is PaletteItem { IsCommand: true } item) Run(item);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Results_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PaletteItem { IsCommand: true } item) Run(item);
    }

    private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => Hide();
}
