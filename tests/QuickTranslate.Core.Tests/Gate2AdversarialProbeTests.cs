using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class Gate2AdversarialProbeTests
{
    [Theory]
    [InlineData("i love u", "en")]
    [InlineData("u r awesome", "en")]
    [InlineData("tbh idk", "en")]
    [InlineData("afaik it works", "en")]
    [InlineData("使用 std::vector 管理动态数组", "zh-CN")]
    [InlineData("面子方面没问题", "zh-CN")]
    [InlineData("关系系统", "zh-CN")]
    [InlineData("干什么去", "zh-CN")]
    [InlineData("后来怎么样了", "zh-CN")]
    [InlineData("里面有什么", "zh-CN")]
    [InlineData("", null)]
    [InlineData("   \t\r\n  ", null)]
    [InlineData("😀🎉🚀", null)]
    [InlineData("() => {}", null)]
    [InlineData("for (int i = 0; i < n; i++)", "en")]
    [InlineData("std::vector<int> v;", "en")]
    public void OfflineLanguageDetector_EdgeCases_BaselinePassing(string text, string? expected)
    {
        var detector = new OfflineLanguageDetector();
        Assert.Equal(expected, detector.Detect(text));
    }

    [Theory]
    [InlineData("no problem")]
    [InlineData("no thanks")]
    [InlineData("no thx")]
    [InlineData("no way")]
    [InlineData("no idea")]
    [InlineData("do well")]
    [InlineData("as soon as possible")]
    public void OfflineLanguageDetector_ShortCommonEnglishPhrases_ShouldNotMisclassifyAsPortuguese(string text)
    {
        var detector = new OfflineLanguageDetector();
        Assert.Equal("en", detector.Detect(text));
    }

    [Fact]
    public async Task TranslationService_NoThx_ShouldDetectEnglishExpandSlangAndTargetSimplifiedChinese()
    {
        string? capturedText = null;
        string? capturedSource = null;
        string? capturedTarget = null;

        var provider = new CallbackProvider((text, src, tgt, _) =>
        {
            capturedText = text;
            capturedSource = src;
            capturedTarget = tgt;
            return Task.FromResult(new ProviderOutput("不用谢", "mock"));
        });

        var service = new TranslationService(provider);
        var result = await service.TranslateAsync("no thx");

        Assert.Equal("en", result.SourceLanguage);
        Assert.Equal("zh-CN", result.TargetLanguage);
        Assert.Equal("en", capturedSource);
        Assert.Equal("zh-CN", capturedTarget);
        Assert.Equal("no thanks", capturedText);
    }

    [Theory]
    [InlineData("il fait froid", "fr")]
    [InlineData("tu es mon ami", "fr")]
    [InlineData("je suis content", "fr")]
    [InlineData("es geht", "de")]
    [InlineData("no tengo tiempo", "es")]
    [InlineData("mi piace molto", "it")]
    [InlineData("bom dia", "pt")]
    public void OfflineLanguageDetector_ShortLatinSentencesWithoutDiacritics_ShouldDetectCorrectLanguage(
        string text,
        string expected)
    {
        var detector = new OfflineLanguageDetector();
        Assert.Equal(expected, detector.Detect(text));
    }

    [Theory]
    [InlineData("裡面", "zh-TW")]
    [InlineData("心裡", "zh-TW")]
    [InlineData("後面", "zh-TW")]
    public void OfflineLanguageDetector_TaiwanStandardTraditionalCharacters_ShouldDetectTraditionalChinese(
        string text,
        string expected)
    {
        var detector = new OfflineLanguageDetector();
        Assert.Equal(expected, detector.Detect(text));
    }

    [Theory]
    [InlineData("((imo))", "((in my opinion))")]
    [InlineData("[btw, (idk)]", "[by the way, (I don't know)]")]
    [InlineData("\"thx!\"", "\"thanks!\"")]
    [InlineData("thx u", "thank you")]
    [InlineData("thx u2", "thanks u2")]
    [InlineData("THX U", "thank you")]
    [InlineData("imoCount", "imoCount")]
    public void SlangExpander_NestedPunctuationPhraseAndCamelCaseEdges(string input, string expected)
    {
        var expander = new SlangExpander();
        Assert.Equal(expected, expander.Expand(input));
    }

    [Theory]
    [InlineData("Hello, how are you today?", "en")]
    [InlineData("你好世界", "zh-CN")]
    [InlineData("繁體中文測試", "zh-TW")]
    [InlineData("こんにちは世界", "ja")]
    [InlineData("안녕하세요", "ko")]
    [InlineData("что это такое", "ru")]
    [InlineData("c'est la vie", "fr")]
    [InlineData("auf wiedersehen", "de")]
    [InlineData("muy bien", "es")]
    [InlineData("grazie mille", "it")]
    [InlineData("tudo bem", "pt")]
    public void OfflineLanguageDetector_AdditionalCrossLanguageRegressionChecks(string text, string expected)
    {
        var detector = new OfflineLanguageDetector();
        Assert.Equal(expected, detector.Detect(text));
    }

    private sealed class CallbackProvider : ITranslationProvider
    {
        private readonly Func<string, string?, string, CancellationToken, Task<ProviderOutput>> _handler;

        public CallbackProvider(Func<string, string?, string, CancellationToken, Task<ProviderOutput>> handler)
        {
            _handler = handler;
        }

        public string Name => "callback";

        public Task<ProviderOutput> TranslateAsync(
            string text,
            string? sourceLanguage,
            string targetLanguage,
            CancellationToken cancellationToken = default) =>
            _handler(text, sourceLanguage, targetLanguage, cancellationToken);
    }
}
