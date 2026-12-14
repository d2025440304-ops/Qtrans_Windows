using QuickTranslate.App.Core.Policies;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class ForegroundPolicyEvaluatorTests
{
    [Theory]
    [InlineData("windowsterminal")]
    [InlineData("openconsole")]
    [InlineData("cmd")]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    [InlineData("mintty")]
    [InlineData("wezterm-gui")]
    [InlineData("alacritty")]
    [InlineData("conemu64")]
    [InlineData("conemu")]
    [InlineData("tabby")]
    [InlineData("hyper")]
    [InlineData("putty")]
    [InlineData("xshell")]
    [InlineData("securecrt")]
    [InlineData("mstsc")]
    [InlineData("vmware-vmx")]
    public void BuiltInDenyList_ContainsAll17ProtectedProcesses(string process)
    {
        Assert.Equal(17, ForegroundPolicyEvaluator.BuiltInDenyList.Count);
        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked(process));
        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked($"{process.ToUpperInvariant()}.EXE"));
        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked($@"C:\Program Files\App\{process}.exe"));
    }

    [Fact]
    public void NormalizesPathsCaseAndExeSuffix_AcrossWindowsAndUnixSeparators()
    {
        Assert.Equal("cmd", ForegroundPolicyEvaluator.NormalizeProcessName(@"  C:\Windows\System32\CMD.EXE  "));
        Assert.Equal("wezterm-gui", ForegroundPolicyEvaluator.NormalizeProcessName("/usr/bin/wezterm-gui"));
        Assert.Null(ForegroundPolicyEvaluator.NormalizeProcessName("   "));
        Assert.Null(ForegroundPolicyEvaluator.NormalizeProcessName(null));
        Assert.Null(ForegroundPolicyEvaluator.NormalizeProcessName(".exe"));
    }

    [Fact]
    public void NullOrEmptyProcess_ConservativelyBlocksFallback()
    {
        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked(null));
        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked(""));
        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked("   "));
    }

    [Fact]
    public void UserDenyList_BlocksMatchingProcessRegardlessOfCaseOrExe()
    {
        var userDeny = new[] { @"C:\Tools\CustomShell.exe", "  anotherTerm  " };

        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked("customshell", userDeny));
        Assert.True(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked("AnotherTerm.EXE", userDeny));
        Assert.False(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked("notepad.exe", userDeny));
        Assert.False(ForegroundPolicyEvaluator.IsClipboardFallbackBlocked("chrome.exe", userDeny));
    }

    [Theory]
    [InlineData(1u, false)] // QUNS_NOT_PRESENT
    [InlineData(2u, true)]  // QUNS_BUSY
    [InlineData(3u, true)]  // QUNS_RUNNING_D3D_FULL_SCREEN
    [InlineData(4u, true)]  // QUNS_PRESENTATION_MODE
    [InlineData(5u, false)] // QUNS_ACCEPTS_NOTIFICATIONS
    [InlineData(6u, false)] // QUNS_QUIET_TIME
    [InlineData(7u, false)] // QUNS_APP
    [InlineData(0u, false)]
    public void IsFullscreenState_MatchesQunsFlags(uint quns, bool expected)
    {
        Assert.Equal(expected, ForegroundPolicyEvaluator.IsFullscreenState(quns));
    }
}
