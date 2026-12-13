namespace Hisingen.App.Views.Controls;

/// <summary>
/// A tiny string-keyed least-recently-used cache with a hard capacity bound. Decoded car
/// artwork is several megabytes per surface, so every cache of it must evict by count: an
/// unbounded dictionary would retain one full decode per URI ever shown. Access is expected
/// on the UI thread (every caller draws), so no lock is taken; the bound, not the lock, is
/// the point. A hit refreshes recency, so the surfaces on screen now are the last evicted.
/// </summary>
internal sealed class BoundedLruCache<TValue>
    where TValue : class
{
    private readonly int capacity;
    private readonly Dictionary<string, TValue> values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedListNode<string>> nodes = new(StringComparer.Ordinal);
    private readonly LinkedList<string> recency = []; // First is the most recently used key.

    public BoundedLruCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.capacity = capacity;
    }

    public int Count => values.Count;

    /// <summary>The cached value for <paramref name="key"/>, or null; a hit refreshes recency.</summary>
    public TValue? Get(string key)
    {
        if (!values.TryGetValue(key, out var value))
        {
            return null;
        }

        Touch(key);
        return value;
    }

    /// <summary>
    /// The cached value, or <paramref name="factory"/>'s result cached under the key. Inserting
    /// past capacity evicts least-recently-used entries until the bound holds again.
    /// </summary>
    public TValue GetOrAdd(string key, Func<TValue> factory)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);
        if (Get(key) is { } cached)
        {
            return cached;
        }

        var created = factory();
        values[key] = created;
        nodes[key] = recency.AddFirst(key);
        while (values.Count > capacity && recency.Last is { } oldest)
        {
            recency.RemoveLast();
            values.Remove(oldest.Value);
            nodes.Remove(oldest.Value);
        }

        return created;
    }

    private void Touch(string key)
    {
        if (nodes.TryGetValue(key, out var node) && recency.First != node)
        {
            recency.Remove(node);
            recency.AddFirst(node);
        }
    }
}
