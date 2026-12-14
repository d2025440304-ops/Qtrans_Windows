using QuickTranslate.Core.Cache;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class TranslationCacheTests
{
    [Fact]
    public void Evicts_Oldest_Entry_In_Fifo_Order()
    {
        var cache = new TranslationCache(capacity: 2);
        cache.Set("k1", "v1");
        cache.Set("k2", "v2");
        cache.Set("k3", "v3");

        Assert.Equal(2, cache.Count);
        Assert.Null(cache.Get("k1"));
        Assert.Equal("v2", cache.Get("k2"));
        Assert.Equal("v3", cache.Get("k3"));
    }

    [Fact]
    public void Updating_Existing_Key_Preserves_Order_And_Overwrites_Value()
    {
        var cache = new TranslationCache(capacity: 2);
        cache.Set("k1", "v1");
        cache.Set("k2", "v2");
        cache.Set("k1", "v1-updated");
        cache.Set("k3", "v3");

        Assert.Null(cache.Get("k1"));
        Assert.Equal("v2", cache.Get("k2"));
        Assert.Equal("v3", cache.Get("k3"));
    }

    [Fact]
    public void Key_Isolates_Provider_Source_Target_And_Text_With_Constant_Length()
    {
        var k1 = TranslationCache.BuildKey("google", "hello", "en", "zh-CN");
        var k2 = TranslationCache.BuildKey("ldfy", "hello", "en", "zh-CN");
        var k3 = TranslationCache.BuildKey("google", "hello", "en", "ja");
        var k4 = TranslationCache.BuildKey("google", "world", "en", "zh-CN");
        var kAuto = TranslationCache.BuildKey("google", "hello", null, "zh-CN");

        Assert.NotEqual(k1, k2);
        Assert.NotEqual(k1, k3);
        Assert.NotEqual(k1, k4);
        Assert.NotEqual(k1, kAuto);

        var shortKey = TranslationCache.BuildKey("p", "a", null, "en");
        var longKey = TranslationCache.BuildKey("p", new string('a', 5000), null, "en");
        Assert.Equal(shortKey.Length, longKey.Length);
    }

    [Fact]
    public void Clear_Removes_All_Entries()
    {
        var cache = new TranslationCache(capacity: 10);
        cache.Set("k1", "v1");
        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Null(cache.Get("k1"));
    }

    [Fact]
    public async Task Concurrent_Reads_And_Writes_Never_Deadlock_Or_Throw()
    {
        var cache = new TranslationCache(capacity: 100);
        var tasks = Enumerable.Range(0, 20).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 50; i++)
            {
                cache.Set($"k{worker}-{i}", $"v{i}");
                _ = cache.Get($"k{worker}-{i % 10}");
            }
        }));

        await Task.WhenAll(tasks);
        Assert.InRange(cache.Count, 1, 100);
    }
}
