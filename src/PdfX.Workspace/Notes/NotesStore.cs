using PdfX.Workspace.Serialization;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Notes;

/// <summary>What changed in a <see cref="NotesStore.Changed"/> notification.</summary>
public enum NotesChangeKind
{
    /// <summary>A highlight was added.</summary>
    HighlightAdded,
    /// <summary>A highlight was replaced.</summary>
    HighlightUpdated,
    /// <summary>A highlight was removed.</summary>
    HighlightRemoved,
    /// <summary>A local mark was set.</summary>
    MarkSet,
    /// <summary>A global (uppercase) mark was set; <see cref="NotesChangedEventArgs.DocumentId"/> is the owning document, if any.</summary>
    GlobalMarkSet,
}

/// <summary>Event data for <see cref="NotesStore.Changed"/>.</summary>
public sealed class NotesChangedEventArgs(string? documentId, NotesChangeKind kind, string? highlightId, char mark) : EventArgs
{
    /// <summary>Affected document.</summary>
    public string? DocumentId { get; } = documentId;
    /// <summary>Kind of change.</summary>
    public NotesChangeKind Kind { get; } = kind;
    /// <summary>Affected highlight id for highlight changes.</summary>
    public string? HighlightId { get; } = highlightId;
    /// <summary>Affected mark character for mark changes, otherwise '\0'.</summary>
    public char Mark { get; } = mark;
}

/// <summary>
/// Per-document highlights, notes and Vim marks. Each document lives in <c>&lt;root&gt;\notes\&lt;documentId&gt;.json</c>;
/// uppercase (global) marks live in <c>&lt;root&gt;\marks.json</c>. Thread-safe; saves are debounced per file.
/// A document must be loaded with <see cref="LoadAsync"/> before it is edited.
/// </summary>
public sealed class NotesStore
{
    private sealed class Entry(DocumentNotes notes, DebouncedSaver? saver)
    {
        public DocumentNotes Notes = notes;
        public DebouncedSaver? Saver = saver;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _docs = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _saveDelay;
    private readonly string _notesDir;
    private readonly string _marksPath;
    private GlobalMarksData? _globalMarks;
    private readonly DebouncedSaver _marksSaver;

    /// <summary>Creates a store rooted at <paramref name="rootDirectory"/>.</summary>
    public NotesStore(string rootDirectory, TimeSpan? saveDelay = null)
    {
        _saveDelay = saveDelay ?? WorkspacePaths.DefaultSaveDelay;
        _notesDir = Path.Combine(rootDirectory, "notes");
        _marksPath = Path.Combine(rootDirectory, "marks.json");
        _marksSaver = new DebouncedSaver(WriteGlobalMarks, _saveDelay);
    }

    /// <summary>Raised after every change, on the calling thread.</summary>
    public event EventHandler<NotesChangedEventArgs>? Changed;

    /// <summary>Path of the JSON file backing <paramref name="documentId"/>.</summary>
    public string GetNotesFilePath(string documentId)
    {
        ValidateId(documentId);
        return Path.Combine(_notesDir, documentId + ".json");
    }

    /// <summary>
    /// Loads (or creates an empty) notes document and caches it. Returns a snapshot. If the stored
    /// <see cref="DocumentNotes.FilePath"/> differs (document moved), it is updated. Never throws for bad files.
    /// </summary>
    public async Task<DocumentNotes> LoadAsync(string documentId, string filePath)
    {
        ValidateId(documentId);
        string normalized = WorkspacePaths.NormalizePath(filePath);
        bool cachedHit;
        lock (_gate) cachedHit = _docs.ContainsKey(documentId);

        if (!cachedHit)
        {
            var loaded = await VersionedJsonFile.TryLoadAsync(GetNotesFilePath(documentId), WorkspaceJsonContext.Default.DocumentNotes,
                DocumentNotes.CurrentSchemaVersion).ConfigureAwait(false);
            loaded ??= new DocumentNotes();
            loaded.SchemaVersion = DocumentNotes.CurrentSchemaVersion;
            loaded.DocumentId = documentId;
            loaded.FilePath ??= "";
            loaded.Highlights ??= [];
            loaded.Highlights.RemoveAll(h => h is null);
            loaded.Marks ??= [];

            lock (_gate)
            {
                if (!_docs.ContainsKey(documentId)) // Another caller may have won the race.
                {
                    var entry = new Entry(loaded, null);
                    entry.Saver = new DebouncedSaver(() => WriteDocument(documentId), _saveDelay);
                    _docs.Add(documentId, entry);
                }
            }
        }

        DocumentNotes result;
        bool moved;
        lock (_gate)
        {
            var entry = _docs[documentId];
            bool hadPath = entry.Notes.FilePath.Length > 0;
            moved = UpdatePath(entry, normalized) && hadPath;
            result = entry.Notes.Clone();
        }
        // Persist only a real relocation; merely opening a document never creates an empty notes file.
        if (moved) Schedule(documentId);
        return result;
    }

    /// <summary>Returns a snapshot of an already loaded document, or null.</summary>
    public DocumentNotes? TryGetLoaded(string documentId)
    {
        lock (_gate)
            return _docs.TryGetValue(documentId, out var e) ? e.Notes.Clone() : null;
    }

    /// <summary>
    /// Adds <paramref name="highlight"/>. An empty <see cref="Highlight.Id"/> gets a new GUID; default timestamps get "now".
    /// Returns the stored highlight.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document was not loaded.</exception>
    /// <exception cref="ArgumentException">A highlight with the same id exists.</exception>
    public Highlight AddHighlight(string documentId, Highlight highlight)
    {
        ArgumentNullException.ThrowIfNull(highlight);
        var now = DateTime.UtcNow;
        var stored = highlight with
        {
            Id = string.IsNullOrEmpty(highlight.Id) ? Guid.NewGuid().ToString("D") : highlight.Id,
            CreatedUtc = highlight.CreatedUtc == default ? now : highlight.CreatedUtc,
            ModifiedUtc = highlight.ModifiedUtc == default ? now : highlight.ModifiedUtc,
            Rects = [.. highlight.Rects ?? []],
        };
        lock (_gate)
        {
            var notes = GetEntry(documentId).Notes;
            if (notes.Highlights.Exists(h => h.Id == stored.Id))
                throw new ArgumentException($"Highlight '{stored.Id}' already exists.", nameof(highlight));
            notes.Highlights.Add(stored);
        }
        Schedule(documentId);
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.HighlightAdded, stored.Id, '\0'));
        return stored;
    }

    /// <summary>
    /// Replaces the highlight with the same <see cref="Highlight.Id"/> and stamps <see cref="Highlight.ModifiedUtc"/>.
    /// Typical use: <c>store.UpdateHighlight(doc, h with { Note = "…" })</c>. Returns false if the id is unknown.
    /// </summary>
    public bool UpdateHighlight(string documentId, Highlight highlight)
    {
        ArgumentNullException.ThrowIfNull(highlight);
        lock (_gate)
        {
            var list = GetEntry(documentId).Notes.Highlights;
            int idx = list.FindIndex(h => h.Id == highlight.Id);
            if (idx < 0) return false;
            list[idx] = highlight with { ModifiedUtc = DateTime.UtcNow, CreatedUtc = list[idx].CreatedUtc, Rects = [.. highlight.Rects ?? []] };
        }
        Schedule(documentId);
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.HighlightUpdated, highlight.Id, '\0'));
        return true;
    }

    /// <summary>Removes a highlight. Returns false if the id is unknown.</summary>
    public bool RemoveHighlight(string documentId, string highlightId)
    {
        lock (_gate)
        {
            if (GetEntry(documentId).Notes.Highlights.RemoveAll(h => h.Id == highlightId) == 0)
                return false;
        }
        Schedule(documentId);
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.HighlightRemoved, highlightId, '\0'));
        return true;
    }

    /// <summary>
    /// Sets a Vim mark. Lowercase <c>a–z</c> are stored with the document; uppercase <c>A–Z</c> become global marks
    /// (stored in marks.json together with the document's file path).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mark"/> is not an ASCII letter.</exception>
    public void SetMark(string documentId, char mark, MarkPosition position)
    {
        if (char.IsAsciiLetterUpper(mark))
        {
            string filePath;
            lock (_gate) filePath = GetEntry(documentId).Notes.FilePath;
            SetGlobalMark(mark, filePath, documentId, position);
            return;
        }
        if (!char.IsAsciiLetterLower(mark))
            throw new ArgumentOutOfRangeException(nameof(mark), "Marks must be ASCII letters.");
        lock (_gate) GetEntry(documentId).Notes.Marks[mark] = position;
        Schedule(documentId);
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.MarkSet, null, mark));
    }

    /// <summary>
    /// Gets a local (lowercase) mark of a loaded document. For an uppercase mark this succeeds only when the global
    /// mark points into this same document; use <see cref="TryGetGlobalMark"/> to jump across documents.
    /// </summary>
    public bool TryGetMark(string documentId, char mark, out MarkPosition position)
    {
        if (char.IsAsciiLetterUpper(mark))
        {
            if (TryGetGlobalMark(mark, out var g) && string.Equals(g.DocumentId, documentId, StringComparison.OrdinalIgnoreCase))
            {
                position = g.Position;
                return true;
            }
            position = default;
            return false;
        }
        lock (_gate)
        {
            if (_docs.TryGetValue(documentId, out var e) && e.Notes.Marks.TryGetValue(mark, out position))
                return true;
        }
        position = default;
        return false;
    }

    /// <summary>Sets a global (uppercase A–Z) mark.</summary>
    public void SetGlobalMark(char mark, string filePath, string? documentId, MarkPosition position)
    {
        if (!char.IsAsciiLetterUpper(mark))
            throw new ArgumentOutOfRangeException(nameof(mark), "Global marks must be A–Z.");
        var gm = new GlobalMark { FilePath = WorkspacePaths.NormalizePath(filePath), DocumentId = documentId, Position = position };
        lock (_gate) EnsureGlobalMarks().Marks[mark] = gm;
        _marksSaver.Schedule();
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.GlobalMarkSet, null, mark));
    }

    /// <summary>Gets a global (uppercase) mark.</summary>
    public bool TryGetGlobalMark(char mark, out GlobalMark globalMark)
    {
        lock (_gate)
            return EnsureGlobalMarks().Marks.TryGetValue(mark, out globalMark!);
    }

    /// <summary>Writes all pending changes immediately.</summary>
    public async Task FlushAsync()
    {
        List<DebouncedSaver> savers;
        lock (_gate) savers = _docs.Values.Select(e => e.Saver!).ToList();
        foreach (var s in savers)
            await s.FlushAsync().ConfigureAwait(false);
        await _marksSaver.FlushAsync().ConfigureAwait(false);
    }

    private static bool UpdatePath(Entry entry, string normalized)
    {
        if (WorkspacePaths.PathComparer.Equals(entry.Notes.FilePath, normalized)) return false;
        entry.Notes.FilePath = normalized;
        return true;
    }

    private Entry GetEntry(string documentId) =>
        _docs.TryGetValue(documentId, out var e)
            ? e
            : throw new InvalidOperationException($"Notes for '{documentId}' are not loaded; call LoadAsync first.");

    private void Schedule(string documentId)
    {
        DebouncedSaver? saver;
        lock (_gate) saver = _docs.TryGetValue(documentId, out var e) ? e.Saver : null;
        saver?.Schedule();
    }

    private GlobalMarksData EnsureGlobalMarks()
    {
        if (_globalMarks is null)
        {
            var data = VersionedJsonFile.TryLoad(_marksPath, WorkspaceJsonContext.Default.GlobalMarksData, GlobalMarksData.CurrentSchemaVersion)
                       ?? new GlobalMarksData();
            data.Marks ??= [];
            _globalMarks = data;
        }
        return _globalMarks;
    }

    private void WriteDocument(string documentId)
    {
        byte[] bytes;
        lock (_gate)
            bytes = VersionedJsonFile.Serialize(_docs[documentId].Notes, WorkspaceJsonContext.Default.DocumentNotes);
        AtomicFile.WriteAllBytes(GetNotesFilePath(documentId), bytes);
    }

    private void WriteGlobalMarks()
    {
        byte[] bytes;
        lock (_gate)
            bytes = VersionedJsonFile.Serialize(EnsureGlobalMarks(), WorkspaceJsonContext.Default.GlobalMarksData);
        AtomicFile.WriteAllBytes(_marksPath, bytes);
    }

    private static void ValidateId(string documentId)
    {
        ArgumentException.ThrowIfNullOrEmpty(documentId);
        if (documentId.Length > 128 || documentId is "." or "..")
            throw new ArgumentException("Invalid document id.", nameof(documentId));
        foreach (char c in documentId)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                throw new ArgumentException("Document ids may only contain ASCII letters, digits, '-', '_' and '.'.", nameof(documentId));
        }
    }
}
