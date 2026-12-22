using PdfX.Workspace.Serialization;
using PdfX.Workspace.Storage;

namespace PdfX.Workspace.Settings;

/// <summary>Event data for <see cref="SettingsStore.Changed"/>.</summary>
public sealed class SettingsChangedEventArgs(AppSettings oldSettings, AppSettings newSettings) : EventArgs
{
    /// <summary>Snapshot before the update.</summary>
    public AppSettings OldSettings { get; } = oldSettings;
    /// <summary>Snapshot after the update (same instance as <see cref="SettingsStore.Current"/>).</summary>
    public AppSettings NewSettings { get; } = newSettings;
}

/// <summary>
/// Persists <see cref="AppSettings"/> to <c>&lt;root&gt;\settings.json</c>. Thread-safe.
/// Saves are debounced; call <see cref="FlushAsync"/> on shutdown.
/// </summary>
public sealed class SettingsStore
{
    private readonly object _gate = new();
    private readonly DebouncedSaver _saver;
    /// <summary>What the file was like when it was last read or written.</summary>
    private JsonFileStatus _file;
    private AppSettings _current;

    /// <summary>Opens (or creates) the settings file under <paramref name="rootDirectory"/>.</summary>
    /// <param name="rootDirectory">Data root, typically <see cref="WorkspacePaths.DefaultRoot"/>.</param>
    /// <param name="saveDelay">Debounce interval; defaults to 400 ms.</param>
    /// <param name="monitor">Told when saving does not work.</param>
    public SettingsStore(string rootDirectory, TimeSpan? saveDelay = null, SaveMonitor? monitor = null)
    {
        FilePath = Path.Combine(rootDirectory, "settings.json");
        _file = VersionedJsonFile.Load(FilePath, WorkspaceJsonContext.Default.AppSettings, AppSettings.CurrentSchemaVersion, out var stored);
        _current = stored ?? new AppSettings();
        _current.Normalize();
        _saver = new DebouncedSaver(Write, saveDelay ?? WorkspacePaths.DefaultSaveDelay, monitor);
    }

    /// <summary>Full path of the settings file.</summary>
    public string FilePath { get; }

    /// <summary>Current immutable-by-convention snapshot. Do not mutate; use <see cref="Update"/>.</summary>
    public AppSettings Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>Raised after every <see cref="Update"/>, on the calling thread.</summary>
    public event EventHandler<SettingsChangedEventArgs>? Changed;

    /// <summary>
    /// Applies <paramref name="mutate"/> to a copy of the current settings, clamps the result,
    /// publishes it as <see cref="Current"/>, raises <see cref="Changed"/> and schedules a save.
    /// </summary>
    public void Update(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        AppSettings old, next;
        lock (_gate)
        {
            old = _current;
            next = old.Clone();
            mutate(next);
            next.Normalize();
            _current = next;
        }
        _saver.Schedule();
        Changed?.Invoke(this, new SettingsChangedEventArgs(old, next));
    }

    /// <summary>Writes pending changes immediately, trying again for <paramref name="retryFor"/> if that fails.</summary>
    public Task FlushAsync(TimeSpan retryFor = default) => _saver.FlushAsync(retryFor);

    private void Write()
    {
        AppSettings snapshot;
        lock (_gate) snapshot = _current;
        VersionedJsonFile.Write(FilePath, VersionedJsonFile.Serialize(snapshot, WorkspaceJsonContext.Default.AppSettings), ref _file);
    }
}
