namespace PDFDesk.Core.Collections;

/// <summary>
/// Thread-safe bounded Least-Recently-Used (LRU) cache with an optional eviction callback
/// (for example, to dispose off-screen page bitmaps when memory budget is reached).
/// </summary>
public sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Action<TKey, TValue>? _onEvicted;
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map;
    private readonly LinkedList<(TKey Key, TValue Value)> _list = new();
    private readonly Lock _lock = new();

    public LruCache(int capacity, Action<TKey, TValue>? onEvicted = null)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be greater than zero.");
        }

        _capacity = capacity;
        _onEvicted = onEvicted;
        _map = new Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>(capacity);
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _map.Count;
            }
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _list.Remove(node);
                _list.AddFirst(node);
                value = node.Value.Value;
                return true;
            }

            value = default!;
            return false;
        }
    }

    public void Set(TKey key, TValue value)
    {
        (TKey Key, TValue Value)? evicted = null;

        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                var oldValue = existing.Value.Value;
                _list.Remove(existing);
                existing.Value = (key, value);
                _list.AddFirst(existing);

                if (!EqualityComparer<TValue>.Default.Equals(oldValue, value))
                {
                    evicted = (key, oldValue);
                }
            }
            else
            {
                if (_map.Count >= _capacity && _list.Last is { } lruNode)
                {
                    _list.RemoveLast();
                    _map.Remove(lruNode.Value.Key);
                    evicted = lruNode.Value;
                }

                var newNode = new LinkedListNode<(TKey, TValue)>((key, value));
                _list.AddFirst(newNode);
                _map[key] = newNode;
            }
        }

        if (evicted is { } e)
        {
            _onEvicted?.Invoke(e.Key, e.Value);
        }
    }

    public bool Remove(TKey key)
    {
        (TKey Key, TValue Value)? removed = null;

        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _list.Remove(node);
                _map.Remove(key);
                removed = node.Value;
            }
        }

        if (removed is { } r)
        {
            _onEvicted?.Invoke(r.Key, r.Value);
            return true;
        }

        return false;
    }

    public void Clear()
    {
        List<(TKey Key, TValue Value)> items;

        lock (_lock)
        {
            items = [.. _list];
            _list.Clear();
            _map.Clear();
        }

        if (_onEvicted is not null)
        {
            foreach (var (k, v) in items)
            {
                _onEvicted(k, v);
            }
        }
    }
}
