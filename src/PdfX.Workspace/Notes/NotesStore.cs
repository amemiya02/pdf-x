using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using PdfX.Workspace.Serialization;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Notes;

/// <summary>What changed in a <see cref="NotesStore.Changed"/> notification.</summary>
public enum NotesChangeKind
{
    /// <summary>A highlight was added.</summary>
    HighlightAdded,
    /// <summary>Note, colour or place of a highlight changed.</summary>
    HighlightUpdated,
    /// <summary>A highlight was removed.</summary>
    HighlightRemoved,
    /// <summary>Any number of highlights changed, because another window saved some or a revision's were taken over.</summary>
    HighlightsMerged,
    /// <summary>There are notes of an earlier revision that do not seem to belong to this one, and were left with it.</summary>
    EarlierNotesRefused,
    /// <summary>A local mark was set.</summary>
    MarkSet,
    /// <summary>A global (uppercase) mark was set; <see cref="NotesChangedEventArgs.DocumentId"/> is the owning document, if any.</summary>
    GlobalMarkSet,
}

/// <summary>Event data for <see cref="NotesStore.Changed"/>.</summary>
public sealed class NotesChangedEventArgs(string? documentId, NotesChangeKind kind, string? highlightId = null, char mark = '\0') : EventArgs
{
    /// <summary>Affected document.</summary>
    public string? DocumentId { get; } = documentId;
    /// <summary>Kind of change.</summary>
    public NotesChangeKind Kind { get; } = kind;
    /// <summary>Affected highlight id for changes of a single highlight.</summary>
    public string? HighlightId { get; } = highlightId;
    /// <summary>Affected mark character for mark changes, otherwise '\0'.</summary>
    public char Mark { get; } = mark;
}

/// <summary>
/// Per-document highlights, notes and Vim marks. Each document lives in <c>&lt;root&gt;\notes\&lt;documentId&gt;.json</c>;
/// uppercase (global) marks live in <c>&lt;root&gt;\marks.json</c>. Thread-safe; saves are debounced per file, and each one
/// adds to what is in the file by then, because another pdf-x process may have saved the same notes.
/// A document must be loaded with <see cref="LoadAsync"/> before it is edited. Loading also carries notes over from
/// earlier revisions of a file; the id of such a revision then stands for the new one in every other member. Where a
/// copy elsewhere still has the old content, that id stays with the copy, and only an edit that names the path of the
/// changed file reaches the new notes.
/// </summary>
public sealed partial class NotesStore
{
    /// <summary>The notes of one id as this process knows them. There is only one entry per id, and it is never replaced.</summary>
    private sealed class Entry(DocumentNotes notes)
    {
        public readonly DocumentNotes Notes = notes;
        public DebouncedSaver Saver = null!;
        /// <summary>What the backing file was like when last read or written; null before that.</summary>
        public JsonFileStatus? File;
        /// <summary>Write time of the file as of then. Another one now means that a second pdf-x process has saved.</summary>
        public DateTime FileUtc;
        /// <summary>A document that was loaded, and not only looked at for the notes it might have for another.</summary>
        public bool IsOpen;
        /// <summary>
        /// The file changed while the reader had these notes on screen: the next revision gets them without proof, even if
        /// another window has refused them for it, or the search for them failed at first.
        /// </summary>
        public bool WasReplaced;
        /// <summary>When the notes last changed; default while there is nothing to save. Also becomes the time of the file.</summary>
        public DateTime ChangedUtc;
        /// <summary>Counts changes, to notice those made while a relocation is running…</summary>
        public int Version;
        /// <summary>…and those that are not in the file yet.</summary>
        public int SavedVersion;
        /// <summary>Paths that have other content by now. They are still in the file, and must not be read back from there.</summary>
        public readonly HashSet<string> LeftPaths = new(WorkspacePaths.PathComparer);
        /// <summary>Who took these notes over. They are not put aside in the file before that is saved, or a crash would hide them.</summary>
        public (Entry Entry, int Version)? Successor;

        /// <summary>Nothing in it that another revision could want.</summary>
        public bool IsEmpty => Notes.Highlights.Count == 0 && Notes.Marks.Count == 0 && Notes.Removed.Count == 0;

        public void Touch()
        {
            Version++;
            ChangedUtc = After(ChangedUtc);
        }
    }

    // Everything in memory is guarded by _gate. _files is held while a notes file is read or written; it is always taken
    // before _gate, never inside it.
    private readonly object _gate = new();
    private readonly object _files = new();
    private readonly Dictionary<string, Entry> _docs = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _saveDelay;
    private readonly SaveMonitor? _monitor;
    private readonly string _notesDir;
    private readonly string _marksPath;
    private readonly GlobalMarksData _globalMarks = new();
    /// <summary>What marks.json was like when it was last read; null before that. While it cannot be read it is never overwritten.</summary>
    private JsonFileStatus? _marksFile;
    private DateTime _marksUtc;
    /// <summary>The global marks set here that are not in the file yet. For all others the file counts.</summary>
    private readonly HashSet<char> _unsavedMarks = [];
    private readonly DebouncedSaver _marksSaver;
    /// <summary>Since when another process has kept this one from saving, and from when on it is worth waiting for it again (<see cref="Environment.TickCount64"/>). Guarded by _files.</summary>
    private long _blockedSince, _waitAgainAt;
    private volatile bool _isLastSave;

    /// <summary>Creates a store rooted at <paramref name="rootDirectory"/>.</summary>
    public NotesStore(string rootDirectory, TimeSpan? saveDelay = null, SaveMonitor? monitor = null)
    {
        _saveDelay = saveDelay ?? WorkspacePaths.DefaultSaveDelay;
        _monitor = monitor;
        _notesDir = Path.Combine(rootDirectory, "notes");
        _marksPath = Path.Combine(rootDirectory, "marks.json");
        _marksSaver = new DebouncedSaver(WriteGlobalMarks, _saveDelay, monitor);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory)).ToUpperInvariant();
        MutexName = @"Local\pdf-x-notes-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16];
    }

    /// <summary>What the processes that use the same folder take turns with.</summary>
    internal string MutexName { get; }

    /// <summary>
    /// Raised after every change: on the calling thread for an edit, on any thread for
    /// <see cref="NotesChangeKind.HighlightsMerged"/> and <see cref="NotesChangeKind.EarlierNotesRefused"/>.
    /// </summary>
    public event EventHandler<NotesChangedEventArgs>? Changed;

    /// <summary>Path of the JSON file backing <paramref name="documentId"/>.</summary>
    public string GetNotesFilePath(string documentId)
    {
        ValidateId(documentId);
        return Path.Combine(_notesDir, documentId + ".json");
    }

    /// <summary>Returns a snapshot of an already loaded document, or null.</summary>
    public DocumentNotes? TryGetLoaded(string documentId)
    {
        lock (_gate)
            return _docs.TryGetValue(Resolve(documentId), out var e) && e.IsOpen ? e.Notes.Clone() : null;
    }

    /// <summary>
    /// Adds <paramref name="highlight"/>. An empty <see cref="Highlight.Id"/> gets a new GUID; default timestamps get "now".
    /// Returns the stored highlight. When <paramref name="documentId"/> was superseded meanwhile, the highlight is stored as
    /// detached: it was made on a page of the old revision and is placed with the next one. With <paramref name="filePath"/>,
    /// the file on screen, that also holds when the old notes are still those of a copy elsewhere; likewise for other edits.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document was not loaded.</exception>
    /// <exception cref="ArgumentException">A highlight with the same id exists.</exception>
    public Highlight AddHighlight(string documentId, Highlight highlight, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(highlight);
        var now = DateTime.UtcNow;
        var stored = highlight with
        {
            Id = string.IsNullOrEmpty(highlight.Id) ? Guid.NewGuid().ToString("D") : highlight.Id,
            CreatedUtc = highlight.CreatedUtc == default ? now : highlight.CreatedUtc,
            ModifiedUtc = highlight.ModifiedUtc == default ? now : highlight.ModifiedUtc,
            Rects = CopyRects(highlight.Rects),
        };
        Entry entry;
        lock (_gate)
        {
            entry = GetEntry(ref documentId, filePath, out bool superseded);
            if (entry.Notes.Highlights.Exists(h => h.Id == stored.Id))
                throw new ArgumentException($"Highlight '{stored.Id}' already exists.", nameof(highlight));
            if (superseded) stored = stored with { Detached = true };
            if (entry.Notes.Removed.Remove(stored.Id, out var removed) && stored.ModifiedUtc <= removed)
                stored = stored with { ModifiedUtc = After(removed) }; // back again, also for those who know it as removed
            entry.Notes.Highlights.Add(stored);
            entry.Touch();
        }
        entry.Saver.Schedule();
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.HighlightAdded, stored.Id));
        return stored;
    }

    /// <summary>
    /// Makes a change of the <see cref="HighlightHistory"/> and returns it as it was made. Only the colour or note that the
    /// change is about is written, and what is removed is what is stored now: the rest may have been edited in another tab or
    /// window since. Null when the highlight is gone, or there already.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document was not loaded.</exception>
    public HighlightChange? Make(string documentId, HighlightChange change, string? filePath = null)
    {
        if (change is { Before: { } from, After: { } to })
        {
            Highlight? was = null;
            var stored = UpdateHighlight(documentId, to.Id, h => (was = h) with
            {
                Color = from.Color == to.Color ? h.Color : to.Color,
                Note = from.Note == to.Note ? h.Note : to.Note,
            }, filePath);
            return stored is null ? null : new HighlightChange(was, stored);
        }
        var known = TryGetLoaded(documentId)?.Highlights.Find(h => h.Id == change.Id);
        if (change.After is { } added)
            return known is null ? new HighlightChange(null, AddHighlight(documentId, added, filePath)) : null;
        return known is not null && RemoveHighlight(documentId, known.Id, filePath) ? new HighlightChange(known, null) : null;
    }

    /// <summary>
    /// Edits a highlight: <paramref name="edit"/> gets the version stored now, which may have been changed by another tab or
    /// window since the caller last saw it, and returns it with nothing but the wanted fields changed, for example
    /// <c>h => h with { Note = "…" }</c>. It is called inside the lock of the store. Returns the new version, or null if the id is unknown.
    /// When <paramref name="documentId"/> was superseded meanwhile, only the note and the colour are taken over, and the
    /// surroundings if they were not known.
    /// </summary>
    public Highlight? UpdateHighlight(string documentId, string highlightId, Func<Highlight, Highlight> edit, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(edit);
        Highlight stored;
        Entry entry;
        lock (_gate)
        {
            entry = GetEntry(ref documentId, filePath, out bool superseded);
            var list = entry.Notes.Highlights;
            int idx = list.FindIndex(h => h.Id == highlightId);
            if (idx < 0) return null;
            var old = list[idx];
            var edited = edit(old);
            bool note = edited.Note != old.Note, color = edited.Color != old.Color;
            var now = After(old.ModifiedUtc);
            stored = superseded // the caller's position is that of the old revision
                ? old with { Note = edited.Note, Color = edited.Color, Before = old.Before ?? edited.Before, After = old.After ?? edited.After }
                : edited with { Id = old.Id, CreatedUtc = old.CreatedUtc, Rects = CopyRects(edited.Rects) };
            stored = stored with
            {
                ModifiedUtc = note || color ? now : old.ModifiedUtc,
                NoteUtc = note ? now : color ? NoteTime(old) : old.NoteUtc,
                ColorUtc = color ? now : note ? ColorTime(old) : old.ColorUtc,
            };
            list[idx] = stored;
            entry.Touch();
        }
        entry.Saver.Schedule();
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.HighlightUpdated, highlightId));
        return stored;
    }

    /// <summary>Removes a highlight. Returns false if the id is unknown.</summary>
    public bool RemoveHighlight(string documentId, string highlightId, string? filePath = null)
    {
        Entry entry;
        lock (_gate)
        {
            entry = GetEntry(ref documentId, filePath, out _);
            if (entry.Notes.Highlights.Find(h => h.Id == highlightId) is not { } removed)
                return false;
            entry.Notes.Highlights.Remove(removed);
            entry.Touch();
            DocumentNotes.Remember(entry.Notes.Removed, highlightId, After(removed.ModifiedUtc), DocumentNotes.MaxRemoved);
        }
        entry.Saver.Schedule();
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.HighlightRemoved, highlightId));
        return true;
    }

    /// <summary>Sets a local (lowercase) Vim mark, which is stored with the document.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mark"/> is not one of a–z.</exception>
    public void SetMark(string documentId, char mark, MarkPosition position, string? filePath = null)
    {
        if (!char.IsAsciiLetterLower(mark))
            throw new ArgumentOutOfRangeException(nameof(mark), "Local marks must be a–z.");
        Entry entry;
        lock (_gate)
        {
            entry = GetEntry(ref documentId, filePath, out _);
            entry.Notes.Marks[mark] = Finite(position);
            entry.Notes.MarkTimes[mark] = After(entry.Notes.MarkTimes.GetValueOrDefault(mark));
            entry.Touch();
        }
        entry.Saver.Schedule();
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.MarkSet, mark: mark));
    }

    /// <summary>Gets a local (lowercase) mark of a loaded document.</summary>
    public bool TryGetMark(string documentId, char mark, out MarkPosition position)
    {
        position = default;
        lock (_gate)
            return _docs.TryGetValue(Resolve(documentId), out var entry) && entry.Notes.Marks.TryGetValue(mark, out position);
    }

    /// <summary>Sets a global (uppercase A–Z) mark.</summary>
    public void SetGlobalMark(char mark, string filePath, string? documentId, MarkPosition position)
    {
        if (!char.IsAsciiLetterUpper(mark))
            throw new ArgumentOutOfRangeException(nameof(mark), "Global marks must be A–Z.");
        filePath = WorkspacePaths.NormalizePath(filePath);
        lock (_gate)
        {
            if (documentId is not null) documentId = Resolve(documentId, filePath);
            _globalMarks.Marks[mark] = new GlobalMark { FilePath = filePath, DocumentId = documentId, Position = Finite(position) };
            _unsavedMarks.Add(mark);
        }
        _marksSaver.Schedule();
        Changed?.Invoke(this, new NotesChangedEventArgs(documentId, NotesChangeKind.GlobalMarkSet, mark: mark));
    }

    /// <summary>Gets a global (uppercase) mark.</summary>
    public bool TryGetGlobalMark(char mark, out GlobalMark globalMark)
    {
        lock (_gate)
        {
            ReadGlobalMarks();
            return _globalMarks.Marks.TryGetValue(mark, out globalMark!);
        }
    }

    /// <summary>
    /// Writes all pending changes immediately. With <paramref name="retryFor"/> it is the last time before the program ends: what
    /// cannot be written is tried again that long, and another process that does not let this one save is not waited for much longer.
    /// </summary>
    public Task FlushAsync(TimeSpan retryFor = default)
    {
        if (retryFor > TimeSpan.Zero) _isLastSave = true;
        lock (_gate)
            return Task.WhenAll([_marksSaver.FlushAsync(retryFor), .. _docs.Values.Select(e => e.Saver.FlushAsync(retryFor))]);
    }

    /// <summary>The entry an edit goes to. <paramref name="documentId"/> becomes the id of the current revision.</summary>
    private Entry GetEntry(ref string documentId, string? filePath, out bool superseded)
    {
        string id = Resolve(documentId, string.IsNullOrEmpty(filePath) ? null : WorkspacePaths.NormalizePath(filePath));
        superseded = !SameId(id, documentId);
        if (!_docs.TryGetValue(id, out var entry) || !entry.IsOpen)
            throw new InvalidOperationException($"Notes for '{documentId}' are not loaded; call LoadAsync first.");
        documentId = id;
        return entry;
    }

    /// <summary>Now, but later than <paramref name="previous"/> even if the clock was set back: the last edit has to win.</summary>
    private static DateTime After(DateTime previous)
    {
        var now = DateTime.UtcNow;
        return now > previous ? now : previous.AddTicks(1);
    }

    private static DateTime NoteTime(Highlight h) => h.NoteUtc ?? h.ModifiedUtc;

    private static DateTime ColorTime(Highlight h) => h.ColorUtc ?? h.ModifiedUtc;

    /// <summary>A private copy without NaN or infinite values, which JSON cannot hold: one would block every later save.</summary>
    private static RectF[] CopyRects(IReadOnlyList<RectF>? rects) =>
        [.. (rects ?? []).Where(r => float.IsFinite(r.X) && float.IsFinite(r.Y) && float.IsFinite(r.W) && float.IsFinite(r.H))];

    /// <summary>The same for a mark.</summary>
    private static MarkPosition Finite(MarkPosition p) => p with
    {
        X = float.IsFinite(p.X) ? p.X : 0,
        Y = float.IsFinite(p.Y) ? p.Y : 0,
        Zoom = double.IsFinite(p.Zoom) ? p.Zoom : 1,
    };

    // ───────────────────────── files ─────────────────────────

    /// <summary>
    /// Reads the file of <paramref name="id"/> and adds what is new in it to the entry, which may have been edited since it
    /// was last read. Returns whether that changed the highlights of an open document. Only with <paramref name="isOwn"/> is
    /// a damaged file moved out of the way.
    /// </summary>
    private bool ReadFile(string id, Entry entry, bool isOwn)
    {
        lock (_files)
        {
            string path = GetNotesFilePath(id);
            var written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default; // before reading, so that a change in between is noticed
            var status = ReadNotes(id, isOwn, out var stored);
            lock (_gate)
            {
                bool isOther = written != entry.FileUtc, isEdited = entry.ChangedUtc != entry.FileUtc;
                entry.File = status;
                if (status == JsonFileStatus.Unreadable) return false;
                entry.FileUtc = written;
                if (stored is null) return false;

                var (notes, before) = (entry.Notes, entry.Notes.Highlights);
                notes.Highlights = before.FindAll(h => !IsRemoved(stored, h));
                Merge(notes, stored.Highlights.FindAll(h => !IsRemoved(notes, h)));
                TakeMarksAndRemoved(notes, stored);
                foreach (var (other, at) in stored.Adopted) if (!notes.Adopted.ContainsKey(other)) DocumentNotes.Remember(notes.Adopted, other, at);
                foreach (var (other, at) in stored.Refused) if (!notes.Refused.ContainsKey(other)) DocumentNotes.Remember(notes.Refused, other, at);

                if (isOther) entry.LeftPaths.Clear(); // someone has worked with it under these paths since
                SetPaths(notes, [.. PathsOf(notes), .. PathsOf(stored).Where(p => !entry.LeftPaths.Contains(p))]);
                (notes.AsidePath, notes.AsideUtc) = notes.FilePath.Length > 0 ? (null, null) : (notes.AsidePath ?? stored.AsidePath, notes.AsideUtc ?? stored.AsideUtc);
                if (isOther)
                {
                    // With edits of our own it is a new state. Under the time of the file the other process would take it for the one it knows.
                    entry.ChangedUtc = isEdited ? After(entry.ChangedUtc > written ? entry.ChangedUtc : written) : written;
                    entry.Version++;
                    if (!isEdited) entry.SavedVersion = entry.Version;
                }
                return entry.IsOpen && !before.SequenceEqual(notes.Highlights, ReferenceEqualityComparer.Instance);
            }
        }
    }

    private JsonFileStatus ReadNotes(string id, bool isOwn, out DocumentNotes? notes)
    {
        string path = GetNotesFilePath(id);
        JsonFileStatus status;
        for (int attempt = 1; ; attempt++)
        {
            status = isOwn
                ? VersionedJsonFile.Load(path, WorkspaceJsonContext.Default.DocumentNotes, DocumentNotes.CurrentSchemaVersion, out notes)
                : VersionedJsonFile.Read(path, WorkspaceJsonContext.Default.DocumentNotes, DocumentNotes.CurrentSchemaVersion, out notes, out _);
            if (status != JsonFileStatus.Unreadable || attempt == 4) break;
            Thread.Sleep(25 * attempt); // typically antivirus or a sync client
        }
        if (status == JsonFileStatus.Corrupt && !File.Exists(path)) status = JsonFileStatus.Missing;
        if (notes is null) return status;

        SetPaths(notes, [.. (notes.OtherPaths ?? []).Prepend(notes.FilePath).Where(p => !string.IsNullOrWhiteSpace(p)).Select(WorkspacePaths.NormalizePath)]);
        // Ids must be unique, or merging would take two highlights for one; and the same whenever the file is read, or one for two.
        var highlights = (notes.Highlights ?? []).FindAll(h => h is not null);
        HashSet<string> ids = [], taken = [.. highlights.Select(h => h.Id ?? "")];
        notes.Highlights = highlights.ConvertAll(h => h with
        {
            Id = !string.IsNullOrEmpty(h.Id) && ids.Add(h.Id) ? h.Id : NewId(),
            Rects = h.Rects ?? [],
            Text = h.Text ?? "",
        });
        notes.Marks ??= [];
        notes.MarkTimes ??= [];
        notes.Removed = DocumentNotes.NewRevisions(notes.Removed, DocumentNotes.MaxRemoved);
        notes.Adopted = DocumentNotes.NewRevisions(notes.Adopted);
        notes.Refused = DocumentNotes.NewRevisions(notes.Refused);
        return status;

        string NewId()
        {
            string free;
            for (int i = 1; !taken.Add(free = $"{id}-{i}"); i++) { }
            return free;
        }
    }

    private void WriteDocument(string id, Entry entry)
    {
        bool merged = false;
        try
        {
            lock (_files)
                WithoutOtherProcesses(() =>
                {
                    // Always, because not every change shows in the time of the file.
                    merged = ReadFile(id, entry, isOwn: true);
                    if (entry.File == JsonFileStatus.Unreadable)
                        throw new IOException($"The notes of '{id}' cannot be read, so they are not overwritten.");
                    WriteFile(id, entry);
                });
        }
        finally
        {
            if (merged) Changed?.Invoke(this, new NotesChangedEventArgs(id, NotesChangeKind.HighlightsMerged));
        }
    }

    private void WriteFile(string id, Entry entry)
    {
        byte[] bytes;
        DateTime changed;
        int version;
        lock (_gate)
        {
            if (entry.Successor is { } next && next.Entry.SavedVersion < next.Version)
                throw new IOException($"The notes of '{id}' are put aside when those that replace them are saved.");
            var notes = entry.Notes;
            version = entry.Version;
            if (entry.IsEmpty)
            {
                // Nothing to say, so do not create a file for it, unless there is something to remember. That one is not to be found by path.
                if (notes.Refused.Count == 0 && entry.File != JsonFileStatus.Ok) { entry.SavedVersion = version; return; }
                notes = notes.Clone();
                if (notes.FilePath.Length > 0) PutAside(notes, notes.FilePath);
            }
            changed = entry.ChangedUtc == default ? DateTime.UtcNow : entry.ChangedUtc;
            bytes = VersionedJsonFile.Serialize(notes, WorkspaceJsonContext.Default.DocumentNotes);
        }
        string path = GetNotesFilePath(id);
        AtomicFile.WriteAllBytes(path, bytes);
        // The order of edits decides which revision is the latest, not the order in which files were flushed.
        try { File.SetLastWriteTimeUtc(path, changed); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        var written = File.GetLastWriteTimeUtc(path); // some file systems round it
        lock (_gate)
        {
            entry.File = JsonFileStatus.Ok;
            entry.FileUtc = written;
            entry.SavedVersion = version;
            if (entry.ChangedUtc == changed || entry.ChangedUtc == default) entry.ChangedUtc = written;
        }
    }

    /// <summary>
    /// Several pdf-x processes that show the same file save at the same moment when it is rebuilt. Unless they take turns,
    /// each finds no file yet and replaces what the other has just written. Throws if it is not this one's turn, so that the
    /// save is tried again later. Inside _files.
    /// </summary>
    private void WithoutOtherProcesses(Action write)
    {
        Mutex? turn = null;
        bool entered = false, isBlocked = false;
        try
        {
            turn = new Mutex(false, MutexName);
            long now = Environment.TickCount64;
            bool wait = now >= _waitAgainAt; // not again for every file, or closing the window would take too long
            entered = turn.WaitOne(wait ? 1000 : 0);
            if (!entered)
            {
                if (_blockedSince == 0) _blockedSince = now;
                if (wait) _waitAgainAt = now + 5000;
                isBlocked = !_isLastSave && now - _blockedSince < 10_000; // not for ever: the other one may hang
            }
        }
        catch (AbandonedMutexException) { entered = true; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            Debug.WriteLine($"pdf-x workspace: saving without the lock: {ex.Message}"); // e.g. the other one runs as administrator
        }
        if (entered) _blockedSince = _waitAgainAt = 0;
        try
        {
            if (isBlocked) throw new IOException("Another pdf-x is saving.");
            write();
        }
        finally
        {
            if (entered) turn!.ReleaseMutex();
            turn?.Dispose();
        }
    }

    /// <summary>Takes over what is new in marks.json. Inside _gate.</summary>
    private void ReadGlobalMarks()
    {
        var written = File.Exists(_marksPath) ? File.GetLastWriteTimeUtc(_marksPath) : default;
        if (_marksFile is not (null or JsonFileStatus.Unreadable) && written == _marksUtc) return;
        _marksUtc = written;
        _marksFile = VersionedJsonFile.Load(_marksPath, WorkspaceJsonContext.Default.GlobalMarksData, GlobalMarksData.CurrentSchemaVersion, out var stored);
        foreach (var (mark, value) in stored?.Marks ?? [])
            if (value is not null && !_unsavedMarks.Contains(mark)) _globalMarks.Marks[mark] = value;
    }

    private void WriteGlobalMarks()
    {
        lock (_files)
            WithoutOtherProcesses(() =>
            {
                byte[] bytes;
                char[] saving;
                lock (_gate)
                {
                    ReadGlobalMarks();
                    if (_marksFile == JsonFileStatus.Unreadable)
                        throw new IOException("The global marks cannot be read, so they are not overwritten.");
                    bytes = VersionedJsonFile.Serialize(_globalMarks, WorkspaceJsonContext.Default.GlobalMarksData);
                    saving = [.. _unsavedMarks];
                    _unsavedMarks.Clear();
                }
                try
                {
                    AtomicFile.WriteAllBytes(_marksPath, bytes);
                }
                catch
                {
                    lock (_gate) _unsavedMarks.UnionWith(saving);
                    throw;
                }
            });
    }

    private static void ValidateId(string documentId)
    {
        ArgumentException.ThrowIfNullOrEmpty(documentId);
        if (!IsValidId(documentId))
            throw new ArgumentException("Document ids may only contain ASCII letters, digits, '-', '_' and '.' (at most 128).", nameof(documentId));
    }

    private static bool IsValidId(string id) =>
        id.Length is > 0 and <= 128 && id is not ("." or "..") && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static bool SameId(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
