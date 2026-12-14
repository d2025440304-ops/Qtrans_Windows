using System.ComponentModel;
using System.Runtime.CompilerServices;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;

namespace QuickTranslate.App.Core.Policies;

/// <summary>
/// 全局快捷键生命周期与冲突控制器：
/// - 启动注册失败时每 5 秒自动重试；
/// - 录制期间挂起当前热键，避免本地录制被全局热键抢先截获；
/// - 切换新热键失败时自动恢复旧热键并暴露冲突错误文案，不丢失可用热键。
/// </summary>
public sealed class HotkeyConflictController : INotifyPropertyChanged, IDisposable
{
    public static readonly TimeSpan DefaultRetryInterval = TimeSpan.FromSeconds(5);

    private readonly IGlobalHotkeyManager _hotkeyManager;
    private readonly Action<HotkeyConfig>? _onHotkeyPersisted;
    private readonly TimeSpan _retryInterval;
    private readonly object _gate = new();

    private CancellationTokenSource? _retryCts;
    private HotkeyConfig _activeHotkey;
    private string? _hotkeyError;
    private bool _isSuspended;
    private bool _isRetrying;
    private bool _disposed;

    public HotkeyConflictController(
        IGlobalHotkeyManager hotkeyManager,
        HotkeyConfig? initialHotkey = null,
        Action<HotkeyConfig>? onHotkeyPersisted = null,
        TimeSpan? retryInterval = null)
    {
        _hotkeyManager = hotkeyManager ?? throw new ArgumentNullException(nameof(hotkeyManager));
        _activeHotkey = initialHotkey is { IsValid: true } valid ? valid : HotkeyConfig.Default;
        _onHotkeyPersisted = onHotkeyPersisted;
        _retryInterval = retryInterval ?? DefaultRetryInterval;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public HotkeyConfig ActiveHotkey
    {
        get { lock (_gate) return _activeHotkey; }
        private set
        {
            lock (_gate)
            {
                if (_activeHotkey == value) return;
                _activeHotkey = value;
            }
            OnPropertyChanged();
        }
    }

    public string? HotkeyError
    {
        get { lock (_gate) return _hotkeyError; }
        private set
        {
            lock (_gate)
            {
                if (string.Equals(_hotkeyError, value, StringComparison.Ordinal)) return;
                _hotkeyError = value;
            }
            OnPropertyChanged();
        }
    }

    public bool IsSuspended
    {
        get { lock (_gate) return _isSuspended; }
        private set
        {
            lock (_gate)
            {
                if (_isSuspended == value) return;
                _isSuspended = value;
            }
            OnPropertyChanged();
        }
    }

    public bool IsRetrying
    {
        get { lock (_gate) return _isRetrying; }
        private set
        {
            lock (_gate)
            {
                if (_isRetrying == value) return;
                _isRetrying = value;
            }
            OnPropertyChanged();
        }
    }

    public void Start(HotkeyConfig? config = null)
    {
        var target = config is { IsValid: true } valid ? valid : ActiveHotkey;
        ActiveHotkey = target;
        RegisterWithRetry(target);
    }

    public void SuspendForRecording()
    {
        CancelRetry();
        IsSuspended = true;
        _hotkeyManager.Unregister();
    }

    public void ResumeAfterRecording()
    {
        if (!IsSuspended && _hotkeyManager.IsRegistered)
        {
            return;
        }

        IsSuspended = false;
        RegisterWithRetry(ActiveHotkey);
    }

    public bool UpdateHotkey(HotkeyConfig config)
    {
        if (!config.IsValid)
        {
            HotkeyError = "快捷键至少需要一个修饰键。";
            return false;
        }

        if (config == ActiveHotkey && HotkeyError is null && _hotkeyManager.IsRegistered && !IsSuspended)
        {
            return true;
        }

        CancelRetry();

        if (_hotkeyManager.TryRegister(config, out _))
        {
            IsSuspended = false;
            ActiveHotkey = config;
            HotkeyError = null;
            _onHotkeyPersisted?.Invoke(config);
            return true;
        }

        var conflictMessage = $"{config.DisplayText} 注册失败，可能被其他应用占用；已恢复原快捷键。";
        HotkeyError = conflictMessage;

        if (!_hotkeyManager.IsRegistered)
        {
            IsSuspended = false;
            var previous = ActiveHotkey;
            if (!_hotkeyManager.TryRegister(previous, out _))
            {
                StartRetryLoop(previous);
            }
        }
        else
        {
            IsSuspended = false;
        }

        return false;
    }

    public bool ResetToDefault() => UpdateHotkey(HotkeyConfig.Default);

    public void Stop()
    {
        CancelRetry();
        IsSuspended = false;
        _hotkeyManager.Unregister();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private void RegisterWithRetry(HotkeyConfig target)
    {
        CancelRetry();

        if (_hotkeyManager.TryRegister(target, out _))
        {
            ActiveHotkey = target;
            HotkeyError = null;
            return;
        }

        HotkeyError = $"{target.DisplayText} 注册失败，可能被其他应用或已运行的 QuickTranslate 占用，将自动重试。";
        StartRetryLoop(target);
    }

    private void StartRetryLoop(HotkeyConfig target)
    {
        if (_disposed) return;

        var cts = new CancellationTokenSource();
        CancellationTokenSource? oldCts;
        lock (_gate)
        {
            oldCts = _retryCts;
            _retryCts = cts;
        }
        oldCts?.Cancel();
        oldCts?.Dispose();

        IsRetrying = true;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(_retryInterval, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (_hotkeyManager.TryRegister(target, out _))
                    {
                        ActiveHotkey = target;
                        HotkeyError = null;
                        IsRetrying = false;
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_retryCts, cts))
                    {
                        _retryCts = null;
                        _isRetrying = false;
                    }
                }
                OnPropertyChanged(nameof(IsRetrying));
                cts.Dispose();
            }
        }, CancellationToken.None);
    }

    private void CancelRetry()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _retryCts;
            _retryCts = null;
        }

        if (cts is not null)
        {
            cts.Cancel();
        }

        IsRetrying = false;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
