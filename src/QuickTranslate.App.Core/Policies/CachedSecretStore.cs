using QuickTranslate.App.Core.Contracts;

namespace QuickTranslate.App.Core.Policies;

/// <summary>
/// 凭据存储内存缓存装饰器（线程安全正缓存 + 负缓存）。
/// 避免每次 RaceProvider 竞速都反复访问系统凭据管理器。
/// </summary>
public sealed class CachedSecretStore : ISecretStore
{
    private readonly ISecretStore _inner;
    private readonly object _gate = new();
    private readonly Dictionary<string, string?> _cache = new(StringComparer.Ordinal);

    public CachedSecretStore(ISecretStore inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public string? Load(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var loaded = _inner.Load(key);
            _cache[key] = loaded;
            return loaded;
        }
    }

    public bool Save(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            if (!_inner.Save(key, value))
            {
                return false;
            }

            _cache[key] = value;
            return true;
        }
    }

    public bool Delete(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        lock (_gate)
        {
            if (!_inner.Delete(key))
            {
                return false;
            }

            _cache[key] = null;
            return true;
        }
    }

    public void ClearCache()
    {
        lock (_gate)
        {
            _cache.Clear();
        }
    }
}
