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

    [Fact]
    public void ContainsCjk_Handles_Chinese_And_Ascii()
    {
        Assert.True(OfflineLanguageDetector.ContainsCjk("虚拟内存"));
        Assert.False(OfflineLanguageDetector.ContainsCjk("virtual memory"));
    }
}
