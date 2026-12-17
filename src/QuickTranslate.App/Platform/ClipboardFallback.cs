using System.Runtime.InteropServices;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace QuickTranslate.App.Platform;

public enum ClipboardCopyOutcome
{
    Success,
    EmptyOrTimeout,
    UnsafeClipboardSkipped,
    UipiBlocked,
    Canceled,
}

public readonly record struct ClipboardCopyResult(
    string? Text,
    ClipboardCopyOutcome Outcome);

/// <summary>
/// Stage 2 安全剪贴板回退：
/// - SemaphoreSlim(1, 1) 单飞串行化，防止连续热键交叉破坏剪贴板快照；
/// - 发送前等待热键修饰键与触发键完全释放（≤250ms），避免 Ctrl 抬起竞态把选中文本覆盖成 'c' 或 Alt 误触记事本菜单栏；
/// - SendInput 返回 0（UIPI 拦截）立即恢复并给出状态；
/// - 轮询 GetClipboardSequenceNumber（≤300ms）+ 剪贴板短暂占用重试 + 最多 2 次复制尝试，最后恢复快照并写入 Win+V 屏蔽标记。
/// </summary>
public sealed class ClipboardFallback : IDisposable
{
    private const int ModifierReleaseTimeoutMs = 250;
    private const int SequencePollTimeoutMs = 300;
    private const int PollStepMs = 5;
    private const int MaxCopyAttempts = 2;
    private const int RetryDelayMs = 35;
    private const int ReadRetryCount = 3;
    private const int ReadRetryDelayMs = 15;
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
        var result = await TryCopySelectionWithStatusAsync(maxLength, ct).ConfigureAwait(false);
        return result.Outcome == ClipboardCopyOutcome.Success ? result.Text : null;
    }

    public async Task<ClipboardCopyResult> TryCopySelectionWithStatusAsync(int maxLength, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested)
        {
            return new ClipboardCopyResult(null, ClipboardCopyOutcome.Canceled);
        }

        await _singleFlight.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed || ct.IsCancellationRequested)
            {
                return new ClipboardCopyResult(null, ClipboardCopyOutcome.Canceled);
            }

            var triggerVk = _hotkeyProvider().VirtualKey;
            await WaitForHotkeyKeysReleasedAsync(triggerVk, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            var snapshot = _clipboardAccess.CaptureSafeSnapshot(ClipboardSafetyPolicy.MaxFormatBytes);
            if (snapshot is null)
            {
                return new ClipboardCopyResult(null, ClipboardCopyOutcome.UnsafeClipboardSkipped);
            }

            try
            {
                for (var attempt = 0; attempt < MaxCopyAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();

                    if (attempt > 0)
                    {
                        await Task.Delay(RetryDelayMs, ct).ConfigureAwait(false);
                        await WaitForHotkeyKeysReleasedAsync(triggerVk, ct).ConfigureAwait(false);
                    }

                    var seqBefore = _clipboardAccess.GetSequenceNumber();
                    if (!SendSafeCtrlC(triggerVk))
                    {
                        return new ClipboardCopyResult(null, ClipboardCopyOutcome.UipiBlocked);
                    }

                    var changed = await WaitForClipboardChangeAsync(seqBefore, ct).ConfigureAwait(false);
                    if (!changed || ct.IsCancellationRequested)
                    {
                        continue;
                    }

                    for (var readAttempt = 0; readAttempt < ReadRetryCount; readAttempt++)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return new ClipboardCopyResult(null, ClipboardCopyOutcome.Canceled);
                        }

                        if (_clipboardAccess.TryReadText(out var text) && !string.IsNullOrWhiteSpace(text))
                        {
                            return new ClipboardCopyResult(
                                SelectionGuard.Truncate(text, maxLength),
                                ClipboardCopyOutcome.Success);
                        }

                        if (readAttempt + 1 < ReadRetryCount)
                        {
                            await Task.Delay(ReadRetryDelayMs, ct).ConfigureAwait(false);
                        }
                    }
                }

                return new ClipboardCopyResult(null, ClipboardCopyOutcome.EmptyOrTimeout);
            }
            finally
            {
                _clipboardAccess.TryRestoreSnapshotWithPrivacyMarkers(snapshot);
            }
        }
        catch (OperationCanceledException)
        {
            return new ClipboardCopyResult(null, ClipboardCopyOutcome.Canceled);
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

    private static async Task WaitForHotkeyKeysReleasedAsync(uint triggerVk, CancellationToken ct)
    {
        var elapsed = 0;
        while (elapsed < ModifierReleaseTimeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (!AreAnyHotkeyKeysPressed(triggerVk))
            {
                return;
            }

            await Task.Delay(PollStepMs, ct).ConfigureAwait(false);
            elapsed += PollStepMs;
        }
    }

    private async Task<bool> WaitForClipboardChangeAsync(uint seqBefore, CancellationToken ct)
    {
        var elapsed = 0;
        while (elapsed < SequencePollTimeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (_clipboardAccess.GetSequenceNumber() != seqBefore)
            {
                return true;
            }

            await Task.Delay(PollStepMs, ct).ConfigureAwait(false);
            elapsed += PollStepMs;
        }

        return _clipboardAccess.GetSequenceNumber() != seqBefore;
    }

    private static bool AreAnyHotkeyKeysPressed(uint triggerVk)
    {
        if (IsKeyPressed(VIRTUAL_KEY.VK_CONTROL) ||
            IsKeyPressed(VIRTUAL_KEY.VK_LCONTROL) ||
            IsKeyPressed(VIRTUAL_KEY.VK_RCONTROL) ||
            IsKeyPressed(VIRTUAL_KEY.VK_MENU) ||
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
        var inputs = new List<INPUT>(14);

        var altHeld = IsKeyPressed(VIRTUAL_KEY.VK_MENU) ||
                      IsKeyPressed(VIRTUAL_KEY.VK_LMENU) ||
                      IsKeyPressed(VIRTUAL_KEY.VK_RMENU);
        if (altHeld)
        {
            // 注入 0xFF 掩码键防止抬起 Alt 时误触发目标窗口（如记事本）菜单栏焦点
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

        var lctrlHeld = IsKeyPressed(VIRTUAL_KEY.VK_LCONTROL);
        var rctrlHeld = IsKeyPressed(VIRTUAL_KEY.VK_RCONTROL);
        if (rctrlHeld)
        {
            inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_RCONTROL, keyUp: true));
        }

        if (!lctrlHeld)
        {
            inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_LCONTROL, keyUp: false));
        }

        inputs.Add(CreateKeyInput((VIRTUAL_KEY)VkKeyC, keyUp: false));
        inputs.Add(CreateKeyInput((VIRTUAL_KEY)VkKeyC, keyUp: true));
        inputs.Add(CreateKeyInput(VIRTUAL_KEY.VK_LCONTROL, keyUp: true));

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
