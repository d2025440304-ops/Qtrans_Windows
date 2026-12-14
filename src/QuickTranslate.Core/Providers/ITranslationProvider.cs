using QuickTranslate.Core.Models;

namespace QuickTranslate.Core.Providers;

/// <summary>
/// 翻译 Provider 统一契约（对应 macOS TranslationProvider 协议）。
/// </summary>
public interface ITranslationProvider
{
    string Name { get; }

    Task<ProviderOutput> TranslateAsync(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default);
}

internal static class SharedDefaultHttpClient
{
    internal static readonly HttpClient Instance = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromSeconds(90),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
        ConnectTimeout = TimeSpan.FromSeconds(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
}
