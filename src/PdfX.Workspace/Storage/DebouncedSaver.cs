using System.Diagnostics;

namespace PdfX.Workspace.Storage;

/// <summary>
/// Coalesces bursts of change notifications into a single background write.
/// <see cref="Schedule"/> restarts the quiet period; <see cref="FlushAsync"/> writes immediately.
/// The write callback runs on the thread pool and is never executed concurrently with itself.
/// </summary>
internal sealed class DebouncedSaver
{
    private readonly Action _write;
    private readonly TimeSpan _delay;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private long _generation;
    private bool _dirty;

    public DebouncedSaver(Action write, TimeSpan delay)
    {
        _write = write;
        _delay = delay;
    }

    /// <summary>Marks the data dirty and (re)starts the debounce timer.</summary>
    public void Schedule()
    {
        long gen;
        lock (_gate)
        {
            _dirty = true;
            gen = ++_generation;
        }
        _ = RunAfterDelayAsync(gen);
    }

    private async Task RunAfterDelayAsync(long gen)
    {
        await Task.Delay(_delay).ConfigureAwait(false);
        lock (_gate)
        {
            if (gen != _generation)
                return; // A newer Schedule() superseded this one.
        }
        await WriteIfDirtyAsync().ConfigureAwait(false);
    }

    /// <summary>Writes pending changes now (if any) and waits for completion.</summary>
    public Task FlushAsync() => WriteIfDirtyAsync();

    private async Task WriteIfDirtyAsync()
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (!_dirty)
                    return;
                _dirty = false;
            }
            await Task.Run(_write).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the data dirty so the next Schedule/Flush retries; never surface to callers.
            lock (_gate) _dirty = true;
            Debug.WriteLine($"pdf-x workspace: save failed: {ex.Message}");
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
