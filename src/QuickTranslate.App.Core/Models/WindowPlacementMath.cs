using QuickTranslate.App.Core.Contracts;

namespace QuickTranslate.App.Core.Models;

/// <summary>
/// 混合 DPI 显示器工作区物理像素定位与左右布局扩宽数学。
/// </summary>
public static class WindowPlacementMath
{
    public const double DefaultWidthDip = 468.0;
    public const double DefaultHeightDip = 368.0;
    public const double MinWidthDip = 440.0;
    public const double MaxWidthDip = 1400.0;
    public const double MinHeightDip = 360.0;
    public const double MaxHeightDip = 1200.0;
    public const double HorizontalMinWidthDip = 600.0;
    public const double HorizontalExpandedWidthDip = 680.0;
    public const double VerticalCenterOffsetDip = 12.0;

    /// <summary>
    /// 计算浮窗在目标显示器工作区上的物理像素矩形：
    /// 水平居中、垂直居中偏上 12 DIP（Win32 Y 轴向下，故减去 round(12 * dpiScale)），并钳制在工作区内。
    /// </summary>
    public static PixelRect ComputePlacement(
        MonitorWorkArea workArea,
        double desiredDipWidth,
        double desiredDipHeight,
        string? panelLayout = null)
    {
        var dpiScale = SanitizeDpiScale(workArea.DpiScale);
        var dipW = ClampDipWidth(desiredDipWidth);
        var dipH = ClampDipHeight(desiredDipHeight);

        if (string.Equals(panelLayout, "horizontal", StringComparison.OrdinalIgnoreCase) &&
            dipW < HorizontalMinWidthDip)
        {
            dipW = HorizontalExpandedWidthDip;
        }

        var workW = workArea.PixelWidth;
        var workH = workArea.PixelHeight;

        var pxW = Math.Min((int)Math.Round(dipW * dpiScale), workW);
        var pxH = Math.Min((int)Math.Round(dipH * dpiScale), workH);

        var pxX = workArea.PixelLeft + (workW - pxW) / 2;
        var pxY = workArea.PixelTop + (workH - pxH) / 2 - (int)Math.Round(VerticalCenterOffsetDip * dpiScale);

        var maxX = Math.Max(workArea.PixelLeft, workArea.PixelRight - pxW);
        var maxY = Math.Max(workArea.PixelTop, workArea.PixelBottom - pxH);

        pxX = Math.Clamp(pxX, workArea.PixelLeft, maxX);
        pxY = Math.Clamp(pxY, workArea.PixelTop, maxY);

        return new PixelRect(pxX, pxY, pxW, pxH);
    }

    /// <summary>
    /// 保持当前窗口水平中心点不变扩宽/调整宽度，并钳制在显示器工作区内。
    /// </summary>
    public static PixelRect ResizeWidthKeepingCenter(
        PixelRect currentRect,
        double targetDipWidth,
        MonitorWorkArea workArea)
    {
        var dpiScale = SanitizeDpiScale(workArea.DpiScale);
        var clampedDipW = ClampDipWidth(targetDipWidth);

        var workW = workArea.PixelWidth;
        var workH = workArea.PixelHeight;

        var newPxW = Math.Min((int)Math.Round(clampedDipW * dpiScale), workW);
        var pxH = Math.Min(Math.Max(0, currentRect.Height), workH);

        var newX = (int)Math.Round(currentRect.X + (currentRect.Width - newPxW) / 2.0);
        var maxX = Math.Max(workArea.PixelLeft, workArea.PixelRight - newPxW);
        newX = Math.Clamp(newX, workArea.PixelLeft, maxX);

        var maxY = Math.Max(workArea.PixelTop, workArea.PixelBottom - pxH);
        var newY = Math.Clamp(currentRect.Y, workArea.PixelTop, maxY);

        return new PixelRect(newX, newY, newPxW, pxH);
    }

    public static double ClampDipWidth(double dipWidth) =>
        double.IsFinite(dipWidth)
            ? Math.Clamp(dipWidth, MinWidthDip, MaxWidthDip)
            : DefaultWidthDip;

    public static double ClampDipHeight(double dipHeight) =>
        double.IsFinite(dipHeight)
            ? Math.Clamp(dipHeight, MinHeightDip, MaxHeightDip)
            : DefaultHeightDip;

    private static double SanitizeDpiScale(double dpiScale) =>
        double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
}
