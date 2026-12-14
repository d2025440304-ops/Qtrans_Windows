using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace QuickTranslate.App.Platform;

/// <summary>
/// Win11 DWM Acrylic/圆角/深色标题栏与 Win10 降级检测。
/// 配合 AllowsTransparency="False" + WindowChrome 使用。
/// </summary>
public static class DwmBackdropHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpRound = 2;
    private const int DwmsbtTransientWindow = 3; // Acrylic

    public static bool IsWin11BackdropSupported =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    public static unsafe void ApplyToMainWindow(nint hwnd, bool isDark)
    {
        if (hwnd == 0) return;
        var h = new HWND(hwnd);

        int dark = isDark ? 1 : 0;
        PInvoke.DwmSetWindowAttribute(h, (DWMWINDOWATTRIBUTE)DwmwaUseImmersiveDarkMode, &dark, sizeof(int));

        if (IsWin11BackdropSupported)
        {
            int corner = DwmwcpRound;
            PInvoke.DwmSetWindowAttribute(h, (DWMWINDOWATTRIBUTE)DwmwaWindowCornerPreference, &corner, sizeof(int));

            int backdrop = DwmsbtTransientWindow;
            PInvoke.DwmSetWindowAttribute(h, (DWMWINDOWATTRIBUTE)DwmwaSystemBackdropType, &backdrop, sizeof(int));
        }
    }

    public static unsafe void ApplyToSettingsWindow(nint hwnd, bool isDark)
    {
        if (hwnd == 0) return;
        var h = new HWND(hwnd);

        int dark = isDark ? 1 : 0;
        PInvoke.DwmSetWindowAttribute(h, (DWMWINDOWATTRIBUTE)DwmwaUseImmersiveDarkMode, &dark, sizeof(int));

        if (IsWin11BackdropSupported)
        {
            int corner = DwmwcpRound;
            PInvoke.DwmSetWindowAttribute(h, (DWMWINDOWATTRIBUTE)DwmwaWindowCornerPreference, &corner, sizeof(int));
        }
    }
}
