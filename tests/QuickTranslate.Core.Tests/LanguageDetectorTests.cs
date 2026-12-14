using System.Text.Json;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class LanguageDetectorTests
{
    private sealed record DetectFixture(List<DetectCase> Cases);
    private sealed record DetectCase(string Text, string? Expected);

    [Fact]
    public void Detects_All_Shared_Fixture_Languages()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "language-detect-cases.json");
        var json = File.ReadAllText(path);
        var fixture = JsonSerializer.Deserialize<DetectFixture>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });

        Assert.NotNull(fixture);
        Assert.NotEmpty(fixture.Cases);

        var detector = new OfflineLanguageDetector();
        foreach (var item in fixture.Cases)
        {
            Assert.Equal(item.Expected, detector.Detect(item.Text));
        }
    }

    [Theory]
    [InlineData("programming language compiler", "en")]
    [InlineData("programmation ordinateur logiciel", "fr")]
    [InlineData("Entwicklung Umgebung Programmierung", "de")]
    [InlineData("programacion computadora software", "es")]
    [InlineData("programmazione computer sviluppo", "it")]
    [InlineData("programacao computador desenvolvimento", "pt")]
    public void Trigrams_Disambiguate_Latin_Languages_Without_Diacritics_Or_Stopwords(string text, string expected)
    {
        var detector = new OfflineLanguageDetector();
        Assert.Equal(expected, detector.Detect(text));
    }

    [Theory]
    [InlineData("页面设置与内存方面", "zh-CN")]
    [InlineData("系统关系设置", "zh-CN")]
    [InlineData("這裏邊發現數據庫網絡", "zh-TW")]
    [InlineData("繁體中文測試與記憶體管理", "zh-TW")]
    public void Traditional_And_Simplified_Chinese_Markers_Resolve_Accurately(string text, string expected)
    {
        var detector = new OfflineLanguageDetector();
        Assert.Equal(expected, detector.Detect(text));
    }

    [Fact]
    public void ContainsCjk_Handles_Chinese_Mixed_And_Ascii()
    {
        Assert.True(OfflineLanguageDetector.ContainsCjk("虚拟内存"));
        Assert.True(OfflineLanguageDetector.ContainsCjk("使用 std::vector 管理动态数组"));
        Assert.False(OfflineLanguageDetector.ContainsCjk("virtual memory"));
        Assert.False(OfflineLanguageDetector.ContainsCjk(""));
    }
}
