using System.Text.Json;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class SlangExpanderTests
{
    private sealed record SlangFixture(List<SlangCase> Cases);
    private sealed record SlangCase(string Input, string Expected);

    [Fact]
    public void Expands_All_Shared_Fixture_Cases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "slang-cases.json");
        var json = File.ReadAllText(path);
        var fixture = JsonSerializer.Deserialize<SlangFixture>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });

        Assert.NotNull(fixture);
        Assert.True(fixture.Cases.Count >= 60);

        var expander = new SlangExpander();
        foreach (var item in fixture.Cases)
        {
            Assert.Equal(item.Expected, expander.Expand(item.Input));
        }
    }

    [Fact]
    public void Does_Not_Corrupt_Substrings_Or_Alphanumeric_Tokens()
    {
        var expander = new SlangExpander();
        Assert.Equal("guest", expander.Expand("guest"));
        Assert.Equal("u2", expander.Expand("u2"));
        Assert.Equal("r2d2", expander.Expand("r2d2"));
    }

    [Fact]
    public void Two_Word_Phrases_Do_Not_Merge_Across_Newlines_Or_Punctuation()
    {
        var expander = new SlangExpander();
        Assert.Equal("thanks\nyou", expander.Expand("thx\nu"));
        Assert.Equal("thanks, you", expander.Expand("thx, u"));
    }
}
