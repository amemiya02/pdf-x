using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace PdfX;

/// <summary>Puts commands on buttons and into menus. What they are called, their icon and keys come from the command.</summary>
internal static class CommandUi
{
    /// <summary>Makes a button run a command, and say in its tooltip which one and by which keys.</summary>
    public static void Attach(ButtonBase button, Command command)
    {
        button.Click += (_, _) => command.Run();
        Describe(button, command);
    }

    /// <summary>Tooltip and screen reader name for something that does what the command does.</summary>
    public static void Describe(FrameworkElement element, Command command)
    {
        ToolTipService.SetToolTip(element, command.Shortcut.Length > 0 ? $"{command.Title} ({command.Shortcut})" : command.Title);
        AutomationProperties.SetName(element, command.Title);
        AutomationProperties.SetAcceleratorKey(element, command.Shortcut);
    }

    /// <summary>Adds the command as it stands: greyed when it cannot be done, checked when it is in effect.</summary>
    public static void Add(this IList<MenuFlyoutItemBase> items, Command command)
    {
        MenuFlyoutItem item;
        if (command.Checked is null) item = new MenuFlyoutItem { Icon = Icon(command.Glyph) };
        else if (command.IsChoice) item = new RadioMenuFlyoutItem { GroupName = command.Group, IsChecked = command.Checked() };
        else item = new ToggleMenuFlyoutItem { IsChecked = command.Checked() };
        item.Text = command.Title;
        item.IsEnabled = command.IsAvailable;
        if (command.Shortcut.Length > 0) item.KeyboardAcceleratorTextOverride = command.Shortcut;
        item.Click += (_, _) => command.Run();
        items.Add(item);
    }

    /// <summary>Adds something that only makes sense for the thing the menu is about.</summary>
    public static MenuFlyoutItem Add(this IList<MenuFlyoutItemBase> items, string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = Icon(glyph) };
        item.Click += (_, _) => action();
        items.Add(item);
        return item;
    }

    /// <summary>Adds one of several, of which <paramref name="isChosen"/> tells the one in effect.</summary>
    public static void AddChoice(this IList<MenuFlyoutItemBase> items, string group, string text, bool isChosen, Action action)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = isChosen };
        item.Click += (_, _) => action();
        items.Add(item);
    }

    public static IList<MenuFlyoutItemBase> AddSubmenu(this IList<MenuFlyoutItemBase> items, string text, string glyph)
    {
        var submenu = new MenuFlyoutSubItem { Text = text, Icon = Icon(glyph) };
        items.Add(submenu);
        return submenu.Items;
    }

    /// <summary>A line between what is above and what comes next; none at the top or after another one.</summary>
    [DynamicWindowsRuntimeCast(typeof(MenuFlyoutSeparator))]
    public static void AddSeparator(this IList<MenuFlyoutItemBase> items)
    {
        if (items.Count > 0 && items[^1] is not MenuFlyoutSeparator) items.Add(new MenuFlyoutSeparator());
    }

    private static FontIcon? Icon(string glyph) => glyph.Length > 0 ? new FontIcon { Glyph = glyph } : null;
}
