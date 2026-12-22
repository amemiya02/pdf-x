using PdfX.Workspace.Serialization;
using PdfX.Workspace.Session;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Recent;

/// <summary>An entry of the recent-files list (immutable).</summary>
public sealed record RecentFile
{
    /// <summary>Absolute document path.</summary>
    public required string FilePath { get; init; }
    /// <summary>Document title from metadata, if any.</summary>
    public string? Title { get; init; }
    /// <summary>Number of pages when last opened.</summary>
    public int PageCount { get; init; }
    /// <summary>0-based page index when last closed.</summary>
    public int LastPageIndex { get; init; }
    /// <summary>Last time the file was opened (UTC).</summary>
    public DateTime LastOpenedUtc { get; init; }
}

/// <summary>Last reading position of a document (immutable).</summary>
public sealed record ReadingPosition
{
    /// <summary>0-based page index.</summary>
    public int PageIndex { get; init; }
    /// <summary>Horizontal anchor in page points.</summary>
    public float X { get; init; }
    /// <summary>Vertical anchor in page points.</summary>
    public float Y { get; init; }
    /// <summary>Zoom factor (1 = 100 %).</summary>
    public double Zoom { get; init; } = 1;
    /// <summary>Zoom mode.</summary>
    public ZoomMode ZoomMode { get; init; } = ZoomMode.FitWidth;
    /// <summary>Clockwise quarter turns applied by the reader, 0-3.</summary>
    public int Rotation { get; init; }
    /// <summary>When the position was recorded (UTC); used to evict old entries.</summary>
    public DateTime UpdatedUtc { get; init; }
}

/// <summary>Persisted form of <see cref="RecentFilesStore"/>.</summary>
public sealed class RecentFilesData : IVersionedDocument
{
    /// <summary>Current file format version.</summary>
    public const int CurrentSchemaVersion = 1;
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>Most recent first.</summary>
    public List<RecentFile> Items { get; set; } = [];
    /// <summary>Last reading position per absolute path.</summary>
    public Dictionary<string, ReadingPosition> Positions { get; set; } = [];
}

/// <summary>
/// Most-recently-used documents (max <see cref="MaxItems"/>) plus the last reading position of every document
/// (max <see cref="MaxPositions"/>), persisted to <c>&lt;root&gt;\recent.json</c>. Thread-safe.
/// The constructor never touches the documents themselves; call <see cref="PruneMissingAsync"/> once the UI is up.
/// </summary>
public sealed class RecentFilesStore
{
    /// <summary>Maximum number of recent entries.</summary>
    public const int MaxItems = 30;
    /// <summary>Maximum number of remembered reading positions.</summary>
    public const int MaxPositions = 1000;

    private readonly object _gate = new();
    private readonly DebouncedSaver _saver;
    /// <summary>What the file was like when it was last read or written.</summary>
    private JsonFileStatus _file;
    private List<RecentFile> _items;
    private readonly Dictionary<string, ReadingPosition> _positions;
    private IReadOnlyList<RecentFile> _snapshot;

    /// <summary>Loads <c>&lt;rootDirectory&gt;\recent.json</c> (local file only).</summary>
    public RecentFilesStore(string rootDirectory, TimeSpan? saveDelay = null, SaveMonitor? monitor = null)
    {
        FilePath = Path.Combine(rootDirectory, "recent.json");
        _file = VersionedJsonFile.Load(FilePath, WorkspaceJsonContext.Default.RecentFilesData, RecentFilesData.CurrentSchemaVersion, out var stored);
        var data = stored ?? new RecentFilesData();
        _items = (data.Items ?? [])
            .Where(i => i is not null && !string.IsNullOrWhiteSpace(i.FilePath))
            .DistinctBy(i => i.FilePath, WorkspacePaths.PathComparer)
            .OrderByDescending(i => i.LastOpenedUtc)
            .Take(MaxItems)
            .ToList();
        _positions = new Dictionary<string, ReadingPosition>(WorkspacePaths.PathComparer);
        foreach (var (k, v) in data.Positions ?? [])
            if (!string.IsNullOrWhiteSpace(k) && v is not null)
                _positions[k] = v with { Rotation = v.Rotation & 3 };
        _snapshot = _items.ToArray();
        _saver = new DebouncedSaver(Write, saveDelay ?? WorkspacePaths.DefaultSaveDelay, monitor);
    }

    /// <summary>Full path of the backing file.</summary>
    public string FilePath { get; }

    /// <summary>Snapshot of the list, most recent first.</summary>
    public IReadOnlyList<RecentFile> Items
    {
        get { lock (_gate) return _snapshot; }
    }

    /// <summary>Raised after the list changes (not for position-only updates), on the calling thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Moves (or inserts) <paramref name="filePath"/> to the top of the list, stamped with the current time.</summary>
    public RecentFile Touch(string filePath, string? title = null, int pageCount = 0, int lastPageIndex = 0)
    {
        string path = WorkspacePaths.NormalizePath(filePath);
        var entry = new RecentFile
        {
            FilePath = path,
            Title = string.IsNullOrWhiteSpace(title) ? null : title,
            PageCount = Math.Max(0, pageCount),
            LastPageIndex = Math.Max(0, lastPageIndex),
            LastOpenedUtc = DateTime.UtcNow,
        };
        lock (_gate)
        {
            int idx = IndexOf(path);
            if (idx >= 0)
            {
                var old = _items[idx];
                _items.RemoveAt(idx);
                // Keep previously known metadata when the caller did not supply it.
                entry = entry with
                {
                    Title = entry.Title ?? old.Title,
                    PageCount = pageCount > 0 ? entry.PageCount : old.PageCount,
                };
            }
            _items.Insert(0, entry);
            if (_items.Count > MaxItems)
                _items.RemoveRange(MaxItems, _items.Count - MaxItems);
            _snapshot = _items.ToArray();
        }
        Commit(listChanged: true);
        return entry;
    }

    /// <summary>Removes an entry (its reading position is kept). Returns false if not present.</summary>
    public bool Remove(string filePath)
    {
        string path = WorkspacePaths.NormalizePath(filePath);
        lock (_gate)
        {
            int idx = IndexOf(path);
            if (idx < 0) return false;
            _items.RemoveAt(idx);
            _snapshot = _items.ToArray();
        }
        Commit(listChanged: true);
        return true;
    }

    /// <summary>Clears the list and all remembered positions.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            _positions.Clear();
            _snapshot = [];
        }
        Commit(listChanged: true);
    }

    /// <summary>
    /// Checks every entry on a background thread and removes those whose file no longer exists.
    /// Returns the number of removed entries.
    /// </summary>
    public async Task<int> PruneMissingAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<RecentFile> snapshot = Items;
        var missing = await Task.Run(() =>
        {
            var result = new List<string>();
            foreach (var item in snapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(item.FilePath))
                    result.Add(item.FilePath);
            }
            return result;
        }, cancellationToken).ConfigureAwait(false);

        if (missing.Count == 0) return 0;
        int removed;
        lock (_gate)
        {
            var set = new HashSet<string>(missing, WorkspacePaths.PathComparer);
            removed = _items.RemoveAll(i => set.Contains(i.FilePath));
            _snapshot = _items.ToArray();
        }
        if (removed > 0) Commit(listChanged: true);
        return removed;
    }

    /// <summary>Remembers where the user stopped reading <paramref name="filePath"/>.</summary>
    public void SetPosition(string filePath, ReadingPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        string path = WorkspacePaths.NormalizePath(filePath);
        lock (_gate)
        {
            _positions[path] = position with { UpdatedUtc = DateTime.UtcNow };
            if (_positions.Count > MaxPositions)
            {
                foreach (var old in _positions.OrderBy(p => p.Value.UpdatedUtc).Take(_positions.Count - MaxPositions).ToList())
                    _positions.Remove(old.Key);
            }
            int idx = IndexOf(path);
            if (idx >= 0 && _items[idx].LastPageIndex != position.PageIndex)
            {
                _items[idx] = _items[idx] with { LastPageIndex = position.PageIndex };
                _snapshot = _items.ToArray();
            }
        }
        Commit(listChanged: false);
    }

    /// <summary>Gets the remembered reading position of <paramref name="filePath"/>.</summary>
    public bool TryGetPosition(string filePath, out ReadingPosition position)
    {
        string path = WorkspacePaths.NormalizePath(filePath);
        lock (_gate)
            return _positions.TryGetValue(path, out position!);
    }

    /// <summary>Writes pending changes immediately, trying again for <paramref name="retryFor"/> if that fails.</summary>
    public Task FlushAsync(TimeSpan retryFor = default) => _saver.FlushAsync(retryFor);

    private int IndexOf(string path) =>
        _items.FindIndex(i => WorkspacePaths.PathComparer.Equals(i.FilePath, path));

    private void Commit(bool listChanged)
    {
        _saver.Schedule();
        if (listChanged) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Write()
    {
        byte[] bytes;
        lock (_gate)
        {
            var data = new RecentFilesData
            {
                Items = [.. _items],
                Positions = new Dictionary<string, ReadingPosition>(_positions),
            };
            bytes = VersionedJsonFile.Serialize(data, WorkspaceJsonContext.Default.RecentFilesData);
        }
        VersionedJsonFile.Write(FilePath, bytes, ref _file);
    }
}
