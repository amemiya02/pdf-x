using System.Diagnostics;

namespace PdfX.Workspace.Storage;

/// <summary>
/// Coalesces bursts of change notifications into a single background write.
/// <see cref="Schedule"/> restarts the quiet period; <see cref="FlushAsync"/> writes immediately.
/// A write that fails is tried again, less and less often, until it works.
/// The write callback runs on the thread pool and is never executed concurrently with itself.
/// </summary>
internal sealed class DebouncedSaver(Action write, TimeSpan delay, SaveMonitor? monitor = null)
{
    private static readonly TimeSpan FirstPause = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(30);
    /// <summary>An antivirus or a sync client locks a file for a moment all the time; that is not worth a word.</summary>
    private const int FailuresToReport = 3;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private long _generation;
    private int _failures;
    private bool _dirty;

    /// <summary>Marks the data dirty and (re)starts the debounce timer.</summary>
    public void Schedule()
    {
        lock (_gate) _dirty = true;
        _ = WriteAfterAsync(delay);
    }

    private async Task WriteAfterAsync(TimeSpan pause)
    {
        long gen;
        lock (_gate) gen = ++_generation;
        await Task.Delay(pause).ConfigureAwait(false);
        lock (_gate)
        {
            if (gen != _generation)
                return; // A newer Schedule() or retry superseded this one.
        }
        await WriteIfDirtyAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Writes pending changes now (if any) and waits for completion, trying again for <paramref name="retryFor"/>.
    /// False if they could not be written.
    /// </summary>
    public async Task<bool> FlushAsync(TimeSpan retryFor = default)
    {
        long until = Environment.TickCount64 + (long)retryFor.TotalMilliseconds;
        while (!await WriteIfDirtyAsync().ConfigureAwait(false))
        {
            if (Environment.TickCount64 >= until) return false;
            await Task.Delay(50).ConfigureAwait(false);
        }
        return true;
    }

    private async Task<bool> WriteIfDirtyAsync()
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (!_dirty)
                    return true;
                _dirty = false;
            }
            await Task.Run(write).ConfigureAwait(false);
            lock (_gate) _failures = 0;
            monitor?.Report(this, failing: false);
            return true;
        }
        catch (Exception ex) // whatever it is: the data stays dirty, other files are not held up, and callers never see it
        {
            Debug.WriteLine($"pdf-x workspace: save failed: {ex.Message}");
            int failures;
            lock (_gate)
            {
                _dirty = true;
                failures = ++_failures;
            }
            _ = WriteAfterAsync(TimeSpan.FromTicks(Math.Min(LongestPause.Ticks, FirstPause.Ticks << Math.Min(failures - 1, 10))));
            if (failures >= FailuresToReport) monitor?.Report(this, failing: true);
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
