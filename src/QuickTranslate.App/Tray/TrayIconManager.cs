using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using QuickTranslate.App.Core.Models;
using QuickTranslate.Core.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace QuickTranslate.App.Tray;

/// <summary>
/// 系统托盘图标与原生 Win32 右键菜单管理器：
/// - 顶层 0x0 隐藏窗口接收托盘回调与 TaskbarCreated 广播（explorer.exe 重启自动重建）；
/// - 严格 DestroyIcon 清理 HICON；
/// - 右键 TrackPopupMenuEx 前 SetForegroundWindow + 结束后 PostMessageW(WM_NULL)。
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private const uint TrayIconId = 1;
    private const uint WmTrayCallback = 0x8001; // WM_APP + 1
    private const uint WmNull = 0x0000;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int NinSelect = 0x0400;
    private const int NinKeySelect = 0x0401;

    private const uint CmdOpen = 1001;
    private const uint CmdSettings = 1002;
    private const uint CmdExit = 1003;
    private const uint CmdConflictInfo = 1004;
    private const uint CmdDefaultLangAuto = 2000;
    private const uint CmdDefaultLangBase = 2001;

    private readonly Action _onOpenRequested;
    private readonly Action _onSettingsRequested;
    private readonly Action _onExitRequested;
    private readonly Func<string?> _getDefaultTargetLanguage;
    private readonly Action<string> _setDefaultTargetLanguage;
    private readonly Func<(HotkeyConfig Hotkey, string? Error)> _getHotkeyState;

    private HwndSource? _hwndSource;
    private uint _taskbarCreatedMsg;
    private IntPtr _hIcon;
    private bool _iconAdded;
    private bool _disposed;

    public TrayIconManager(
        Action onOpenRequested,
        Action onSettingsRequested,
        Action onExitRequested,
        Func<string?> getDefaultTargetLanguage,
        Action<string> setDefaultTargetLanguage,
        Func<(HotkeyConfig Hotkey, string? Error)> getHotkeyState)
    {
        _onOpenRequested = onOpenRequested ?? throw new ArgumentNullException(nameof(onOpenRequested));
        _onSettingsRequested = onSettingsRequested ?? throw new ArgumentNullException(nameof(onSettingsRequested));
        _onExitRequested = onExitRequested ?? throw new ArgumentNullException(nameof(onExitRequested));
        _getDefaultTargetLanguage = getDefaultTargetLanguage ?? throw new ArgumentNullException(nameof(getDefaultTargetLanguage));
        _setDefaultTargetLanguage = setDefaultTargetLanguage ?? throw new ArgumentNullException(nameof(setDefaultTargetLanguage));
        _getHotkeyState = getHotkeyState ?? throw new ArgumentNullException(nameof(getHotkeyState));
    }

    public void Initialize()
    {
        if (_disposed) return;

        EnsureHelperWindow();
        LoadIconFromResource();
        AddOrUpdateTrayIcon(add: true);
    }

    public void UpdateTooltip()
    {
        if (_disposed || !_iconAdded) return;
        AddOrUpdateTrayIcon(add: false);
    }

    public void ShowBalloonNotification(string title, string message, bool isWarning = false)
    {
        if (_disposed || !_iconAdded || _hwndSource is null || _hwndSource.Handle == IntPtr.Zero)
        {
            return;
        }

        var safeTitle = string.IsNullOrWhiteSpace(title) ? "QuickTranslate" : title.Trim();
        if (safeTitle.Length > 63) safeTitle = safeTitle[..63];

        var safeMsg = (message ?? string.Empty).Trim();
        if (safeMsg.Length > 255) safeMsg = safeMsg[..255];

        var (hotkey, error) = _getHotkeyState();
        var tip = error is null
            ? $"QuickTranslate ({hotkey.DisplayText})"
            : "QuickTranslate（快捷键冲突）";

        var data = new TrayIconInterop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<TrayIconInterop.NOTIFYICONDATAW>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            uFlags = TrayIconInterop.NifInfo | TrayIconInterop.NifTip | TrayIconInterop.NifShowTip,
            szTip = tip,
            szInfoTitle = safeTitle,
            szInfo = safeMsg,
            dwInfoFlags = isWarning ? TrayIconInterop.NiifWarning : TrayIconInterop.NiifInfo,
        };

        TrayIconInterop.Shell_NotifyIconW(TrayIconInterop.NimModify, ref data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        RemoveTrayIcon();
        DestroyCurrentIcon();

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    private void EnsureHelperWindow()
    {
        if (_hwndSource is not null)
        {
            return;
        }

        _taskbarCreatedMsg = PInvoke.RegisterWindowMessage("TaskbarCreated");

        // 必须为顶层 0x0 隐藏窗口（ParentWindow = Zero），才能收到 TaskbarCreated 广播消息。
        var parameters = new HwndSourceParameters("QuickTranslateTrayHost")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
            ParentWindow = IntPtr.Zero,
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    private unsafe void LoadIconFromResource()
    {
        DestroyCurrentIcon();

        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/QuickTranslate.ico"));
            if (streamInfo?.Stream is null)
            {
                return;
            }

            using var ms = new MemoryStream();
            streamInfo.Stream.CopyTo(ms);
            var icoBytes = ms.ToArray();

            if (TrySelectBestIconEntry(icoBytes, desiredSize: 32, out var entryOffset, out var entrySize))
            {
                fixed (byte* pData = &icoBytes[entryOffset])
                {
                    var hIcon = PInvoke.CreateIconFromResourceEx(
                        pData,
                        (uint)entrySize,
                        fIcon: true,
                        dwVer: 0x00030000,
                        cxDesired: 32,
                        cyDesired: 32,
                        Flags: IMAGE_FLAGS.LR_DEFAULTCOLOR);

                    if (!hIcon.IsNull)
                    {
                        _hIcon = hIcon.Value;
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static bool TrySelectBestIconEntry(byte[] icoBytes, int desiredSize, out int offset, out int size)
    {
        offset = 0;
        size = 0;

        if (icoBytes.Length < 6)
        {
            return false;
        }

        var count = BitConverter.ToUInt16(icoBytes, 4);
        if (count == 0 || icoBytes.Length < 6 + count * 16)
        {
            return false;
        }

        var bestScore = int.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var dirOffset = 6 + i * 16;
            int w = icoBytes[dirOffset] == 0 ? 256 : icoBytes[dirOffset];
            var bytesInRes = BitConverter.ToInt32(icoBytes, dirOffset + 8);
            var imageOffset = BitConverter.ToInt32(icoBytes, dirOffset + 12);

            if (bytesInRes <= 0 || imageOffset < 6 || imageOffset + bytesInRes > icoBytes.Length)
            {
                continue;
            }

            var score = Math.Abs(w - desiredSize);
            if (score < bestScore)
            {
                bestScore = score;
                offset = imageOffset;
                size = bytesInRes;
            }
        }

        return size > 0;
    }

    private void DestroyCurrentIcon()
    {
        if (_hIcon != IntPtr.Zero)
        {
            PInvoke.DestroyIcon(new HICON(_hIcon));
            _hIcon = IntPtr.Zero;
        }
    }

    private void AddOrUpdateTrayIcon(bool add)
    {
        if (_hwndSource is null || _hwndSource.Handle == IntPtr.Zero)
        {
            return;
        }

        var (hotkey, error) = _getHotkeyState();
        var tip = error is null
            ? $"QuickTranslate ({hotkey.DisplayText})"
            : $"QuickTranslate（快捷键冲突）";

        var data = new TrayIconInterop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<TrayIconInterop.NOTIFYICONDATAW>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            uFlags = TrayIconInterop.NifMessage | TrayIconInterop.NifIcon | TrayIconInterop.NifTip | TrayIconInterop.NifShowTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = _hIcon,
            szTip = tip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
            uTimeoutOrVersion = TrayIconInterop.NotifyIconVersion4,
        };

        if (add)
        {
            _iconAdded = TrayIconInterop.Shell_NotifyIconW(TrayIconInterop.NimAdd, ref data);
            if (_iconAdded)
            {
                TrayIconInterop.Shell_NotifyIconW(TrayIconInterop.NimSetVersion, ref data);
            }
        }
        else
        {
            TrayIconInterop.Shell_NotifyIconW(TrayIconInterop.NimModify, ref data);
        }
    }

    private void RemoveTrayIcon()
    {
        if (!_iconAdded || _hwndSource is null || _hwndSource.Handle == IntPtr.Zero)
        {
            return;
        }

        var data = new TrayIconInterop.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<TrayIconInterop.NOTIFYICONDATAW>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        TrayIconInterop.Shell_NotifyIconW(TrayIconInterop.NimDelete, ref data);
        _iconAdded = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            AddOrUpdateTrayIcon(add: true);
            handled = true;
            return IntPtr.Zero;
        }

        if ((uint)msg == WmTrayCallback)
        {
            var evt = (int)(lParam.ToInt64() & 0xFFFF);
            switch (evt)
            {
                case WmLButtonUp:
                case WmLButtonDblClk:
                case NinSelect:
                case NinKeySelect:
                    handled = true;
                    _onOpenRequested();
                    break;

                case WmRButtonUp:
                case WmContextMenu:
                    handled = true;
                    ShowContextMenu(hwnd);
                    break;
            }
        }

        return IntPtr.Zero;
    }

    private unsafe void ShowContextMenu(IntPtr helperHwnd)
    {
        if (_disposed || helperHwnd == IntPtr.Zero)
        {
            return;
        }

        var hMenu = PInvoke.CreatePopupMenu();
        var hLangMenu = PInvoke.CreatePopupMenu();
        if (hMenu.IsNull || hLangMenu.IsNull)
        {
            if (!hMenu.IsNull) PInvoke.DestroyMenu(hMenu);
            if (!hLangMenu.IsNull) PInvoke.DestroyMenu(hLangMenu);
            return;
        }

        try
        {
            var (hotkey, error) = _getHotkeyState();
            if (!string.IsNullOrEmpty(error))
            {
                AppendMenuString(
                    hMenu,
                    MENU_ITEM_FLAGS.MF_STRING | MENU_ITEM_FLAGS.MF_DISABLED | MENU_ITEM_FLAGS.MF_GRAYED,
                    CmdConflictInfo,
                    $"快捷键 {hotkey.DisplayText} 冲突，正在重试…");
                PInvoke.AppendMenu(hMenu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, default(PCWSTR));
            }

            AppendMenuString(hMenu, MENU_ITEM_FLAGS.MF_STRING, CmdOpen, "打开翻译窗口");

            var currentDefault = _getDefaultTargetLanguage() ?? string.Empty;
            var autoFlags = MENU_ITEM_FLAGS.MF_STRING |
                            (string.IsNullOrEmpty(currentDefault) ? MENU_ITEM_FLAGS.MF_CHECKED : 0);
            AppendMenuString(hLangMenu, autoFlags, CmdDefaultLangAuto, "自动（中英互译）");

            for (var i = 0; i < SupportedLanguages.All.Length; i++)
            {
                var lang = SupportedLanguages.All[i];
                var flags = MENU_ITEM_FLAGS.MF_STRING |
                            (string.Equals(currentDefault, lang.Code, StringComparison.OrdinalIgnoreCase)
                                ? MENU_ITEM_FLAGS.MF_CHECKED
                                : 0);
                AppendMenuString(hLangMenu, flags, (nuint)(CmdDefaultLangBase + i), lang.DisplayName);
            }

            AppendMenuString(hMenu, MENU_ITEM_FLAGS.MF_POPUP, (nuint)hLangMenu.Value, "默认翻译语言");
            PInvoke.AppendMenu(hMenu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, default(PCWSTR));
            AppendMenuString(hMenu, MENU_ITEM_FLAGS.MF_STRING, CmdSettings, "设置…");
            AppendMenuString(hMenu, MENU_ITEM_FLAGS.MF_STRING, CmdExit, "退出 QuickTranslate");

            PInvoke.GetCursorPos(out var pt);
            var hHelper = new HWND(helperHwnd);
            PInvoke.SetForegroundWindow(hHelper);

            var cmd = PInvoke.TrackPopupMenuEx(
                hMenu,
                (uint)(TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON),
                pt.X,
                pt.Y,
                hHelper,
                null);

            // 确保点击菜单外部时能够可靠关闭
            PInvoke.PostMessage(hHelper, WmNull, 0, 0);

            HandleMenuCommand((uint)cmd.Value);
        }
        finally
        {
            // hLangMenu 已通过 MF_POPUP 挂载在 hMenu 下，DestroyMenu(hMenu) 会递归销毁子菜单
            PInvoke.DestroyMenu(hMenu);
        }
    }

    private static unsafe void AppendMenuString(HMENU menu, MENU_ITEM_FLAGS flags, nuint id, string text)
    {
        fixed (char* pText = text)
        {
            PInvoke.AppendMenu(menu, flags, id, new PCWSTR(pText));
        }
    }

    private void HandleMenuCommand(uint cmd)
    {
        if (cmd == 0) return;

        if (cmd == CmdOpen)
        {
            _onOpenRequested();
        }
        else if (cmd == CmdSettings)
        {
            _onSettingsRequested();
        }
        else if (cmd == CmdExit)
        {
            _onExitRequested();
        }
        else if (cmd == CmdDefaultLangAuto)
        {
            _setDefaultTargetLanguage(string.Empty);
        }
        else if (cmd >= CmdDefaultLangBase && cmd < CmdDefaultLangBase + (uint)SupportedLanguages.All.Length)
        {
            var lang = SupportedLanguages.All[(int)(cmd - CmdDefaultLangBase)];
            _setDefaultTargetLanguage(lang.Code);
        }
    }
}
