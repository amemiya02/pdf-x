using Microsoft.UI.Xaml.Controls;
using PdfX.ViewModels;

namespace PdfX.Views;

/// <summary>What can be done with a highlight, wherever it is clicked: on the page or in the sidebar.</summary>
internal static class HighlightMenu
{
    public static void Fill(IList<MenuFlyoutItemBase> items, DocumentTab tab, HighlightItem highlight, Action editNote)
    {
        items.Add(highlight.HasNote ? Strings.EditNote : Strings.AddNote, "\uE70B", editNote);
        AddInks(items, highlight.Model.Color, ink => tab.UpdateHighlight(highlight, color: ink));
        items.Add(Strings.Delete, "\uE74D", () => tab.RemoveHighlight(highlight));
    }

    public static void AddInks(IList<MenuFlyoutItemBase> items, HighlightColor? current, Action<HighlightColor> choose)
    {
        var inks = items.AddSubmenu(Strings.Highlight, "\uE7E6");
        foreach (var ink in Inks.All) inks.AddChoice("ink", Inks.Name(ink), current == ink, () => choose(ink));
    }
}
