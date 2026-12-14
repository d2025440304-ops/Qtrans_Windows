using QuickTranslate.App.Core.Policies;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class ClipboardSafetyPolicyTests
{
    [Fact]
    public void Constants_MatchSpec()
    {
        Assert.Equal(2 * 1024 * 1024, ClipboardSafetyPolicy.MaxFormatBytes);
        Assert.Equal(6, ClipboardSafetyPolicy.OpenRetryCount);
        Assert.Equal(5, ClipboardSafetyPolicy.OpenRetryDelayMs);

        Assert.Equal(
            ["CanIncludeInClipboardHistory", "CanUploadToCloudClipboard", "ExcludeClipboardContentFromMonitorProcessing"],
            ClipboardSafetyPolicy.PrivacyMarkerFormatNames);
    }

    [Theory]
    [InlineData(ClipboardSafetyPolicy.CfBitmap)]
    [InlineData(ClipboardSafetyPolicy.CfMetafilePict)]
    [InlineData(ClipboardSafetyPolicy.CfPalette)]
    [InlineData(ClipboardSafetyPolicy.CfEnhMetafile)]
    [InlineData(ClipboardSafetyPolicy.CfOwnerDisplay)]
    [InlineData(ClipboardSafetyPolicy.CfHDrop)]
    [InlineData(9999u)] // Non-whitelisted unknown format
    public void UnsafeFormats_AbortBeforeInvokingGlobalSize(uint formatId)
    {
        var globalSizeCalled = false;

        var abort = ClipboardSafetyPolicy.ShouldAbortFormat(
            formatId,
            registeredFormatName: null,
            hasDataHandle: true,
            getGlobalSizeBytes: () =>
            {
                globalSizeCalled = true;
                return 64;
            });

        Assert.True(abort);
        Assert.False(globalSizeCalled);
    }

    [Fact]
    public void DelayedRendering_AbortsBeforeInvokingGlobalSize()
    {
        var globalSizeCalled = false;

        var abort = ClipboardSafetyPolicy.ShouldAbortFormat(
            ClipboardSafetyPolicy.CfUnicodeText,
            registeredFormatName: null,
            hasDataHandle: false,
            getGlobalSizeBytes: () =>
            {
                globalSizeCalled = true;
                return 64;
            });

        Assert.True(abort);
        Assert.False(globalSizeCalled);
    }

    [Theory]
    [InlineData(ClipboardSafetyPolicy.CfText, null)]
    [InlineData(ClipboardSafetyPolicy.CfOemText, null)]
    [InlineData(ClipboardSafetyPolicy.CfUnicodeText, null)]
    [InlineData(ClipboardSafetyPolicy.CfLocale, null)]
    [InlineData(49321u, "HTML Format")]
    [InlineData(49322u, "Rich Text Format")]
    public void SafeWhitelistedFormats_AllowedUnder2MBAndAbortedOver2MB(uint formatId, string? name)
    {
        Assert.False(ClipboardSafetyPolicy.ShouldAbortFormat(
            formatId, name, hasDataHandle: true, globalSizeBytes: ClipboardSafetyPolicy.MaxFormatBytes));

        Assert.True(ClipboardSafetyPolicy.ShouldAbortFormat(
            formatId, name, hasDataHandle: true, globalSizeBytes: ClipboardSafetyPolicy.MaxFormatBytes + 1));
    }
}
