namespace PdfX.Core.Engine;

/// <summary>Small thread-safe LRU map. <paramref name="onEvict"/> runs outside the lock on the evicting thread.</summary>
internal sealed class LruCache<TKey, TValue>(int capacity, Action<TValue>? onEvict = null) where TKey : notnull
{
    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map = new();
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new();

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    public void Add(TKey key, TValue value)
    {
        TValue evicted = default!;
        bool hasEvicted = false;
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _order.Remove(existing);
                _map.Remove(key);
                (evicted, hasEvicted) = (existing.Value.Value, true);
            }
            else if (_map.Count >= capacity)
            {
                var last = _order.Last!;
                _order.RemoveLast();
                _map.Remove(last.Value.Key);
                (evicted, hasEvicted) = (last.Value.Value, true);
            }
            _map[key] = _order.AddFirst((key, value));
        }
        if (hasEvicted)
            onEvict?.Invoke(evicted);
    }

    /// <summary>What is in it now, most recent first. Does not count as using the entries.</summary>
    public List<(TKey Key, TValue Value)> Snapshot()
    {
        lock (_gate)
            return [.. _order];
    }

    /// <summary>Removes every entry, invoking the eviction callback for each.</summary>
    public void Clear()
    {
        List<TValue> values;
        lock (_gate)
        {
            values = [.. _order.Select(e => e.Value)];
            _order.Clear();
            _map.Clear();
        }
        if (onEvict is not null)
            foreach (var v in values)
                onEvict(v);
    }
}
