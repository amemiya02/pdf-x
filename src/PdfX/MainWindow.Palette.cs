using PdfX.ViewModels;

namespace PdfX;

// What the palette (Ctrl+K) finds for what is typed: pages, commands, open documents, contents, recent files.
public sealed partial class MainWindow
{
    private IReadOnlyList<PaletteItem> BuildPaletteRows(string text)
    {
        var tab = ViewModel.ActiveTab;
        var query = PaletteQuery.Parse(text);
        var rows = new List<PaletteItem>();
        // ":" alone is somebody about to name a page.
        if (text.Trim() == ":" && tab is not null) { rows.Add(PaletteItem.Section(string.Format(Strings.TypePageFormat, tab.PageCount))); return rows; }

        switch (query.Kind)
        {
            case PaletteQueryKind.Page when tab is not null:
                int page = Math.Clamp(query.Number, 1, tab.PageCount);
                // In a book whose page 1 comes after a preface, "12" means the page with 12 printed on
                // it first, and the twelfth page of the file second.
                int named = tab.FindPageByLabel(query.Number.ToString());
                bool differs = named >= 0 && named != page - 1;
                if (differs) rows.Add(NamedPageRow(named));
                rows.Add(new PaletteItem
                {
                    Glyph = "\uE8AD", Title = string.Format(differs ? Strings.GoToFilePageFormat : Strings.GoToPageFormat, page),
                    Detail = Strings.PageOf(page, tab.PageCount), Invoke = () => tab.GoToPage(page - 1),
                });
                if (!char.IsDigit(text.TrimStart()[0])) return rows; // ":12" or "p12" is unambiguous
                break;
            case PaletteQueryKind.RelativePage when tab is not null:
                int target = Math.Clamp(tab.CurrentPage + 1 + query.Number, 1, tab.PageCount);
                rows.Add(new PaletteItem
                {
                    Glyph = "\uE8AD", Title = string.Format(Strings.GoToPageFormat, target),
                    Detail = Strings.PageOf(target, tab.PageCount), Invoke = () => tab.GoToPage(target - 1),
                });
                return rows;
            case PaletteQueryKind.DocumentSearch when tab is not null:
                if (query.Text.Length > 0) rows.Add(FindRow(query.Text));
                return rows;
        }

        string needle = query.Kind is PaletteQueryKind.Command or PaletteQueryKind.Outline ? query.Text : text.Trim();
        if (tab is not null && query.Kind is PaletteQueryKind.Mixed or PaletteQueryKind.Command && tab?.FindPageByLabel(needle) is >= 0 and var byName)
            rows.Add(NamedPageRow(byName)); // "iv", ":A-3"
        bool all = query.Kind is PaletteQueryKind.Empty or PaletteQueryKind.Mixed or PaletteQueryKind.Page;

        if (all || query.Kind == PaletteQueryKind.Command)
        {
            Append(Strings.GroupCommands,
                PaletteRanker.Rank(needle, Commands.All.Where(c => !c.Unlisted && c.IsAvailable).ToArray(), c => c.FullTitle, c => c.Keywords, needle.Length == 0 ? 9 : 8),
                c => new PaletteItem { Glyph = c.Glyph, Title = c.FullTitle, Detail = c.Checked?.Invoke() == true ? "✓" : "", Shortcut = c.Shortcut, Invoke = c.Run });
        }

        if (all && needle.Length > 0)
        {
            Append(Strings.OpenDocuments, PaletteRanker.Rank(needle, ViewModel.Tabs.Where(t => !ReferenceEquals(t, tab)).ToArray(), t => t.Title, null, 4),
                t => new PaletteItem { Glyph = "\uE8A5", Title = t.Title, Invoke = () => ViewModel.ActiveTab = t });
        }

        if ((all && needle.Length > 0 || query.Kind == PaletteQueryKind.Outline) && tab is not null)
        {
            Append(Strings.Outline,
                PaletteRanker.Rank(needle, tab.FlattenOutline().Where(o => o.Target is not null).Take(4000).ToArray(), o => o.Title, null,
                    query.Kind == PaletteQueryKind.Outline ? 12 : 5, minimum: FuzzyMatcher.TierSubstring),
                o => new PaletteItem { Glyph = "\uE8FD", Title = o.Title, Detail = Strings.PageNamed(tab.LabelOf(o.PageIndex)), Invoke = () => tab.GoTo(o.Target!.Value) });
        }

        if (all)
        {
            var open = ViewModel.Tabs.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Append(Strings.Recent,
                PaletteRanker.Rank(needle, Services.Recent.Items.Where(f => !open.Contains(f.FilePath)).ToArray(),
                    f => Path.GetFileNameWithoutExtension(f.FilePath), null, needle.Length == 0 ? 4 : 5),
                f => new PaletteItem
                {
                    Glyph = "\uE8A5", Title = Path.GetFileNameWithoutExtension(f.FilePath),
                    Detail = Path.GetDirectoryName(f.FilePath) ?? "", Invoke = () => _ = ViewModel.OpenAsync(f.FilePath),
                });
        }

        if (all && tab is not null && needle.Length > 1 && query.Kind != PaletteQueryKind.Page) rows.Add(FindRow(needle));
        return rows;

        PaletteItem NamedPageRow(int index) => new()
        {
            Glyph = "\uE8A5", Title = string.Format(Strings.GoToPageFormat, tab!.LabelOf(index)),
            Detail = Strings.PageOf(index + 1, tab.PageCount), Invoke = () => tab.GoToPage(index),
        };

        PaletteItem FindRow(string term) => new()
        {
            Glyph = "\uE721", Title = string.Format(Strings.FindInDocumentFormat, term), Invoke = () => ShowFind(term),
        };

        void Append<T>(string header, IReadOnlyList<T> matches, Func<T, PaletteItem> make)
        {
            if (matches.Count == 0) return;
            rows.Add(PaletteItem.Section(header));
            foreach (var match in matches) rows.Add(make(match));
        }
    }
}
