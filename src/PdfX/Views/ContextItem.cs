using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace PdfX.Views;

/// <summary>
/// Finds what a list's context menu was asked for. A click arrives from inside a row, the menu key or
/// Shift+F10 from the row's container, so the request has to be handled by the list to catch both.
/// </summary>
internal static class ContextItem
{
    [DynamicWindowsRuntimeCast(typeof(SelectorItem))]
    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    public static T? Find<T>(ContextRequestedEventArgs args) where T : class => args.OriginalSource switch
    {
        SelectorItem { Content: T item } => item,
        FrameworkElement { DataContext: T item } => item,
        _ => null,
    };

    /// <summary>Shows the menu at the pointer, or at the row when it was asked for by keyboard.</summary>
    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    public static void Show(FlyoutBase menu, ContextRequestedEventArgs args)
    {
        var element = (FrameworkElement)args.OriginalSource;
        if (args.TryGetPosition(element, out var point)) menu.ShowAt(element, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(element);
        args.Handled = true;
    }
}
