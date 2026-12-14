using System.Text.Json;
using QuickTranslate.App.Core.Models;
using QuickTranslate.Core.Models;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class AppSettingsModelTests
{
    [Fact]
    public void Defaults_MatchSpec()
    {
        var model = new AppSettingsModel();

        Assert.True(model.AutoReadSelection);
        Assert.True(model.EnableClipboardFallback);
        Assert.True(model.PasteInstantTranslate);
        Assert.True(model.ShowKeyboardHints);
        Assert.True(model.SuppressInFullscreen);
        Assert.Equal("", model.DefaultTargetLanguageCode);
        Assert.Null(model.EffectiveDefaultTargetLanguageCode);
        Assert.Empty(model.TranslationPresets);
        Assert.Equal("vertical", model.PanelLayout);
        Assert.Equal(PanelLayoutMode.Vertical, model.GetPanelLayoutMode());
        Assert.Equal("balanced", model.TranslationDebounce);
        Assert.Equal(TimeSpan.FromMilliseconds(250), model.GetDebounceDelay());
        Assert.True(model.ShowDictionaryCard);
        Assert.True(model.AllowOnlineTtsFallback);
        Assert.Equal("1", model.LdfyEngineType);
        Assert.Equal(LdfyEngine.DeepL, model.GetLdfyEngine());
        Assert.Equal("system", model.AppAppearance);
        Assert.Equal(AppAppearanceMode.System, model.GetAppearanceMode());
        Assert.Equal("standard", model.TranslationTextSize);
        Assert.Equal((15.0, 16.0), AppSettingsModel.GetFontSizes(model.GetTextSizeMode()));
        Assert.Equal(0x4Du, model.HotkeyVirtualKey);
        Assert.Equal(0x0003u, model.HotkeyModifiers);
        Assert.Equal(HotkeyConfig.Default, model.GetHotkeyConfig());
        Assert.Empty(model.ClipboardFallbackDenyList);

        Assert.Equal(468, model.PanelWidth);
        Assert.Equal(368, model.PanelHeight);
        Assert.Equal(0.38, model.SourceFraction);
        Assert.Equal(0.36, model.TranslationFraction);
        Assert.Equal(0.50, model.HorizontalTranslationFraction);
    }

    [Fact]
    public void JsonRoundTrip_UsesExactSpecPropertyNames()
    {
        var model = new AppSettingsModel
        {
            AutoReadSelection = false,
            EnableClipboardFallback = false,
            PasteInstantTranslate = false,
            ShowKeyboardHints = false,
            SuppressInFullscreen = false,
            DefaultTargetLanguageCode = "ja",
            TranslationPresets = [new TranslationPreset(Guid.NewGuid(), "en", "zh-CN")],
            PanelLayout = "horizontal",
            TranslationDebounce = "fast",
            ShowDictionaryCard = false,
            AllowOnlineTtsFallback = false,
            LdfyEngineType = "3",
            AppAppearance = "dark",
            TranslationTextSize = "large",
            HotkeyVirtualKey = 0x51,
            HotkeyModifiers = HotkeyConfig.ModAlt | HotkeyConfig.ModShift,
            ClipboardFallbackDenyList = ["myterm"],
            PanelWidth = 720,
            PanelHeight = 520,
            SourceFraction = 0.42,
            TranslationFraction = 0.34,
            HorizontalTranslationFraction = 0.55,
        };

        var json = model.ToJson();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var expectedKeys = new[]
        {
            "autoReadSelection", "enableClipboardFallback", "pasteInstantTranslate",
            "showKeyboardHints", "suppressInFullscreen", "defaultTargetLanguageCode",
            "translationPresets", "panelLayout", "translationDebounce",
            "showDictionaryCard", "allowOnlineTtsFallback", "ldfyEngineType",
            "appAppearance", "translationTextSize", "hotkeyVirtualKey",
            "hotkeyModifiers", "clipboardFallbackDenyList",
            "panelWidth", "panelHeight", "sourceFraction",
            "translationFraction", "horizontalTranslationFraction",
        };
        foreach (var key in expectedKeys)
        {
            Assert.True(root.TryGetProperty(key, out _), $"Missing JSON key '{key}'");
        }

        var loaded = AppSettingsModel.FromJson(json);
        Assert.False(loaded.AutoReadSelection);
        Assert.False(loaded.EnableClipboardFallback);
        Assert.Equal("ja", loaded.DefaultTargetLanguageCode);
        Assert.Single(loaded.TranslationPresets);
        Assert.Equal("horizontal", loaded.PanelLayout);
        Assert.Equal("fast", loaded.TranslationDebounce);
        Assert.Equal("3", loaded.LdfyEngineType);
        Assert.Equal("dark", loaded.AppAppearance);
        Assert.Equal("large", loaded.TranslationTextSize);
        Assert.Equal(0x51u, loaded.HotkeyVirtualKey);
        Assert.Equal(HotkeyConfig.ModAlt | HotkeyConfig.ModShift, loaded.HotkeyModifiers);
        Assert.Equal(["myterm"], loaded.ClipboardFallbackDenyList);
        Assert.Equal(720, loaded.PanelWidth);
        Assert.Equal(520, loaded.PanelHeight);
        Assert.Equal(0.42, loaded.SourceFraction);
        Assert.Equal(0.34, loaded.TranslationFraction);
        Assert.Equal(0.55, loaded.HorizontalTranslationFraction);
    }

    [Fact]
    public void ResetToDefaults_ResetsAll17Keys_AndPreserves5GeometryKeys()
    {
        var model = new AppSettingsModel
        {
            AutoReadSelection = false,
            EnableClipboardFallback = false,
            PasteInstantTranslate = false,
            ShowKeyboardHints = false,
            SuppressInFullscreen = false,
            DefaultTargetLanguageCode = "ko",
            TranslationPresets = [new TranslationPreset(Guid.NewGuid(), null, "ja")],
            PanelLayout = "horizontal",
            TranslationDebounce = "relaxed",
            ShowDictionaryCard = false,
            AllowOnlineTtsFallback = false,
            LdfyEngineType = "4",
            AppAppearance = "dark",
            TranslationTextSize = "compact",
            HotkeyVirtualKey = 0x51,
            HotkeyModifiers = HotkeyConfig.ModWin,
            ClipboardFallbackDenyList = ["custom-app"],
            PanelWidth = 800,
            PanelHeight = 600,
            SourceFraction = 0.45,
            TranslationFraction = 0.30,
            HorizontalTranslationFraction = 0.62,
        };

        model.ResetToDefaults();

        Assert.True(model.AutoReadSelection);
        Assert.True(model.EnableClipboardFallback);
        Assert.True(model.PasteInstantTranslate);
        Assert.True(model.ShowKeyboardHints);
        Assert.True(model.SuppressInFullscreen);
        Assert.Equal("", model.DefaultTargetLanguageCode);
        Assert.Empty(model.TranslationPresets);
        Assert.Equal("vertical", model.PanelLayout);
        Assert.Equal("balanced", model.TranslationDebounce);
        Assert.True(model.ShowDictionaryCard);
        Assert.True(model.AllowOnlineTtsFallback);
        Assert.Equal("1", model.LdfyEngineType);
        Assert.Equal("system", model.AppAppearance);
        Assert.Equal("standard", model.TranslationTextSize);
        Assert.Equal(HotkeyConfig.DefaultVirtualKey, model.HotkeyVirtualKey);
        Assert.Equal(HotkeyConfig.DefaultModifiers, model.HotkeyModifiers);
        Assert.Empty(model.ClipboardFallbackDenyList);

        // 5 geometry keys must be preserved
        Assert.Equal(800, model.PanelWidth);
        Assert.Equal(600, model.PanelHeight);
        Assert.Equal(0.45, model.SourceFraction);
        Assert.Equal(0.30, model.TranslationFraction);
        Assert.Equal(0.62, model.HorizontalTranslationFraction);
    }

    [Fact]
    public void InvalidOrCorruptJson_SanitizesCleanly()
    {
        var corrupt = AppSettingsModel.FromJson("{ not valid json");
        Assert.Equal(468, corrupt.PanelWidth);
        Assert.Equal(HotkeyConfig.Default, corrupt.GetHotkeyConfig());

        var invalidValues = AppSettingsModel.FromJson("""
        {
          "defaultTargetLanguageCode": "xx-invalid",
          "panelLayout": "diagonal",
          "translationDebounce": "turbo",
          "ldfyEngineType": "99",
          "appAppearance": "neon",
          "translationTextSize": "giant",
          "hotkeyVirtualKey": 0,
          "hotkeyModifiers": 0,
          "panelWidth": 10,
          "panelHeight": 99999,
          "sourceFraction": 0.99,
          "translationFraction": -1,
          "horizontalTranslationFraction": 0.01
        }
        """);

        Assert.Equal("", invalidValues.DefaultTargetLanguageCode);
        Assert.Null(invalidValues.EffectiveDefaultTargetLanguageCode);
        Assert.Equal("vertical", invalidValues.PanelLayout);
        Assert.Equal("balanced", invalidValues.TranslationDebounce);
        Assert.Equal("1", invalidValues.LdfyEngineType);
        Assert.Equal("system", invalidValues.AppAppearance);
        Assert.Equal("standard", invalidValues.TranslationTextSize);
        Assert.Equal(HotkeyConfig.Default, invalidValues.GetHotkeyConfig());
        Assert.Equal(468, invalidValues.PanelWidth);
        Assert.Equal(368, invalidValues.PanelHeight);
        Assert.Equal(0.38, invalidValues.SourceFraction);
        Assert.Equal(0.36, invalidValues.TranslationFraction);
        Assert.Equal(0.50, invalidValues.HorizontalTranslationFraction);
    }

    [Fact]
    public void SettingsPathResolver_DetectsPortableMarker()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"qt-path-test-{Guid.NewGuid():N}");
        var appDir = Path.Combine(tempDir, "app");
        var localAppData = Path.Combine(tempDir, "localappdata");
        Directory.CreateDirectory(appDir);

        try
        {
            var installed = SettingsPathResolver.Resolve(appDir, localAppData);
            Assert.False(installed.IsPortableMode);
            Assert.Equal(Path.Combine(localAppData, "QuickTranslate", "settings.json"), installed.SettingsFilePath);

            File.WriteAllText(Path.Combine(appDir, ".portable"), "");
            var portable = SettingsPathResolver.Resolve(appDir, localAppData);
            Assert.True(portable.IsPortableMode);
            Assert.Equal(Path.Combine(appDir, "data", "settings.json"), portable.SettingsFilePath);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void HotkeyConfig_ValidationDisplayAndKeyNames()
    {
        Assert.Equal("Ctrl+Alt+M", HotkeyConfig.Default.DisplayText);
        Assert.Equal(HotkeyConfig.ModControl | HotkeyConfig.ModAlt | HotkeyConfig.ModNoRepeat, HotkeyConfig.Default.RegistrationModifiers);
        Assert.True(HotkeyConfig.Default.IsValid);

        // Masks out extra bits like MOD_NOREPEAT
        var masked = new HotkeyConfig(0x41, HotkeyConfig.ModControl | HotkeyConfig.ModNoRepeat);
        Assert.Equal(HotkeyConfig.ModControl, masked.Modifiers);
        Assert.Equal("Ctrl+A", masked.DisplayText);

        // Canonical order: Ctrl+Alt+Shift+Win+<Key>
        var allMods = new HotkeyConfig(0x70, HotkeyConfig.ModWin | HotkeyConfig.ModShift | HotkeyConfig.ModAlt | HotkeyConfig.ModControl);
        Assert.Equal("Ctrl+Alt+Shift+Win+F1", allMods.DisplayText);

        // Invalid cases
        Assert.False(new HotkeyConfig(0x4D, 0).IsValid);
        Assert.False(new HotkeyConfig(0, HotkeyConfig.ModControl).IsValid);
        Assert.False(new HotkeyConfig(0x10, HotkeyConfig.ModControl).IsValid); // VK_SHIFT
        Assert.False(new HotkeyConfig(0xA2, HotkeyConfig.ModAlt).IsValid); // VK_LCONTROL
        Assert.False(new HotkeyConfig(0x5B, HotkeyConfig.ModControl).IsValid); // VK_LWIN

        // OEM & Special keys
        Assert.Equal("Space", HotkeyConfig.KeyName(0x20));
        Assert.Equal("Enter", HotkeyConfig.KeyName(0x0D));
        Assert.Equal("Backspace", HotkeyConfig.KeyName(0x08));
        Assert.Equal("Delete", HotkeyConfig.KeyName(0x2E));
        Assert.Equal("Home", HotkeyConfig.KeyName(0x24));
        Assert.Equal("End", HotkeyConfig.KeyName(0x23));
        Assert.Equal("PageUp", HotkeyConfig.KeyName(0x21));
        Assert.Equal("PageDown", HotkeyConfig.KeyName(0x22));
        Assert.Equal("Left", HotkeyConfig.KeyName(0x25));
        Assert.Equal("Up", HotkeyConfig.KeyName(0x26));
        Assert.Equal("Right", HotkeyConfig.KeyName(0x27));
        Assert.Equal("Down", HotkeyConfig.KeyName(0x28));
        Assert.Equal(";", HotkeyConfig.KeyName(0xBA));
        Assert.Equal("=", HotkeyConfig.KeyName(0xBB));
        Assert.Equal(",", HotkeyConfig.KeyName(0xBC));
        Assert.Equal("-", HotkeyConfig.KeyName(0xBD));
        Assert.Equal(".", HotkeyConfig.KeyName(0xBE));
        Assert.Equal("/", HotkeyConfig.KeyName(0xBF));
        Assert.Equal("`", HotkeyConfig.KeyName(0xC0));
        Assert.Equal("[", HotkeyConfig.KeyName(0xDB));
        Assert.Equal("\\", HotkeyConfig.KeyName(0xDC));
        Assert.Equal("]", HotkeyConfig.KeyName(0xDD));
        Assert.Equal("'", HotkeyConfig.KeyName(0xDE));
        Assert.Equal("Key 0xFE", HotkeyConfig.KeyName(0xFE));
    }
}
