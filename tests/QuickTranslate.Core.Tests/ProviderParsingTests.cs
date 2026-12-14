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
    public void Google_And_DictionaryService_Parse_Shared_Fixtures()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "gtx-dictionary-responses.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var cases = doc.RootElement.GetProperty("cases");

        foreach (var item in cases.EnumerateArray())
        {
            var includeDict = item.GetProperty("includeDictionary").GetBoolean();
            var payloadJson = item.GetProperty("payload").GetRawText();

            var (translated, detected) = GoogleTranslateProvider.Parse(payloadJson);
            Assert.Equal(item.GetProperty("expectedTranslated").GetString(), translated);
            Assert.Equal(item.GetProperty("expectedDetectedLanguage").GetString(), detected);

            var (_, dict) = GoogleTranslateProvider.ParseOutput(payloadJson, includeDict);
            var expectedPhonetic = item.GetProperty("expectedPhonetic").GetString();
            if (expectedPhonetic is null)
            {
                Assert.Null(dict);
            }
            else
            {
                Assert.NotNull(dict);
                Assert.Equal(expectedPhonetic, dict.Phonetic);
                Assert.Equal(item.GetProperty("expectedFirstPos").GetString(), dict.Senses[0].PartOfSpeech);
                Assert.Equal(item.GetProperty("expectedFirstMeaningCount").GetInt32(), dict.Senses[0].Meanings.Count);
            }
        }
    }

    [Fact]
    public void DictionaryService_IsWordLike_Matches_Rules()
    {
        Assert.True(DictionaryService.IsWordLike("concurrency"));
        Assert.True(DictionaryService.IsWordLike("C++"));
        Assert.True(DictionaryService.IsWordLike("don't"));
        Assert.True(DictionaryService.IsWordLike("虚拟内存"));
        Assert.False(DictionaryService.IsWordLike("memory management"));
        Assert.False(DictionaryService.IsWordLike("12345"));
        Assert.False(DictionaryService.IsWordLike("   "));
        Assert.False(DictionaryService.IsWordLike(new string('a', 33)));
    }

    [Fact]
    public void Ldfy_MakeBody_And_Parse_Work_For_Int_And_String_Codes()
    {
        var deeplBody = LdfyTranslateProvider.MakeBody("hello", "zh-CN", "en", LdfyEngine.DeepL);
        Assert.Equal("zh", deeplBody.SourceLang);
        Assert.Equal("1", deeplBody.Type);
        Assert.Equal("quality_optimized", deeplBody.DeeplType);

        var baiduBody = LdfyTranslateProvider.MakeBody("hello", null, "zh-TW", LdfyEngine.Baidu);
        Assert.Equal("auto", baiduBody.SourceLang);
        Assert.Equal("zh", baiduBody.TargetLang);
        Assert.Equal("3", baiduBody.Type);
        Assert.Null(baiduBody.DeeplType);

        Assert.Equal("你好", LdfyTranslateProvider.Parse("""{"code":200,"data":{"translatedText":"你好"}}"""));
        Assert.Equal("hello", LdfyTranslateProvider.Parse("""{"code":"200","data":{"translatedText":"hello"}}"""));

        var ex = Assert.Throws<TranslationException>(() =>
            LdfyTranslateProvider.Parse("""{"code":500,"data":{"translatedText":"err"}}"""));
        Assert.Equal(TranslationErrorKind.Network, ex.Kind);
    }

    [Fact]
    public void MyMemory_Chunks_And_Filters_Quota_Errors()
    {
        var longText = string.Join(" ", Enumerable.Repeat("virtual memory sentence.", 40));
        var chunks = MyMemoryProvider.SplitChunks(longText, 480);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Length <= 480));
        Assert.Equal(longText, string.Concat(chunks));

        var ex = Assert.Throws<TranslationException>(() =>
            MyMemoryProvider.Parse("""{"responseData":{"translatedText":"MYMEMORY WARNING: YOU USED ALL AVAILABLE FREE TRANSLATIONS FOR TODAY"},"responseStatus":200}"""));
        Assert.Equal(TranslationErrorKind.InvalidResponse, ex.Kind);
    }
}
