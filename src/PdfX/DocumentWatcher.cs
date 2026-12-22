namespace PdfX;

/// <summary>
/// Notices when an open file is rewritten: by a LaTeX build, an export, a sync client. One save is
/// many file events, so <see cref="Settled"/> is raised once, after they have stopped.
/// </summary>
internal sealed partial class DocumentWatcher : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    private readonly FileSystemWatcher? _watcher;
    private readonly Timer _timer;
    private volatile bool _disposed;

    public DocumentWatcher(string filePath)
    {
        _timer = new Timer(_ => { if (!_disposed) Settled?.Invoke(); });
        try
        {
            // Filtering by name also reports a file moved over this one, which is how most programs save.
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(filePath)!, Path.GetFileName(filePath))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            _watcher.Changed += (_, _) => Poke();
            _watcher.Created += (_, _) => Poke();
            _watcher.Renamed += (_, _) => Poke();
            _watcher.Error += (_, _) => Poke();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception)
        {
            // Some network folders cannot be watched. The window also looks when it is activated.
        }
    }

    /// <summary>Raised on a pool thread.</summary>
    public event Action? Settled;

    private void Poke()
    {
        try { if (!_disposed) _timer.Change(Quiet, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { /* closed while an event was on its way */ }
    }

    /// <summary>
    /// Whether the file has its end marker yet. A PDF that is still being written can often be opened,
    /// with the pages that are already there; showing that would lose the reader's place. Looks
    /// without locking, because a lock here could make the program that is writing fail.
    /// </summary>
    public static bool IsComplete(string filePath)
    {
        try
        {
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> tail = stackalloc byte[(int)Math.Min(1024, file.Length)];
            file.Seek(-tail.Length, SeekOrigin.End);
            file.ReadExactly(tail);
            return tail.IndexOf("%%EOF"u8) >= 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _watcher?.Dispose();
        _timer.Dispose();
    }
}
