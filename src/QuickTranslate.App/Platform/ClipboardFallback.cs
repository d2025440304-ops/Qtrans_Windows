using System.Runtime.InteropServices;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace QuickTranslate.App.Platform;

/// <summary>
/// Stage 2 安全剪贴板回退：
/// - SemaphoreSlim(1, 1) 单飞串行化，防止连续热键交叉破坏剪贴板快照；
/// - 发送前校验安全快照、等待非 Ctrl 修饰键及触发键释放（≤120ms）、注入 0xFF Alt 菜单掩码；
/// - SendInput 返回 0（UIPI 拦截）立即恢复并退出；
/// - 轮询 GetClipboardSequenceNumber（≤120ms）读取文本后立即恢复快照并写入 Win+V 屏蔽标记。
/// </summary>
public sealed class ClipboardFallback : IDisposable
{
    private const int ModifierReleaseTimeoutMs = 120;
    private const int SequencePollTimeoutMs = 120;
    private const int PollStepMs = 5;
    private const ushort VkMask0xFF = 0xFF;
    private const ushort VkKeyC = 0x43;

    private readonly IClipboardAccess _clipboardAccess;
    private readonly Func<HotkeyConfig> _hotkeyProvider;
    private readonly SemaphoreSlim _singleFlight = new(1, 1);
    private bool _disposed;

    public ClipboardFallback(
        IClipboardAccess clipboardAccess,
        Func<HotkeyConfig>? hotkeyProvider = null)
    {
        _clipboardAccess = clipboardAccess ?? throw new ArgumentNullException(nameof(clipboardAccess));
        _hotkeyProvider = hotkeyProvider ?? (() => HotkeyConfig.Default);
    }

    public async Task<string?> TryCopySelectionAsync(int maxLength, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested)
        {
            return null;
        }

        await _singleFlight.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed || ct.IsCancellationRequested)
            {
                return null;
            }

            var triggerVk = _hotkeyProvider().VirtualKey;
            await WaitForNonCtrlKeysReleasedAsync(triggerVk, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            var snapshot = _clipboardAccess.CaptureSafeSnapshot(ClipboardSafetyPolicy.MaxFormatBytes);
            if (snapshot is null)
            {
                return null;
            }

            try
            {
                ct.ThrowIfCancellationRequested();

                var seqBefore = _clipboardAccess.GetSequenceNumber();
                if (!SendSafeCtrlC(triggerVk))
                {
                    return null;
                }

                var changed = await WaitForClipboardChangeAsync(seqBefore, ct).ConfigureAwait(false);
                if (!changed || ct.IsCancellationRequested)
                {
                    return null;
                }

                if (_clipboardAccess.TryReadText(out var text) && !string.IsNullOrWhiteSpace(text))
                {
                    return SelectionGuard.Truncate(text, maxLength);
                }

                return null;
            }
            finally
            {
                _clipboardAccess.TryRestoreSnapshotWithPrivacyMarkers(snapshot);
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _singleFlight.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _singleFlight.Dispose();
    }

    private static async Task WaitForNonCtrlKeysReleasedAsync(uint triggerVk, CancellationToken ct)
    {
        var elapsed = 0;
        while (elapsed < ModifierReleaseTimeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (!AreBlockingKeysPressed(triggerVk))
            {
                return;
            }

            await Task.Delay(PollStepMs, ct).ConfigureAwait(false);
            elapsed += PollStepMs;
        }
    }

    private static async Task<bool> WaitForClipboardChangeAsync(uint seqBefore, CancellationToken ct)
    {
        var elapsed = 0;
        while (elapsed < SequencePollTimeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (_isSequenceChanged(seqBefore, _clipboardSequenceProvider()))
            {
                return true;
            }

            await Task.Delay(PollStepMs, ct).ConfigureAwait(false);
            elapsed += PollStepMs;
        }

        return _isSequenceChanged(seqBefore, _clipboardSequenceProvider());
    }

    private static uint _clipboardSequenceProvider() => PInvoke.GetClipboardSequenceNumber();

    private static bool _isSequenceChanged(uint before, uint after) => after != before;

    private static bool AreBlockingKeysPressed(uint triggerVk)
    {
        if (IsKeyPressed(VIRTUAL_KEY.VK_MENU) ||
            IsKeyPressed(VIRTUAL_KEY.VK_LMENU) ||
            IsKeyPressed(VIRTUAL_KEY.VK_RMENU) ||
            IsKeyPressed(VIRTUAL_KEY.VK_SHIFT) ||
            IsKeyPressed(VIRTUAL_KEY.VK_LSHIFT) ||
            IsKeyPressed(VIRTUAL_KEY.VK_RSHIFT) ||
            IsKeyPressed(VIRTUAL_KEY.VK_LWIN) ||
            IsKeyPressed(VIRTUAL_KEY.VK_RWIN))
        {
            return true;
        }

        if (triggerVk != 0 && IsKeyPressed((VIRTUAL_KEY)triggerVk))
        {
            return true;
        }

        return false;
    }

    private static bool IsKeyPressed(VIRTUAL_KEY vk) => (PInvoke.GetAsyncKeyState((int)vk) & 0x8000) != 0;

    private static unsafe bool SendSafeCtrlC(uint triggerVk)
    {
        var inputs = new List<INPUT>(12);

        var altHeld = IsKeyPressed(VIRTUAL_KEY.VK_MENU) ||
                      IsKeyPressed(VIRTUAL_KEY.VK_LMENU) ||
                      IsKeyPressed(VIRTUAL_KEY.VK_RMENU);
        if (altHeld)
        {
            // 注入 0xFF 掩码键防止抬起 Alt 时误触发目标窗口菜单栏焦点
            inputs.Add(CreateKeyInput((VIRTUAL_KEY)VkMask0xFF, keyUp: false));
            inputs.Add(CreateKeyInput((VIRTUAL_KEY)VkMask0xFF, keyUp: true));
            if (IsKeyPressed(VIRTUAL_KEY.VK_LMENU)) inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_LMENU, keyUp: true));
            if (IsKeyPressed(VIRTUAL_KEY.VK_RMENU)) inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_RMENU, keyUp: true));
        }

        if (IsKeyPressed(VIRTUAL_KEY.VK_LSHIFT)) inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_LSHIFT, keyUp: true));
        if (IsKeyPressed(VIRTUAL_KEY.VK_RSHIFT)) inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_RSHIFT, keyUp: true));
        if (IsKeyPressed(VIRTUAL_KEY.VK_LWIN)) inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_LWIN, keyUp: true));
        if (IsKeyPressed(VIRTUAL_KEY.VK_RWIN)) inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_RWIN, keyUp: true));
        if (triggerVk != 0 && IsKeyPressed((VIRTUAL_KEY)triggerVk))
        {
            inputs.Add(CreateKeyInput((VIRTUAL_KEY)triggerVk, keyUp: true));
        }

        var ctrlAlreadyHeld = IsKeyPressed(VIRTUAL_KEY.VK_LCONTROL) || IsKeyPressed(VIRTUAL_KEY.VK_RCONTROL);
        if (!ctrlAlreadyHeld)
        {
            inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_LCONTROL, keyUp: false));
        }

        inputs.Add(CreateKeyInput((VIRTUAL_KEY)VkKeyC, keyUp: false));
        inputs.Add(CreateKeyInput((VIRTUAL_KEY)VkKeyC, keyUp: true));

        if (!ctrlAlreadyHeld)
        {
            inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_LCONTROL, keyUp: true));
        }

        var span = CollectionsMarshal.AsSpan(inputs);
        fixed (INPUT* pInputs = span)
        {
            var sent = PInvoke.SendInput((uint)span.Length, pInputs, sizeof(INPUT));
            return sent > 0;
        }
    }

    private static INPUT CreateKeyInput(VIRTUAL_KEY vk, bool keyUp)
    {
        return new INPUT
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = keyUp ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0,
                    time = 0,
                    dwExtraInfo = 0,
                },
            },
        };
    }
}
