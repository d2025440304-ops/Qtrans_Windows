using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 基于隐藏 HwndSource + Win32 RegisterHotKey (MOD_NOREPEAT) 的全局快捷键管理器。
/// 严禁使用全局低级键盘钩子。
/// </summary>
public sealed class Win32HotkeyManager : IGlobalHotkeyManager, IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int PrimaryHotkeyId = 1;
    private const int AlternateHotkeyId = 2;

    private readonly Dispatcher _dispatcher;
    private readonly object _gate = new();

    private HwndSource? _hwndSource;
    private int _activeId = PrimaryHotkeyId;
    private bool _isRegistered;
    private bool _disposed;

    public Win32HotkeyManager(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    public event Action? HotkeyPressed;

    public bool IsRegistered
    {
        get { lock (_gate) return _isRegistered; }
    }

    public bool TryRegister(HotkeyConfig config, out string? error)
    {
        if (!config.IsValid)
        {
            error = "快捷键至少需要一个修饰键。";
            return false;
        }

        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            error = "应用正在退出。";
            return false;
        }

        string? localError = null;
        var ok = _dispatcher.CheckAccess()
            ? TryRegisterOnUiThread(config, out localError)
            : _dispatcher.Invoke(() => TryRegisterOnUiThread(config, out localError));

        error = localError;
        return ok;
    }

    public void Unregister()
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            UnregisterOnUiThread();
        }
        else
        {
            _dispatcher.Invoke(UnregisterOnUiThread);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
        {
            if (_dispatcher.CheckAccess())
            {
                DisposeOnUiThread();
            }
            else
            {
                try
                {
                    _dispatcher.Invoke(DisposeOnUiThread);
                }
                catch
                {
                }
            }
        }
    }

    private void EnsureHelperWindow()
    {
        if (_hwndSource is not null)
        {
            return;
        }

        var parameters = new HwndSourceParameters("QuickTranslateHotkeyHost")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    private bool TryRegisterOnUiThread(HotkeyConfig config, out string? error)
    {
        if (_disposed)
        {
            error = "Disposed";
            return false;
        }

        EnsureHelperWindow();
        if (_hwndSource is null || _hwndSource.Handle == IntPtr.Zero)
        {
            error = "无法创建热键监听窗口。";
            return false;
        }

        var hwnd = new HWND(_hwndSource.Handle);
        var nextId = _isRegistered
            ? (_activeId == PrimaryHotkeyId ? AlternateHotkeyId : PrimaryHotkeyId)
            : PrimaryHotkeyId;

        var registered = PInvoke.RegisterHotKey(
            hwnd,
            nextId,
            (HOT_KEY_MODIFIERS)config.RegistrationModifiers,
            config.VirtualKey);

        if (!registered)
        {
            var win32Err = Marshal.GetLastWin32Error();
            error = win32Err switch
            {
                1409 => $"{config.DisplayText} 注册失败，已被其他应用占用。",
                5 => $"{config.DisplayText} 注册失败，受系统权限隔离（UIPI）限制。",
                _ when win32Err != 0 => $"{config.DisplayText} 注册失败（错误 {win32Err}），可能被其他应用占用。",
                _ => $"{config.DisplayText} 注册失败，可能被其他应用占用。",
            };
            return false;
        }

        if (_isRegistered && _activeId != nextId)
        {
            PInvoke.UnregisterHotKey(hwnd, _activeId);
        }

        lock (_gate)
        {
            _activeId = nextId;
            _isRegistered = true;
        }

        error = null;
        return true;
    }

    private void UnregisterOnUiThread()
    {
        if (_hwndSource is null || _hwndSource.Handle == IntPtr.Zero)
        {
            lock (_gate) _isRegistered = false;
            return;
        }

        if (_isRegistered)
        {
            PInvoke.UnregisterHotKey(new HWND(_hwndSource.Handle), _activeId);
        }

        lock (_gate)
        {
            _isRegistered = false;
        }
    }

    private void DisposeOnUiThread()
    {
        UnregisterOnUiThread();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == _activeId)
        {
            handled = true;
            HotkeyPressed?.Invoke();
        }

        return IntPtr.Zero;
    }
}
