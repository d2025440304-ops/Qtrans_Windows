namespace QuickTranslate.App.Core.Contracts;

/// <summary>
/// 热键按下瞬间捕获的前台窗口快照（必须在显窗激活前读取）。
/// </summary>
public sealed record ForegroundTarget(
    nint WindowHandle,
    uint ProcessId,
    string? ProcessName,
    bool IsElevated,
    DateTimeOffset CapturedAt)
{
    public static ForegroundTarget Empty => new(0, 0, null, false, DateTimeOffset.MinValue);
}

/// <summary>
/// 选区读取结果（附带捕获时间戳用于 1.5s 过期守卫）。
/// </summary>
public sealed record SelectionPayload(
    string Text,
    DateTimeOffset CapturedAt);

/// <summary>
/// 选区读取诊断结果，用于区分成功、无选区、UIPI 拦截与策略拦截。
/// </summary>
public enum SelectionReadOutcome
{
    Captured,
    NoSelection,
    ElevatedTargetBlocked,
    UipiBlocked,
    ClipboardBlockedByPolicy,
    ClipboardBlockedByUnsafeData,
    ClipboardBusyOrFailed,
}

public sealed record SelectionReadResult(
    SelectionPayload? Payload,
    SelectionReadOutcome Outcome);

/// <summary>
/// 选区读取选项。
/// </summary>
public sealed record SelectionReadOptions(
    bool EnableClipboardFallback,
    IReadOnlyList<string> UserDenyList,
    int MaxLength = 5000);

/// <summary>
/// 剪贴板单个安全格式快照条目。
/// </summary>
public sealed record ClipboardFormatData(
    uint FormatId,
    string? FormatName,
    byte[] Data);

/// <summary>
/// 剪贴板安全快照（仅含白名单且大小合规的格式）。
/// </summary>
public sealed record ClipboardSnapshot(
    IReadOnlyList<ClipboardFormatData> Entries,
    uint SequenceNumber)
{
    public bool IsEmpty => Entries.Count == 0;
}

/// <summary>
/// Win32 物理像素矩形。
/// </summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// 显示器工作区物理像素边界与 DPI 缩放系数。
/// </summary>
public readonly record struct MonitorWorkArea(
    int PixelLeft,
    int PixelTop,
    int PixelRight,
    int PixelBottom,
    double DpiScale)
{
    public int PixelWidth => Math.Max(0, PixelRight - PixelLeft);
    public int PixelHeight => Math.Max(0, PixelBottom - PixelTop);
}

/// <summary>
/// 单实例启动仲裁结果。
/// </summary>
public enum SingleInstanceOutcome
{
    AcquiredPrimary,
    SignaledExistingAndExit,
    QuitCompleted,
    TakeoverTimedOut,
}
