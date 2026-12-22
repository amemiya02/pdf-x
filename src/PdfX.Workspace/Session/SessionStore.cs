using PdfX.Workspace.Serialization;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Session;

/// <summary>
/// Persists <see cref="SessionState"/> to <c>&lt;root&gt;\session.json</c>. Thread-safe.
/// <see cref="Save"/> snapshots the state immediately and writes it after a debounce; call <see cref="FlushAsync"/> on shutdown.
/// </summary>
public sealed class SessionStore
{
    private readonly object _gate = new();
    private readonly DebouncedSaver _saver;
    /// <summary>What the file was like when it was last read or written.</summary>
    private JsonFileStatus _file;
    private byte[]? _pending;

    /// <summary>Creates a store for <c>&lt;rootDirectory&gt;\session.json</c>.</summary>
    public SessionStore(string rootDirectory, TimeSpan? saveDelay = null, SaveMonitor? monitor = null)
    {
        FilePath = Path.Combine(rootDirectory, "session.json");
        _saver = new DebouncedSaver(Write, saveDelay ?? WorkspacePaths.DefaultSaveDelay, monitor);
    }

    /// <summary>Full path of the session file.</summary>
    public string FilePath { get; }

    /// <summary>Reads the last saved session. Returns an empty session if missing, corrupt or from a newer version. Never throws.</summary>
    public SessionState Load()
    {
        _file = VersionedJsonFile.Load(FilePath, WorkspaceJsonContext.Default.SessionState, SessionState.CurrentSchemaVersion, out var stored);
        var state = stored ?? new SessionState();
        state.Normalize();
        return state;
    }

    /// <summary>Snapshots <paramref name="state"/> (the caller may keep mutating it) and schedules a debounced write.</summary>
    public void Save(SessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var copy = state.Clone();
        copy.Normalize();
        var bytes = VersionedJsonFile.Serialize(copy, WorkspaceJsonContext.Default.SessionState);
        lock (_gate) _pending = bytes;
        _saver.Schedule();
    }

    /// <summary>Writes a pending save immediately, trying again for <paramref name="retryFor"/> if that fails.</summary>
    public Task FlushAsync(TimeSpan retryFor = default) => _saver.FlushAsync(retryFor);

    private void Write()
    {
        byte[]? bytes;
        lock (_gate) bytes = _pending;
        if (bytes is not null)
            VersionedJsonFile.Write(FilePath, bytes, ref _file);
    }
}
