using System.Collections.Immutable;

namespace QuickTranslate.Core.Models;

/// <summary>
/// 单词模式的词典条目（对应 macOS DictionaryEntry）。
/// </summary>
public sealed record DictionaryEntry(
    string? Phonetic,
    IReadOnlyList<DictionarySense> Senses)
{
    public bool IsEmpty => Senses.Count == 0 && string.IsNullOrEmpty(Phonetic);
}

/// <summary>
/// 按词性分组的释义组。
/// </summary>
public sealed record DictionarySense(
    string PartOfSpeech,
    IReadOnlyList<string> Meanings);

/// <summary>
/// Provider 单次输出：译文 + 可选词典 + 实际胜出的 Provider。
/// </summary>
public sealed record ProviderOutput(
    string Text,
    string Provider,
    DictionaryEntry? Dictionary = null);

/// <summary>
/// 完整翻译结果。
/// </summary>
public sealed record TranslationResult(
    string SourceText,
    string SourceLanguage,
    string TargetLanguage,
    string TranslatedText,
    string Provider,
    TimeSpan Latency,
    DateTimeOffset Timestamp,
    DictionaryEntry? Dictionary = null);

/// <summary>
/// 内部翻译错误类型（对 UI 统一映射为可理解的中文提示）。
/// </summary>
public enum TranslationErrorKind
{
    Network,
    EmptyResult,
    InvalidResponse,
}

/// <summary>
/// 翻译业务异常。
/// </summary>
public sealed class TranslationException : Exception
{
    public TranslationErrorKind Kind { get; }

    public TranslationException(TranslationErrorKind kind, string? message = null, Exception? inner = null)
        : base(message ?? kind.ToString(), inner)
    {
        Kind = kind;
    }

    /// <summary>
    /// 对外统一错误文案（不泄露原始错误码）。
    /// </summary>
    public static string UserFacingErrorMessage => "翻译失败，请检查网络后重试";
}

/// <summary>
/// 支持的 11 种语言定义（与 macOS SupportedLanguage 1:1 对齐）。
/// </summary>
public sealed record SupportedLanguage(
    string Code,
    string DisplayName,
    string VoiceLocale);

public static class SupportedLanguages
{
    public static readonly ImmutableArray<SupportedLanguage> All =
    [
        new("zh-CN", "简体中文", "zh-CN"),
        new("zh-TW", "繁體中文", "zh-TW"),
        new("en", "English", "en-US"),
        new("ja", "日本語", "ja-JP"),
        new("ko", "한국어", "ko-KR"),
        new("fr", "Français", "fr-FR"),
        new("de", "Deutsch", "de-DE"),
        new("es", "Español", "es-ES"),
        new("ru", "Русский", "ru-RU"),
        new("it", "Italiano", "it-IT"),
        new("pt", "Português", "pt-PT"),
    ];

    private static readonly Dictionary<string, SupportedLanguage> ByCode =
        All.ToDictionary(l => l.Code, StringComparer.OrdinalIgnoreCase);

    public static SupportedLanguage? Find(string? code) =>
        !string.IsNullOrWhiteSpace(code) && ByCode.TryGetValue(code, out var lang) ? lang : null;

    public static string GetDisplayName(string? code) =>
        Find(code)?.DisplayName ?? code ?? "自动检测";

    public static string GetVoiceLocale(string? code) =>
        Find(code)?.VoiceLocale ?? code ?? "en-US";
}

/// <summary>
/// LDFY 聚合引擎选择。
/// </summary>
public enum LdfyEngine
{
    DeepL = 1,
    Google = 2,
    Baidu = 3,
    Youdao = 4,
}

public static class LdfyEngineExtensions
{
    public static string ToCode(this LdfyEngine engine) => ((int)engine).ToString();

    public static string? ToDeeplType(this LdfyEngine engine) =>
        engine == LdfyEngine.DeepL ? "quality_optimized" : null;

    public static string GetDisplayName(this LdfyEngine engine) => engine switch
    {
        LdfyEngine.DeepL => "DeepL",
        LdfyEngine.Google => "Google",
        LdfyEngine.Baidu => "百度",
        LdfyEngine.Youdao => "有道",
        _ => engine.ToString(),
    };
}

/// <summary>
/// 常用翻译方案预设。
/// </summary>
public sealed record TranslationPreset(
    Guid Id,
    string? SourceCode,
    string TargetCode)
{
    public string DisplayName =>
        $"{(SourceCode is not null ? SupportedLanguages.GetDisplayName(SourceCode) : "自动检测")} → {SupportedLanguages.GetDisplayName(TargetCode)}";
}
