using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class WindowPlacementMathTests
{
    [Fact]
    public void ComputePlacement_YAxisInvertsUpwardOffset_Minus12TimesDpiScale()
    {
        // Win32 Y points downward: "12 DIP above visual center" MUST subtract round(12 * dpiScale).
        var workArea = new MonitorWorkArea(0, 0, 1920, 1040, 1.0);
        var rect = WindowPlacementMath.ComputePlacement(workArea, 468, 368, "vertical");

        Assert.Equal(468, rect.Width);
        Assert.Equal(368, rect.Height);
        Assert.Equal((1920 - 468) / 2, rect.X);
        Assert.Equal((1040 - 368) / 2 - 12, rect.Y);
    }

    [Theory]
    [InlineData(1.0, 468, 368, 12)]
    [InlineData(1.25, 585, 460, 15)]
    [InlineData(1.5, 702, 552, 18)]
    [InlineData(2.0, 936, 736, 24)]
    public void ComputePlacement_MixedDpiScalesCorrectly(
        double dpiScale,
        int expectedWidth,
        int expectedHeight,
        int expectedYOffset)
    {
        // Secondary monitor to the left with negative coordinates
        var workArea = new MonitorWorkArea(-2560, 0, 0, 1400, dpiScale);
        var rect = WindowPlacementMath.ComputePlacement(workArea, 468, 368, "vertical");

        Assert.Equal(expectedWidth, rect.Width);
        Assert.Equal(expectedHeight, rect.Height);

        var expectedX = -2560 + (2560 - expectedWidth) / 2;
        var expectedY = (1400 - expectedHeight) / 2 - expectedYOffset;
        Assert.Equal(expectedX, rect.X);
        Assert.Equal(expectedY, rect.Y);
    }

    [Fact]
    public void ComputePlacement_ClampsInsideTinyWorkArea()
    {
        var tinyMonitor = new MonitorWorkArea(100, 50, 500, 400, 1.0); // 400x350 physical
        var rect = WindowPlacementMath.ComputePlacement(tinyMonitor, 468, 368, "vertical");

        Assert.Equal(400, rect.Width);
        Assert.Equal(350, rect.Height);
        Assert.Equal(100, rect.X);
        Assert.Equal(50, rect.Y);
    }

    [Fact]
    public void ComputePlacement_HorizontalLayoutExpandsBelow600To680()
    {
        var workArea = new MonitorWorkArea(0, 0, 1920, 1040, 1.5);
        var expanded = WindowPlacementMath.ComputePlacement(workArea, 468, 368, "horizontal");
        Assert.Equal((int)Math.Round(680 * 1.5), expanded.Width);

        var kept = WindowPlacementMath.ComputePlacement(workArea, 720, 368, "horizontal");
        Assert.Equal((int)Math.Round(720 * 1.5), kept.Width);
    }

    [Fact]
    public void ResizeWidthKeepingCenter_PreservesCenterXAndClampsToWorkArea()
    {
        var workArea = new MonitorWorkArea(0, 0, 1920, 1040, 1.0);
        var initial = new PixelRect(726, 324, 468, 368); // center X = 960

        var widened = WindowPlacementMath.ResizeWidthKeepingCenter(initial, 680, workArea);
        Assert.Equal(680, widened.Width);
        Assert.Equal(368, widened.Height);
        Assert.Equal(324, widened.Y);
        Assert.Equal(960 - 340, widened.X);

        // Near right edge: clamps X inside work area
        var nearRightEdge = new PixelRect(1450, 324, 468, 368);
        var clamped = WindowPlacementMath.ResizeWidthKeepingCenter(nearRightEdge, 680, workArea);
        Assert.True(clamped.X + clamped.Width <= workArea.PixelRight);
        Assert.True(clamped.X >= workArea.PixelLeft);
    }
}
