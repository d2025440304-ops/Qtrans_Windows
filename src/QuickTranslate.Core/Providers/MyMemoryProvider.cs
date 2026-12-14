using System.Text;
using System.Text.Json;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Services;

namespace QuickTranslate.Core.Providers;

/// <summary>
/// MyMemory 免费兜底 Provider（480 字符智能分块 + 120ms 块间节流 + 配额告警过滤）。
/// </summary>
public sealed class MyMemoryProvider : ITranslationProvider
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);
    private const int MaxAttempts = 2;
    public const int DefaultChunkLength = 480;

    private static readonly string[] ErrorMarkers =
    [
        "INVALID LANGUAGE",
        "QUERY LENGTH",
        "NO QUERY",
        "PLEASE SELECT",
        "LIMIT EXCEEDED",
        "MYMEMORY WARNING",
        "ALL AVAILABLE FREE TRANSLATIONS",
    ];

    private readonly ILanguageDetector _detector;
    private readonly Func<HttpClient> _httpClientFactory;

    public string Name => "mymemory";

    public MyMemoryProvider(
        ILanguageDetector? detector = null,
        Func<HttpClient>? httpClientFactory = null)
    {
        _detector = detector ?? new OfflineLanguageDetector();
        _httpClientFactory = httpClientFactory ?? (() => SharedDefaultHttpClient.Instance);
    }

    public async Task<ProviderOutput> TranslateAsync(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        var source = ResolveSource(sourceLanguage, text);
        var chunks = SplitChunks(text, DefaultChunkLength);
        var sb = new StringBuilder();

        for (var i = 0; i < chunks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i > 0)
            {
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }

            var translated = await PerformWithRetryAsync(
                _httpClientFactory(), chunks[i], source, targetLanguage, cancellationToken).ConfigureAwait(false);
            sb.Append(translated);
        }

        return new ProviderOutput(sb.ToString(), Name);
    }

    public string ResolveSource(string? sourceLanguage, string text)
    {
        if (!string.IsNullOrEmpty(sourceLanguage))
        {
            return sourceLanguage;
        }

        return _detector.Detect(text) switch
        {
            "zh-CN" => "zh-CN",
            "zh-TW" => "zh-TW",
            "ja" => "ja",
            "ko" => "ko",
            _ => "en",
        };
    }

    private static async Task<string> PerformWithRetryAsync(
        HttpClient client,
        string chunk,
        string source,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        var lastError = new TranslationException(TranslationErrorKind.Network);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 0)
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                return await PerformAsync(client, chunk, source, targetLanguage, cancellationToken).ConfigureAwait(false);
            }
            catch (TranslationException ex) when (ex.Kind == TranslationErrorKind.Network)
            {
                lastError = ex;
            }
        }

        throw lastError;
    }

    private static async Task<string> PerformAsync(
        HttpClient client,
        string chunk,
        string source,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, MakeUrl(chunk, source, targetLanguage));
        request.Headers.TryAddWithoutValidation("User-Agent", "QuickTranslate/1.0");

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TranslationException(TranslationErrorKind.Network, inner: ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new TranslationException(TranslationErrorKind.Network);
            }

            string json;
            try
            {
                json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new TranslationException(TranslationErrorKind.Network, inner: ex);
            }

            return Parse(json);
        }
    }

    public static Uri MakeUrl(string text, string source, string targetLanguage)
    {
        var q = GoogleTranslateProvider.PercentEncodeQueryValue(text);
        var langPair = GoogleTranslateProvider.PercentEncodeQueryValue($"{source}|{targetLanguage}");
        return new Uri($"https://api.mymemory.translated.net/get?q={q}&langpair={langPair}");
    }

    public static string Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new TranslationException(TranslationErrorKind.InvalidResponse, inner: ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("responseData", out var dataEl) ||
                dataEl.ValueKind != JsonValueKind.Object ||
                !dataEl.TryGetProperty("translatedText", out var textEl) ||
                textEl.ValueKind != JsonValueKind.String)
            {
                throw new TranslationException(TranslationErrorKind.InvalidResponse);
            }

            var translated = textEl.GetString() ?? string.Empty;
            var details = root.TryGetProperty("responseDetails", out var detailsEl) &&
                          detailsEl.ValueKind == JsonValueKind.String
                ? detailsEl.GetString() ?? string.Empty
                : string.Empty;

            if (!IsSuccessful(root) || IsErrorText(translated) || IsErrorText(details))
            {
                throw new TranslationException(TranslationErrorKind.InvalidResponse);
            }

            if (string.IsNullOrEmpty(translated))
            {
                throw new TranslationException(TranslationErrorKind.EmptyResult);
            }

            return translated;
        }
    }

    public static IReadOnlyList<string> SplitChunks(string text, int maxLength = DefaultChunkLength)
    {
        if (text.Length <= maxLength)
        {
            return [text];
        }

        var chunks = new List<string>();
        var start = 0;

        while (start < text.Length)
        {
            var end = Math.Min(start + maxLength, text.Length);
            if (end < text.Length)
            {
                var cut = end;
                var whitespaceCut = -1;
                for (var cursor = end - 1; cursor > start; cursor--)
                {
                    var ch = text[cursor];
                    if (IsSentenceBoundary(ch))
                    {
                        cut = cursor + 1;
                        whitespaceCut = -1;
                        break;
                    }

                    if (char.IsWhiteSpace(ch) && whitespaceCut < 0)
                    {
                        whitespaceCut = cursor + 1;
                    }
                }

                if (cut == end && whitespaceCut > start)
                {
                    cut = whitespaceCut;
                }

                chunks.Add(text[start..cut]);
                start = cut;
            }
            else
            {
                chunks.Add(text[start..end]);
                start = end;
            }
        }

        return chunks;
    }

    private static bool IsSentenceBoundary(char ch) =>
        ch is '。' or '，' or '！' or '？' or '.' or ',' or '!' or '?' or ';' or '；' or '\n';

    private static bool IsSuccessful(JsonElement root)
    {
        if (root.TryGetProperty("quotaFinished", out var quotaEl) && quotaEl.ValueKind == JsonValueKind.True)
        {
            return false;
        }

        if (root.TryGetProperty("responseStatus", out var statusEl))
        {
            if (statusEl.ValueKind == JsonValueKind.Number && statusEl.TryGetInt32(out var intStatus))
            {
                return intStatus == 200;
            }

            if (statusEl.ValueKind == JsonValueKind.String)
            {
                return statusEl.GetString() == "200";
            }
        }

        return true;
    }

    private static bool IsErrorText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var upper = text.ToUpperInvariant();
        foreach (var marker in ErrorMarkers)
        {
            if (upper.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
