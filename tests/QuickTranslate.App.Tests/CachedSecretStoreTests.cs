using QuickTranslate.App.Core.Policies;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class CachedSecretStoreTests
{
    [Fact]
    public void NegativeCache_QueriesUnderlyingStoreOnlyOnceForMissingKey()
    {
        var inner = new MockSecretStore();
        var cached = new CachedSecretStore(inner);

        Assert.Null(cached.Load("missing-key"));
        Assert.Null(cached.Load("missing-key"));
        Assert.Null(cached.Load("missing-key"));
        Assert.Equal(1, inner.LoadCalls);
    }

    [Fact]
    public void PositiveCache_SaveUpdatesCacheAndDeleteResetsToNegativeCache()
    {
        var inner = new MockSecretStore();
        var cached = new CachedSecretStore(inner);

        Assert.Null(cached.Load("api-key"));
        Assert.Equal(1, inner.LoadCalls);

        Assert.True(cached.Save("api-key", "secret-123"));
        Assert.Equal("secret-123", cached.Load("api-key"));
        Assert.Equal("secret-123", cached.Load("api-key"));
        Assert.Equal(1, inner.LoadCalls); // served from positive cache

        Assert.True(cached.Delete("api-key"));
        Assert.Null(cached.Load("api-key"));
        Assert.Equal(1, inner.LoadCalls); // served from negative cache
    }

    [Fact]
    public void FailedSaveOrDelete_DoesNotCorruptCache()
    {
        var inner = new MockSecretStore();
        inner.Save("k", "initial");
        var cached = new CachedSecretStore(inner);
        Assert.Equal("initial", cached.Load("k"));

        inner.FailOperations = true;
        Assert.False(cached.Save("k", "new-val"));
        Assert.Equal("initial", cached.Load("k"));

        Assert.False(cached.Delete("k"));
        Assert.Equal("initial", cached.Load("k"));
    }

    [Fact]
    public async Task ConcurrentLoads_AreThreadSafe()
    {
        var inner = new MockSecretStore();
        inner.Save("shared", "v1");
        var cached = new CachedSecretStore(inner);

        var tasks = Enumerable.Range(0, 32).Select(_ => Task.Run(() => cached.Load("shared")));
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal("v1", r));
        Assert.Equal(1, inner.LoadCalls);
    }
}
