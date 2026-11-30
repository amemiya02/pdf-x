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

public sealed record OutlineNode(string Title, PdfDestination? Destination, IReadOnlyList<OutlineNode> Children);

public sealed record PageLink(PdfRect Bounds, PdfDestination? Destination, string? Uri);

/// <summary>A visual line of text on a page: [Start, Start+Length) into <see cref="PageText.Text"/>.</summary>
public readonly record struct TextLine(int Start, int Length, PdfRect Bounds);

public enum RenderPriority { Visible = 0, Secondary = 1, Prefetch = 2, Thumbnail = 3 }

/// <summary>
/// One raster request. <paramref name="Scale"/> is device pixels per PDF point. X/Y/Width/Height
/// are a device-pixel rectangle inside the page scaled by <paramref name="Scale"/>.
/// </summary>
public readonly record struct TileRequest(int PageIndex, float Scale, int X, int Y, int Width, int Height);

public sealed record SearchQuery(string Pattern, bool MatchCase = false, bool UseRegex = false, bool WholeWord = false);

/// <summary>
/// A search match. Snippet is one line of context with the match at
/// [SnippetMatchStart, SnippetMatchStart + SnippetMatchLength). Rects are one per visual line.
/// </summary>
public sealed record SearchHit(int PageIndex, int CharIndex, int Length, string Snippet,
    int SnippetMatchStart, int SnippetMatchLength, IReadOnlyList<PdfRect> Rects);

public enum ReferenceKind { Figure, Table, Equation, Citation, Section, Other }

/// <summary>Result of Smart Jump: text such as "Fig. 2" or "[13]" resolved without a PDF link.</summary>
public sealed record ReferenceTarget(string Label, ReferenceKind Kind, PdfRect SourceBounds,
    PdfDestination Destination, PdfRect? FocusRect, float Confidence);

public class PdfLoadException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class PdfPasswordRequiredException(bool wrongPassword)
    : PdfLoadException(wrongPassword ? "Wrong password." : "Password required.")
{
    public bool WrongPassword { get; } = wrongPassword;
}
