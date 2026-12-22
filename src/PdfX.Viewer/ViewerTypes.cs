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

public sealed record ViewportHighlight(string Id, int PageIndex, IReadOnlyList<PdfRect> Rects, Windows.UI.Color Color);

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
