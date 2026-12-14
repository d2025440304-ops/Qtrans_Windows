using QuickTranslate.App.Core.Policies;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class SelectionGuardTests
{
    [Fact]
    public void ShouldFillSelection_RequiresEmptyInputAndWithinMaxAge()
    {
        Assert.True(SelectionGuard.ShouldFillSelection("", TimeSpan.Zero));
        Assert.True(SelectionGuard.ShouldFillSelection("  \n\t ", TimeSpan.FromSeconds(0.5)));
        Assert.True(SelectionGuard.ShouldFillSelection("", TimeSpan.FromSeconds(1.5)));
        Assert.False(SelectionGuard.ShouldFillSelection("typed", TimeSpan.Zero));
        Assert.False(SelectionGuard.ShouldFillSelection("", TimeSpan.FromSeconds(1.501)));
    }

    [Fact]
    public void Truncate_CapsAt5000WithoutSplittingSurrogatePairs()
    {
        var shortText = "hello";
        Assert.Equal(shortText, SelectionGuard.Truncate(shortText));
        Assert.Equal("", SelectionGuard.Truncate(null));

        var exact = new string('a', SelectionGuard.MaxSelectionLength);
        Assert.Equal(5000, SelectionGuard.Truncate(exact + "extra").Length);

        // Put a UTF-16 surrogate pair straddling index 4999..5000 (emoji 😀 = 2 chars)
        var straddling = new string('a', 4999) + "😀tail";
        var truncated = SelectionGuard.Truncate(straddling);
        Assert.Equal(4999, truncated.Length);
        Assert.False(char.IsHighSurrogate(truncated[^1]));
    }

    [Fact]
    public void CanRunClipboardFallback_EnforcesAllFiveGuards()
    {
        Assert.True(SelectionGuard.CanRunClipboardFallback(
            autoReadSelection: true,
            enableClipboardFallback: true,
            isElevatedTarget: false,
            isDenyListedProcess: false,
            uiaText: null));

        Assert.True(SelectionGuard.CanRunClipboardFallback(true, true, false, false, "   "));

        Assert.False(SelectionGuard.CanRunClipboardFallback(false, true, false, false, null));
        Assert.False(SelectionGuard.CanRunClipboardFallback(true, false, false, false, null));
        Assert.False(SelectionGuard.CanRunClipboardFallback(true, true, true, false, null));
        Assert.False(SelectionGuard.CanRunClipboardFallback(true, true, false, true, null));
        Assert.False(SelectionGuard.CanRunClipboardFallback(true, true, false, false, "already captured"));
    }
}
