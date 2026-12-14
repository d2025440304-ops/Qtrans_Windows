using System.Diagnostics;
using QuickTranslate.Core.Cache;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;

namespace QuickTranslate.Core.Services;

/// <summary>
/// 翻译服务核心编排（语言检测、Identity 短路、口语展开、FIFO 缓存、竞速调用）。
/// </summary>
public sealed class TranslationService
{
    private readonly ITranslationProvider _provider;
    private readonly ILanguageDetector _detector;
    private readonly SlangExpander _slangExpander = new();
    private readonly TranslationCache _cache;

    public TranslationService(
        ITranslationProvider provider,
        ILanguageDetector? detector = null,
        TranslationCache? cache = null)
    {
        _provider = provider;
        _detector = detector ?? new OfflineLanguageDetector();
        _cache = cache ?? new TranslationCache();
    }

    public static RaceProvider MakeDefaultProvider(
        Func<string?> ldfyApiKeyProvider,
        Func<LdfyEngine>? ldfyEngineProvider = null,
        Func<bool>? showDictionaryProvider = null,
        Func<HttpClient>? httpClientFactory = null,
        ILanguageDetector? detector = null,
        ILocalDictionaryEnricher? dictionaryEnricher = null)
    {
        return new RaceProvider(
            [
                new GoogleTranslateProvider(httpClientFactory, showDictionaryProvider, dictionaryEnricher),
                new LdfyTranslateProvider(ldfyApiKeyProvider, ldfyEngineProvider, httpClientFactory),
                new MyMemoryProvider(detector, httpClientFactory),
            ],
            cooldown: TimeSpan.FromSeconds(60),
            hedgeDelay: TimeSpan.FromMilliseconds(250));
    }

    public int CacheEntryCount => _cache.Count;

    public void ClearCache() => _cache.Clear();

    public static string AutoTarget(string? sourceLanguage) =>
        sourceLanguage == "en" ? "zh-CN" : "en";

    public async Task<TranslationResult> TranslateAsync(
        string text,
        string? sourceLanguage = null,
        string? targetLanguage = null,
        string? defaultTargetLanguage = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startTimestamp = Stopwatch.GetTimestamp();
        var startedAt = DateTimeOffset.UtcNow;

        var detected = sourceLanguage ?? _detector.Detect(text);
        cancellationToken.ThrowIfCancellationRequested();

        var effectiveSource = detected ?? (OfflineLanguageDetector.ContainsCjk(text) ? null : "en");

        var isIdentity = targetLanguage is null &&
                         defaultTargetLanguage is not null &&
                         string.Equals(effectiveSource, defaultTargetLanguage, StringComparison.OrdinalIgnoreCase);

        var target = targetLanguage
            ?? defaultTargetLanguage
            ?? AutoTarget(effectiveSource);

        if (isIdentity)
        {
            return new TranslationResult(
                SourceText: text,
                SourceLanguage: effectiveSource ?? "auto",
                TargetLanguage: target,
                TranslatedText: text,
                Provider: _provider.Name,
                Latency: Stopwatch.GetElapsedTime(startTimestamp),
                Timestamp: startedAt,
                Dictionary: null);
        }

        var normalizedText = effectiveSource == "en" ? _slangExpander.Expand(text) : text;

        var cacheKey = TranslationCache.BuildKey(_provider.Name, normalizedText, effectiveSource, target);
        if (_cache.Get(cacheKey) is { } cachedText)
        {
            return new TranslationResult(
                SourceText: text,
                SourceLanguage: detected ?? "auto",
                TargetLanguage: target,
                TranslatedText: cachedText,
                Provider: _provider.Name,
                Latency: Stopwatch.GetElapsedTime(startTimestamp),
                Timestamp: startedAt,
                Dictionary: null);
        }

        var output = await _provider.TranslateAsync(
            normalizedText, effectiveSource, target, cancellationToken).ConfigureAwait(false);

        _cache.Set(cacheKey, output.Text);

        return new TranslationResult(
            SourceText: text,
            SourceLanguage: detected ?? "auto",
            TargetLanguage: target,
            TranslatedText: output.Text,
            Provider: output.Provider,
            Latency: Stopwatch.GetElapsedTime(startTimestamp),
            Timestamp: startedAt,
            Dictionary: output.Dictionary);
    }
}
