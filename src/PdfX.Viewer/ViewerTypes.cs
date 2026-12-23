using PdfX.Core;

namespace PdfX.Viewer;

public enum ZoomMode { Custom, FitWidth, FitPage }

public enum PageAppearance { Original, Sepia, Night }

/// <summary>How pages are arranged: one per row, or two facing pages per row.</summary>
public enum PageSpread
{
    /// <summary>One page per row.</summary>
    Single,
    /// <summary>Two pages per row: 1–2, 3–4, …</summary>
    TwoPage,
    /// <summary>Two pages per row with the first page on its own, as in a printed book: 1, 2–3, 4–5, …</summary>
    Book,
}

public enum LinkHintAction { Navigate, Preview }

/// <summary>
/// X/Y = page point shown at the viewport's top-left corner, in points of the page as stored,
/// whichever way <see cref="PdfViewport.Rotation"/> has turned it. It can lie beside the page.
/// (0, 0) always means the top left of the page on screen.
/// </summary>
public readonly record struct ViewAnchor(int PageIndex, float X, float Y, double Zoom, ZoomMode Mode)
{
    /// <summary>How the pages were turned then: which way the text goes on from this corner.</summary>
    public PageRotation Rotation { get; init; }
}

public sealed record ViewportHighlight(string Id, int PageIndex, IReadOnlyList<PdfRect> Rects, Windows.UI.Color Color)
{
    /// <summary>The highlighted text and the note on it, for screen readers.</summary>
    public string? Text { get; init; }
    public string? Note { get; init; }
}

public sealed record TextSelectionSpan(int PageIndex, int CharIndex, int Length, string Text, IReadOnlyList<PdfRect> Rects);

public sealed class LinkEventArgs : EventArgs
{
    public LinkEventArgs(PdfDestination destination, Windows.Foundation.Rect sourceBounds, string? label,
        PdfRect? focusRect, bool isSmartReference)
    {
        Destination = destination; SourceBounds = sourceBounds; Label = label;
        FocusRect = focusRect; IsSmartReference = isSmartReference;
    }

    /// <summary>Target of the link.</summary>
    public PdfDestination Destination { get; }
    /// <summary>Bounds of the link source in DIPs, relative to the <see cref="PdfViewport"/>.</summary>
    public Windows.Foundation.Rect SourceBounds { get; }
    /// <summary>"Fig. 2", "[13]" … null for plain links.</summary>
    public string? Label { get; }
    /// <summary>Target region to centre on, when known.</summary>
    public PdfRect? FocusRect { get; }
    /// <summary>Resolved by text heuristics, not a PDF link.</summary>
    public bool IsSmartReference { get; }
}

/// <summary>A link on a page, of the file's own or recognised in its text.</summary>
internal sealed class LinkTarget
{
    public int Page;
    public PdfRect Bounds;
    /// <summary>Of the file's own links, which have to be resolved before they can be followed…</summary>
    public PageTarget? Target;
    /// <summary>…and of those recognised in the text.</summary>
    public PdfDestination? Destination;
    /// <summary>The page it leads to; null for one out of the document.</summary>
    public int? TargetPage => Destination?.PageIndex ?? Target?.PageIndex;
    public string? Uri;
    public string? Label;
    public PdfRect? Focus;
    public bool Smart;
    public bool SameAs(LinkTarget? o) => o != null && o.Page == Page && o.Bounds == Bounds;
}

/// <summary>
/// What screen readers are told in words of the application's. Pages count from 0. The functions are
/// called on any thread.
/// </summary>
public sealed record AccessibilityStrings
{
    public Func<int, string> PageName { get; init; } = page => $"Page {page + 1}";
    /// <summary>First and last page shown, and how many there are.</summary>
    public Func<int, int, int, string> Position { get; init; } = (first, last, count) =>
        last > first ? $"Pages {first + 1} to {last + 1} of {count}" : $"Page {first + 1} of {count}";
    /// <summary>Read in place of the text of a page that has none.</summary>
    public string PageWithoutText { get; init; } = "This page has no text to read aloud. It may be a scanned image.";
    /// <summary>A link without any text, by where it leads.</summary>
    public Func<string, string> LinkTo { get; init; } = target => $"Link to {target}";
    /// <summary>A highlight, by its text and the note on it; either can be empty.</summary>
    public Func<string, string, string> Highlight { get; init; } = (text, note) =>
        note.Length == 0 ? $"Highlight: {text}" : $"Highlight: {text}; note: {note}";
}
