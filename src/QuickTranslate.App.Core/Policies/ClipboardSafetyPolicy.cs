namespace QuickTranslate.App.Core.Policies;

/// <summary>
/// 剪贴板安全快照与恢复策略（禁止 GDI/所有者句柄/文件/非白名单/延迟渲染/超大对象，附加 Win+V 隐私屏蔽标记）。
/// </summary>
public static class ClipboardSafetyPolicy
{
    public const int MaxFormatBytes = 2 * 1024 * 1024;
    public const int OpenRetryCount = 6;
    public const int OpenRetryDelayMs = 5;

    // Standard Win32 clipboard format IDs
    public const uint CfText = 1;
    public const uint CfBitmap = 2;
    public const uint CfMetafilePict = 3;
    public const uint CfOemText = 7;
    public const uint CfPalette = 9;
    public const uint CfUnicodeText = 13;
    public const uint CfEnhMetafile = 14;
    public const uint CfHDrop = 15;
    public const uint CfLocale = 16;
    public const uint CfOwnerDisplay = 0x0080;

    public const string HtmlFormatName = "HTML Format";
    public const string RtfFormatName = "Rich Text Format";

    public const string CanIncludeInClipboardHistoryFormat = "CanIncludeInClipboardHistory";
    public const string CanUploadToCloudClipboardFormat = "CanUploadToCloudClipboard";
    public const string ExcludeFromMonitorProcessingFormat = "ExcludeClipboardContentFromMonitorProcessing";

    public static IReadOnlyList<string> PrivacyMarkerFormatNames { get; } =
    [
        CanIncludeInClipboardHistoryFormat,
        CanUploadToCloudClipboardFormat,
        ExcludeFromMonitorProcessingFormat,
    ];

    public static IReadOnlyList<(string FormatName, uint DwordValue)> PrivacyMarkers { get; } =
    [
        (CanIncludeInClipboardHistoryFormat, 0u),
        (CanUploadToCloudClipboardFormat, 0u),
        (ExcludeFromMonitorProcessingFormat, 1u),
    ];

    public static bool IsGdiOrOwnerFormat(uint formatId) => formatId is
        CfBitmap or
        CfMetafilePict or
        CfPalette or
        CfEnhMetafile or
        CfOwnerDisplay;

    public static bool IsFileDropFormat(uint formatId) => formatId == CfHDrop;

    public static bool IsSafeWhitelistedFormat(uint formatId, string? registeredFormatName = null)
    {
        if (formatId is CfText or CfOemText or CfUnicodeText or CfLocale)
        {
            return true;
        }

        return string.Equals(registeredFormatName, HtmlFormatName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(registeredFormatName, RtfFormatName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 必须在调用 GlobalSize / GlobalLock 之前检查的立即中止条件：
    /// 非 HGLOBAL 的 GDI/Owner 格式、CF_HDROP 文件或任何非白名单格式。
    /// </summary>
    public static bool ShouldAbortFormatBeforeGlobalSize(uint formatId, string? registeredFormatName = null)
    {
        if (IsGdiOrOwnerFormat(formatId) || IsFileDropFormat(formatId))
        {
            return true;
        }

        return !IsSafeWhitelistedFormat(formatId, registeredFormatName);
    }

    /// <summary>
    /// 完整格式安全判定（严格按顺序：前置格式过滤 → 延迟渲染 hData == 0 → GlobalSize <= 2MB）。
    /// </summary>
    public static bool ShouldAbortFormat(
        uint formatId,
        string? registeredFormatName,
        bool hasDataHandle,
        Func<ulong> getGlobalSizeBytes)
    {
        if (ShouldAbortFormatBeforeGlobalSize(formatId, registeredFormatName))
        {
            return true;
        }

        if (!hasDataHandle)
        {
            return true;
        }

        var size = getGlobalSizeBytes();
        return size > MaxFormatBytes;
    }

    public static bool ShouldAbortFormat(
        uint formatId,
        string? registeredFormatName,
        bool hasDataHandle,
        ulong globalSizeBytes) =>
        ShouldAbortFormat(formatId, registeredFormatName, hasDataHandle, () => globalSizeBytes);
}
