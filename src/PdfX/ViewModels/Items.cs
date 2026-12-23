using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using PdfX.Core;
using PdfX.Viewer;

namespace PdfX.ViewModels;

// Lists announce an item to a screen reader by its ToString().

/// <summary>A table-of-contents entry.</summary>
public sealed partial class OutlineItem(OutlineNode node, int depth, Func<int, string> pageLabel) : ObservableObject
{
    public string Title { get; } = string.IsNullOrWhiteSpace(node.Title) ? "—" : node.Title.Trim();
    public PageTarget? Target { get; } = node.Target;
    public int PageIndex { get; } = node.Target?.PageIndex ?? -1;
    public string PageText { get; } = node.Target is { } t ? pageLabel(t.PageIndex) : "";
    public int Depth { get; } = depth;
    public IReadOnlyList<OutlineItem> Children { get; } = Build(node.Children, pageLabel, depth + 1);
    public override string ToString() => PageText.Length > 0 ? $"{Title}, {Strings.PageNamed(PageText)}" : Title;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = depth == 0 && node.Children.Count is > 0 and <= 12;

    public static IReadOnlyList<OutlineItem> Build(IReadOnlyList<OutlineNode> nodes, Func<int, string> pageLabel, int depth = 0)
    {
        if (nodes.Count == 0) return [];
        var items = new OutlineItem[nodes.Count];
        for (int i = 0; i < items.Length; i++) items[i] = new OutlineItem(nodes[i], depth, pageLabel);
        return items;
    }

    /// <summary>Opens the branches of a rebuilt outline that were open in the one it replaces.</summary>
    public static void KeepExpansion(IReadOnlyList<OutlineItem> before, IReadOnlyList<OutlineItem> after)
    {
        if (before.Count == 0 || after.Count == 0) return;
        var known = new Dictionary<string, OutlineItem>(before.Count);
        foreach (var item in before) known.TryAdd(item.Title, item);
        foreach (var item in after)
        {
            if (!known.TryGetValue(item.Title, out var same)) continue;
            item.IsExpanded = same.IsExpanded;
            KeepExpansion(same.Children, item.Children);
        }
    }
}

/// <summary>One page in the thumbnail grid. The bitmap is rendered only while the cell is realized.</summary>
public sealed partial class ThumbnailItem(DocumentTab tab, int pageIndex, PdfSize size, PageRotation rotation) : ObservableObject
{
    public double CellWidth => 104;
    private const double MaxPageWidth = 88;
    private const double MaxPageHeight = 124;

    private CancellationTokenSource? _cts;
    private bool _requested;
    private double _rasterScale = 1;

    public int PageIndex { get; } = pageIndex;
    [ObservableProperty] public partial string Label { get; set; } = tab.LabelOf(pageIndex);
    public override string ToString() => Strings.PageNamed(Label);
    public double CellHeight => MaxPageHeight + 24 + 10;
    public double PageWidth { get; } = Fit(size, rotation).Width;
    public double PageHeight { get; } = Fit(size, rotation).Height;

    /// <summary>What the page is drawn on, until its picture is there and around it.</summary>
    public Brush Paper => new SolidColorBrush(PageThumbnails.PaperOf(tab.Appearance));

    [ObservableProperty]
    public partial ImageSource? Image { get; set; }

    /// <summary>The page being read: drawn with an accent ring and an accent page number.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    private static (double Width, double Height) Fit(PdfSize s, PageRotation rotation)
    {
        if (rotation is PageRotation.Quarter or PageRotation.ThreeQuarter) s = new PdfSize(s.Height, s.Width);
        if (s.Width <= 0 || s.Height <= 0) return (MaxPageWidth, MaxPageHeight);
        var k = Math.Min(MaxPageWidth / s.Width, MaxPageHeight / s.Height);
        return (Math.Round(s.Width * k), Math.Round(s.Height * k));
    }

    public async void Realize(double rasterScale)
    {
        if (_requested) return;
        _requested = true;
        _rasterScale = rasterScale;
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var px = Math.Max(48, (int)Math.Ceiling(PageWidth * rasterScale));
            var image = await PageThumbnails.RenderAsync(tab.Document, PageIndex, px, rotation, tab.Appearance, cts.Token);
            // A recycled-then-realized cell has a newer request in flight; this one is stale.
            if (image is not null && ReferenceEquals(_cts, cts)) Image = image;
        }
        catch (Exception ex)
        {
            // Out of reach, unlike a damaged page, it may be there again in a moment; while it is shown, that is worth waiting for.
            if (ex is PdfLoadException { Problem: PdfLoadProblem.Unreadable }) await Task.Delay(2000);
            if (!ReferenceEquals(_cts, cts)) return;
            _requested = false; // a damaged one stays blank until it is shown again
            if (ex is PdfLoadException { Problem: PdfLoadProblem.Unreadable }) Realize(rasterScale);
        }
    }

    /// <summary>The page looks different now. The old picture stays until the new one is there.</summary>
    public void Refresh()
    {
        if (!_requested) return;
        _cts?.Cancel();
        _requested = false;
        Realize(_rasterScale);
    }

    public void Recycle()
    {
        _cts?.Cancel();
        _cts = null;
        _requested = false;
        Image = null;
    }
}

public sealed partial class HighlightItem : ObservableObject
{
    public HighlightItem(Highlight model, string pageLabel)
    {
        PageText = Strings.PageNamed(pageLabel);
        Apply(model);
    }

    public Highlight Model { get; private set; } = null!;
    public string Id => Model.Id;
    public int PageIndex => Model.PageIndex;
    public string Quote { get; private set; } = "";
    /// <summary>The passage is no longer in the document: kept here with its note, but not drawn on a page.</summary>
    public bool IsDetached => Model.Detached;
    public override string ToString() => string.Join(", ", new[] { Quote, Note, IsDetached ? Strings.DetachedHighlight : PageText }.Where(s => s.Length > 0));

    [ObservableProperty] public partial string PageText { get; set; }
    [ObservableProperty] public partial Brush? Swatch { get; set; }
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial bool HasNote { get; set; }

    public void Apply(Highlight model)
    {
        Model = model;
        Quote = MarkdownExporter.CollapseText(model.Text);
        Swatch = new SolidColorBrush(Inks.Swatch(model.Color));
        Note = model.Note ?? "";
        HasNote = !string.IsNullOrWhiteSpace(model.Note);
    }
}

public sealed class SearchHitItem(SearchHit hit, string pageLabel)
{
    public SearchHit Hit { get; } = hit;
    public string Before { get; } = hit.Snippet[..Math.Clamp(hit.SnippetMatchStart, 0, hit.Snippet.Length)];
    public string Match { get; } = Slice(hit.Snippet, hit.SnippetMatchStart, hit.SnippetMatchLength);
    public string After { get; } = Slice(hit.Snippet, hit.SnippetMatchStart + hit.SnippetMatchLength, int.MaxValue);
    public string PageText { get; } = pageLabel;
    public override string ToString() => $"{Before}{Match}{After}, {Strings.PageNamed(PageText)}";

    private static string Slice(string s, int start, int length)
    {
        start = Math.Clamp(start, 0, s.Length);
        return s.Substring(start, Math.Clamp(length, 0, s.Length - start));
    }
}

/// <summary>A recently read document on the start page, shown as its first page.</summary>
public sealed partial class RecentItem : ObservableObject
{
    private const double MaxCoverWidth = 136;
    private const double MaxCoverHeight = 176;
    private bool _requested;

    public RecentItem(RecentFile file, int pageIndex)
    {
        File = file;
        PageIndex = pageIndex;
        FilePath = file.FilePath;
        Name = Path.GetFileNameWithoutExtension(file.FilePath);
        string when = Describe(file.LastOpenedUtc);
        Detail = file.PageCount > 0 ? $"{Math.Min(pageIndex + 1, file.PageCount)} / {file.PageCount}  ·  {when}" : when;
    }

    /// <summary>The record this row was built from; an unchanged record keeps its row (and its cover).</summary>
    public RecentFile File { get; }
    public int PageIndex { get; }
    public string FilePath { get; }
    public string Name { get; }
    public string Detail { get; }
    public override string ToString() => $"{Name}, {Detail}";

    // Until the cover arrives the tile holds an A4-shaped blank, so the shelf does not jump.
    [ObservableProperty] public partial double CoverWidth { get; set; } = Math.Round(MaxCoverHeight / 1.4142);
    [ObservableProperty] public partial double CoverHeight { get; set; } = MaxCoverHeight;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowPlaceholder))] public partial ImageSource? Cover { get; set; }
    public bool ShowPlaceholder => Cover is null;

    public async void LoadCover(double rasterScale)
    {
        if (_requested) return;
        _requested = true;
        try
        {
            int pixels = (int)Math.Ceiling(MaxCoverWidth * Math.Clamp(rasterScale, 1, 3));
            if (await CoverCache.GetAsync(FilePath, pixels) is not { } cover)
            {
                _requested = false; // try again the next time the tile is shown
                return;
            }

            double k = Math.Min(MaxCoverWidth / cover.Width, MaxCoverHeight / cover.Height);
            CoverWidth = Math.Round(cover.Width * k);
            CoverHeight = Math.Round(cover.Height * k);
            Cover = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(cover.Path));
        }
        catch (Exception)
        {
            _requested = false; // the placeholder stays; a later showing may succeed
        }
    }

    private static string Describe(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTime.Now.Date;
        var culture = Strings.Culture;
        if (local.Date == today) return local.ToString("t", culture);
        if (local.Date == today.AddDays(-1)) return Strings.Yesterday;
        if (local.Date > today.AddDays(-7)) return local.ToString("dddd", culture);
        return local.Year == today.Year ? local.ToString("M", culture) : local.ToString("d", culture);
    }
}

/// <summary>A row in the command palette: either a runnable entry or a section header.</summary>
public sealed class PaletteItem
{
    public string Glyph { get; init; } = "";
    public required string Title { get; init; }
    public string Detail { get; init; } = "";
    public string Shortcut { get; init; } = "";
    public Action? Invoke { get; init; }

    public bool IsHeader => Invoke is null;
    public bool IsCommand => Invoke is not null;
    public bool HasShortcut => Shortcut.Length > 0;
    public override string ToString() => string.Join(", ", new[] { Title, Detail, Shortcut }.Where(s => s.Length > 0));

    public static PaletteItem Section(string title) => new() { Title = title };
}

/// <summary>The five highlighter inks, as drawn over the page and as shown in swatches.</summary>
public static class Inks
{
    public static readonly HighlightColor[] All =
        [HighlightColor.Yellow, HighlightColor.Green, HighlightColor.Blue, HighlightColor.Pink, HighlightColor.Purple];

    public static Windows.UI.Color Swatch(HighlightColor color) => color switch
    {
        HighlightColor.Green => Windows.UI.Color.FromArgb(255, 0x5F, 0xD0, 0x6B),
        HighlightColor.Blue => Windows.UI.Color.FromArgb(255, 0x5A, 0xB0, 0xFF),
        HighlightColor.Pink => Windows.UI.Color.FromArgb(255, 0xFF, 0x7A, 0xA8),
        HighlightColor.Purple => Windows.UI.Color.FromArgb(255, 0xB5, 0x8C, 0xF5),
        _ => Windows.UI.Color.FromArgb(255, 0xFF, 0xCF, 0x33),
    };

    public static string Name(HighlightColor color) => color switch
    {
        HighlightColor.Green => Strings.InkGreen,
        HighlightColor.Blue => Strings.InkBlue,
        HighlightColor.Pink => Strings.InkPink,
        HighlightColor.Purple => Strings.InkPurple,
        _ => Strings.InkYellow,
    };
}
