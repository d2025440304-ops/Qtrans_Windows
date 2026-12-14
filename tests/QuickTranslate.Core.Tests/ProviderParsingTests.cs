using System.Text.Json;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class ProviderParsingTests
{
    [Fact]
    public void Google_MakeUrl_Encodes_Plus_And_Reserved_Chars()
    {
        var uri = GoogleTranslateProvider.MakeUrl("C++ & Rust?", "en", "zh-CN", includeDictionary: true);
        var query = uri.AbsoluteUri;

        Assert.Contains("C%2B%2B", query);
        Assert.Contains("%26", query);
        Assert.Contains("%3F", query);
        Assert.Contains("dt=bd", query);
        Assert.Contains("dt=rm", query);
    }

    [Fact]
    public void Google_MakeUrl_Uses_Auto_When_Source_Is_Null_And_Omits_Dictionary_When_False()
    {
        var uri = GoogleTranslateProvider.MakeUrl("hello", null, "zh-CN", includeDictionary: false);
        var query = uri.Query;

        Assert.Contains("sl=auto", query);
        Assert.Contains("tl=zh-CN", query);
        Assert.Contains("dt=t", query);
        Assert.DoesNotContain("dt=bd", query);
        Assert.DoesNotContain("dt=rm", query);
    }

    [Fact]
    public void Google_Parse_Rejects_Malformed_Or_Empty_Output()
    {
        var malformed = Assert.Throws<TranslationException>(() => GoogleTranslateProvider.Parse("not json"));
        Assert.Equal(TranslationErrorKind.InvalidResponse, malformed.Kind);

        var nonArray = Assert.Throws<TranslationException>(() => GoogleTranslateProvider.Parse("{}"));
        Assert.Equal(TranslationErrorKind.InvalidResponse, nonArray.Kind);

        var (translated, detected) = GoogleTranslateProvider.Parse("""[[],null,"en"]""");
        Assert.Equal(string.Empty, translated);
        Assert.Equal("en", detected);

        var emptyResult = Assert.Throws<TranslationException>(() =>
            GoogleTranslateProvider.ParseOutput("""[[],null,"en"]""", includeDictionary: false));
        Assert.Equal(TranslationErrorKind.EmptyResult, emptyResult.Kind);
    }

    [Fact]
    public void Google_And_DictionaryService_Parse_Shared_Fixtures()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "gtx-dictionary-responses.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var cases = doc.RootElement.GetProperty("cases");
        Assert.Equal(5, cases.GetArrayLength());

        foreach (var item in cases.EnumerateArray())
        {
            var includeDict = item.GetProperty("includeDictionary").GetBoolean();
            var payloadJson = item.GetProperty("payload").GetRawText();

            var (translated, detected) = GoogleTranslateProvider.Parse(payloadJson);
            Assert.Equal(item.GetProperty("expectedTranslated").GetString(), translated);
            Assert.Equal(item.GetProperty("expectedDetectedLanguage").GetString(), detected);

            var (_, dict) = GoogleTranslateProvider.ParseOutput(payloadJson, includeDict);
            var expectedPhonetic = item.GetProperty("expectedPhonetic").GetString();
            var expectedSenseCount = item.GetProperty("expectedSenseCount").GetInt32();

            if (expectedPhonetic is null && expectedSenseCount == 0)
            {
                Assert.Null(dict);
            }
            else
            {
                Assert.NotNull(dict);
                Assert.False(dict.IsEmpty);
                Assert.Equal(expectedPhonetic, dict.Phonetic);
                Assert.Equal(expectedSenseCount, dict.Senses.Count);
                if (expectedSenseCount > 0)
                {
                    Assert.Equal(item.GetProperty("expectedFirstPos").GetString(), dict.Senses[0].PartOfSpeech);
                    Assert.Equal(item.GetProperty("expectedFirstMeaningCount").GetInt32(), dict.Senses[0].Meanings.Count);
                }
            }
        }
    }

    [Fact]
    public void DictionaryService_MakeUrl_Parse_And_LocalizePartOfSpeech_Work()
    {
        var uri = DictionaryService.MakeUrl("concurrency", "en", "zh-CN");
        var query = uri.Query;
        Assert.Contains("dt=t", query);
        Assert.Contains("dt=bd", query);
        Assert.Contains("dt=rm", query);
        Assert.Contains("sl=en", query);
        Assert.Contains("tl=zh-CN", query);

        var ex = Assert.Throws<TranslationException>(() => DictionaryService.Parse("{}"));
        Assert.Equal(TranslationErrorKind.InvalidResponse, ex.Kind);

        Assert.Equal("名词", DictionaryService.LocalizePartOfSpeech("noun"));
        Assert.Equal("动词", DictionaryService.LocalizePartOfSpeech("verb"));
        Assert.Equal("形容词", DictionaryService.LocalizePartOfSpeech("adjective"));
        Assert.Equal("副词", DictionaryService.LocalizePartOfSpeech("adverb"));
        Assert.Equal("介词", DictionaryService.LocalizePartOfSpeech("preposition"));
        Assert.Equal("代词", DictionaryService.LocalizePartOfSpeech("pronoun"));
        Assert.Equal("连词", DictionaryService.LocalizePartOfSpeech("conjunction"));
        Assert.Equal("感叹词", DictionaryService.LocalizePartOfSpeech("interjection"));
        Assert.Equal("感叹词", DictionaryService.LocalizePartOfSpeech("exclamation"));
        Assert.Equal("数词", DictionaryService.LocalizePartOfSpeech("numeral"));
        Assert.Equal("冠词", DictionaryService.LocalizePartOfSpeech("article"));
        Assert.Equal("短语", DictionaryService.LocalizePartOfSpeech("phrase"));
        Assert.Equal("前缀", DictionaryService.LocalizePartOfSpeech("prefix"));
        Assert.Equal("后缀", DictionaryService.LocalizePartOfSpeech("suffix"));
        Assert.Equal("auxiliary", DictionaryService.LocalizePartOfSpeech("auxiliary"));
    }

    [Fact]
    public void DictionaryService_IsWordLike_Matches_Rules()
    {
        Assert.True(DictionaryService.IsWordLike("concurrency"));
        Assert.True(DictionaryService.IsWordLike("C++"));
        Assert.True(DictionaryService.IsWordLike("  don't  "));
        Assert.True(DictionaryService.IsWordLike("虚拟内存"));
        Assert.False(DictionaryService.IsWordLike("memory management"));
        Assert.False(DictionaryService.IsWordLike("12345"));
        Assert.False(DictionaryService.IsWordLike(""));
        Assert.False(DictionaryService.IsWordLike("   "));
        Assert.False(DictionaryService.IsWordLike(new string('a', 33)));
    }

    [Fact]
    public void Ldfy_MakeBody_And_Parse_Work_For_All_Engines_And_Errors()
    {
        var deeplBody = LdfyTranslateProvider.MakeBody("hello", "zh-CN", "en", LdfyEngine.DeepL);
        Assert.Equal("zh", deeplBody.SourceLang);
        Assert.Equal("1", deeplBody.Type);
        Assert.Equal("quality_optimized", deeplBody.DeeplType);

        var googleBody = LdfyTranslateProvider.MakeBody("hello", null, "en", LdfyEngine.Google);
        Assert.Equal("auto", googleBody.SourceLang);
        Assert.Equal("2", googleBody.Type);
        Assert.Null(googleBody.DeeplType);

        var baiduBody = LdfyTranslateProvider.MakeBody("hello", null, "zh-TW", LdfyEngine.Baidu);
        Assert.Equal("auto", baiduBody.SourceLang);
        Assert.Equal("zh", baiduBody.TargetLang);
        Assert.Equal("3", baiduBody.Type);
        Assert.Null(baiduBody.DeeplType);

        var youdaoBody = LdfyTranslateProvider.MakeBody("hello", "en", "ja", LdfyEngine.Youdao);
        Assert.Equal("4", youdaoBody.Type);
        Assert.Null(youdaoBody.DeeplType);

        Assert.Equal("你好", LdfyTranslateProvider.Parse("""{"code":200,"data":{"translatedText":"你好"}}"""));
        Assert.Equal("hello", LdfyTranslateProvider.Parse("""{"code":"200","data":{"translatedText":"hello"}}"""));

        var networkEx = Assert.Throws<TranslationException>(() =>
            LdfyTranslateProvider.Parse("""{"code":500,"data":{"translatedText":"err"}}"""));
        Assert.Equal(TranslationErrorKind.Network, networkEx.Kind);

        var emptyMissingData = Assert.Throws<TranslationException>(() =>
            LdfyTranslateProvider.Parse("""{"code":200,"data":{}}"""));
        Assert.Equal(TranslationErrorKind.EmptyResult, emptyMissingData.Kind);

        var emptyText = Assert.Throws<TranslationException>(() =>
            LdfyTranslateProvider.Parse("""{"code":200,"data":{"translatedText":""}}"""));
        Assert.Equal(TranslationErrorKind.EmptyResult, emptyText.Kind);

        var malformed = Assert.Throws<TranslationException>(() =>
            LdfyTranslateProvider.Parse("not json"));
        Assert.Equal(TranslationErrorKind.InvalidResponse, malformed.Kind);

        var nonObject = Assert.Throws<TranslationException>(() =>
            LdfyTranslateProvider.Parse("[]"));
        Assert.Equal(TranslationErrorKind.InvalidResponse, nonObject.Kind);
    }

    [Theory]
    [InlineData("INVALID LANGUAGE PAIR")]
    [InlineData("QUERY LENGTH LIMIT EXCEEDED")]
    [InlineData("NO QUERY SPECIFIED")]
    [InlineData("PLEASE SELECT TWO DISTINCT LANGUAGES")]
    [InlineData("LIMIT EXCEEDED")]
    [InlineData("MYMEMORY WARNING: YOU USED ALL AVAILABLE FREE TRANSLATIONS FOR TODAY.")]
    [InlineData("ALL AVAILABLE FREE TRANSLATIONS USED")]
    public void MyMemory_Parse_Rejects_All_7_ErrorMarkers_In_TranslatedText_And_Details(string marker)
    {
        var inTextJson = $$"""{"responseData":{"translatedText":"{{marker}}"},"responseStatus":200}""";
        var ex1 = Assert.Throws<TranslationException>(() => MyMemoryProvider.Parse(inTextJson));
        Assert.Equal(TranslationErrorKind.InvalidResponse, ex1.Kind);

        var inDetailsJson = $$"""{"responseData":{"translatedText":"ok"},"responseDetails":"{{marker}}","responseStatus":200}""";
        var ex2 = Assert.Throws<TranslationException>(() => MyMemoryProvider.Parse(inDetailsJson));
        Assert.Equal(TranslationErrorKind.InvalidResponse, ex2.Kind);
    }

    [Fact]
    public void MyMemory_Parse_Handles_QuotaFinished_Status_And_Empty_Result()
    {
        Assert.Equal("你好世界", MyMemoryProvider.Parse(
            """{"responseData":{"translatedText":"你好世界","match":0.9},"responseStatus":200,"quotaFinished":false}"""));

        var quotaTrue = Assert.Throws<TranslationException>(() => MyMemoryProvider.Parse(
            """{"responseData":{"translatedText":"你好"},"responseStatus":200,"quotaFinished":true}"""));
        Assert.Equal(TranslationErrorKind.InvalidResponse, quotaTrue.Kind);

        var quotaNullWarning = Assert.Throws<TranslationException>(() => MyMemoryProvider.Parse(
            """{"responseData":{"translatedText":"MYMEMORY WARNING: YOU USED ALL AVAILABLE FREE TRANSLATIONS FOR TODAY."},"quotaFinished":null,"responseDetails":"MYMEMORY WARNING: YOU USED ALL AVAILABLE FREE TRANSLATIONS FOR TODAY.","responseStatus":200}"""));
        Assert.Equal(TranslationErrorKind.InvalidResponse, quotaNullWarning.Kind);

        var status403 = Assert.Throws<TranslationException>(() => MyMemoryProvider.Parse(
            """{"responseData":{"translatedText":"QUERY LENGTH LIMIT EXCEEDED. MAX ALLOWED QUERY : 500 CHARS"},"responseStatus":"403"}"""));
        Assert.Equal(TranslationErrorKind.InvalidResponse, status403.Kind);

        var emptyResult = Assert.Throws<TranslationException>(() => MyMemoryProvider.Parse(
            """{"responseData":{"translatedText":""},"responseStatus":200}"""));
        Assert.Equal(TranslationErrorKind.EmptyResult, emptyResult.Kind);

        var malformed = Assert.Throws<TranslationException>(() => MyMemoryProvider.Parse("not json"));
        Assert.Equal(TranslationErrorKind.InvalidResponse, malformed.Kind);
    }

    [Fact]
    public void MyMemory_MakeUrl_SplitChunks_And_ResolveSource_Work()
    {
        var url = MyMemoryProvider.MakeUrl("What is C++?", "en", "zh-CN");
        var query = url.Query;
        Assert.Contains("langpair=en%7Czh-CN", query);
        Assert.Contains("q=What%20is%20C%2B%2B%3F", query);

        var sentenceText = new string('字', 300) + "。第二句内容。第三句内容。" + new string('余', 120);
        var sentenceChunks = MyMemoryProvider.SplitChunks(sentenceText, 400);
        Assert.Equal(2, sentenceChunks.Count);
        Assert.EndsWith("。", sentenceChunks[0]);
        Assert.Equal(sentenceText, string.Concat(sentenceChunks));

        var spaced = string.Concat(Enumerable.Repeat("word ", 120));
        var spacedChunks = MyMemoryProvider.SplitChunks(spaced, 480);
        Assert.Equal(2, spacedChunks.Count);
        Assert.EndsWith(" ", spacedChunks[0]);
        Assert.Equal(spaced, string.Concat(spacedChunks));

        var dense = new string('字', 700);
        var denseChunks = MyMemoryProvider.SplitChunks(dense, 480);
        Assert.Equal(2, denseChunks.Count);
        Assert.Equal(480, denseChunks[0].Length);
        Assert.Equal(dense, string.Concat(denseChunks));

        var provider = new MyMemoryProvider();
        Assert.Equal("zh-CN", provider.ResolveSource(null, "虚拟内存"));
        Assert.Equal("zh-TW", provider.ResolveSource(null, "繁體中文測試與記憶體管理"));
        Assert.Equal("ja", provider.ResolveSource(null, "これは日本語のテストです"));
        Assert.Equal("ko", provider.ResolveSource(null, "한국어 번역 테스트입니다"));
        Assert.Equal("en", provider.ResolveSource(null, "hello world"));
        Assert.Equal("en", provider.ResolveSource(null, "Bonjour, comment allez-vous?"));
        Assert.Equal("fr", provider.ResolveSource("fr", "任何文本"));
    }
}
