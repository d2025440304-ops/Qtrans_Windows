using System.Security.Cryptography;
using System.Text;

namespace QuickTranslate.Core.Cache;

/// <summary>
/// 内存 FIFO 翻译缓存（线程安全，容量默认 200）。
/// 键格式：provider|sourceLanguage|targetLanguage|sha256LowerHex(normalizedText)。
/// </summary>
public sealed class TranslationCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _storage = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private readonly int _capacity;

    public TranslationCache(int capacity = 200)
    {
        _capacity = Math.Max(1, capacity);
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _storage.Count;
            }
        }
    }

    public static string BuildKey(string provider, string text, string? sourceLanguage, string targetLanguage)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var textHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
        return $"{provider}|{sourceLanguage ?? "auto"}|{targetLanguage}|{textHash}";
    }

    public string? Get(string key)
    {
        lock (_gate)
        {
            return _storage.TryGetValue(key, out var value) ? value : null;
        }
    }

    public void Set(string key, string value)
    {
        lock (_gate)
        {
            if (!_storage.ContainsKey(key))
            {
                _order.AddLast(key);
                if (_order.Count > _capacity && _order.First is { } oldest)
                {
                    _order.RemoveFirst();
                    _storage.Remove(oldest.Value);
                }
            }

            _storage[key] = value;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _storage.Clear();
            _order.Clear();
        }
    }
}
