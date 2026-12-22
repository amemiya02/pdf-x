using System.Text.Json.Serialization;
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
public readonly record struct MarkPosition(int PageIndex, float X, float Y, double Zoom)
{
    /// <summary>
    /// Clockwise quarter turns of the pages (0-3) when the mark was set: turned another way, the anchor is in another corner of
    /// the view. Null if that is not known, as for the marks of the first releases.
    /// </summary>
    public int? Rotation { get; init; }
}

/// <summary>A highlight with an optional note (immutable; use <c>with</c> to edit).</summary>
public sealed record Highlight
{
    /// <summary>Longest <see cref="Before"/> and <see cref="After"/>, in characters.</summary>
    public const int MaxContext = 32;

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
    /// <summary>Page text just before the highlight (at most <see cref="MaxContext"/> characters); tells repeated words apart.</summary>
    public string? Before { get; init; }
    /// <summary>Page text just after the highlight (at most <see cref="MaxContext"/> characters).</summary>
    public string? After { get; init; }
    /// <summary>
    /// The text could not be found in the current revision of the document. Position and rectangles are
    /// those of the last revision that had it, so they must not be painted.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Detached { get; init; }
    /// <summary>Colour.</summary>
    public HighlightColor Color { get; init; }
    /// <summary>Plain-text note; may contain <c>$LaTeX$</c>.</summary>
    public string? Note { get; init; }
    /// <summary>Creation time (UTC).</summary>
    public DateTime CreatedUtc { get; init; }
    /// <summary>When the note or the colour was last changed (UTC); not the place, which follows the document.</summary>
    public DateTime ModifiedUtc { get; init; }
    /// <summary>When the note was last changed, if that is not <see cref="ModifiedUtc"/>. Two windows may change one of the two each.</summary>
    public DateTime? NoteUtc { get; init; }
    /// <summary>The same for the colour.</summary>
    public DateTime? ColorUtc { get; init; }

    /// <summary>
    /// Creates a highlight with a new id and current timestamps. Of <paramref name="before"/> and
    /// <paramref name="after"/> only the <see cref="MaxContext"/> characters next to the highlight are kept.
    /// </summary>
    public static Highlight Create(int pageIndex, int charIndex, int length, IReadOnlyList<RectF> rects, string text,
        HighlightColor color = HighlightColor.Yellow, string? note = null, string? before = null, string? after = null)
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
            Before = before?.Length > MaxContext ? before[^MaxContext..] : before,
            After = after?.Length > MaxContext ? after[..MaxContext] : after,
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
    /// <summary>Maximum number of <see cref="OtherPaths"/>.</summary>
    public const int MaxOtherPaths = 8;
    /// <summary>Maximum number of <see cref="Adopted"/> and of <see cref="Refused"/>; a build can add one every few seconds.</summary>
    public const int MaxRevisions = 200;
    /// <summary>Maximum number of <see cref="Removed"/>.</summary>
    public const int MaxRemoved = 1000;

    // Highlights and what follows stay last: looking a document up by path reads only the lines before them.

    /// <inheritdoc />
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>Stable document identifier supplied by the shell (letters, digits, '-', '_', '.').</summary>
    public string DocumentId { get; set; } = "";
    /// <summary>Last known path of the document. Empty while the notes are put aside.</summary>
    public string FilePath { get; set; } = "";
    /// <summary>Earlier paths of the document, most recent first; never contains <see cref="FilePath"/>.</summary>
    public List<string> OtherPaths { get; set; } = [];
    /// <summary>
    /// Set while the notes are put aside: the path under which they were, until a later revision of the file took them over.
    /// They are kept in case the original turns up again, or something went wrong, but are no longer found by path. The same
    /// goes for a file without notes that only remembers what was <see cref="Refused"/>.
    /// </summary>
    public string? AsidePath { get; set; }
    /// <summary>Since when they are put aside.</summary>
    public DateTime? AsideUtc { get; set; }
    /// <summary>Ids of the revisions whose notes were taken over, directly or by one of the others, and the time of the file then.</summary>
    public Dictionary<string, DateTime> Adopted { get; set; } = NewRevisions();
    /// <summary>Ids found under the same path whose notes do not belong to this content, and the time of the file then.</summary>
    public Dictionary<string, DateTime> Refused { get; set; } = NewRevisions();
    /// <summary>Highlights in the order in which they were made.</summary>
    public List<Highlight> Highlights { get; set; } = [];
    /// <summary>Local Vim marks (lowercase a–z), keyed by the mark character.</summary>
    public Dictionary<char, MarkPosition> Marks { get; set; } = [];
    /// <summary>When each mark was set. Missing for those of the first releases, which count as older than any other.</summary>
    public Dictionary<char, DateTime> MarkTimes { get; set; } = [];
    /// <summary>
    /// Ids of removed highlights and when that was. Another notes file, or another pdf-x process, may still have them, and
    /// nothing else tells a highlight that was removed here from one that was never seen here.
    /// </summary>
    public Dictionary<string, DateTime> Removed { get; set; } = NewRevisions();

    /// <summary>Copy whose collections are independent of this instance (elements are immutable).</summary>
    public DocumentNotes Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        DocumentId = DocumentId,
        FilePath = FilePath,
        OtherPaths = [.. OtherPaths],
        AsidePath = AsidePath,
        AsideUtc = AsideUtc,
        Adopted = NewRevisions(Adopted),
        Refused = NewRevisions(Refused),
        Highlights = [.. Highlights],
        Marks = new Dictionary<char, MarkPosition>(Marks),
        MarkTimes = new Dictionary<char, DateTime>(MarkTimes),
        Removed = NewRevisions(Removed, MaxRemoved),
    };

    /// <summary>A copy that compares ids the way file names are compared.</summary>
    internal static Dictionary<string, DateTime> NewRevisions(Dictionary<string, DateTime>? revisions = null, int max = MaxRevisions)
    {
        var result = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, at) in revisions ?? []) Remember(result, id, at, max);
        return result;
    }

    /// <summary>Notes the latest time, and forgets the oldest entry when there are too many.</summary>
    internal static void Remember(Dictionary<string, DateTime> revisions, string id, DateTime at, int max = MaxRevisions)
    {
        if (!revisions.TryGetValue(id, out var known) || known < at) revisions[id] = at;
        if (revisions.Count > max) revisions.Remove(revisions.MinBy(r => r.Value).Key);
    }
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
