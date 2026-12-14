using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuickTranslate.Core.Models;

namespace QuickTranslate.Core.Providers;

/// <summary>
/// LDFY 聚合翻译 Provider（支持 DeepL / Google / 百度 / 有道引擎切换）。
/// </summary>
public sealed class LdfyTranslateProvider : ITranslationProvider
{
    private static readonly Uri Endpoint = new("https://ldfy.cc/translation/language/translate");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);
    private const int MaxAttempts = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Func<string?> _apiKeyProvider;
    private readonly Func<LdfyEngine> _engineProvider;
    private readonly Func<HttpClient> _httpClientFactory;

    public string Name => "ldfy";

    public LdfyTranslateProvider(
        Func<string?> apiKeyProvider,
        Func<LdfyEngine>? engineProvider = null,
        Func<HttpClient>? httpClientFactory = null)
    {
        _apiKeyProvider = apiKeyProvider;
        _engineProvider = engineProvider ?? (() => LdfyEngine.DeepL);
        _httpClientFactory = httpClientFactory ?? (() => SharedDefaultHttpClient.Instance);
    }

    public sealed record RequestBody(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("sourceLang")] string SourceLang,
        [property: JsonPropertyName("targetLang")] string TargetLang,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("deeplType")] string? DeeplType);

    public async Task<ProviderOutput> TranslateAsync(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        var apiKey = _apiKeyProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new TranslationException(TranslationErrorKind.Network);
        }

        var body = MakeBody(text, sourceLanguage, targetLanguage, _engineProvider());
        var payload = JsonSerializer.Serialize(body, JsonOptions);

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
                var translated = await PerformAsync(
                    _httpClientFactory(), apiKey, payload, cancellationToken).ConfigureAwait(false);
                return new ProviderOutput(translated, Name);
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
        string apiKey,
        string payload,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey}");
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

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

    public static RequestBody MakeBody(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        LdfyEngine engine) =>
        new(
            Text: text,
            SourceLang: NormalizeLanguage(string.IsNullOrEmpty(sourceLanguage) ? "auto" : sourceLanguage),
            TargetLang: NormalizeLanguage(targetLanguage),
            Type: engine.ToCode(),
            DeeplType: engine.ToDeeplType());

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
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new TranslationException(TranslationErrorKind.InvalidResponse);
            }

            int? code = null;
            if (root.TryGetProperty("code", out var codeEl))
            {
                if (codeEl.ValueKind == JsonValueKind.Number && codeEl.TryGetInt32(out var intCode))
                {
                    code = intCode;
                }
                else if (codeEl.ValueKind == JsonValueKind.String && int.TryParse(codeEl.GetString(), out var strCode))
                {
                    code = strCode;
                }
            }

            if (code != 200)
            {
                throw new TranslationException(TranslationErrorKind.Network);
            }

            if (!root.TryGetProperty("data", out var dataEl) ||
                dataEl.ValueKind != JsonValueKind.Object ||
                !dataEl.TryGetProperty("translatedText", out var textEl) ||
                textEl.ValueKind != JsonValueKind.String)
            {
                throw new TranslationException(TranslationErrorKind.EmptyResult);
            }

            var translated = textEl.GetString();
            if (string.IsNullOrEmpty(translated))
            {
                throw new TranslationException(TranslationErrorKind.EmptyResult);
            }

            return translated;
        }
    }

    private static string NormalizeLanguage(string code) =>
        code is "zh-CN" or "zh-TW" ? "zh" : code;
}
