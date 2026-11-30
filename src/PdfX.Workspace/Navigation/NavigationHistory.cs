namespace PdfX.Workspace.Navigation;

/// <summary>
/// Browser-style back/forward history of reading anchors. Not thread-safe (use from the UI thread).
/// <para>Usage: before a jump call <see cref="Push"/> with the position being left. To go back call
/// <see cref="TryGoBack"/> with the current position (it becomes the forward entry) and navigate to the result.</para>
/// </summary>
/// <typeparam name="T">Anchor type; value types are stored without boxing.</typeparam>
public sealed class NavigationHistory<T>
{
    /// <summary>Default maximum number of back entries.</summary>
    public const int DefaultCapacity = 100;

    private readonly List<T> _back = [];
    private readonly List<T> _forward = [];

    /// <summary>Creates a history keeping at most <paramref name="capacity"/> back (and forward) entries.</summary>
    public NavigationHistory(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    /// <summary>Maximum entries per direction; the oldest are dropped.</summary>
    public int Capacity { get; }
    /// <summary>True when <see cref="TryGoBack"/> would succeed.</summary>
    public bool CanGoBack => _back.Count > 0;
    /// <summary>True when <see cref="TryGoForward"/> would succeed.</summary>
    public bool CanGoForward => _forward.Count > 0;
    /// <summary>Number of back entries.</summary>
    public int BackCount => _back.Count;
    /// <summary>Number of forward entries.</summary>
    public int ForwardCount => _forward.Count;

    /// <summary>Raised whenever <see cref="CanGoBack"/>/<see cref="CanGoForward"/> or the stacks change.</summary>
    public event EventHandler? Changed;

    /// <summary>Records <paramref name="current"/> (the position being left) and clears the forward stack.</summary>
    public void Push(T current)
    {
        _back.Add(current);
        if (_back.Count > Capacity) _back.RemoveAt(0);
        _forward.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pops the previous anchor into <paramref name="target"/>; <paramref name="current"/> goes on the forward stack.</summary>
    public bool TryGoBack(T current, out T target) => Move(_back, _forward, current, out target);

    /// <summary>Pops the next anchor into <paramref name="target"/>; <paramref name="current"/> goes on the back stack.</summary>
    public bool TryGoForward(T current, out T target) => Move(_forward, _back, current, out target);

    /// <summary>Removes all entries.</summary>
    public void Clear()
    {
        if (_back.Count == 0 && _forward.Count == 0) return;
        _back.Clear();
        _forward.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool Move(List<T> from, List<T> to, T current, out T target)
    {
        if (from.Count == 0)
        {
            target = default!;
            return false;
        }
        target = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(current);
        if (to.Count > Capacity) to.RemoveAt(0);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
