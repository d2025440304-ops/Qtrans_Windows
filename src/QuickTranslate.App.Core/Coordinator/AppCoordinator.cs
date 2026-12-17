using System.ComponentModel;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using QuickTranslate.App.Core.ViewModels;

namespace QuickTranslate.App.Core.Coordinator;

public enum CoordinatorState
{
    Hidden,
    RevealingNoActivate,
    Capturing,
    ActiveReady,
}

/// <summary>
/// 应用核心编排状态机（WIN-ADR-005 两阶段瞬显 + sessionToken 防竞态）。
/// </summary>
public sealed class AppCoordinator : IDisposable
{
    private readonly IWindowManager _windowManager;
    private readonly IForegroundPolicy _foregroundPolicy;
    private readonly ISelectionReader _selectionReader;
    private readonly MainViewModel _mainViewModel;
    private readonly Func<AppSettingsModel> _settingsProvider;
    private readonly object _gate = new();

    private CoordinatorState _state = CoordinatorState.Hidden;
    private long _sessionToken;
    private CancellationTokenSource? _captureCts;
    private bool _disposed;

    public AppCoordinator(
        IWindowManager windowManager,
        IForegroundPolicy foregroundPolicy,
        ISelectionReader selectionReader,
        MainViewModel mainViewModel,
        Func<AppSettingsModel>? settingsProvider = null)
    {
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _foregroundPolicy = foregroundPolicy ?? throw new ArgumentNullException(nameof(foregroundPolicy));
        _selectionReader = selectionReader ?? throw new ArgumentNullException(nameof(selectionReader));
        _mainViewModel = mainViewModel ?? throw new ArgumentNullException(nameof(mainViewModel));
        _settingsProvider = settingsProvider ?? (() => new AppSettingsModel());

        _windowManager.UserInteracted += OnWindowUserInteracted;
        _windowManager.CloseRequested += Hide;
        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
    }

    public CoordinatorState State
    {
        get { lock (_gate) return _state; }
        private set
        {
            lock (_gate)
            {
                _state = value;
            }
        }
    }

    public long CurrentSessionToken => Volatile.Read(ref _sessionToken);

    /// <summary>
    /// 全局热键触发：已显示则隐藏；已隐藏则检查全屏防打扰后两阶段瞬显并按需取词。
    /// </summary>
    public async Task OnHotkeyPressedAsync()
    {
        if (_disposed) return;

        if (State != CoordinatorState.Hidden)
        {
            Hide();
            return;
        }

        var settings = _settingsProvider();
        await ShowOrActivateInternalAsync(
            captureSelection: settings.AutoReadSelection,
            checkFullscreen: true).ConfigureAwait(false);
    }

    /// <summary>
    /// 托盘“打开翻译窗口”或单实例“SHOW”唤醒：
    /// 若已显示，仅晋升到前台并聚焦输入框（绝不切换关闭）。
    /// </summary>
    public async Task ShowOrActivateAsync()
    {
        if (_disposed) return;

        var currentState = State;
        if (currentState != CoordinatorState.Hidden)
        {
            if (currentState == CoordinatorState.Capturing)
            {
                CancelCaptureAndSetActive();
            }
            else if (currentState == CoordinatorState.RevealingNoActivate)
            {
                State = CoordinatorState.ActiveReady;
            }

            _windowManager.PromoteToForegroundAndFocus();
            return;
        }

        var settings = _settingsProvider();
        await ShowOrActivateInternalAsync(
            captureSelection: settings.AutoReadSelection,
            checkFullscreen: false).ConfigureAwait(false);
    }

    public void Hide()
    {
        CancellationTokenSource? ctsToCancel;
        lock (_gate)
        {
            Interlocked.Increment(ref _sessionToken);
            ctsToCancel = _captureCts;
            _captureCts = null;
            _state = CoordinatorState.Hidden;
        }

        ctsToCancel?.Cancel();

        _mainViewModel.Cancel();
        _windowManager.Hide();
    }

    public void NotifyUserInteracted()
    {
        if (_disposed) return;

        if (State == CoordinatorState.Capturing)
        {
            CancelCaptureAndSetActive();
            _windowManager.PromoteToForegroundAndFocus();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _windowManager.UserInteracted -= OnWindowUserInteracted;
        _windowManager.CloseRequested -= Hide;
        _mainViewModel.PropertyChanged -= OnMainViewModelPropertyChanged;

        CancellationTokenSource? ctsToCancel;
        lock (_gate)
        {
            Interlocked.Increment(ref _sessionToken);
            ctsToCancel = _captureCts;
            _captureCts = null;
            _state = CoordinatorState.Hidden;
        }
        ctsToCancel?.Cancel();
    }

    private async Task ShowOrActivateInternalAsync(bool captureSelection, bool checkFullscreen)
    {
        var settings = _settingsProvider();

        if (checkFullscreen && _foregroundPolicy.IsFullscreenSuppressed(settings.SuppressInFullscreen))
        {
            return;
        }

        // 必须在无焦点显窗与晋升焦点之前捕获原前台窗口信息
        var target = _foregroundPolicy.CaptureForegroundTarget();

        var token = Interlocked.Increment(ref _sessionToken);
        State = CoordinatorState.RevealingNoActivate;

        var monitor = _windowManager.GetActiveMonitorAtCursor();
        var rect = WindowPlacementMath.ComputePlacement(
            monitor,
            settings.PanelWidth,
            settings.PanelHeight,
            settings.PanelLayout);

        _mainViewModel.ResetForNewSession(settings.EffectiveDefaultTargetLanguageCode);
        _windowManager.ShowNoActivate(rect);

        if (Volatile.Read(ref _sessionToken) != token)
        {
            return;
        }

        if (!captureSelection || target.IsElevated)
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _sessionToken) != token || _disposed)
                {
                    return;
                }

                _state = CoordinatorState.ActiveReady;
            }

            if (captureSelection && target.IsElevated)
            {
                _mainViewModel.SetSelectionNotice("目标窗口以管理员权限运行（受系统 UIPI 限制），无法自动取词，请手动输入或粘贴原文。");
            }

            _windowManager.PromoteToForegroundAndFocus();
            return;
        }

        using var captureCts = new CancellationTokenSource();
        var captureToken = captureCts.Token;
        lock (_gate)
        {
            if (Volatile.Read(ref _sessionToken) != token || _disposed)
            {
                return;
            }

            _captureCts?.Cancel();
            _captureCts = captureCts;
            _state = CoordinatorState.Capturing;
        }

        var options = new SelectionReadOptions(
            settings.EnableClipboardFallback,
            settings.ClipboardFallbackDenyList,
            SelectionGuard.MaxSelectionLength);

        SelectionReadResult readResult;
        try
        {
            readResult = await _selectionReader.ReadSelectionWithStatusAsync(target, options, captureToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            readResult = new SelectionReadResult(null, SelectionReadOutcome.ClipboardBusyOrFailed);
        }

        lock (_gate)
        {
            if (ReferenceEquals(_captureCts, captureCts))
            {
                _captureCts = null;
            }

            if (captureToken.IsCancellationRequested ||
                Volatile.Read(ref _sessionToken) != token ||
                _state != CoordinatorState.Capturing ||
                _disposed)
            {
                return;
            }

            _state = CoordinatorState.ActiveReady;
        }

        _windowManager.PromoteToForegroundAndFocus();

        var payload = readResult.Payload;
        if (payload is not null && !string.IsNullOrWhiteSpace(payload.Text))
        {
            lock (_gate)
            {
                if (captureToken.IsCancellationRequested ||
                    Volatile.Read(ref _sessionToken) != token ||
                    _state != CoordinatorState.ActiveReady ||
                    _disposed)
                {
                    return;
                }
            }

            _mainViewModel.FillSelection(payload.Text, payload.CapturedAt);
        }
        else
        {
            lock (_gate)
            {
                if (captureToken.IsCancellationRequested ||
                    Volatile.Read(ref _sessionToken) != token ||
                    _state != CoordinatorState.ActiveReady ||
                    _disposed)
                {
                    return;
                }
            }

            _mainViewModel.SetSelectionNotice(GetSelectionFailureNotice(readResult.Outcome));
        }
    }

    private static string GetSelectionFailureNotice(SelectionReadOutcome outcome) => outcome switch
    {
        SelectionReadOutcome.ElevatedTargetBlocked or SelectionReadOutcome.UipiBlocked =>
            "目标窗口以管理员权限运行（受系统 UIPI 限制），无法自动取词，请手动输入或粘贴原文。",
        SelectionReadOutcome.ClipboardBlockedByPolicy =>
            "未取到选中文本（当前应用已禁用自动复制取词，请手动输入或粘贴）。",
        SelectionReadOutcome.ClipboardBlockedByUnsafeData =>
            "未取到选中文本（剪贴板含图片/文件等非文本内容，请手动输入或粘贴）。",
        _ =>
            "未取到选中文本，可直接输入或粘贴原文翻译。",
    };

    private void CancelCaptureAndSetActive()
    {
        CancellationTokenSource? ctsToCancel;
        lock (_gate)
        {
            ctsToCancel = _captureCts;
            _captureCts = null;
            if (_state == CoordinatorState.Capturing)
            {
                _state = CoordinatorState.ActiveReady;
            }
        }

        ctsToCancel?.Cancel();
    }

    private void OnWindowUserInteracted() => NotifyUserInteracted();

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.InputText) &&
            State == CoordinatorState.Capturing &&
            !string.IsNullOrEmpty(_mainViewModel.InputText))
        {
            CancelCaptureAndSetActive();
            _windowManager.PromoteToForegroundAndFocus();
        }
    }
}
