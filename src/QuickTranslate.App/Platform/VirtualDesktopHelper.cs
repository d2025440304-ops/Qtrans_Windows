using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 基于 COM IVirtualDesktopManager 的虚拟桌面跟随检测。
/// </summary>
public sealed class VirtualDesktopHelper : IDisposable
{
    private IVirtualDesktopManager? _manager;
    private bool _initAttempted;
    private bool _disposed;

    public bool IsWindowOnCurrentDesktop(nint hwnd)
    {
        if (_disposed || hwnd == 0)
        {
            return true;
        }

        EnsureManager();
        if (_manager is null)
        {
            return true;
        }

        try
        {
            unsafe
            {
                BOOL isOnCurrent = false;
                _manager.IsWindowOnCurrentVirtualDesktop(new HWND(hwnd), &isOnCurrent);
                return isOnCurrent;
            }
        }
        catch
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_manager is not null)
        {
            try
            {
                if (Marshal.IsComObject(_manager))
                {
                    Marshal.ReleaseComObject(_manager);
                }
            }
            catch
            {
            }
            finally
            {
                _manager = null;
            }
        }
    }

    private void EnsureManager()
    {
        if (_initAttempted) return;
        _initAttempted = true;

        try
        {
            _manager = new VirtualDesktopManager() as IVirtualDesktopManager;
        }
        catch
        {
            _manager = null;
        }
    }
}
