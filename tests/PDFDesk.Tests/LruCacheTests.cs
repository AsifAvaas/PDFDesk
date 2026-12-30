using PDFDesk.Core.Collections;

namespace PDFDesk.Tests;

public sealed class LruCacheTests
{
    [Fact]
    public void SetAndTryGet_EvictsLeastRecentlyUsedItem()
    {
        var evicted = new List<(int Key, string Value)>();
        var cache = new LruCache<int, string>(capacity: 2, onEvicted: (k, v) => evicted.Add((k, v)));

        cache.Set(1, "page-1");
        cache.Set(2, "page-2");

        // Access key 1 so key 2 becomes least recently used
        Assert.True(cache.TryGet(1, out var value1));
        Assert.Equal("page-1", value1);

        // Adding key 3 should evict key 2
        cache.Set(3, "page-3");

        Assert.Equal(2, cache.Count);
        Assert.Single(evicted);
        Assert.Equal((2, "page-2"), evicted[0]);
        Assert.False(cache.TryGet(2, out _));
        Assert.True(cache.TryGet(1, out _));
        Assert.True(cache.TryGet(3, out _));
    }

    [Fact]
    public void Clear_InvokesEvictionCallbackForAllCachedItems()
    {
        var evictedKeys = new List<int>();
        var cache = new LruCache<int, string>(capacity: 4, onEvicted: (k, _) => evictedKeys.Add(k));

        cache.Set(10, "a");
        cache.Set(20, "b");
        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(2, evictedKeys.Count);
        Assert.Contains(10, evictedKeys);
        Assert.Contains(20, evictedKeys);
    }
}
