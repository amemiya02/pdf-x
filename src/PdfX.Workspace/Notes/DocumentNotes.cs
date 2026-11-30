using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Notes;

/// <summary>Highlight colour.</summary>
public enum HighlightColor
{
    /// <summary>Default.</summary>
    Yellow,
    /// <summary>Green.</summary>
    Green,
    /// <summary>Blue.</summary>
    Blue,
    /// <summary>Pink.</summary>
    Pink,
    /// <summary>Purple.</summary>
    Purple,
}

/// <summary>Rectangle in page points, origin top-left of the page.</summary>
/// <param name="X">Left.</param>
/// <param name="Y">Top.</param>
/// <param name="W">Width.</param>
/// <param name="H">Height.</param>
public readonly record struct RectF(float X, float Y, float W, float H);

/// <summary>Saved view position used by Vim marks.</summary>
/// <param name="PageIndex">0-based page index.</param>
/// <param name="X">Horizontal anchor in page points.</param>
/// <param name="Y">Vertical anchor in page points.</param>
/// <param name="Zoom">Zoom factor (1 = 100 %).</param>
public readonly record struct MarkPosition(int PageIndex, float X, float Y, double Zoom);

/// <summary>A highlight with an optional note (immutable; use <c>with</c> to edit).</summary>
public sealed record Highlight
{
    /// <summary>Unique id (GUID "D" format).</summary>
    public string Id { get; init; } = "";
    /// <summary>0-based page index.</summary>
    public int PageIndex { get; init; }
    /// <summary>Index of the first highlighted character in the page's text.</summary>
    public int CharIndex { get; init; }
    /// <summary>Number of highlighted characters.</summary>
    public int Length { get; init; }
    /// <summary>Highlight quads as rectangles in page points (top-left origin).</summary>
    public IReadOnlyList<RectF> Rects { get; init; } = [];
    /// <summary>Highlighted text as extracted.</summary>
    public string Text { get; init; } = "";
    /// <summary>Colour.</summary>
    public HighlightColor Color { get; init; }
    /// <summary>Plain-text note; may contain <c>$LaTeX$</c>.</summary>
    public string? Note { get; init; }
    /// <summary>Creation time (UTC).</summary>
    public DateTime CreatedUtc { get; init; }
    /// <summary>Last modification time (UTC).</summary>
    public DateTime ModifiedUtc { get; init; }

    /// <summary>Creates a highlight with a new id and current timestamps.</summary>
    public static Highlight Create(int pageIndex, int charIndex, int length, IReadOnlyList<RectF> rects, string text,
        HighlightColor color = HighlightColor.Yellow, string? note = null)
    {
        var now = DateTime.UtcNow;
        return new Highlight
        {
            Id = Guid.NewGuid().ToString("D"),
            PageIndex = pageIndex,
            CharIndex = charIndex,
            Length = length,
            Rects = rects,
            Text = text,
            Color = color,
            Note = note,
            CreatedUtc = now,
            ModifiedUtc = now,
        };
    }
}

/// <summary>
/// Annotations of one document, persisted as <c>&lt;root&gt;\notes\&lt;DocumentId&gt;.json</c>.
/// Objects returned by <see cref="NotesStore"/> are snapshots; edit through the store.
/// </summary>
public sealed class DocumentNotes : IVersionedDocument
{
    /// <summary>Current file format version.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <inheritdoc />
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>Stable document identifier supplied by the shell (letters, digits, '-', '_', '.').</summary>
    public string DocumentId { get; set; } = "";
    /// <summary>Last known path of the document.</summary>
    public string FilePath { get; set; } = "";
    /// <summary>Highlights in insertion order.</summary>
    public List<Highlight> Highlights { get; set; } = [];
    /// <summary>Local Vim marks (lowercase a–z), keyed by the mark character.</summary>
    public Dictionary<char, MarkPosition> Marks { get; set; } = [];

    /// <summary>Copy whose collections are independent of this instance (elements are immutable).</summary>
    public DocumentNotes Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        DocumentId = DocumentId,
        FilePath = FilePath,
        Highlights = [.. Highlights],
        Marks = new Dictionary<char, MarkPosition>(Marks),
    };
}

/// <summary>A cross-document (uppercase) mark.</summary>
public sealed record GlobalMark
{
    /// <summary>Absolute document path.</summary>
    public string FilePath { get; init; } = "";
    /// <summary>Document id, if known.</summary>
    public string? DocumentId { get; init; }
    /// <summary>Position inside the document.</summary>
    public MarkPosition Position { get; init; }
}

/// <summary>Persisted form of global marks (<c>&lt;root&gt;\marks.json</c>).</summary>
public sealed class GlobalMarksData : IVersionedDocument
{
    /// <summary>Current file format version.</summary>
    public const int CurrentSchemaVersion = 1;
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>Marks keyed by uppercase letter.</summary>
    public Dictionary<char, GlobalMark> Marks { get; set; } = [];
}
