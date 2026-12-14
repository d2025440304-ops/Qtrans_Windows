using System.Net;
using QuickTranslate.Core.Network;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class ProxyAwareHttpClientPoolTests
{
    [Fact]
    public async Task Pool_Provides_Client_Refreshes_Cleanly_And_Disposes_Current()
    {
        var proxyCalls = 0;
        var pool = new ProxyAwareHttpClientPool(() =>
        {
            proxyCalls++;
            return new WebProxy();
        });

        var first = pool.Current;
        Assert.NotNull(first);
        Assert.Equal(1, proxyCalls);

        pool.Refresh();
        var second = pool.Current;
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Equal(2, proxyCalls);

        pool.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            second.GetAsync("https://example.invalid"));
    }
}
