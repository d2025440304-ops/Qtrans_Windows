using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Services;

namespace QuickTranslate.App.Core.ViewModels;

/// <summary>
/// 主翻译面板视图模型（1:1 对齐 macOS TranslationViewModel.swift）。
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly TranslationService _translationService;
    private readonly IDictionaryLookup? _dictionaryLookup;
    private readonly IClipboardAccess? _clipboardAccess;
    private readonly ISpeechService? _speechService;
    private readonly Func<AppSettingsModel> _settingsProvider;
    private readonly TimeSpan? _debounceOverride;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Action>? _uiDispatcher;
    private readonly object _gate = new();

    private CancellationTokenSource? _translationCts;
    private CancellationTokenSource? _dictionaryCts;
    private CancellationTokenSource? _copyResetCts;
    private CancellationTokenSource? _speechCts;

    private long _generation;
    private string _inputText = string.Empty;
    private string _resultText = string.Empty;
    private bool _isLoading;
    private string? _errorMessage;
    private string? _selectionNotice;
    private DictionaryEntry? _dictionary;
    private string _directionText;
    private string? _targetLanguageOverride;
    private string? _sourceLanguageOverride;
    private bool _isCopied;
    private bool _disposed;

    public MainViewModel(
        TranslationService translationService,
        DictionaryService? dictionaryService = null,
        IClipboardAccess? clipboardAccess = null,
        ISpeechService? speechService = null,
        Func<AppSettingsModel>? settingsProvider = null,
        TimeSpan? debounceOverride = null,
        TimeProvider? timeProvider = null,
        Action<Action>? uiDispatcher = null)
        : this(
            translationService,
            dictionaryService is not null ? new DictionaryServiceLookup(dictionaryService) : null,
            clipboardAccess,
            speechService,
            settingsProvider,
            debounceOverride,
            timeProvider,
            uiDispatcher)
    {
    }

    public MainViewModel(
        TranslationService translationService,
        IDictionaryLookup? dictionaryLookup,
        IClipboardAccess? clipboardAccess = null,
        ISpeechService? speechService = null,
        Func<AppSettingsModel>? settingsProvider = null,
        TimeSpan? debounceOverride = null,
        TimeProvider? timeProvider = null,
        Action<Action>? uiDispatcher = null)
    {
        _translationService = translationService ?? throw new ArgumentNullException(nameof(translationService));
        _dictionaryLookup = dictionaryLookup;
        _clipboardAccess = clipboardAccess;
        _speechService = speechService;
        _settingsProvider = settingsProvider ?? (() => new AppSettingsModel());
        _debounceOverride = debounceOverride;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _uiDispatcher = uiDispatcher;

        _directionText = PendingDirectionText(
            _targetLanguageOverride,
            _settingsProvider().EffectiveDefaultTargetLanguageCode);
    }

    public string InputText
    {
        get => _inputText;
        set
        {
            var next = value ?? string.Empty;
            if (!SetProperty(ref _inputText, next))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(next))
            {
                SelectionNotice = null;
            }

            ScheduleTranslation(skipDebounce: false);
        }
    }

    public string ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public string? SelectionNotice
    {
        get => _selectionNotice;
        private set => SetProperty(ref _selectionNotice, value);
    }

    public void SetSelectionNotice(string? message)
    {
        SelectionNotice = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
    }

    public DictionaryEntry? Dictionary
    {
        get => _dictionary;
        private set => SetProperty(ref _dictionary, value);
    }

    public string DirectionText
    {
        get => _directionText;
        private set => SetProperty(ref _directionText, value);
    }

    public string? TargetLanguageOverride
    {
        get => _targetLanguageOverride;
        set
        {
            var normalized = NormalizeLanguageCode(value);
            if (!SetProperty(ref _targetLanguageOverride, normalized))
            {
                return;
            }

            ScheduleTranslation(skipDebounce: false);
        }
    }

    public string? SourceLanguageOverride
    {
        get => _sourceLanguageOverride;
        set
        {
            var normalized = NormalizeLanguageCode(value);
            if (!SetProperty(ref _sourceLanguageOverride, normalized))
            {
                return;
            }

            ScheduleTranslation(skipDebounce: false);
        }
    }

    public bool IsCopied
    {
        get => _isCopied;
        private set => SetProperty(ref _isCopied, value);
    }

    public string LastTargetLanguage { get; private set; } = "en";

    public void Cancel()
    {
        lock (_gate)
        {
            _generation++;
            CancelPendingWorkLocked();
        }

        IsLoading = false;
    }

    public void ClearResult()
    {
        ResultText = string.Empty;
        ErrorMessage = null;
        IsLoading = false;
        Dictionary = null;
        IsCopied = false;
        DirectionText = PendingDirectionText(
            _targetLanguageOverride,
            _settingsProvider().EffectiveDefaultTargetLanguageCode);
    }

    /// <summary>
    /// 清空原文按钮语义：取消任务、递增代数、清空输入/译文/错误/词典/已复制态，
    /// 同时保留当前会话的 TargetLanguageOverride 与 SourceLanguageOverride。
    /// </summary>
    public void ClearInputAndResult()
    {
        lock (_gate)
        {
            _generation++;
            CancelPendingWorkLocked();
            CancelCopyResetLocked();
        }

        if (!string.IsNullOrEmpty(_inputText))
        {
            _inputText = string.Empty;
            OnPropertyChanged(nameof(InputText));
        }

        SelectionNotice = null;
        ClearResult();
    }

    /// <summary>
    /// 面板每次唤起重置语义：先清空输入与结果，再重置方向覆盖为默认目标语言（源语言恢复自动检测）。
    /// </summary>
    public void ResetForNewSession(string? defaultTarget)
    {
        ClearInputAndResult();
        SelectionNotice = null;

        var normalized = NormalizeLanguageCode(defaultTarget);
        if (!string.Equals(_targetLanguageOverride, normalized, StringComparison.Ordinal))
        {
            _targetLanguageOverride = normalized;
            OnPropertyChanged(nameof(TargetLanguageOverride));
        }

        if (_sourceLanguageOverride is not null)
        {
            _sourceLanguageOverride = null;
            OnPropertyChanged(nameof(SourceLanguageOverride));
        }

        DirectionText = PendingDirectionText(
            _targetLanguageOverride,
            _settingsProvider().EffectiveDefaultTargetLanguageCode ?? normalized);
    }

    public void ApplyDefaultTarget(string? code)
    {
        var normalized = NormalizeLanguageCode(code);
        var targetChanged = !string.Equals(_targetLanguageOverride, normalized, StringComparison.Ordinal);
        var sourceChanged = _sourceLanguageOverride is not null;

        _targetLanguageOverride = normalized;
        _sourceLanguageOverride = null;

        if (targetChanged) OnPropertyChanged(nameof(TargetLanguageOverride));
        if (sourceChanged) OnPropertyChanged(nameof(SourceLanguageOverride));

        if (targetChanged || sourceChanged)
        {
            ScheduleTranslation(skipDebounce: false);
        }
        else if (string.IsNullOrWhiteSpace(_inputText))
        {
            ClearResult();
        }
    }

    public void ApplyPreset(TranslationPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        var nextSource = NormalizeLanguageCode(preset.SourceCode);
        var nextTarget = NormalizeLanguageCode(preset.TargetCode);

        var sourceChanged = !string.Equals(_sourceLanguageOverride, nextSource, StringComparison.Ordinal);
        var targetChanged = !string.Equals(_targetLanguageOverride, nextTarget, StringComparison.Ordinal);

        _sourceLanguageOverride = nextSource;
        _targetLanguageOverride = nextTarget;

        if (sourceChanged) OnPropertyChanged(nameof(SourceLanguageOverride));
        if (targetChanged) OnPropertyChanged(nameof(TargetLanguageOverride));

        if (sourceChanged || targetChanged)
        {
            ScheduleTranslation(skipDebounce: false);
        }
    }

    /// <summary>
    /// Ctrl+L 循环切换目标语言：自动(null) → 默认目标语言(若有) → en → zh-CN → 自动（去重并清除源语言覆盖）。
    /// </summary>
    public void CycleTargetOverride()
    {
        var options = new List<string?> { null };
        var defaultTarget = _settingsProvider().EffectiveDefaultTargetLanguageCode;
        if (defaultTarget is not null && !options.Contains(defaultTarget))
        {
            options.Add(defaultTarget);
        }

        foreach (var code in new[] { "en", "zh-CN" })
        {
            if (!options.Contains(code))
            {
                options.Add(code);
            }
        }

        var currentIndex = options.IndexOf(_targetLanguageOverride);
        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        var nextTarget = options[(currentIndex + 1) % options.Count];
        var sourceChanged = _sourceLanguageOverride is not null;
        var targetChanged = !string.Equals(_targetLanguageOverride, nextTarget, StringComparison.Ordinal);

        _sourceLanguageOverride = null;
        _targetLanguageOverride = nextTarget;

        if (sourceChanged) OnPropertyChanged(nameof(SourceLanguageOverride));
        if (targetChanged) OnPropertyChanged(nameof(TargetLanguageOverride));

        ScheduleTranslation(skipDebounce: false);
    }

    public void TranslateImmediately(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return;
        }

        if (!string.Equals(_inputText, trimmed, StringComparison.Ordinal))
        {
            _inputText = trimmed;
            OnPropertyChanged(nameof(InputText));
        }

        ScheduleTranslation(skipDebounce: true);
    }

    public bool FillSelection(string? text, DateTimeOffset capturedAt)
    {
        var age = _timeProvider.GetUtcNow() - capturedAt;
        if (!SelectionGuard.ShouldFillSelection(_inputText, age))
        {
            return false;
        }

        var truncated = SelectionGuard.Truncate(text).Trim();
        if (truncated.Length == 0)
        {
            return false;
        }

        SelectionNotice = null;
        TranslateImmediately(truncated);
        return true;
    }

    public bool CopyResult()
    {
        if (string.IsNullOrEmpty(ResultText))
        {
            return false;
        }

        if (_clipboardAccess is not null && !_clipboardAccess.TryWriteText(ResultText))
        {
            return false;
        }

        IsCopied = true;

        CancellationTokenSource resetCts;
        lock (_gate)
        {
            CancelCopyResetLocked();
            resetCts = new CancellationTokenSource();
            _copyResetCts = resetCts;
        }

        var token = resetCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1.2), _timeProvider, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    DispatchToUi(() =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            IsCopied = false;
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);

        return true;
    }

    public void SpeakResult()
    {
        if (string.IsNullOrEmpty(ResultText) || _speechService is null)
        {
            return;
        }

        var text = ResultText;
        var language = LastTargetLanguage;
        var allowOnlineFallback = _settingsProvider().AllowOnlineTtsFallback;

        CancellationTokenSource speechCts;
        lock (_gate)
        {
            _speechCts?.Cancel();
            _speechCts?.Dispose();
            speechCts = new CancellationTokenSource();
            _speechCts = speechCts;
        }

        var token = speechCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await _speechService.SpeakAsync(text, language, allowOnlineFallback, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        }, CancellationToken.None);
    }

    public static string PendingDirectionText(string? targetOverride, string? defaultTarget = null)
    {
        if (string.IsNullOrWhiteSpace(targetOverride))
        {
            return !string.IsNullOrWhiteSpace(defaultTarget)
                ? $"自动检测 → {SupportedLanguages.GetDisplayName(defaultTarget)}"
                : "自动检测 · 中英互译";
        }

        return targetOverride switch
        {
            "en" => "中文 → English",
            "zh-CN" => "English → 中文",
            _ => $"自动检测 → {SupportedLanguages.GetDisplayName(targetOverride)}",
        };
    }

    public static string GetDirectionText(string source, string target)
    {
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            return $"{SupportedLanguages.GetDisplayName(target)}（原文）";
        }

        var sourceName = string.Equals(source, "auto", StringComparison.OrdinalIgnoreCase)
            ? "自动检测"
            : SupportedLanguages.GetDisplayName(source);

        return $"{sourceName} → {SupportedLanguages.GetDisplayName(target)}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_gate)
        {
            _generation++;
            CancelPendingWorkLocked();
            CancelCopyResetLocked();
            _speechCts?.Cancel();
            _speechCts?.Dispose();
            _speechCts = null;
        }
    }

    private void ScheduleTranslation(bool skipDebounce)
    {
        if (_disposed) return;

        long generation;
        CancellationTokenSource cts;
        lock (_gate)
        {
            _generation++;
            generation = _generation;
            CancelPendingWorkLocked();
            cts = new CancellationTokenSource();
            _translationCts = cts;
        }

        Dictionary = null;

        var text = _inputText.Trim();
        if (text.Length == 0)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_translationCts, cts))
                {
                    _translationCts.Dispose();
                    _translationCts = null;
                }
            }
            ClearResult();
            return;
        }

        var settings = _settingsProvider();
        var debounce = skipDebounce
            ? TimeSpan.Zero
            : (_debounceOverride ?? settings.GetDebounceDelay());
        var targetOverride = _targetLanguageOverride;
        var sourceOverride = _sourceLanguageOverride;
        var defaultTarget = settings.EffectiveDefaultTargetLanguageCode;
        var token = cts.Token;

        IsLoading = true;
        ErrorMessage = null;

        _ = Task.Run(async () =>
        {
            try
            {
                if (debounce > TimeSpan.Zero)
                {
                    await Task.Delay(debounce, _timeProvider, token).ConfigureAwait(false);
                }

                token.ThrowIfCancellationRequested();

                var result = await _translationService.TranslateAsync(
                    text,
                    sourceOverride,
                    targetOverride,
                    defaultTarget,
                    token).ConfigureAwait(false);

                DispatchToUi(() =>
                {
                    if (token.IsCancellationRequested || !IsCurrentGeneration(generation))
                    {
                        return;
                    }

                    ResultText = result.TranslatedText;
                    ErrorMessage = null;
                    DirectionText = GetDirectionText(result.SourceLanguage, result.TargetLanguage);
                    IsLoading = false;
                    LastTargetLanguage = result.TargetLanguage;
                    Dictionary = result.Dictionary;

                    if (!string.Equals(result.SourceLanguage, result.TargetLanguage, StringComparison.OrdinalIgnoreCase) &&
                        (result.Dictionary is null || result.Dictionary.IsEmpty))
                    {
                        ScheduleEnrichment(text, result.SourceLanguage, result.TargetLanguage, generation);
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                DispatchToUi(() =>
                {
                    if (token.IsCancellationRequested || !IsCurrentGeneration(generation))
                    {
                        return;
                    }

                    ResultText = string.Empty;
                    ErrorMessage = TranslationException.UserFacingErrorMessage;
                    IsLoading = false;
                });
            }
        }, CancellationToken.None);
    }

    private void ScheduleEnrichment(string text, string source, string target, long generation)
    {
        if (_disposed || _dictionaryLookup is null)
        {
            return;
        }

        var settings = _settingsProvider();
        if (!settings.ShowDictionaryCard || !DictionaryService.IsWordLike(text))
        {
            return;
        }

        CancellationTokenSource dictCts;
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            _dictionaryCts?.Cancel();
            _dictionaryCts?.Dispose();
            dictCts = new CancellationTokenSource();
            _dictionaryCts = dictCts;
        }

        var token = dictCts.Token;
        var lookup = _dictionaryLookup;

        _ = Task.Run(async () =>
        {
            try
            {
                var entry = await lookup.LookupAsync(text, source, target, token).ConfigureAwait(false);

                DispatchToUi(() =>
                {
                    if (token.IsCancellationRequested || !IsCurrentGeneration(generation))
                    {
                        return;
                    }

                    Dictionary = entry;
                });
            }
            catch
            {
                // 词典补齐失败静默降级，不影响主译文展示。
            }
        }, CancellationToken.None);
    }

    private bool IsCurrentGeneration(long generation)
    {
        lock (_gate)
        {
            return !_disposed && generation == _generation;
        }
    }

    private void CancelPendingWorkLocked()
    {
        _translationCts?.Cancel();
        _translationCts?.Dispose();
        _translationCts = null;

        _dictionaryCts?.Cancel();
        _dictionaryCts?.Dispose();
        _dictionaryCts = null;
    }

    private void CancelCopyResetLocked()
    {
        _copyResetCts?.Cancel();
        _copyResetCts?.Dispose();
        _copyResetCts = null;
    }

    private void DispatchToUi(Action action)
    {
        if (_uiDispatcher is not null)
        {
            _uiDispatcher(action);
        }
        else
        {
            action();
        }
    }

    private static string? NormalizeLanguageCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : code.Trim();
}
