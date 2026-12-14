using QuickTranslate.App.Core.Policies;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class SingleInstanceLaunchGuardTests
{
    [Theory]
    [InlineData(new string[0], LaunchMode.Normal)]
    [InlineData(new[] { "--minimized" }, LaunchMode.Normal)]
    [InlineData(new[] { "--takeover" }, LaunchMode.Takeover)]
    [InlineData(new[] { "--TAKEOVER" }, LaunchMode.Takeover)]
    [InlineData(new[] { "--quit" }, LaunchMode.Quit)]
    [InlineData(new[] { "--takeover", "--quit" }, LaunchMode.Quit)]
    public void ParseLaunchMode_HandlesCliFlags(string[] args, LaunchMode expected)
    {
        Assert.Equal(expected, SingleInstanceLaunchGuard.ParseLaunchMode(args));
    }

    [Fact]
    public void IsTestHost_DetectsDotnetTestEnvironmentAndAssemblyNames()
    {
        Assert.True(SingleInstanceLaunchGuard.IsTestHost(
            new Dictionary<string, string?> { ["DOTNET_RUNNING_IN_TEST"] = "true" },
            "QuickTranslate.App"));

        Assert.True(SingleInstanceLaunchGuard.IsTestHost(
            new Dictionary<string, string?> { ["DOTNET_RUNNING_IN_TEST"] = "1" },
            "QuickTranslate.App"));

        Assert.True(SingleInstanceLaunchGuard.IsTestHost(
            new Dictionary<string, string?>(),
            "testhost"));

        Assert.True(SingleInstanceLaunchGuard.IsTestHost(
            new Dictionary<string, string?>(),
            "vstest.console"));

        Assert.False(SingleInstanceLaunchGuard.IsTestHost(
            new Dictionary<string, string?>(),
            "QuickTranslate.App"));

        Assert.False(SingleInstanceLaunchGuard.CanParticipateInTakeover(
            new Dictionary<string, string?> { ["DOTNET_RUNNING_IN_TEST"] = "true" },
            "testhost"));

        Assert.True(SingleInstanceLaunchGuard.CanParticipateInTakeover(
            new Dictionary<string, string?>(),
            "QuickTranslate.App"));
    }
}
