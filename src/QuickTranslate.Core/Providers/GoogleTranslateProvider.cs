using System.Text;
using System.Text.Json;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Services;

namespace QuickTranslate.Core.Providers;

/// <summary>
/// Google 免费端点 Provider（translate.googleapis.com/translate_a/single?client=gtx）。
/// 单词模式下同一次请求携带 dt=bd/rm，一次取回译文与词典。
/// </summary>
public sealed class GoogleTranslateProvider : ITranslationProvider
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);
    private const int MaxAttempts = 2;

    private readonly Func<HttpClient> _httpClientFactory;
    private readonly Func<bool> _showDictionaryProvider;
    private readonly ILocalDictionaryEnricher? _enricher;

    public string Name => "google";

    public GoogleTranslateProvider(
        Func<HttpClient>? httpClientFactory = null,
        Func<bool>? showDictionaryProvider = null,
        ILocalDictionaryEnricher? enricher = null)
    {
        _httpClientFactory = httpClientFactory ?? (() => SharedDefaultHttpClient.Instance);
        _showDictionaryProvider = showDictionaryProvider ?? (() => true);
        _enricher = enricher;
    }

    public async Task<ProviderOutput> TranslateAsync(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        var includeDictionary = _showDictionaryProvider() && DictionaryService.IsWordLike(text);
        var url = MakeUrl(text, sourceLanguage, targetLanguage, includeDictionary);

        var lastError = new TranslationException(TranslationErrorKind.Network);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 0)
            {
                var delayMs = (int)(200 * Math.Pow(4, attempt - 1));
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                var (translated, dictionary) = await PerformAsync(
                    _httpClientFactory(), url, includeDictionary, cancellationToken).ConfigureAwait(false);
                if (includeDictionary && _enricher is not null)
                {
                    dictionary = _enricher.Enrich(text, dictionary);
                }

                return new ProviderOutput(translated, Name, dictionary);
            }
            catch (TranslationException ex) when (ex.Kind == TranslationErrorKind.Network)
            {
                lastError = ex;
            }
        }

        throw lastError;
    }

    private static async Task<(string Text, DictionaryEntry? Dictionary)> PerformAsync(
        HttpClient client,
        Uri url,
        bool includeDictionary,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);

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

            return ParseOutput(json, includeDictionary);
        }
    }

    public static (string Text, DictionaryEntry? Dictionary) ParseOutput(string json, bool includeDictionary)
    {
        var (translated, _) = Parse(json);
        if (string.IsNullOrEmpty(translated))
        {
            throw new TranslationException(TranslationErrorKind.EmptyResult);
        }

        DictionaryEntry? dictionary = null;
        if (includeDictionary)
        {
            try
            {
                dictionary = DictionaryService.Parse(json);
            }
            catch
            {
                dictionary = null;
            }
        }

        return (translated, dictionary);
    }

    public static (string Translated, string? DetectedLanguage) Parse(string json)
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
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 ||
                root[0].ValueKind != JsonValueKind.Array)
            {
                throw new TranslationException(TranslationErrorKind.InvalidResponse);
            }

            var sb = new StringBuilder();
            foreach (var segment in root[0].EnumerateArray())
            {
                if (segment.ValueKind == JsonValueKind.Array &&
                    segment.GetArrayLength() > 0 &&
                    segment[0].ValueKind == JsonValueKind.String)
                {
                    sb.Append(segment[0].GetString());
                }
            }

            string? detected = null;
            if (root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String)
            {
                var lang = root[2].GetString();
                if (!string.IsNullOrEmpty(lang))
                {
                    detected = lang;
                }
            }

            return (sb.ToString(), detected);
        }
    }

    public static Uri MakeUrl(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        bool includeDictionary = false)
    {
        var pairs = new List<(string Key, string Value)>
        {
            ("client", "gtx"),
            ("sl", string.IsNullOrEmpty(sourceLanguage) ? "auto" : sourceLanguage),
            ("tl", targetLanguage),
            ("dt", "t"),
        };

        if (includeDictionary)
        {
            pairs.Add(("dt", "bd"));
            pairs.Add(("dt", "rm"));
        }

        pairs.Add(("q", text));

        var query = string.Join("&", pairs.Select(p => $"{p.Key}={PercentEncodeQueryValue(p.Value)}"));
        return new Uri($"https://translate.googleapis.com/translate_a/single?{query}");
    }

    /// <summary>
    /// 严格百分号编码：保留字 + &amp; = ? / 全部编码，防止 C++ 中的 + 被服务端视为空格。
    /// </summary>
    public static string PercentEncodeQueryValue(string value) => Uri.EscapeDataString(value);
}
