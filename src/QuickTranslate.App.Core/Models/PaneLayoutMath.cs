namespace QuickTranslate.App.Core.Models;

public readonly record struct PaneHeights(double Source, double Translation, double Dictionary);

public readonly record struct PaneWidths(double Translation, double Source);

/// <summary>
/// 翻译面板分栏纯几何与比例计算（1:1 复刻 macOS PaneLayout.swift）。
/// </summary>
public static class PaneLayoutMath
{
    public const double DefaultSourceFraction = 0.38;
    public const double DefaultTranslationFraction = 0.36;
    public const double DefaultHorizontalTranslationFraction = 0.50;

    public const double MinSourceHeight = 76;
    public const double MinTranslationHeight = 76;
    public const double MinDictionaryHeight = 72;
    public const double MinSourceWidth = 160;
    public const double MinTranslationWidth = 160;
    public const double DividerSize = 14;

    public static double SanitizedFraction(double value, double fallback)
    {
        if (!double.IsFinite(value) || value <= 0.05 || value >= 0.95)
        {
            return fallback;
        }

        return value;
    }

    public static PaneHeights ResolveHeights(
        double usableHeight,
        bool hasDictionary,
        double sourceFraction,
        double translationFraction)
    {
        var total = double.IsFinite(usableHeight) ? Math.Max(usableHeight, 0) : 0;
        if (total <= 0)
        {
            return new PaneHeights(0, 0, 0);
        }

        var safeSource = SanitizedFraction(sourceFraction, DefaultSourceFraction);
        var safeTranslation = SanitizedFraction(translationFraction, DefaultTranslationFraction);

        if (!hasDictionary)
        {
            var minSum2 = MinSourceHeight + MinTranslationHeight;
            if (total <= minSum2)
            {
                var scale = total / minSum2;
                var scaledSource = MinSourceHeight * scale;
                return new PaneHeights(scaledSource, total - scaledSource, 0);
            }

            var maxSource2 = total - MinTranslationHeight;
            var source2 = Clamp(safeSource * total, MinSourceHeight, maxSource2);
            return new PaneHeights(source2, total - source2, 0);
        }

        var minSum3 = MinSourceHeight + MinTranslationHeight + MinDictionaryHeight;
        if (total <= minSum3)
        {
            var scale = total / minSum3;
            var scaledSource = MinSourceHeight * scale;
            var scaledTranslation = MinTranslationHeight * scale;
            return new PaneHeights(scaledSource, scaledTranslation, total - scaledSource - scaledTranslation);
        }

        var maxSource3 = total - MinTranslationHeight - MinDictionaryHeight;
        var source3 = Clamp(safeSource * total, MinSourceHeight, maxSource3);

        var remainingAfterSource = total - source3;
        var maxTranslation = remainingAfterSource - MinDictionaryHeight;
        var translation3 = Clamp(safeTranslation * total, MinTranslationHeight, maxTranslation);
        var dictionary = Math.Max(total - source3 - translation3, 0);

        return new PaneHeights(source3, translation3, dictionary);
    }

    public static double UpdatedSourceFraction(
        double startFraction,
        double deltaY,
        double usableHeight,
        bool hasDictionary)
    {
        if (!double.IsFinite(usableHeight) || usableHeight <= 0)
        {
            return SanitizedFraction(startFraction, DefaultSourceFraction);
        }

        var trailingMin = hasDictionary ? (MinTranslationHeight + MinDictionaryHeight) : MinTranslationHeight;
        var minFraction = MinSourceHeight / usableHeight;
        var maxFraction = Math.Max(usableHeight - trailingMin, MinSourceHeight) / usableHeight;
        var raw = startFraction + (deltaY / usableHeight);
        return Clamp(raw, minFraction, maxFraction);
    }

    public static double UpdatedTranslationFraction(
        double startFraction,
        double deltaY,
        double usableHeight,
        double sourceHeight)
    {
        if (!double.IsFinite(usableHeight) || usableHeight <= 0)
        {
            return SanitizedFraction(startFraction, DefaultTranslationFraction);
        }

        var remaining = Math.Max(usableHeight - sourceHeight, MinTranslationHeight);
        var maxTranslationHeight = Math.Max(remaining - MinDictionaryHeight, MinTranslationHeight);
        var minFraction = MinTranslationHeight / usableHeight;
        var maxFraction = maxTranslationHeight / usableHeight;
        var raw = startFraction + (deltaY / usableHeight);
        return Clamp(raw, minFraction, maxFraction);
    }

    public static PaneWidths ResolveWidths(double usableWidth, double translationFraction)
    {
        var total = double.IsFinite(usableWidth) ? Math.Max(usableWidth, 0) : 0;
        if (total <= 0)
        {
            return new PaneWidths(0, 0);
        }

        var safe = SanitizedFraction(translationFraction, DefaultHorizontalTranslationFraction);
        var minSum = MinTranslationWidth + MinSourceWidth;
        if (total <= minSum)
        {
            var scale = total / minSum;
            var scaledTranslation = MinTranslationWidth * scale;
            return new PaneWidths(scaledTranslation, total - scaledTranslation);
        }

        var maxTranslation = total - MinSourceWidth;
        var translation = Clamp(safe * total, MinTranslationWidth, maxTranslation);
        return new PaneWidths(translation, total - translation);
    }

    public static double UpdatedHorizontalTranslationFraction(
        double startFraction,
        double deltaX,
        double usableWidth)
    {
        if (!double.IsFinite(usableWidth) || usableWidth <= 0)
        {
            return SanitizedFraction(startFraction, DefaultHorizontalTranslationFraction);
        }

        var minFraction = MinTranslationWidth / usableWidth;
        var maxFraction = Math.Max(usableWidth - MinSourceWidth, MinTranslationWidth) / usableWidth;
        var raw = startFraction + (deltaX / usableWidth);
        return Clamp(raw, minFraction, maxFraction);
    }

    public static double ResolveHorizontalDictionaryHeight(double usableHeight)
    {
        if (!double.IsFinite(usableHeight) || usableHeight <= 0)
        {
            return 0;
        }

        var min = MinDictionaryHeight;
        var max = Math.Max(usableHeight * 0.50, MinDictionaryHeight);
        return Clamp(usableHeight * 0.28, min, max);
    }

    public static string FormatPhonetic(string? raw) => DirectionCycle.FormatPhonetic(raw);

    private static double Clamp(double value, double minValue, double maxValue)
    {
        var upper = Math.Max(maxValue, minValue);
        return Math.Min(Math.Max(value, minValue), upper);
    }
}

/// <summary>
/// 词典音标展示辅助（对齐 macOS DirectionCycle.formattedPhonetic）。
/// </summary>
public static class DirectionCycle
{
    public static string FormatPhonetic(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if ((trimmed.StartsWith('/') && trimmed.EndsWith('/') && trimmed.Length >= 2) ||
            (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 2))
        {
            return trimmed;
        }

        return $"/{trimmed}/";
    }
}
