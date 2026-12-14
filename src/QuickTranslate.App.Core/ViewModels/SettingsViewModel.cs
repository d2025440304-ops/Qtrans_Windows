using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;

namespace QuickTranslate.App.Core.ViewModels;

public sealed record LdfyEngineOption(LdfyEngine Engine, string Code, string DisplayName);

/// <summary>
/// 设置窗口 6 页视图模型（通用 / 翻译 / 外观 / 快捷键 / 隐私 / 关于）。
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    public const string LdfyApiKeySecretKey = "QuickTranslate/ldfy-api-key";

    private readonly ISettingsStore _settingsStore;
    private readonly ISecretStore _secretStore;
    private readonly HotkeyConflictController _hotkeyController;
    private readonly TranslationService _translationService;
    private readonly ILaunchAtLoginService _launchAtLoginService;
    private readonly RaceProvider? _raceProvider;
    private readonly Action<AppAppearanceMode>? _onAppearanceChanged;
    private readonly Action<PanelLayoutMode>? _onPanelLayoutChanged;
    private readonly object _settingsGate = new();

    private AppSettingsModel _settings;
    private string _draftSourceCode = string.Empty;
    private string _draftTargetCode = "zh-CN";
    private bool _isRecordingHotkey;
    private string _apiKeyInput = string.Empty;
    private string? _apiKeyStatus;
    private int _cacheEntryCount;

    public SettingsViewModel(
        ISettingsStore settingsStore,
        ISecretStore secretStore,
        HotkeyConflictController hotkeyController,
        TranslationService translationService,
        ILaunchAtLoginService launchAtLoginService,
        RaceProvider? raceProvider = null,
        Action<AppAppearanceMode>? onAppearanceChanged = null,
        Action<PanelLayoutMode>? onPanelLayoutChanged = null)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _hotkeyController = hotkeyController ?? throw new ArgumentNullException(nameof(hotkeyController));
        _translationService = translationService ?? throw new ArgumentNullException(nameof(translationService));
        _launchAtLoginService = launchAtLoginService ?? throw new ArgumentNullException(nameof(launchAtLoginService));
        _raceProvider = raceProvider;
        _onAppearanceChanged = onAppearanceChanged;
        _onPanelLayoutChanged = onPanelLayoutChanged;

        _settings = _settingsStore.Load();
        _settings.Sanitize();
        _cacheEntryCount = _translationService.CacheEntryCount;

        _hotkeyController.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HotkeyConflictController.HotkeyError))
            {
                OnPropertyChanged(nameof(HotkeyError));
            }
            else if (args.PropertyName == nameof(HotkeyConflictController.ActiveHotkey))
            {
                OnPropertyChanged(nameof(CurrentHotkey));
            }
        };
    }

    public AppSettingsModel CurrentSettings
    {
        get
        {
            lock (_settingsGate)
            {
                return _settings.Clone();
            }
        }
    }

    // --- Tab 1: 通用 ---

    public bool AutoReadSelection
    {
        get { lock (_settingsGate) return _settings.AutoReadSelection; }
        set
        {
            lock (_settingsGate)
            {
                if (_settings.AutoReadSelection == value) return;
                _settings.AutoReadSelection = value;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public bool EnableClipboardFallback
    {
        get { lock (_settingsGate) return _settings.EnableClipboardFallback; }
        set
        {
            lock (_settingsGate)
            {
                if (_settings.EnableClipboardFallback == value) return;
                _settings.EnableClipboardFallback = value;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public bool PasteInstantTranslate
    {
        get { lock (_settingsGate) return _settings.PasteInstantTranslate; }
        set
        {
            lock (_settingsGate)
            {
                if (_settings.PasteInstantTranslate == value) return;
                _settings.PasteInstantTranslate = value;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public bool ShowKeyboardHints
    {
        get { lock (_settingsGate) return _settings.ShowKeyboardHints; }
        set
        {
            lock (_settingsGate)
            {
                if (_settings.ShowKeyboardHints == value) return;
                _settings.ShowKeyboardHints = value;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public bool SuppressInFullscreen
    {
        get { lock (_settingsGate) return _settings.SuppressInFullscreen; }
        set
        {
            lock (_settingsGate)
            {
                if (_settings.SuppressInFullscreen == value) return;
                _settings.SuppressInFullscreen = value;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public bool LaunchAtLogin
    {
        get => _launchAtLoginService.IsEnabled;
        set
        {
            if (_launchAtLoginService.IsEnabled == value) return;
            _launchAtLoginService.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    public int CacheEntryCount
    {
        get => _cacheEntryCount;
        private set => SetProperty(ref _cacheEntryCount, value);
    }

    public void RefreshCacheCount() =>
        CacheEntryCount = _translationService.CacheEntryCount;

    public void ClearCache()
    {
        _translationService.ClearCache();
        RefreshCacheCount();
    }

    // --- Tab 2: 翻译 ---

    public string DefaultTargetLanguageCode
    {
        get { lock (_settingsGate) return _settings.DefaultTargetLanguageCode; }
        set
        {
            var normalized = !string.IsNullOrWhiteSpace(value) && SupportedLanguages.Find(value) is { } lang
                ? lang.Code
                : string.Empty;
            lock (_settingsGate)
            {
                if (string.Equals(_settings.DefaultTargetLanguageCode, normalized, StringComparison.Ordinal)) return;
                _settings.DefaultTargetLanguageCode = normalized;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<TranslationPreset> TranslationPresets
    {
        get
        {
            lock (_settingsGate)
            {
                return [.. _settings.TranslationPresets];
            }
        }
    }

    public string DraftSourceCode
    {
        get => _draftSourceCode;
        set
        {
            var next = value ?? string.Empty;
            if (SetProperty(ref _draftSourceCode, next))
            {
                OnPropertyChanged(nameof(CanAddPreset));
            }
        }
    }

    public string DraftTargetCode
    {
        get => _draftTargetCode;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "zh-CN" : value;
            if (SetProperty(ref _draftTargetCode, next))
            {
                OnPropertyChanged(nameof(CanAddPreset));
            }
        }
    }

    public bool CanAddPreset
    {
        get
        {
            if (SupportedLanguages.Find(_draftTargetCode) is null)
            {
                return false;
            }

            var source = string.IsNullOrWhiteSpace(_draftSourceCode) ? null : _draftSourceCode;
            if (source is not null && SupportedLanguages.Find(source) is null)
            {
                return false;
            }

            lock (_settingsGate)
            {
                return !_settings.TranslationPresets.Any(p =>
                    string.Equals(p.SourceCode, source, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(p.TargetCode, _draftTargetCode, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    public bool AddPreset()
    {
        var targetLang = SupportedLanguages.Find(_draftTargetCode);
        if (targetLang is null)
        {
            return false;
        }

        string? source = null;
        if (!string.IsNullOrWhiteSpace(_draftSourceCode))
        {
            var sourceLang = SupportedLanguages.Find(_draftSourceCode);
            if (sourceLang is null)
            {
                return false;
            }
            source = sourceLang.Code;
        }

        lock (_settingsGate)
        {
            var duplicate = _settings.TranslationPresets.Any(p =>
                string.Equals(p.SourceCode, source, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.TargetCode, targetLang.Code, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                return false;
            }

            _settings.TranslationPresets.Add(new TranslationPreset(Guid.NewGuid(), source, targetLang.Code));
            SaveSettingsLocked();
        }

        OnPropertyChanged(nameof(TranslationPresets));
        OnPropertyChanged(nameof(CanAddPreset));
        return true;
    }

    public bool RemovePreset(Guid id)
    {
        bool removed;
        lock (_settingsGate)
        {
            removed = _settings.TranslationPresets.RemoveAll(p => p.Id == id) > 0;
            if (removed)
            {
                SaveSettingsLocked();
            }
        }

        if (removed)
        {
            OnPropertyChanged(nameof(TranslationPresets));
            OnPropertyChanged(nameof(CanAddPreset));
        }
        return removed;
    }

    public static string GetPresetDisplayName(TranslationPreset preset) => preset.DisplayName;

    public string PanelLayout
    {
        get { lock (_settingsGate) return _settings.PanelLayout; }
        set
        {
            var normalized = string.Equals(value, "horizontal", StringComparison.OrdinalIgnoreCase)
                ? "horizontal"
                : "vertical";
            PanelLayoutMode mode;
            lock (_settingsGate)
            {
                if (string.Equals(_settings.PanelLayout, normalized, StringComparison.Ordinal)) return;
                _settings.PanelLayout = normalized;
                SaveSettingsLocked();
                mode = _settings.GetPanelLayoutMode();
            }
            OnPropertyChanged();
            _onPanelLayoutChanged?.Invoke(mode);
        }
    }

    public string TranslationDebounce
    {
        get { lock (_settingsGate) return _settings.TranslationDebounce; }
        set
        {
            var normalized = value?.ToLowerInvariant() switch
            {
                "fast" => "fast",
                "relaxed" => "relaxed",
                _ => "balanced",
            };
            lock (_settingsGate)
            {
                if (string.Equals(_settings.TranslationDebounce, normalized, StringComparison.Ordinal)) return;
                _settings.TranslationDebounce = normalized;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public bool ShowDictionaryCard
    {
        get { lock (_settingsGate) return _settings.ShowDictionaryCard; }
        set
        {
            lock (_settingsGate)
            {
                if (_settings.ShowDictionaryCard == value) return;
                _settings.ShowDictionaryCard = value;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public bool AllowOnlineTtsFallback
    {
        get { lock (_settingsGate) return _settings.AllowOnlineTtsFallback; }
        set
        {
            lock (_settingsGate)
            {
                if (_settings.AllowOnlineTtsFallback == value) return;
                _settings.AllowOnlineTtsFallback = value;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
        }
    }

    public string LdfyEngineType
    {
        get { lock (_settingsGate) return _settings.LdfyEngineType; }
        set
        {
            var normalized = value switch
            {
                "2" => "2",
                "3" => "3",
                "4" => "4",
                _ => "1",
            };
            lock (_settingsGate)
            {
                if (string.Equals(_settings.LdfyEngineType, normalized, StringComparison.Ordinal)) return;
                _settings.LdfyEngineType = normalized;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedLdfyEngine));
        }
    }

    public LdfyEngine SelectedLdfyEngine
    {
        get { lock (_settingsGate) return _settings.GetLdfyEngine(); }
    }

    public static IReadOnlyList<LdfyEngineOption> LdfyEngineOptions { get; } = Enum.GetValues<LdfyEngine>()
        .Select(e => new LdfyEngineOption(e, e.ToCode(), e.GetDisplayName()))
        .ToArray();

    // --- Tab 3: 外观 ---

    public string AppAppearance
    {
        get { lock (_settingsGate) return _settings.AppAppearance; }
        set
        {
            var normalized = value?.ToLowerInvariant() switch
            {
                "light" => "light",
                "dark" => "dark",
                _ => "system",
            };
            AppAppearanceMode mode;
            lock (_settingsGate)
            {
                if (string.Equals(_settings.AppAppearance, normalized, StringComparison.Ordinal)) return;
                _settings.AppAppearance = normalized;
                SaveSettingsLocked();
                mode = _settings.GetAppearanceMode();
            }
            OnPropertyChanged();
            _onAppearanceChanged?.Invoke(mode);
        }
    }

    public string TranslationTextSize
    {
        get { lock (_settingsGate) return _settings.TranslationTextSize; }
        set
        {
            var normalized = value?.ToLowerInvariant() switch
            {
                "compact" => "compact",
                "large" => "large",
                _ => "standard",
            };
            lock (_settingsGate)
            {
                if (string.Equals(_settings.TranslationTextSize, normalized, StringComparison.Ordinal)) return;
                _settings.TranslationTextSize = normalized;
                SaveSettingsLocked();
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(PreviewInputFontSize));
            OnPropertyChanged(nameof(PreviewOutputFontSize));
        }
    }

    public double PreviewInputFontSize
    {
        get
        {
            lock (_settingsGate)
            {
                return AppSettingsModel.GetFontSizes(_settings.GetTextSizeMode()).InputFontSize;
            }
        }
    }

    public double PreviewOutputFontSize
    {
        get
        {
            lock (_settingsGate)
            {
                return AppSettingsModel.GetFontSizes(_settings.GetTextSizeMode()).OutputFontSize;
            }
        }
    }

    // --- Tab 4: 快捷键 ---

    public HotkeyConfig CurrentHotkey
    {
        get { lock (_settingsGate) return _settings.GetHotkeyConfig(); }
    }

    public string? HotkeyError => _hotkeyController.HotkeyError;

    public bool IsRecordingHotkey
    {
        get => _isRecordingHotkey;
        private set => SetProperty(ref _isRecordingHotkey, value);
    }

    public void BeginHotkeyRecording()
    {
        _hotkeyController.SuspendForRecording();
        IsRecordingHotkey = true;
    }

    public void CancelHotkeyRecording()
    {
        IsRecordingHotkey = false;
        _hotkeyController.ResumeAfterRecording();
    }

    public bool CommitRecordedHotkey(HotkeyConfig config)
    {
        IsRecordingHotkey = false;
        if (!_hotkeyController.UpdateHotkey(config))
        {
            return false;
        }

        lock (_settingsGate)
        {
            _settings.SetHotkeyConfig(config);
            SaveSettingsLocked();
        }
        OnPropertyChanged(nameof(CurrentHotkey));
        return true;
    }

    public bool ResetDefaultHotkey()
    {
        IsRecordingHotkey = false;
        var ok = _hotkeyController.ResetToDefault();
        if (ok)
        {
            lock (_settingsGate)
            {
                _settings.SetHotkeyConfig(HotkeyConfig.Default);
                SaveSettingsLocked();
            }
            OnPropertyChanged(nameof(CurrentHotkey));
        }
        return ok;
    }

    // --- Tab 5: 隐私 ---

    public string ApiKeyInput
    {
        get => _apiKeyInput;
        set => SetProperty(ref _apiKeyInput, value ?? string.Empty);
    }

    public string? ApiKeyStatus
    {
        get => _apiKeyStatus;
        private set => SetProperty(ref _apiKeyStatus, value);
    }

    public bool HasSavedApiKey => !string.IsNullOrWhiteSpace(_secretStore.Load(LdfyApiKeySecretKey));

    public bool SaveApiKey()
    {
        var trimmed = _apiKeyInput.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (_secretStore.Save(LdfyApiKeySecretKey, trimmed))
        {
            ApiKeyInput = string.Empty;
            ApiKeyStatus = "已保存到凭据管理器";
            _raceProvider?.ResetHealth();
            OnPropertyChanged(nameof(HasSavedApiKey));
            return true;
        }

        ApiKeyStatus = "保存失败，请稍后重试";
        return false;
    }

    public bool ClearApiKey()
    {
        var deleted = _secretStore.Delete(LdfyApiKeySecretKey);
        ApiKeyStatus = deleted ? "已从凭据管理器清除" : "清除失败，请稍后重试";
        if (deleted)
        {
            _raceProvider?.ResetHealth();
            OnPropertyChanged(nameof(HasSavedApiKey));
        }
        return deleted;
    }

    public IReadOnlyList<string> BuiltInDenyList => ForegroundPolicyEvaluator.BuiltInDenyList;

    public IReadOnlyList<string> UserDenyList
    {
        get
        {
            lock (_settingsGate)
            {
                return [.. _settings.ClipboardFallbackDenyList];
            }
        }
    }

    public bool AddUserDenyProcess(string? processName)
    {
        var normalized = ForegroundPolicyEvaluator.NormalizeProcessName(processName);
        if (normalized is null)
        {
            return false;
        }

        if (ForegroundPolicyEvaluator.IsBuiltInDenyListed(normalized))
        {
            return false;
        }

        lock (_settingsGate)
        {
            if (_settings.ClipboardFallbackDenyList.Any(x =>
                string.Equals(x, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            _settings.ClipboardFallbackDenyList.Add(normalized);
            SaveSettingsLocked();
        }

        OnPropertyChanged(nameof(UserDenyList));
        return true;
    }

    public bool RemoveUserDenyProcess(string? processName)
    {
        var normalized = ForegroundPolicyEvaluator.NormalizeProcessName(processName);
        if (normalized is null)
        {
            return false;
        }

        bool removed;
        lock (_settingsGate)
        {
            removed = _settings.ClipboardFallbackDenyList.RemoveAll(x =>
                string.Equals(ForegroundPolicyEvaluator.NormalizeProcessName(x), normalized, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                SaveSettingsLocked();
            }
        }

        if (removed)
        {
            OnPropertyChanged(nameof(UserDenyList));
        }
        return removed;
    }

    // --- Tab 6: 关于 ---

    /// <summary>
    /// 恢复默认设置：重置 17 个可配置键，保留 API Key、登录启动状态及 5 个几何键；
    /// 立即重应用外观、布局与默认全局快捷键（热键冲突时保持原生效热键一致，不与存储脱节）。
    /// </summary>
    public void ResetToDefaults()
    {
        IsRecordingHotkey = false;
        var hotkeyResetSucceeded = _hotkeyController.ResetToDefault();

        AppAppearanceMode appearanceMode;
        PanelLayoutMode layoutMode;
        lock (_settingsGate)
        {
            _settings.ResetToDefaults();
            if (!hotkeyResetSucceeded)
            {
                _settings.SetHotkeyConfig(_hotkeyController.ActiveHotkey);
            }

            SaveSettingsLocked();
            appearanceMode = _settings.GetAppearanceMode();
            layoutMode = _settings.GetPanelLayoutMode();
        }

        _onAppearanceChanged?.Invoke(appearanceMode);
        _onPanelLayoutChanged?.Invoke(layoutMode);

        NotifyAllSettingsProperties();
        OnPropertyChanged(nameof(HotkeyError));
    }

    /// <summary>
    /// 更新并持久化 5 个几何记忆键之一（由窗口层异步/防抖触发）。
    /// </summary>
    public void UpdatePanelGeometry(
        double? width = null,
        double? height = null,
        double? sourceFraction = null,
        double? translationFraction = null,
        double? horizontalTranslationFraction = null)
    {
        lock (_settingsGate)
        {
            if (width.HasValue) _settings.PanelWidth = width.Value;
            if (height.HasValue) _settings.PanelHeight = height.Value;
            if (sourceFraction.HasValue) _settings.SourceFraction = sourceFraction.Value;
            if (translationFraction.HasValue) _settings.TranslationFraction = translationFraction.Value;
            if (horizontalTranslationFraction.HasValue) _settings.HorizontalTranslationFraction = horizontalTranslationFraction.Value;

            _settings.Sanitize();
            SaveSettingsLocked();
        }
    }

    private void SaveSettingsLocked() => _settingsStore.Save(_settings);

    private void NotifyAllSettingsProperties()
    {
        OnPropertyChanged(nameof(AutoReadSelection));
        OnPropertyChanged(nameof(EnableClipboardFallback));
        OnPropertyChanged(nameof(PasteInstantTranslate));
        OnPropertyChanged(nameof(ShowKeyboardHints));
        OnPropertyChanged(nameof(SuppressInFullscreen));
        OnPropertyChanged(nameof(DefaultTargetLanguageCode));
        OnPropertyChanged(nameof(TranslationPresets));
        OnPropertyChanged(nameof(CanAddPreset));
        OnPropertyChanged(nameof(PanelLayout));
        OnPropertyChanged(nameof(TranslationDebounce));
        OnPropertyChanged(nameof(ShowDictionaryCard));
        OnPropertyChanged(nameof(AllowOnlineTtsFallback));
        OnPropertyChanged(nameof(LdfyEngineType));
        OnPropertyChanged(nameof(SelectedLdfyEngine));
        OnPropertyChanged(nameof(AppAppearance));
        OnPropertyChanged(nameof(TranslationTextSize));
        OnPropertyChanged(nameof(PreviewInputFontSize));
        OnPropertyChanged(nameof(PreviewOutputFontSize));
        OnPropertyChanged(nameof(CurrentHotkey));
        OnPropertyChanged(nameof(UserDenyList));
    }
}
