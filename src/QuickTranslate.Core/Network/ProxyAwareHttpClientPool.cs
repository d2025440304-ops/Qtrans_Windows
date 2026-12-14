using System.Net;

namespace QuickTranslate.Core.Network;

/// <summary>
/// 代理感知 HTTP 客户端池：
/// - 默认跟随 Windows 系统代理（HttpClient.DefaultProxy）；
/// - 限制连接池生命周期，避免 Clash/v2rayN/TUN 切换后复用僵死连接；
/// - 网络或代理变化时支持平滑重建实例（旧在途请求自然结束）。
/// </summary>
public sealed class ProxyAwareHttpClientPool : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<IWebProxy>? _customProxyFactory;
    private HttpClient _current;

    public ProxyAwareHttpClientPool(Func<IWebProxy>? customProxyFactory = null)
    {
        _customProxyFactory = customProxyFactory;
        _current = CreateClient();
    }

    public HttpClient Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// 在网络/系统代理变更后平滑重建 HttpClient；旧实例交由 GC 回收以免中断在途请求。
    /// </summary>
    public void Refresh()
    {
        var next = CreateClient();
        lock (_gate)
        {
            _current = next;
        }
    }

    private HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            Proxy = _customProxyFactory?.Invoke() ?? HttpClient.DefaultProxy,
            PooledConnectionLifetime = TimeSpan.FromSeconds(90),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            ConnectTimeout = TimeSpan.FromSeconds(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _current.Dispose();
        }
    }
}
