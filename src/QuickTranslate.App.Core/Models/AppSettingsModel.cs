using System.Text.Json;
using System.Text.Json.Serialization;
using QuickTranslate.Core.Models;

namespace QuickTranslate.App.Core.Models;

public enum PanelLayoutMode
{
    Vertical,
    Horizontal,
}

public enum TranslationDebounceMode
{
    Fast,
    Balanced,
    Relaxed,
}

public enum AppAppearanceMode
{
    System,
    Light,
    Dark,
}

public enum TranslationTextSizeMode
{
    Compact,
    Standard,
    Large,
}

public sealed record SettingsPathResolution(string SettingsFilePath, bool IsPortableMode);

public static class SettingsPathResolver
{
    public const string PortableMarkerFileName = ".portable";

    public static SettingsPathResolution Resolve(string baseDirectory, string localAppData)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory) &&
            File.Exists(Path.Combine(baseDirectory, PortableMarkerFileName)))
        {
            return new SettingsPathResolution(
                Path.Combine(baseDirectory, "data", "settings.json"),
                IsPortableMode: true);
        }

        return new SettingsPathResolution(
            Path.Combine(localAppData, "QuickTranslate", "settings.json"),
            IsPortableMode: false);
    }
}

/// <summary>
/// 应用设置模型（17 个可重置配置键 + 5 个 ResetToDefaults 保留的几何键）。
/// JSON 键名与默认值严格对齐 PLAN_WINDOWS.md §1.5。
/// </summary>
public sealed class AppSettingsModel
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    // --- 17 Configurable Keys ---

    [JsonPropertyName("autoReadSelection")]
    public bool AutoReadSelection { get; set; } = true;

    [JsonPropertyName("enableClipboardFallback")]
    public bool EnableClipboardFallback { get; set; } = true;

    [JsonPropertyName("pasteInstantTranslate")]
    public bool PasteInstantTranslate { get; set; } = true;

    [JsonPropertyName("showKeyboardHints")]
    public bool ShowKeyboardHints { get; set; } = true;

    [JsonPropertyName("suppressInFullscreen")]
    public bool SuppressInFullscreen { get; set; } = true;

    [JsonPropertyName("defaultTargetLanguageCode")]
    public string DefaultTargetLanguageCode { get; set; } = "";

    [JsonPropertyName("translationPresets")]
    public List<TranslationPreset> TranslationPresets { get; set; } = [];

    [JsonPropertyName("panelLayout")]
    public string PanelLayout { get; set; } = "vertical";

    [JsonPropertyName("translationDebounce")]
    public string TranslationDebounce { get; set; } = "balanced";

    [JsonPropertyName("showDictionaryCard")]
    public bool ShowDictionaryCard { get; set; } = true;

    [JsonPropertyName("allowOnlineTtsFallback")]
    public bool AllowOnlineTtsFallback { get; set; } = true;

    [JsonPropertyName("ldfyEngineType")]
    public string LdfyEngineType { get; set; } = "1";

    [JsonPropertyName("appAppearance")]
    public string AppAppearance { get; set; } = "system";

    [JsonPropertyName("translationTextSize")]
    public string TranslationTextSize { get; set; } = "standard";

    [JsonPropertyName("hotkeyVirtualKey")]
    public uint HotkeyVirtualKey { get; set; } = HotkeyConfig.DefaultVirtualKey;

    [JsonPropertyName("hotkeyModifiers")]
    public uint HotkeyModifiers { get; set; } = HotkeyConfig.DefaultModifiers;

    [JsonPropertyName("clipboardFallbackDenyList")]
    public List<string> ClipboardFallbackDenyList { get; set; } = [];

    // --- 5 Geometry Keys (PRESERVED by ResetToDefaults) ---

    [JsonPropertyName("panelWidth")]
    public double PanelWidth { get; set; } = WindowPlacementMath.DefaultWidthDip;

    [JsonPropertyName("panelHeight")]
    public double PanelHeight { get; set; } = WindowPlacementMath.DefaultHeightDip;

    [JsonPropertyName("sourceFraction")]
    public double SourceFraction { get; set; } = PaneLayoutMath.DefaultSourceFraction;

    [JsonPropertyName("translationFraction")]
    public double TranslationFraction { get; set; } = PaneLayoutMath.DefaultTranslationFraction;

    [JsonPropertyName("horizontalTranslationFraction")]
    public double HorizontalTranslationFraction { get; set; } = PaneLayoutMath.DefaultHorizontalTranslationFraction;

    // --- Computed Helpers ---

    [JsonIgnore]
    public string? EffectiveDefaultTargetLanguageCode =>
        !string.IsNullOrWhiteSpace(DefaultTargetLanguageCode) &&
        SupportedLanguages.Find(DefaultTargetLanguageCode) is { } lang
            ? lang.Code
            : null;

    public PanelLayoutMode GetPanelLayoutMode() =>
        string.Equals(PanelLayout, "horizontal", StringComparison.OrdinalIgnoreCase)
            ? PanelLayoutMode.Horizontal
            : PanelLayoutMode.Vertical;

    public TranslationDebounceMode GetDebounceMode() => TranslationDebounce?.ToLowerInvariant() switch
    {
        "fast" => TranslationDebounceMode.Fast,
        "relaxed" => TranslationDebounceMode.Relaxed,
        _ => TranslationDebounceMode.Balanced,
    };

    public TimeSpan GetDebounceDelay() => GetDebounceDelay(GetDebounceMode());

    public static TimeSpan GetDebounceDelay(TranslationDebounceMode mode) => mode switch
    {
        TranslationDebounceMode.Fast => TimeSpan.FromMilliseconds(120),
        TranslationDebounceMode.Relaxed => TimeSpan.FromMilliseconds(400),
        _ => TimeSpan.FromMilliseconds(250),
    };

    public AppAppearanceMode GetAppearanceMode() => AppAppearance?.ToLowerInvariant() switch
    {
        "light" => AppAppearanceMode.Light,
        "dark" => AppAppearanceMode.Dark,
        _ => AppAppearanceMode.System,
    };

    public TranslationTextSizeMode GetTextSizeMode() => TranslationTextSize?.ToLowerInvariant() switch
    {
        "compact" => TranslationTextSizeMode.Compact,
        "large" => TranslationTextSizeMode.Large,
        _ => TranslationTextSizeMode.Standard,
    };

    public static (double InputFontSize, double OutputFontSize) GetFontSizes(TranslationTextSizeMode mode) => mode switch
    {
        TranslationTextSizeMode.Compact => (13.0, 14.0),
        TranslationTextSizeMode.Large => (17.0, 19.0),
        _ => (15.0, 16.0),
    };

    public LdfyEngine GetLdfyEngine() => LdfyEngineType switch
    {
        "2" => LdfyEngine.Google,
        "3" => LdfyEngine.Baidu,
        "4" => LdfyEngine.Youdao,
        _ => LdfyEngine.DeepL,
    };

    public HotkeyConfig GetHotkeyConfig()
    {
        var config = new HotkeyConfig(HotkeyVirtualKey, HotkeyModifiers);
        return config.IsValid ? config : HotkeyConfig.Default;
    }

    public void SetHotkeyConfig(HotkeyConfig config)
    {
        var valid = config.IsValid ? config : HotkeyConfig.Default;
        HotkeyVirtualKey = valid.VirtualKey;
        HotkeyModifiers = valid.Modifiers & HotkeyConfig.ModifierMask;
    }

    /// <summary>
    /// 恢复 17 个可配置项为默认值，严格保留 5 个窗口与分栏几何键。
    /// </summary>
    public void ResetToDefaults()
    {
        AutoReadSelection = true;
        EnableClipboardFallback = true;
        PasteInstantTranslate = true;
        ShowKeyboardHints = true;
        SuppressInFullscreen = true;
        DefaultTargetLanguageCode = "";
        TranslationPresets = [];
        PanelLayout = "vertical";
        TranslationDebounce = "balanced";
        ShowDictionaryCard = true;
        AllowOnlineTtsFallback = true;
        LdfyEngineType = "1";
        AppAppearance = "system";
        TranslationTextSize = "standard";
        HotkeyVirtualKey = HotkeyConfig.DefaultVirtualKey;
        HotkeyModifiers = HotkeyConfig.DefaultModifiers;
        ClipboardFallbackDenyList = [];
    }

    public void Sanitize()
    {
        DefaultTargetLanguageCode = EffectiveDefaultTargetLanguageCode ?? "";

        TranslationPresets = (TranslationPresets ?? [])
            .Where(p => p is not null && SupportedLanguages.Find(p.TargetCode) is not null)
            .Select(p =>
            {
                var normalizedSource = !string.IsNullOrWhiteSpace(p.SourceCode) &&
                                       SupportedLanguages.Find(p.SourceCode) is { } src
                    ? src.Code
                    : null;
                var normalizedTarget = SupportedLanguages.Find(p.TargetCode)!.Code;
                var id = p.Id == Guid.Empty ? Guid.NewGuid() : p.Id;
                return new TranslationPreset(id, normalizedSource, normalizedTarget);
            })
            .ToList();

        PanelLayout = GetPanelLayoutMode() == PanelLayoutMode.Horizontal ? "horizontal" : "vertical";
        TranslationDebounce = GetDebounceMode() switch
        {
            TranslationDebounceMode.Fast => "fast",
            TranslationDebounceMode.Relaxed => "relaxed",
            _ => "balanced",
        };
        LdfyEngineType = GetLdfyEngine().ToCode();
        AppAppearance = GetAppearanceMode() switch
        {
            AppAppearanceMode.Light => "light",
            AppAppearanceMode.Dark => "dark",
            _ => "system",
        };
        TranslationTextSize = GetTextSizeMode() switch
        {
            TranslationTextSizeMode.Compact => "compact",
            TranslationTextSizeMode.Large => "large",
            _ => "standard",
        };

        var hotkey = new HotkeyConfig(HotkeyVirtualKey, HotkeyModifiers);
        if (!hotkey.IsValid)
        {
            hotkey = HotkeyConfig.Default;
        }
        HotkeyVirtualKey = hotkey.VirtualKey;
        HotkeyModifiers = hotkey.Modifiers;

        ClipboardFallbackDenyList = (ClipboardFallbackDenyList ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        PanelWidth = double.IsFinite(PanelWidth) && PanelWidth >= WindowPlacementMath.MinWidthDip && PanelWidth <= WindowPlacementMath.MaxWidthDip
            ? PanelWidth
            : WindowPlacementMath.DefaultWidthDip;
        PanelHeight = double.IsFinite(PanelHeight) && PanelHeight >= WindowPlacementMath.MinHeightDip && PanelHeight <= WindowPlacementMath.MaxHeightDip
            ? PanelHeight
            : WindowPlacementMath.DefaultHeightDip;

        SourceFraction = PaneLayoutMath.SanitizedFraction(SourceFraction, PaneLayoutMath.DefaultSourceFraction);
        TranslationFraction = PaneLayoutMath.SanitizedFraction(TranslationFraction, PaneLayoutMath.DefaultTranslationFraction);
        HorizontalTranslationFraction = PaneLayoutMath.SanitizedFraction(HorizontalTranslationFraction, PaneLayoutMath.DefaultHorizontalTranslationFraction);
    }

    public AppSettingsModel Clone()
    {
        return new AppSettingsModel
        {
            AutoReadSelection = AutoReadSelection,
            EnableClipboardFallback = EnableClipboardFallback,
            PasteInstantTranslate = PasteInstantTranslate,
            ShowKeyboardHints = ShowKeyboardHints,
            SuppressInFullscreen = SuppressInFullscreen,
            DefaultTargetLanguageCode = DefaultTargetLanguageCode,
            TranslationPresets = [.. TranslationPresets],
            PanelLayout = PanelLayout,
            TranslationDebounce = TranslationDebounce,
            ShowDictionaryCard = ShowDictionaryCard,
            AllowOnlineTtsFallback = AllowOnlineTtsFallback,
            LdfyEngineType = LdfyEngineType,
            AppAppearance = AppAppearance,
            TranslationTextSize = TranslationTextSize,
            HotkeyVirtualKey = HotkeyVirtualKey,
            HotkeyModifiers = HotkeyModifiers,
            ClipboardFallbackDenyList = [.. ClipboardFallbackDenyList],
            PanelWidth = PanelWidth,
            PanelHeight = PanelHeight,
            SourceFraction = SourceFraction,
            TranslationFraction = TranslationFraction,
            HorizontalTranslationFraction = HorizontalTranslationFraction,
        };
    }

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static AppSettingsModel FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AppSettingsModel();
        }

        try
        {
            var model = JsonSerializer.Deserialize<AppSettingsModel>(json, SerializerOptions)
                        ?? new AppSettingsModel();
            model.Sanitize();
            return model;
        }
        catch
        {
            return new AppSettingsModel();
        }
    }
}
