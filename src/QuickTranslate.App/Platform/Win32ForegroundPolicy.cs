using System.IO;
using System.Runtime.InteropServices;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Policies;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Shell;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 前台窗口进程属性、UAC 提权状态与全屏防打扰检测。
/// </summary>
public sealed class Win32ForegroundPolicy : IForegroundPolicy
{
    public unsafe ForegroundTarget CaptureForegroundTarget()
    {
        var capturedAt = DateTimeOffset.UtcNow;
        var hwnd = PInvoke.GetForegroundWindow();
        if (hwnd.IsNull)
        {
            return ForegroundTarget.Empty;
        }

        uint pid = 0;
        PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0)
        {
            return new ForegroundTarget(hwnd.Value, 0, null, IsElevated: false, capturedAt);
        }

        string? processName = null;
        var isElevated = false;

        var hProcess = PInvoke.OpenProcess(
            PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            pid);

        if (hProcess.IsNull)
        {
            // 若连 LIMITED_INFORMATION 都因 ACCESS_DENIED 失败，保守视作高权限/受保护进程。
            if (Marshal.GetLastWin32Error() == 5)
            {
                isElevated = true;
            }
            return new ForegroundTarget(hwnd.Value, pid, null, isElevated, capturedAt);
        }

        try
        {
            var buffer = stackalloc char[512];
            uint size = 512;
            if (PInvoke.QueryFullProcessImageName(
                hProcess,
                PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32,
                new PWSTR(buffer),
                &size) && size > 0)
            {
                var fullPath = new string(buffer, 0, (int)size);
                processName = Path.GetFileNameWithoutExtension(fullPath);
            }

            HANDLE hToken = HANDLE.Null;
            if (PInvoke.OpenProcessToken(hProcess, TOKEN_ACCESS_MASK.TOKEN_QUERY, &hToken))
            {
                try
                {
                    TOKEN_ELEVATION elevation = default;
                    uint returnedLength = 0;
                    if (PInvoke.GetTokenInformation(
                        hToken,
                        TOKEN_INFORMATION_CLASS.TokenElevation,
                        &elevation,
                        (uint)sizeof(TOKEN_ELEVATION),
                        &returnedLength))
                    {
                        isElevated = elevation.TokenIsElevated != 0;
                    }
                }
                finally
                {
                    PInvoke.CloseHandle(hToken);
                }
            }
            else if (Marshal.GetLastWin32Error() == 5)
            {
                // 普通权限进程对提权进程调用 OpenProcessToken(TOKEN_QUERY) 会返回 ERROR_ACCESS_DENIED (5)
                isElevated = true;
            }
        }
        finally
        {
            PInvoke.CloseHandle(hProcess);
        }

        return new ForegroundTarget(hwnd.Value, pid, processName, isElevated, capturedAt);
    }

    public bool IsFullscreenSuppressed(bool suppressInFullscreen)
    {
        if (!suppressInFullscreen)
        {
            return false;
        }

        var hr = PInvoke.SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state);
        if (hr.Failed)
        {
            return false;
        }

        return ForegroundPolicyEvaluator.IsFullscreenState((uint)state);
    }
}
