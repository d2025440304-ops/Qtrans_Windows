using System.Text.Json;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class TranslationCasesFixtureTests
{
    private sealed record TranslationCasesFile(
        int SchemaVersion,
        List<CategoryItem> Categories,
        List<TranslationCaseItem> Cases);

    private sealed record CategoryItem(string Id, string Name, string Note);

    private sealed record TranslationCaseItem(
        string Id,
        string Category,
        string Mode,
        string SourceText,
        string SourceLanguage,
        string TargetLanguage,
        List<string> MustPreserve,
        List<string> ExpectedKeywords);

    private static TranslationCasesFile LoadFixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "translation_cases.json");
        var json = File.ReadAllText(path);
        var fixture = JsonSerializer.Deserialize<TranslationCasesFile>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });
        Assert.NotNull(fixture);
        return fixture;
    }

    [Fact]
    public void TranslationCases_Has_Expected_26_Cases_And_12_Categories()
    {
        var fixture = LoadFixture();

        Assert.Equal(1, fixture.SchemaVersion);
        Assert.Equal(12, fixture.Categories.Count);
        Assert.Equal(26, fixture.Cases.Count);

        var categoryIds = fixture.Categories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(fixture.Cases, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Id));
            Assert.Contains(c.Category, categoryIds);
            Assert.False(string.IsNullOrWhiteSpace(c.SourceText));
            Assert.False(string.IsNullOrWhiteSpace(c.SourceLanguage));
            Assert.False(string.IsNullOrWhiteSpace(c.TargetLanguage));
            Assert.NotNull(c.MustPreserve);
            Assert.NotNull(c.ExpectedKeywords);
        });
    }

    [Fact]
    public void TranslationCases_LanguageDetector_And_SlangExpander_Parity()
    {
        var fixture = LoadFixture();
        var detector = new OfflineLanguageDetector();
        var expander = new SlangExpander();

        foreach (var item in fixture.Cases)
        {
            if (item.SourceLanguage == "en")
            {
                Assert.Equal("en", detector.Detect(item.SourceText));
            }
            else if (item.SourceLanguage == "zh")
            {
                Assert.Equal("zh-CN", detector.Detect(item.SourceText));
                // Non-English text must never be mutated by SlangExpander
                Assert.Equal(item.SourceText, expander.Expand(item.SourceText));
            }
            else if (item.SourceLanguage == "cpp")
            {
                Assert.Equal(item.SourceText, expander.Expand(item.SourceText));
            }
        }
    }

    [Fact]
    public void TranslationCases_DictionaryService_IsWordLike_Matches_WordMode_And_Rejects_Whitespace_Or_Overlong()
    {
        var fixture = LoadFixture();

        foreach (var item in fixture.Cases)
        {
            if (item.Mode == "word")
            {
                Assert.True(DictionaryService.IsWordLike(item.SourceText));
            }
            else if (item.SourceText.Trim().Length > 32 || item.SourceText.Trim().Any(char.IsWhiteSpace))
            {
                Assert.False(DictionaryService.IsWordLike(item.SourceText));
            }
        }
    }

    [Fact]
    public void TranslationCases_GoogleUrl_And_MyMemoryChunks_Handle_All_26_Cases()
    {
        var fixture = LoadFixture();

        foreach (var item in fixture.Cases)
        {
            var includeDict = item.Mode == "word";
            var target = item.TargetLanguage == "zh" ? "zh-CN" : item.TargetLanguage;
            var source = item.SourceLanguage is "cpp" ? null : (item.SourceLanguage == "zh" ? "zh-CN" : item.SourceLanguage);

            var url = GoogleTranslateProvider.MakeUrl(item.SourceText, source, target, includeDict);
            var query = url.Query;

            Assert.Contains("dt=t", query);
            if (includeDict)
            {
                Assert.Contains("dt=bd", query);
                Assert.Contains("dt=rm", query);
            }
            else
            {
                Assert.DoesNotContain("dt=bd", query);
                Assert.DoesNotContain("dt=rm", query);
            }

            if (item.SourceText.Contains("++", StringComparison.Ordinal))
            {
                Assert.Contains("%2B%2B", query);
            }

            var chunks = MyMemoryProvider.SplitChunks(item.SourceText, MyMemoryProvider.DefaultChunkLength);
            Assert.NotEmpty(chunks);
            Assert.All(chunks, chunk => Assert.True(chunk.Length <= MyMemoryProvider.DefaultChunkLength));
            Assert.Equal(item.SourceText, string.Concat(chunks));
        }
    }
}
