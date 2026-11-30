using PdfX.Core.Interop;

namespace PdfX.Core.Engine;

/// <summary>
/// The single process-wide PDFium owner. PDFium is not thread-safe, so every native call is
/// funnelled through one dedicated thread that drains a priority queue.
/// </summary>
internal static class PdfiumThread
{
    /// <summary>Open/close: ahead of everything, in FIFO order so a close never overtakes its load.</summary>
    public const int ControlPriority = -1;

    private static readonly object Gate = new(); // Monitor.Wait/Pulse need a plain object
    private static readonly PriorityQueue<WorkItem, (int Priority, long Order)> Queue = new();
    private static long _sequence;
    private static Thread? _thread;
    private static Exception? _initError;

    /// <summary>
    /// Queues <paramref name="item"/>. Lower priority values run first. With <paramref name="lifo"/>
    /// the newest item of a priority runs first (fast scrolling shows the latest viewport first);
    /// at equal priority LIFO items precede FIFO ones.
    /// </summary>
    public static void Post(WorkItem item, int priority, bool lifo)
    {
        lock (Gate)
        {
            if (_thread is null)
            {
                _thread = new Thread(Run)
                {
                    Name = "PdfX PDFium owner",
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal,
                };
                _thread.Start();
            }
            long seq = ++_sequence;
            Queue.Enqueue(item, (priority, lifo ? -seq : seq));
            Monitor.Pulse(Gate);
        }
    }

    private static unsafe void Run()
    {
        try
        {
            var config = new Pdfium.FPDF_LIBRARY_CONFIG { version = 2 };
            Pdfium.FPDF_InitLibraryWithConfig(&config);
        }
        catch (Exception ex)
        {
            // Typically a missing pdfium.dll: fault every request instead of dying.
            _initError = new PdfLoadException("The PDFium library could not be initialised.", ex);
        }

        while (true)
        {
            WorkItem item;
            lock (Gate)
            {
                while (!Queue.TryDequeue(out item!, out _))
                    Monitor.Wait(Gate);
            }

            if (item.IsAbandoned)
            {
                item.Abandon();
                continue;
            }
            if (_initError is not null)
            {
                item.Fail(_initError);
                continue;
            }
            try
            {
                item.Execute();
            }
            catch (Exception ex)
            {
                item.Fail(ex);
            }
        }
    }
}

internal abstract class WorkItem
{
    /// <summary>True when the item must be dropped without touching PDFium.</summary>
    public abstract bool IsAbandoned { get; }
    public abstract void Execute();
    public abstract void Abandon();
    public abstract void Fail(Exception error);
}

/// <summary>
/// A request with a result. Completes promptly when its token or the owning document's lifetime
/// token is cancelled, even while still queued; the stale queue entry is then skipped.
/// </summary>
internal sealed class PdfiumRequest<T> : WorkItem
{
    private readonly Func<T> _work;
    private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationToken _ct;
    private readonly CancellationToken _lifetime;
    private readonly bool _defaultOnCancel;
    private CancellationTokenRegistration _ctReg;
    private CancellationTokenRegistration _lifetimeReg;

    private PdfiumRequest(Func<T> work, CancellationToken ct, CancellationToken lifetime, bool defaultOnCancel)
    {
        _work = work;
        _ct = ct;
        _lifetime = lifetime;
        _defaultOnCancel = defaultOnCancel;
    }

    /// <param name="defaultOnCancel">Complete with <c>default</c> instead of cancelling the task.</param>
    public static Task<T> Run(Func<T> work, int priority, bool lifo, CancellationToken ct,
        CancellationToken lifetime, bool defaultOnCancel = false)
    {
        var request = new PdfiumRequest<T>(work, ct, lifetime, defaultOnCancel);
        if (request.IsAbandoned)
        {
            request.Abandon();
            return request._tcs.Task;
        }
        if (ct.CanBeCanceled)
            request._ctReg = ct.UnsafeRegister(static s => ((PdfiumRequest<T>)s!).Abandon(), request);
        if (lifetime.CanBeCanceled)
            request._lifetimeReg = lifetime.UnsafeRegister(static s => ((PdfiumRequest<T>)s!).Abandon(), request);
        PdfiumThread.Post(request, priority, lifo);
        return request._tcs.Task;
    }

    public override bool IsAbandoned =>
        _tcs.Task.IsCompleted || _ct.IsCancellationRequested || _lifetime.IsCancellationRequested;

    public override void Execute()
    {
        T result = _work();
        if (!_tcs.TrySetResult(result) && result is IDisposable disposable)
            disposable.Dispose(); // cancelled while running; nobody will receive it
        Unregister();
    }

    public override void Abandon()
    {
        if (_defaultOnCancel)
            _tcs.TrySetResult(default!);
        else
            _tcs.TrySetCanceled(_ct.IsCancellationRequested ? _ct : _lifetime);
        Unregister();
    }

    public override void Fail(Exception error)
    {
        _tcs.TrySetException(error);
        Unregister();
    }

    private void Unregister()
    {
        // Unregister (not Dispose): may run inside the registration's own callback.
        _ctReg.Unregister();
        _lifetimeReg.Unregister();
    }
}
