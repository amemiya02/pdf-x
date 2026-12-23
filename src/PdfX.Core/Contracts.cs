// Public contract of PdfX.Core. The viewer and shell compile against exactly these shapes.
// Coordinate convention for everything public: PDF points (1/72 inch), origin at the TOP-LEFT
// corner of the page, Y growing downward, after applying the page /Rotate entry. Callers never
// see the native bottom-left PDF space.
namespace PdfX.Core;

public readonly record struct PdfSize(float Width, float Height);

public readonly record struct PdfPoint(float X, float Y);

public readonly record struct PdfRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(PdfPoint p) => p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;

    public static PdfRect Union(PdfRect a, PdfRect b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        float x = MathF.Min(a.X, b.X), y = MathF.Min(a.Y, b.Y);
        return new PdfRect(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y);
    }
}

/// <summary>A position inside a document. X/Y are optional top-left page coordinates.</summary>
public readonly record struct PdfDestination(int PageIndex, float? X = null, float? Y = null, float? Zoom = null);

/// <summary>
/// Where a link or an outline entry leads. The page is known at once; the place on it only after that page has been
/// loaded, which is left to <see cref="PdfDocument.ResolveAsync"/>: most targets are never followed.
/// </summary>
public readonly record struct PageTarget(int PageIndex)
{
    // In the page's own coordinates, and null where the file says nothing.
    internal float? UserX { get; init; }
    internal float? UserY { get; init; }
    internal float? Zoom { get; init; }
}

public sealed record OutlineNode(string Title, PageTarget? Target, IReadOnlyList<OutlineNode> Children);

public sealed record PageLink(PdfRect Bounds, PageTarget? Target, string? Uri);

/// <summary>A visual line of text on a page: [Start, Start+Length) into <see cref="PageText.Text"/>.</summary>
public readonly record struct TextLine(int Start, int Length, PdfRect Bounds);

/// <summary>What is worked on first. Urgent is for a short piece of work the reader is waiting for to go somewhere else.</summary>
public enum RenderPriority { Urgent = -1, Visible = 0, Secondary = 1, Prefetch = 2, Thumbnail = 3 }

/// <summary>
/// One raster request. <paramref name="Scale"/> is device pixels per PDF point. X/Y/Width/Height
/// are a device-pixel rectangle inside the page scaled by <paramref name="Scale"/> and then turned
/// by <paramref name="Rotation"/>.
/// </summary>
public readonly record struct TileRequest(int PageIndex, float Scale, int X, int Y, int Width, int Height,
    PageRotation Rotation = PageRotation.None);

/// <summary>How far the reader has turned the pages, clockwise, on top of the page's own /Rotate.</summary>
public enum PageRotation { None = 0, Quarter = 1, Half = 2, ThreeQuarter = 3 }

/// <summary>
/// A passage remembered from an earlier revision of a document. Before/After are the characters
/// around it, which tell two occurrences of the same words apart. NearbyOnly is for a passage that
/// was lost before: alone it is not worth reading the whole document again.
/// </summary>
public sealed record TextAnchor(int PageIndex, int CharIndex, string Text, string? Before = null, string? After = null, bool NearbyOnly = false);

/// <summary>Where a <see cref="TextAnchor"/> is now. Rects are one per visual line.</summary>
public sealed record TextLocation(int PageIndex, int CharIndex, int Length, string Text, IReadOnlyList<PdfRect> Rects);

/// <summary>A highlight to be written into a saved copy as a standard PDF annotation.</summary>
/// <param name="PageIndex">0-based page index.</param>
/// <param name="Rects">One rectangle per visual line.</param>
/// <param name="Rgb">Colour as 0xRRGGBB.</param>
/// <param name="Note">Comment text, if any.</param>
public sealed record HighlightAnnotation(int PageIndex, IReadOnlyList<PdfRect> Rects, uint Rgb, string? Note = null);

/// <summary>What the file says about itself. Text entries are null when absent or blank.</summary>
public sealed record DocumentProperties
{
    public string? Title { get; init; }
    public string? Author { get; init; }
    public string? Subject { get; init; }
    public string? Keywords { get; init; }
    public string? Creator { get; init; }
    public string? Producer { get; init; }
    public DateTimeOffset? Created { get; init; }
    public DateTimeOffset? Modified { get; init; }
    /// <summary>For example "1.7", or null when unknown.</summary>
    public string? PdfVersion { get; init; }
    public long FileLength { get; init; }
    public bool IsEncrypted { get; init; }
    public bool CanPrint { get; init; }
}

public sealed record SearchQuery(string Pattern, bool MatchCase = false, bool UseRegex = false, bool WholeWord = false);

/// <summary>
/// A search match, as a range of <see cref="PageText.Text"/>, which knows where on the page that is. Snippet is
/// one line of context with the match at [SnippetMatchStart, SnippetMatchStart + SnippetMatchLength).
/// </summary>
public sealed record SearchHit(int PageIndex, int CharIndex, int Length, string Snippet,
    int SnippetMatchStart, int SnippetMatchLength);

public enum ReferenceKind { Figure, Table, Equation, Citation, Section, Other }

/// <summary>Result of Smart Jump: text such as "Fig. 2" or "[13]" resolved without a PDF link.</summary>
public sealed record ReferenceTarget(string Label, ReferenceKind Kind, PdfRect SourceBounds,
    PdfDestination Destination, PdfRect? FocusRect, float Confidence);

/// <summary>What keeps a file from being opened. Unreadable is for everything that lies in reaching it, not in the file.</summary>
public enum PdfLoadProblem { Unreadable, Damaged, UnsupportedProtection, TooLarge }

public class PdfLoadException(string message, Exception? inner = null) : Exception(message, inner)
{
    public PdfLoadProblem Problem { get; init; }
}

public sealed class PdfPasswordRequiredException(bool wrongPassword)
    : PdfLoadException(wrongPassword ? "Wrong password." : "Password required.")
{
    public bool WrongPassword { get; } = wrongPassword;
}

/// <summary>
/// Thrown at the end of a search that had to pass over pages it could not read. What was found on the others has been
/// returned before; it is an exception so that nobody takes that for everything there is.
/// </summary>
public sealed class PdfSearchIncompleteException(int unreadPages, int pageCount, Exception cause)
    : PdfLoadException($"{unreadPages} of {pageCount} pages could not be read.", cause)
{
    public int UnreadPages { get; } = unreadPages;
    public int PageCount { get; } = pageCount;
}

/// <summary>The open file was rewritten in place, so what is on screen can no longer be read from it. Open it again.</summary>
public sealed class PdfFileChangedException() : PdfLoadException("The file has changed since it was opened.");
