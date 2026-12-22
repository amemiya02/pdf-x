using System.Diagnostics;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Notes;

/// <summary>
/// Finds highlights of earlier revisions in the current one. Receives them in order, including those already
/// <see cref="Highlight.Detached"/> and possibly two versions of the same one, and returns the same highlights (same ids,
/// same order) with position, text and surroundings updated and Detached cleared, or with Detached set where the passage is
/// gone. A short passage whose surroundings are known but different now counts as gone. Called on a thread-pool thread, more
/// than once if the highlights are edited meanwhile. If it throws, the notes stay with the earlier revisions.
/// </summary>
public delegate Task<IReadOnlyList<Highlight>> HighlightRelocator(IReadOnlyList<Highlight> highlights);

// Loading, and carrying notes over from the previous revision of a document.
//
// The id is a hash of the content, so a rebuilt or edited file has a new one, and its notes are found by path instead.
// "Adopting" copies them to the new id. The file of the old one is not deleted but put aside after that: it loses its path,
// so that it is not looked at again, and is there if the original turns up under another name or the content comes back.
//
// Every notes file with the path is looked at, once for each state of it. What came of it is remembered in the notes, because
// edit times cannot tell: a highlight made in a half-finished build is more recent than all those still waiting. For the
// same reason removed highlights are remembered by id: one that is missing here may as well come from another window.
public sealed partial class NotesStore
{
    /// <summary>How often highlights are relocated again because they were edited meanwhile.</summary>
    private const int MaxRounds = 3;
    /// <summary>What a passage needs to prove by itself that this is the same document: this many characters…</summary>
    private const int DistinctiveLength = 40;
    /// <summary>…or this many together with those around it. Both as in the search for passages.</summary>
    private const int StrongContext = 12;
    /// <summary>This many distinctive passages are not in two documents by chance, no matter how many others are missing.</summary>
    private const int ManyPassages = 3;
    /// <summary>Up to so many missing passages are the work of an editor for each one that is still there.</summary>
    private const int MissingPerFound = 2;

    private sealed class PendingLoad(string documentId, bool canRelocate)
    {
        public readonly string DocumentId = documentId;
        public readonly bool CanRelocate = canRelocate;
        public Task<DocumentNotes> Task = null!;
    }

    /// <summary>Notes that may belong to the document being loaded, as they were at one moment.</summary>
    private sealed record Source(string Id, Entry Entry, int Version, bool IsSameRevision, List<Highlight> Wanted);

    /// <summary>The latest load of each path. The next one waits for it, so revisions are adopted in the order they appeared.</summary>
    private readonly Dictionary<string, PendingLoad> _loads = new(WorkspacePaths.PathComparer);
    /// <summary>Path → the id last loaded from it.</summary>
    private readonly Dictionary<string, string> _latest = new(WorkspacePaths.PathComparer);
    /// <summary>The files of the notes folder by id, except those that have an entry.</summary>
    private readonly Dictionary<string, NotesFileInfo> _index = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Held while the notes folder is listed, so that documents opened together do not all read the same files. Taken before _files.</summary>
    private readonly object _listing = new();

    /// <summary>
    /// Loads (or creates an empty) notes document and caches it. Returns a snapshot. Never throws for bad files, and
    /// creates a file for a document without notes only to remember which ones do not belong to it.
    /// <list type="bullet">
    /// <item>Notes of exactly this content are used as they are; a new path is remembered as <see cref="DocumentNotes.FilePath"/>.</item>
    /// <item>Those stored under <paramref name="legacyDocumentId"/>, the same revision under its former id, are copied. Their file
    /// stays as it is, for the release that wrote it.</item>
    /// <item>Notes of other revisions of <paramref name="filePath"/> are relocated and added, provided the highlights found again
    /// show that it is the same document. Otherwise they stay where they are and wait for a revision that has the text.
    /// Of two versions of one highlight the later edits count, and one that was removed does not come back.</item>
    /// </list>
    /// Without <paramref name="relocate"/> highlights of another revision are neither returned nor touched.
    /// <paramref name="replaces"/> is the id of the revision that the reader had open when the file changed: its notes need no
    /// proof, and come along even if every passage has been rewritten.
    /// </summary>
    public async Task<DocumentNotes> LoadAsync(string documentId, string filePath, string? legacyDocumentId = null,
        HighlightRelocator? relocate = null, string? replaces = null)
    {
        ValidateId(documentId);
        if (string.IsNullOrEmpty(legacyDocumentId) || SameId(legacyDocumentId, documentId)) legacyDocumentId = null;
        else ValidateId(legacyDocumentId);
        string path = WorkspacePaths.NormalizePath(filePath);

        PendingLoad? load;
        lock (_gate)
        {
            _loads.TryGetValue(path, out load);
            if (load is null || !SameId(load.DocumentId, documentId) || (relocate is not null && !load.CanRelocate))
            {
                Task? previous = load?.Task;
                var mine = load = new PendingLoad(documentId, relocate is not null);
                load.Task = Task.Run(async () =>
                {
                    try
                    {
                        if (previous is not null) await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                        return await LoadCoreAsync(documentId, path, legacyDocumentId, relocate, replaces).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            if (ReferenceEquals(_loads.GetValueOrDefault(path), mine)) _loads.Remove(path);
                        }
                    }
                });
                _loads[path] = load;
            }
        }
        return (await load.Task.ConfigureAwait(false)).Clone(); // shared with concurrent callers
    }

    private async Task<DocumentNotes> LoadCoreAsync(string id, string path, string? legacyId, HighlightRelocator? relocate, string? replaces)
    {
        RefreshIndex();
        var own = EntryOf(id);
        Refresh(id, own, isOwn: true);
        // A file of this id that is there but unusable must not be replaced by adopted notes.
        if (own.File is JsonFileStatus.Ok or JsonFileStatus.Missing)
        {
            await AdoptAsync(id, own, path, legacyId, relocate, replaces).ConfigureAwait(false);
            // A second process may have been faster in adopting the notes this one was looking for.
            Refresh(id, own, isOwn: true);
        }
        var notes = Open(id, own, path);
        MoveGlobalMarks(own.Notes, legacyId, path);
        return notes;
    }

    /// <summary>Makes the document available for editing under its current path.</summary>
    private DocumentNotes Open(string id, Entry own, string path)
    {
        DocumentNotes snapshot;
        bool save = false;
        lock (_gate)
        {
            own.IsOpen = true;
            own.Successor = null;
            _latest[path] = id;
            if (!WorkspacePaths.PathComparer.Equals(own.Notes.FilePath, path))
            {
                AddPaths(own, [path]);
                own.Version++;
                save = !own.IsEmpty; // merely opening a document never creates a notes file
            }

            // Notes that have nothing more for this document do not belong to the path any longer, but late edits still do.
            foreach (var (other, entry) in _docs)
                if (!SameId(other, id) && HasPath(entry.Notes, path) &&
                    ((entry.IsEmpty && entry.File == JsonFileStatus.Missing) || IsKnown(own.Notes.Adopted, other, entry.ChangedUtc)))
                    LeavePath(entry, path, []);
            snapshot = own.Notes.Clone();
        }
        if (save) own.Saver.Schedule();
        return snapshot;
    }

    // ───────────────────────── adopting ─────────────────────────

    /// <summary>Takes over what earlier revisions of the file have, and remembers which notes under its path are not for it.</summary>
    private async Task AdoptAsync(string id, Entry own, string path, string? legacyId, HighlightRelocator? relocate, string? replaces)
    {
        bool isShown;
        lock (_gate)
        {
            isShown = own.IsOpen; // by another tab, with a copy of the file
            if (replaces is not null && _docs.TryGetValue(replaces, out var shown)) shown.WasReplaced = true;
        }
        for (int round = 1; ; round++)
        {
            var sources = FindSources(id, own, path, legacyId);
            // One search for all of them, since each may mean reading the whole document.
            List<Highlight> wanted = [.. sources.Where(s => !s.IsSameRevision).SelectMany(s => s.Wanted)];
            IReadOnlyList<Highlight> found = [];
            try
            {
                if (wanted.Count > 0 && relocate is not null) found = await relocate(wanted).ConfigureAwait(false) ?? [];
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"pdf-x workspace: relocating highlights failed: {ex.Message}");
            }
            if (found.Count != wanted.Count) // they wait for the next load
                sources.RemoveAll(s => !s.IsSameRevision && s.Wanted.Count > 0);
            if (sources.Count == 0) return;

            // Looked up outside the lock: a path on a sleeping network share can take seconds.
            List<string> paths;
            lock (_gate) paths = [.. PathsOf(own.Notes), .. sources.SelectMany(s => PathsOf(s.Entry.Notes))];
            var gone = paths.Where(p => !File.Exists(p)).ToHashSet(WorkspacePaths.PathComparer);

            List<Source> adopted = [];
            bool isRefused = false;
            lock (_gate)
            {
                // Start over with the current state. The last round takes over what was edited since without a place for it.
                if (round < MaxRounds && sources.Exists(s => s.Entry.Version != s.Version)) continue;
                AddPaths(own, [path]);
                int at = 0;
                foreach (var source in sources)
                {
                    int count = source.IsSameRevision ? 0 : source.Wanted.Count;
                    switch (Adopt(id, own, path, source, found.Skip(at).Take(count), gone, replaces))
                    {
                        case Adoption.Moved: adopted.Add(source); break;
                        case Adoption.Refused: isRefused |= source.Wanted.Exists(h => !h.Detached); break;
                    }
                    at += count;
                }
                own.Version++;
                foreach (var source in adopted)
                {
                    source.Entry.Successor = (own, own.Version);
                    LeavePath(source.Entry, path, gone);
                }
            }

            own.Saver.Schedule();
            await own.Saver.FlushAsync().ConfigureAwait(false);
            foreach (var source in adopted)
            {
                source.Entry.Saver.Schedule();
                await source.Entry.Saver.FlushAsync().ConfigureAwait(false);
            }
            if (isShown) Changed?.Invoke(this, new NotesChangedEventArgs(id, NotesChangeKind.HighlightsMerged));
            if (isRefused) Changed?.Invoke(this, new NotesChangedEventArgs(id, NotesChangeKind.EarlierNotesRefused));
            return;
        }
    }

    /// <summary>
    /// The notes that may belong to the document, most recent first: those with its path or its former id that it has not
    /// looked at since they last changed.
    /// </summary>
    private List<Source> FindSources(string id, Entry own, string path, string? legacyId)
    {
        List<string> ids;
        lock (_gate)
            ids = [.. _index.Where(f => IsCandidate(f.Key, f.Value.Paths, f.Value.ChangedUtc)).Select(f => f.Key),
                   .. _docs.Where(d => d.Value.File is null || IsCandidate(d.Key, PathsOf(d.Value.Notes), d.Value.ChangedUtc)).Select(d => d.Key)];
        // One that another load is just reading may be for both, as with two copies of a file.
        foreach (string other in ids) Refresh(other, EntryOf(other), isOwn: false);
        lock (_gate)
            return [.. ids.Select(other => (Id: other, Entry: _docs[other]))
                .Where(s => !s.Entry.IsEmpty && s.Entry.File is JsonFileStatus.Ok or JsonFileStatus.Missing &&
                            IsCandidate(s.Id, PathsOf(s.Entry.Notes), s.Entry.ChangedUtc)) // the folder may have been listed before a change
                .OrderByDescending(s => s.Entry.ChangedUtc)
                .Select(s => new Source(s.Id, s.Entry, s.Entry.Version, SameId(s.Id, legacyId), Wanted(s.Entry.Notes, own.Notes)))];

        bool IsCandidate(string other, IEnumerable<string> paths, DateTime changed) =>
            !SameId(other, id) && (SameId(other, legacyId) || paths.Contains(path, WorkspacePaths.PathComparer)) &&
            !IsKnown(own.Notes.Adopted, other, changed) &&
            ((_docs.TryGetValue(other, out var entry) && entry.WasReplaced) || !IsKnown(own.Notes.Refused, other, changed));
    }

    /// <summary>Exactly that state: an older one can be new as well, if two processes have edited the same notes.</summary>
    private static bool IsKnown(Dictionary<string, DateTime> revisions, string id, DateTime changed) =>
        revisions.TryGetValue(id, out var at) && at == changed;

    private enum Adoption { Refused, Copied, Moved }

    /// <summary>Adds the notes of a revision if they belong to the document. Moved ones are to leave its path. Inside _gate.</summary>
    private Adoption Adopt(string id, Entry own, string path, Source source, IEnumerable<Highlight> found, HashSet<string> gone, string? replaces)
    {
        DocumentNotes notes = own.Notes, from = source.Entry.Notes;
        var wanted = Wanted(from, notes);
        var highlights = source.IsSameRevision ? wanted : Relocated(wanted, found);
        bool isRelated = source.IsSameRevision || SameId(source.Id, replaces) || source.Entry.WasReplaced ||
                         from.Adopted.ContainsKey(id) || notes.Adopted.ContainsKey(source.Id) ||
                         wanted.Exists(h => notes.Highlights.Exists(o => o.Id == h.Id));
        if (!isRelated && !IsSameDocument(wanted, highlights))
        {
            notes.Refused.Remove(source.Id); // the present state counts, even if it is older: a restored backup
            DocumentNotes.Remember(notes.Refused, source.Id, source.Entry.ChangedUtc);
            return Adoption.Refused;
        }

        if (!IsElsewhere(notes)) // back from a later revision: what was removed there is gone here too
            notes.Highlights.RemoveAll(h => IsRemoved(from, h));
        Merge(notes, highlights);
        TakeMarksAndRemoved(notes, from);
        foreach (var (earlier, at) in from.Adopted)
            if (!SameId(earlier, id)) DocumentNotes.Remember(notes.Adopted, earlier, at);
        notes.Adopted.Remove(source.Id);
        DocumentNotes.Remember(notes.Adopted, source.Id, source.Entry.ChangedUtc);

        // Still the content of another file, a copy for example? Then that one keeps the old notes.
        if (!IsElsewhere(from)) AddPaths(own, [.. PathsOf(notes), .. PathsOf(from)]);
        own.IsOpen = true;
        own.Touch();
        _latest[path] = id;
        return source.IsSameRevision ? Adoption.Copied : Adoption.Moved;

        bool IsElsewhere(DocumentNotes notes) => PathsOf(notes).Any(p => !WorkspacePaths.PathComparer.Equals(p, path) && !gone.Contains(p));
    }

    /// <summary>The highlights that <paramref name="own"/> is to take over: all but those that were removed from it.</summary>
    private static List<Highlight> Wanted(DocumentNotes from, DocumentNotes own) => from.Highlights.FindAll(h => !IsRemoved(own, h));

    /// <summary>Whether <paramref name="h"/> was removed from <paramref name="notes"/> after its last edit.</summary>
    private static bool IsRemoved(DocumentNotes notes, Highlight h) => notes.Removed.TryGetValue(h.Id, out var at) && h.ModifiedUtc <= at;

    /// <summary>
    /// Whether the passages found again show that this is another revision of the same document. Not too many may be missing for
    /// those found, and one of them has to be long, or between the same words as before. Doubt speaks for taking the notes over:
    /// the original keeps its own, while a reader who misses notes cannot know where they are. A short one without known surroundings, as the first releases stored them, may be anywhere: such passages count only together, and only if none is
    /// missing. One that was edited may be a sentence of a form: it counts only if the words on both sides are the same.
    /// Highlights that had lost their text before say nothing, and must not disappear with the next change.
    /// </summary>
    private static bool IsSameDocument(List<Highlight> before, List<Highlight> now)
    {
        int found = 0, missing = 0, distinctive = 0, strong = 0, characters = 0;
        for (int i = 0; i < now.Count; i++)
        {
            if (now[i].Detached)
            {
                if (!before[i].Detached) missing++;
                continue;
            }
            found++;
            string text = Letters(before[i].Text), left = Letters(before[i].Before), right = Letters(before[i].After);
            if (text != Letters(now[i].Text))
            {
                if (SharedEnd(left, Letters(now[i].Before)) >= StrongContext && Letters(now[i].After).AsSpan().CommonPrefixLength(right) >= StrongContext) strong++;
                continue;
            }
            characters += text.Length;
            if (text.Length >= DistinctiveLength) distinctive++;
            if (text.Length >= DistinctiveLength || (left.Length + right.Length > 0 && text.Length + left.Length + right.Length >= StrongContext)) strong++;
        }
        return found + missing == 0 || distinctive >= ManyPassages ||
               (found * MissingPerFound >= missing && (strong > 0 || (missing == 0 && characters >= StrongContext)));

        static string Letters(string? text) => string.Concat((text ?? "").Where(char.IsLetterOrDigit)); // the rest moves when lines break elsewhere

        static int SharedEnd(string a, string b)
        {
            int n = 0;
            while (n < a.Length && n < b.Length && a[^(n + 1)] == b[^(n + 1)]) n++;
            return n;
        }
    }

    /// <summary>The current highlights with the positions found for them. What was not found, or not even looked for, is detached.</summary>
    private static List<Highlight> Relocated(List<Highlight> current, IEnumerable<Highlight> found)
    {
        var byId = new Dictionary<string, Highlight>();
        foreach (var h in found)
            if (h is { Id: not null }) byId.TryAdd(h.Id, h);
        return current.ConvertAll(h => byId.TryGetValue(h.Id, out var at) && !at.Detached ? MoveTo(h, at) : h with { Detached = true });
    }

    private static Highlight MoveTo(Highlight h, Highlight at) => h with
    {
        PageIndex = at.PageIndex,
        CharIndex = at.CharIndex,
        Length = at.Length,
        Rects = CopyRects(at.Rects),
        Text = string.IsNullOrEmpty(at.Text) ? h.Text : at.Text,
        Before = at.Before ?? h.Before,
        After = at.After ?? h.After,
        Detached = at.Detached,
    };

    /// <summary>
    /// Adds highlights to <paramref name="notes"/>, in the order in which they were made. Of one that is in both, only what was
    /// edited later in the other is taken over.
    /// </summary>
    private static void Merge(DocumentNotes notes, List<Highlight> others)
    {
        var added = others.ToDictionary(h => h.Id);
        var merged = notes.Highlights.ConvertAll(h => added.Remove(h.Id, out var other) ? Merge(h, other) : h);
        notes.Highlights = added.Count == 0 ? merged : [.. merged.Concat(others.Where(h => added.ContainsKey(h.Id))).OrderBy(h => h.CreatedUtc)];
    }

    private static Highlight Merge(Highlight mine, Highlight other)
    {
        // A place that is known already stays: it is that of the notes' own content.
        if (mine.Detached && !other.Detached) mine = MoveTo(mine, other);
        else if (mine.Before is null && other.Before is not null) mine = mine with { Before = other.Before, After = other.After };
        if (NoteTime(other) > NoteTime(mine))
            mine = mine with { Note = other.Note, NoteUtc = NoteTime(other), ColorUtc = ColorTime(mine), ModifiedUtc = Later(mine, other) };
        if (ColorTime(other) > ColorTime(mine))
            mine = mine with { Color = other.Color, ColorUtc = ColorTime(other), NoteUtc = NoteTime(mine), ModifiedUtc = Later(mine, other) };
        return mine;

        static DateTime Later(Highlight a, Highlight b) => a.ModifiedUtc > b.ModifiedUtc ? a.ModifiedUtc : b.ModifiedUtc;
    }

    /// <summary>
    /// Takes over the marks set later than its own. What was removed from the other notes must not come back here from a third
    /// file, unless it is still here.
    /// </summary>
    private static void TakeMarksAndRemoved(DocumentNotes notes, DocumentNotes from)
    {
        foreach (var (mark, position) in from.Marks)
        {
            var at = from.MarkTimes.GetValueOrDefault(mark);
            if (notes.Marks.ContainsKey(mark) && at <= notes.MarkTimes.GetValueOrDefault(mark)) continue;
            notes.Marks[mark] = position;
            if (at != default) notes.MarkTimes[mark] = at;
        }
        foreach (var (id, at) in from.Removed)
            if (!notes.Highlights.Exists(h => h.Id == id)) DocumentNotes.Remember(notes.Removed, id, at, DocumentNotes.MaxRemoved);
    }

    // ───────────────────────── bookkeeping ─────────────────────────

    private Entry EntryOf(string id)
    {
        lock (_gate)
        {
            if (_docs.TryGetValue(id, out var entry)) return entry;
            entry = new Entry(new DocumentNotes { DocumentId = id });
            entry.Saver = new DebouncedSaver(() => WriteDocument(id, entry), _saveDelay, _monitor);
            _index.Remove(id);
            return _docs[id] = entry;
        }
    }

    /// <summary>
    /// The id that holds the notes of <paramref name="id"/> now. They may have been taken over by a later revision, or, where a
    /// copy elsewhere kept them, only those of the file at <paramref name="path"/> have moved on. Inside _gate.
    /// </summary>
    private string Resolve(string id, string? path = null)
    {
        while (_docs.TryGetValue(id, out var entry) && (path ?? entry.Notes.AsidePath) is { } at && !HasPath(entry.Notes, at) &&
               _latest.TryGetValue(at, out string? latest) && !SameId(latest, id))
            id = latest;
        return id;
    }

    /// <summary>Lets the global marks of a document that was moved lead to where it is now. Called outside _gate.</summary>
    private void MoveGlobalMarks(DocumentNotes notes, string? legacyId, string path)
    {
        List<GlobalMark> moved;
        lock (_gate)
        {
            ReadGlobalMarks();
            moved = [.. _globalMarks.Marks.Values.Where(m => !WorkspacePaths.PathComparer.Equals(m.FilePath, path) && m.DocumentId is { } marked &&
                (SameId(marked, notes.DocumentId) || SameId(marked, legacyId) || notes.Adopted.ContainsKey(marked)))];
        }
        moved.RemoveAll(m => File.Exists(m.FilePath));
        if (moved.Count == 0) return;
        lock (_gate)
        {
            foreach (var (mark, value) in _globalMarks.Marks.Where(m => moved.Contains(m.Value)).ToList())
            {
                _globalMarks.Marks[mark] = value with { FilePath = path, DocumentId = notes.DocumentId };
                _unsavedMarks.Add(mark);
            }
        }
        _marksSaver.Schedule();
    }

    private static IEnumerable<string> PathsOf(DocumentNotes notes) => notes.OtherPaths.Prepend(notes.FilePath).Where(p => p.Length > 0);

    private static bool HasPath(DocumentNotes notes, string path) => PathsOf(notes).Contains(path, WorkspacePaths.PathComparer);

    private static void SetPaths(DocumentNotes notes, IEnumerable<string> paths)
    {
        var all = paths.Distinct(WorkspacePaths.PathComparer).Take(1 + DocumentNotes.MaxOtherPaths).ToList();
        notes.FilePath = all.FirstOrDefault() ?? "";
        notes.OtherPaths = [.. all.Skip(1)];
    }

    private static void AddPaths(Entry entry, IEnumerable<string> paths)
    {
        SetPaths(entry.Notes, [.. paths, .. PathsOf(entry.Notes)]);
        entry.LeftPaths.ExceptWith(PathsOf(entry.Notes));
        (entry.Notes.AsidePath, entry.Notes.AsideUtc) = (null, null);
    }

    /// <summary>
    /// Removes a path that has other content now. Without a copy at another one the notes are put aside. Not an edit: the time
    /// stays, or it would look as if there were something new in them.
    /// </summary>
    private static void LeavePath(Entry entry, string path, HashSet<string> gone)
    {
        List<string> others = [.. PathsOf(entry.Notes).Where(p => !WorkspacePaths.PathComparer.Equals(p, path)).OrderBy(gone.Contains)];
        if (others.TrueForAll(gone.Contains))
        {
            entry.LeftPaths.UnionWith(PathsOf(entry.Notes));
            PutAside(entry.Notes, path);
        }
        else
        {
            entry.LeftPaths.Add(path);
            SetPaths(entry.Notes, others);
        }
        entry.Version++;
    }

    private static void PutAside(DocumentNotes notes, string path)
    {
        SetPaths(notes, []);
        (notes.AsidePath, notes.AsideUtc) = (path, DateTime.UtcNow);
    }

    // ───────────────────────── the notes folder ─────────────────────────

    /// <summary>Reads the file into the entry if that was not possible before, or if another process has saved it since.</summary>
    private void Refresh(string id, Entry entry, bool isOwn)
    {
        string path = GetNotesFilePath(id);
        bool isCurrent = entry.File is JsonFileStatus.Missing or JsonFileStatus.Ok && (!File.Exists(path) || File.GetLastWriteTimeUtc(path) == entry.FileUtc);
        if (!isCurrent && ReadFile(id, entry, isOwn))
            Changed?.Invoke(this, new NotesChangedEventArgs(id, NotesChangeKind.HighlightsMerged));
    }

    /// <summary>Lists the notes folder, which other processes write to as well, and reads what is new or has changed in it.</summary>
    private void RefreshIndex()
    {
        lock (_listing)
        {
            var written = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (Directory.Exists(_notesDir))
                    foreach (var file in new DirectoryInfo(_notesDir).EnumerateFiles("*.json"))
                        written[Path.GetFileNameWithoutExtension(file.Name)] = file.LastWriteTimeUtc;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"pdf-x workspace: cannot list {_notesDir}: {ex.Message}");
                return;
            }
            List<string> read = [];
            List<(string, Entry)> loaded = [];
            lock (_gate)
            {
                foreach (string id in _index.Keys.Where(id => !written.ContainsKey(id)).ToList()) _index.Remove(id);
                foreach (var (id, at) in written)
                {
                    if (_docs.TryGetValue(id, out var entry))
                    {
                        if (entry.File == JsonFileStatus.Unreadable || (entry.File is not null && entry.FileUtc != at)) loaded.Add((id, entry));
                    }
                    else if (IsValidId(id) && _index.GetValueOrDefault(id)?.ChangedUtc != at) read.Add(id);
                }
            }
            Parallel.ForEach(read, new ParallelOptions { MaxDegreeOfParallelism = 4 }, AddToIndex);
            foreach (var (id, entry) in loaded) Refresh(id, entry, isOwn: false);
        }
    }

    private void AddToIndex(string id)
    {
        string path = GetNotesFilePath(id);
        try
        {
            var info = NotesFileInfo.Read(path) ?? new NotesFileInfo([], File.GetLastWriteTimeUtc(path)); // not notes: of no use
            lock (_gate)
                if (!_docs.ContainsKey(id)) _index[id] = info;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"pdf-x workspace: cannot read {path}: {ex.Message}"); // the next load tries again
        }
    }
}
