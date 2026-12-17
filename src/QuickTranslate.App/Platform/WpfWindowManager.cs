using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Resources;
using QuickTranslate.App.Views;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 预热复用主窗体、物理像素定位（防混合 DPI 漂移）、虚拟桌面跟随与成对 AttachThreadInput 前台晋升。
/// </summary>
public sealed class WpfWindowManager : IWindowManager, IDisposable
{
    private static readonly HWND HwndTopmost = new(-1);

    private readonly Dispatcher _dispatcher;
    private readonly Func<MainWindow> _windowFactory;
    private readonly VirtualDesktopHelper _virtualDesktopHelper;
    private readonly ThemeManager _themeManager;
    private MainWindow? _window;
    private bool _disposed;

    public WpfWindowManager(
        Dispatcher dispatcher,
        Func<MainWindow> windowFactory,
        VirtualDesktopHelper virtualDesktopHelper,
        ThemeManager themeManager)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _windowFactory = windowFactory ?? throw new ArgumentNullException(nameof(windowFactory));
        _virtualDesktopHelper = virtualDesktopHelper ?? throw new ArgumentNullException(nameof(virtualDesktopHelper));
        _themeManager = themeManager ?? throw new ArgumentNullException(nameof(themeManager));

        _themeManager.ThemeChanged += OnThemeChanged;
    }

    public bool IsVisible
    {
        get
        {
            if (_disposed || _dispatcher.HasShutdownStarted) return false;
            return _dispatcher.CheckAccess()
                ? (_window?.IsVisible ?? false)
                : _dispatcher.Invoke(() => _window?.IsVisible ?? false);
        }
    }

    public double CurrentDpiScale
    {
        get
        {
            if (_disposed || _dispatcher.HasShutdownStarted) return 1.0;
            return _dispatcher.CheckAccess()
                ? (_window?.CurrentDpiScale ?? 1.0)
                : _dispatcher.Invoke(() => _window?.CurrentDpiScale ?? 1.0);
        }
    }

    public event Action? UserInteracted;
    public event Action? CloseRequested;
    public event Action<double, double>? WindowResized;

    public void EnsurePrewarmed()
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;

        if (_dispatcher.CheckAccess())
        {
            EnsureWindowOnUiThread();
        }
        else
        {
            _dispatcher.Invoke(EnsureWindowOnUiThread);
        }
    }

    public void ShowNoActivate(PixelRect targetRect)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;

        if (_dispatcher.CheckAccess())
        {
            ShowNoActivateOnUiThread(targetRect);
        }
        else
        {
            _dispatcher.Invoke(() => ShowNoActivateOnUiThread(targetRect));
        }
    }

    public void PromoteToForegroundAndFocus()
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;

        if (_dispatcher.CheckAccess())
        {
            PromoteOnUiThread();
        }
        else
        {
            _dispatcher.BeginInvoke(PromoteOnUiThread);
        }
    }

    public void Hide()
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;

        if (_dispatcher.CheckAccess())
        {
            _window?.Hide();
        }
        else
        {
            _dispatcher.BeginInvoke(() => _window?.Hide());
        }
    }

    public void ResizeToWidthKeepingCenter(double dipWidth)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;

        if (_dispatcher.CheckAccess())
        {
            ResizeWidthOnUiThread(dipWidth);
        }
        else
        {
            _dispatcher.BeginInvoke(() => ResizeWidthOnUiThread(dipWidth));
        }
    }

    public void RefreshVisualSettings()
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;

        if (_dispatcher.CheckAccess())
        {
            _window?.ApplySettingsVisuals();
        }
        else
        {
            _dispatcher.BeginInvoke(() => _window?.ApplySettingsVisuals());
        }
    }

    public void MarkExiting()
    {
        if (_dispatcher.CheckAccess())
        {
            _window?.MarkExiting();
        }
        else if (!_dispatcher.HasShutdownStarted)
        {
            _dispatcher.Invoke(() => _window?.MarkExiting());
        }
    }

    public unsafe MonitorWorkArea GetActiveMonitorAtCursor()
    {
        PInvoke.GetCursorPos(out var pt);
        var hMonitor = PInvoke.MonitorFromPoint(pt, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMonitor.Value == IntPtr.Zero)
        {
            return new MonitorWorkArea(0, 0, 1920, 1040, 1.0);
        }

        var monitorInfo = new MONITORINFO
        {
            cbSize = (uint)sizeof(MONITORINFO),
        };

        if (!PInvoke.GetMonitorInfo(hMonitor, ref monitorInfo))
        {
            return new MonitorWorkArea(0, 0, 1920, 1040, 1.0);
        }

        double dpiScale = 1.0;
        if (PInvoke.GetDpiForMonitor(hMonitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded &&
            dpiX > 0)
        {
            dpiScale = dpiX / 96.0;
        }

        var work = monitorInfo.rcWork;
        return new MonitorWorkArea(work.left, work.top, work.right, work.bottom, dpiScale);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _themeManager.ThemeChanged -= OnThemeChanged;
    }

    private MainWindow EnsureWindowOnUiThread()
    {
        if (_window is not null)
        {
            return _window;
        }

        var win = _windowFactory();
        win.UserInteracted += () => UserInteracted?.Invoke();
        win.CloseRequested += () => CloseRequested?.Invoke();
        win.WindowResized += (w, h) => WindowResized?.Invoke(w, h);

        // 触发 HWND 创建与 SourceInitialized（不显示），确保首次热键 <15ms 显窗
        new WindowInteropHelper(win).EnsureHandle();
        win.ApplyThemeSurface(_themeManager.IsDarkActive);

        _window = win;
        return win;
    }

    private void ShowNoActivateOnUiThread(PixelRect targetRect)
    {
        var win = EnsureWindowOnUiThread();
        var hwnd = new HWND(new WindowInteropHelper(win).Handle);

        if (win.IsVisible && !_virtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd.Value))
        {
            win.Hide();
        }

        win.ApplyThemeSurface(_themeManager.IsDarkActive);
        win.ApplySettingsVisuals();

        if (win.WindowState != WindowState.Normal)
        {
            win.WindowState = WindowState.Normal;
        }
        win.Topmost = true;
        win.ShowActivated = false;
        if (!win.IsVisible)
        {
            win.Show();
        }

        PInvoke.SetWindowPos(
            hwnd,
            HwndTopmost,
            targetRect.X,
            targetRect.Y,
            targetRect.Width,
            targetRect.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
    }

    private void PromoteOnUiThread()
    {
        if (_window is null) return;
        var hwnd = new HWND(new WindowInteropHelper(_window).Handle);
        if (hwnd.IsNull) return;

        if (!_virtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd.Value) && _window.IsVisible)
        {
            _window.Hide();
            _window.ShowActivated = true;
            _window.Show();
        }

        if (_window.WindowState != WindowState.Normal)
        {
            _window.WindowState = WindowState.Normal;
        }

        // 先确保窗口处于 TopMost Z 序，防止被前台窗口（如 Win11 记事本）遮挡
        PInvoke.SetWindowPos(
            hwnd,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);

        if (!PInvoke.SetForegroundWindow(hwnd))
        {
            var fgHwnd = PInvoke.GetForegroundWindow();
            uint currentTid;
            uint fgTid;
            unsafe
            {
                currentTid = PInvoke.GetWindowThreadProcessId(hwnd, null);
                fgTid = fgHwnd.IsNull ? 0 : PInvoke.GetWindowThreadProcessId(fgHwnd, null);
            }

            var attached = false;
            if (fgTid != 0 && fgTid != currentTid)
            {
                attached = PInvoke.AttachThreadInput(fgTid, currentTid, true);
            }

            try
            {
                PInvoke.BringWindowToTop(hwnd);
                PInvoke.SetForegroundWindow(hwnd);
                _window.Activate();
            }
            finally
            {
                if (attached)
                {
                    PInvoke.AttachThreadInput(fgTid, currentTid, false);
                }
            }

            if (PInvoke.GetForegroundWindow() != hwnd)
            {
                // 某些隔离/提权窗口在前台时 SetForegroundWindow 会被系统拒绝，刷新 Topmost 保证面板不被遮挡
                _window.Topmost = false;
                _window.Topmost = true;
            }
        }
        else
        {
            PInvoke.BringWindowToTop(hwnd);
            _window.Activate();
        }

        _window.FocusSourceInput();
    }

    private void ResizeWidthOnUiThread(double dipWidth)
    {
        if (_window is null || !_window.IsVisible) return;

        var hwnd = new HWND(new WindowInteropHelper(_window).Handle);
        if (hwnd.IsNull || !PInvoke.GetWindowRect(hwnd, out var rect)) return;

        var currentRect = new PixelRect(
            rect.left,
            rect.top,
            rect.right - rect.left,
            rect.bottom - rect.top);

        var monitor = GetMonitorAtRectCenter(rect);
        var updated = WindowPlacementMath.ResizeWidthKeepingCenter(currentRect, dipWidth, monitor);

        PInvoke.SetWindowPos(
            hwnd,
            HwndTopmost,
            updated.X,
            updated.Y,
            updated.Width,
            updated.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    private unsafe MonitorWorkArea GetMonitorAtRectCenter(RECT rect)
    {
        var center = new System.Drawing.Point((rect.left + rect.right) / 2, (rect.top + rect.bottom) / 2);
        var hMonitor = PInvoke.MonitorFromPoint(center, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMonitor.Value == IntPtr.Zero)
        {
            return GetActiveMonitorAtCursor();
        }

        var monitorInfo = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(hMonitor, ref monitorInfo))
        {
            return GetActiveMonitorAtCursor();
        }

        double dpiScale = 1.0;
        if (PInvoke.GetDpiForMonitor(hMonitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded &&
            dpiX > 0)
        {
            dpiScale = dpiX / 96.0;
        }

        var work = monitorInfo.rcWork;
        return new MonitorWorkArea(work.left, work.top, work.right, work.bottom, dpiScale);
    }

    private void OnThemeChanged(bool isDark)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;

        _dispatcher.BeginInvoke(() =>
        {
            _window?.ApplyThemeSurface(isDark);
        });
    }
}
