using System.Collections.Frozen;

namespace QuickTranslate.App.Core.Policies;

/// <summary>
/// 前台窗口安全策略：内置终端/远程桌面黑名单（不可删除）、用户黑名单归一化与全屏状态判定。
/// </summary>
public static class ForegroundPolicyEvaluator
{
    public const uint QunsNotPresent = 1;
    public const uint QunsBusy = 2;
    public const uint QunsRunningD3dFullScreen = 3;
    public const uint QunsPresentationMode = 4;
    public const uint QunsAcceptsNotifications = 5;
    public const uint QunsQuietTime = 6;
    public const uint QunsApp = 7;

    /// <summary>
    /// 内置受保护进程黑名单（17 项，统一小写无 .exe 后缀）。
    /// 对这些进程严禁发送 Ctrl+C，防止向终端注入 SIGINT 杀进程或跨会话误操作。
    /// </summary>
    public static IReadOnlyList<string> BuiltInDenyList { get; } =
    [
        "windowsterminal",
        "openconsole",
        "cmd",
        "powershell",
        "pwsh",
        "mintty",
        "wezterm-gui",
        "alacritty",
        "conemu64",
        "conemu",
        "tabby",
        "hyper",
        "putty",
        "xshell",
        "securecrt",
        "mstsc",
        "vmware-vmx",
    ];

    private static readonly FrozenSet<string> BuiltInDenySet =
        BuiltInDenyList.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 归一化进程名：去空白、剥离 Windows/Unix 路径前缀、剥离尾部 .exe、转小写。
    /// </summary>
    public static string? NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        var trimmed = processName.Trim();
        var lastSlash = trimmed.LastIndexOfAny(['\\', '/']);
        if (lastSlash >= 0)
        {
            trimmed = trimmed[(lastSlash + 1)..];
        }

        trimmed = trimmed.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].Trim();
        }

        return trimmed.Length == 0 ? null : trimmed.ToLowerInvariant();
    }

    public static bool IsBuiltInDenyListed(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        return normalized is null || BuiltInDenySet.Contains(normalized);
    }

    /// <summary>
    /// 判断目标进程是否禁止执行 Stage 2 剪贴板回退。
    /// 进程名缺失/无法识别时保守拒绝（返回 true）。
    /// </summary>
    public static bool IsClipboardFallbackBlocked(
        string? processName,
        IEnumerable<string>? userDenyList = null)
    {
        var normalized = NormalizeProcessName(processName);
        if (normalized is null)
        {
            return true;
        }

        if (BuiltInDenySet.Contains(normalized))
        {
            return true;
        }

        if (userDenyList is not null)
        {
            foreach (var entry in userDenyList)
            {
                if (string.Equals(NormalizeProcessName(entry), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// SHQueryUserNotificationState 全屏防打扰判定（QUNS_BUSY=2 / D3D_FULL_SCREEN=3 / PRESENTATION_MODE=4）。
    /// </summary>
    public static bool IsFullscreenState(uint queryUserNotificationState) =>
        queryUserNotificationState is QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode;
}
