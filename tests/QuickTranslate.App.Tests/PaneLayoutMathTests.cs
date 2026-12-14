using QuickTranslate.App.Core.Models;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class PaneLayoutMathTests
{
    [Fact]
    public void TwoPaneHeights_SumExactlyAndRespectMinimums()
    {
        var heights = PaneLayoutMath.ResolveHeights(
            usableHeight: 400,
            hasDictionary: false,
            sourceFraction: 0.38,
            translationFraction: 0.36);

        Assert.InRange(Math.Abs((heights.Source + heights.Translation) - 400), 0, 0.001);
        Assert.Equal(0, heights.Dictionary);
        Assert.True(heights.Source >= PaneLayoutMath.MinSourceHeight);
        Assert.True(heights.Translation >= PaneLayoutMath.MinTranslationHeight);
    }

    [Fact]
    public void ThreePaneHeights_SumExactlyAndRespectMinimums()
    {
        var heights = PaneLayoutMath.ResolveHeights(
            usableHeight: 360,
            hasDictionary: true,
            sourceFraction: 0.38,
            translationFraction: 0.36);

        Assert.InRange(Math.Abs((heights.Source + heights.Translation + heights.Dictionary) - 360), 0, 0.001);
        Assert.True(heights.Source >= PaneLayoutMath.MinSourceHeight);
        Assert.True(heights.Translation >= PaneLayoutMath.MinTranslationHeight);
        Assert.True(heights.Dictionary >= PaneLayoutMath.MinDictionaryHeight);
    }

    [Fact]
    public void CompactWindow_ScalesProportionallyWithoutOverflow()
    {
        var heights = PaneLayoutMath.ResolveHeights(
            usableHeight: 150,
            hasDictionary: true,
            sourceFraction: 0.5,
            translationFraction: 0.5);

        Assert.InRange(Math.Abs((heights.Source + heights.Translation + heights.Dictionary) - 150), 0, 0.001);
        Assert.True(heights.Source > 0);
        Assert.True(heights.Translation > 0);
        Assert.True(heights.Dictionary > 0);
    }

    [Fact]
    public void SanitizedFraction_RejectsNaNInfinityAndOutOfRange()
    {
        Assert.Equal(0.38, PaneLayoutMath.SanitizedFraction(double.NaN, 0.38));
        Assert.Equal(0.38, PaneLayoutMath.SanitizedFraction(double.PositiveInfinity, 0.38));
        Assert.Equal(0.38, PaneLayoutMath.SanitizedFraction(-0.2, 0.38));
        Assert.Equal(0.38, PaneLayoutMath.SanitizedFraction(1.2, 0.38));
        Assert.Equal(0.38, PaneLayoutMath.SanitizedFraction(0.05, 0.38));
        Assert.Equal(0.38, PaneLayoutMath.SanitizedFraction(0.95, 0.38));
        Assert.Equal(0.45, PaneLayoutMath.SanitizedFraction(0.45, 0.38));
    }

    [Fact]
    public void DragFractions_ClampWithinMinAndMaxBounds()
    {
        var topClamped = PaneLayoutMath.UpdatedSourceFraction(
            startFraction: 0.4,
            deltaY: -500,
            usableHeight: 400,
            hasDictionary: false);
        Assert.InRange(Math.Abs(topClamped - (PaneLayoutMath.MinSourceHeight / 400.0)), 0, 0.001);

        var bottomClamped = PaneLayoutMath.UpdatedSourceFraction(
            startFraction: 0.4,
            deltaY: 500,
            usableHeight: 400,
            hasDictionary: true);
        var maxSource = (400.0 - PaneLayoutMath.MinTranslationHeight - PaneLayoutMath.MinDictionaryHeight) / 400.0;
        Assert.InRange(Math.Abs(bottomClamped - maxSource), 0, 0.001);

        var transClamped = PaneLayoutMath.UpdatedTranslationFraction(
            startFraction: 0.35,
            deltaY: 500,
            usableHeight: 400,
            sourceHeight: 120);
        var maxTrans = (400.0 - 120.0 - PaneLayoutMath.MinDictionaryHeight) / 400.0;
        Assert.InRange(Math.Abs(transClamped - maxTrans), 0, 0.001);
    }

    [Fact]
    public void ResolveWidths_SumsToUsableAndRespectsMinimums()
    {
        var widths = PaneLayoutMath.ResolveWidths(800, 0.5);
        Assert.InRange(Math.Abs((widths.Translation + widths.Source) - 800), 0, 0.001);
        Assert.InRange(Math.Abs(widths.Translation - 400), 0, 0.001);
        Assert.InRange(Math.Abs(widths.Source - 400), 0, 0.001);

        var clamped = PaneLayoutMath.ResolveWidths(500, 0.9);
        Assert.True(clamped.Translation <= 500 - PaneLayoutMath.MinSourceWidth);
        Assert.True(clamped.Source >= PaneLayoutMath.MinSourceWidth);

        var tiny = PaneLayoutMath.ResolveWidths(160, 0.5);
        Assert.InRange(Math.Abs((tiny.Translation + tiny.Source) - 160), 0, 0.001);
        Assert.True(tiny.Translation > 0 && tiny.Source > 0);
    }

    [Fact]
    public void UpdatedHorizontalTranslationFraction_ClampsCorrectly()
    {
        var moved = PaneLayoutMath.UpdatedHorizontalTranslationFraction(0.5, 100, 800);
        Assert.InRange(Math.Abs(moved - 0.625), 0, 0.001);

        var clamped = PaneLayoutMath.UpdatedHorizontalTranslationFraction(0.5, 10000, 800);
        var maxFraction = (800.0 - PaneLayoutMath.MinSourceWidth) / 800.0;
        Assert.InRange(Math.Abs(clamped - maxFraction), 0, 0.001);
    }

    [Fact]
    public void ResolveHorizontalDictionaryHeight_ClampsBetweenMinAndHalfUsable()
    {
        Assert.Equal(0, PaneLayoutMath.ResolveHorizontalDictionaryHeight(0));
        Assert.Equal(72, PaneLayoutMath.ResolveHorizontalDictionaryHeight(120));
        Assert.InRange(Math.Abs(PaneLayoutMath.ResolveHorizontalDictionaryHeight(400) - 112), 0, 0.001);
    }

    [Fact]
    public void FormatPhonetic_WrapsBareOnly()
    {
        Assert.Equal("/həˈlō/", PaneLayoutMath.FormatPhonetic("həˈlō"));
        Assert.Equal("/rən/", DirectionCycle.FormatPhonetic("/rən/"));
        Assert.Equal("[kənˈkərənsē]", DirectionCycle.FormatPhonetic("[kənˈkərənsē]"));
        Assert.Equal("", DirectionCycle.FormatPhonetic("   "));
        Assert.Equal("", DirectionCycle.FormatPhonetic(null));
    }
}
