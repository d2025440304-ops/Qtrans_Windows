using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public void GeneralAndCacheTab_UpdatesSettingsAndClearsCache()
    {
        var store = new MockSettingsStore();
        var secrets = new MockSecretStore();
        var hotkeyMgr = new MockGlobalHotkeyManager();
        using var hotkeyCtrl = new HotkeyConflictController(hotkeyMgr);
        var cache = new QuickTranslate.Core.Cache.TranslationCache();
        cache.Set("k1", "v1");
        var service = new TranslationService(new MockTranslationProvider("x"), cache: cache);
        var login = new MockLaunchAtLoginService();

        var vm = new SettingsViewModel(store, secrets, hotkeyCtrl, service, login);

        Assert.Equal(1, vm.CacheEntryCount);
        vm.ClearCache();
        Assert.Equal(0, vm.CacheEntryCount);

        vm.AutoReadSelection = false;
        vm.EnableClipboardFallback = false;
        vm.PasteInstantTranslate = false;
        vm.ShowKeyboardHints = false;
        vm.SuppressInFullscreen = false;
        vm.LaunchAtLogin = true;

        Assert.False(store.Stored.AutoReadSelection);
        Assert.False(store.Stored.EnableClipboardFallback);
        Assert.False(store.Stored.PasteInstantTranslate);
        Assert.False(store.Stored.ShowKeyboardHints);
        Assert.False(store.Stored.SuppressInFullscreen);
        Assert.True(login.IsEnabled);
    }

    [Fact]
    public void TranslationTab_PresetsDedupAndLayoutNotificationsAndEngineDisplayNames()
    {
        var store = new MockSettingsStore();
        var secrets = new MockSecretStore();
        using var hotkeyCtrl = new HotkeyConflictController(new MockGlobalHotkeyManager());
        var service = new TranslationService(new MockTranslationProvider("x"));
        var login = new MockLaunchAtLoginService();
        PanelLayoutMode? layoutCallback = null;

        var vm = new SettingsViewModel(
            store,
            secrets,
            hotkeyCtrl,
            service,
            login,
            onPanelLayoutChanged: mode => layoutCallback = mode);

        vm.DraftSourceCode = "ja";
        vm.DraftTargetCode = "zh-CN";
        Assert.True(vm.CanAddPreset);
        Assert.True(vm.AddPreset());
        Assert.Single(vm.TranslationPresets);
        Assert.Equal("日本語 → 简体中文", SettingsViewModel.GetPresetDisplayName(vm.TranslationPresets[0]));

        // Duplicate blocked
        Assert.False(vm.CanAddPreset);
        Assert.False(vm.AddPreset());

        // Remove works
        Assert.True(vm.RemovePreset(vm.TranslationPresets[0].Id));
        Assert.Empty(vm.TranslationPresets);

        vm.PanelLayout = "horizontal";
        Assert.Equal(PanelLayoutMode.Horizontal, layoutCallback);

        vm.LdfyEngineType = "3";
        Assert.Equal(LdfyEngine.Baidu, vm.SelectedLdfyEngine);
        Assert.Equal("百度", vm.SelectedLdfyEngine.GetDisplayName());
        Assert.Equal(4, SettingsViewModel.LdfyEngineOptions.Count);
    }

    [Fact]
    public void AppearanceAndShortcutAndPrivacyTabs_WorkEndToEnd()
    {
        var store = new MockSettingsStore();
        var secrets = new MockSecretStore();
        var hotkeyMgr = new MockGlobalHotkeyManager();
        using var hotkeyCtrl = new HotkeyConflictController(hotkeyMgr);
        hotkeyCtrl.Start(HotkeyConfig.Default);
        var service = new TranslationService(new MockTranslationProvider("x"));
        var login = new MockLaunchAtLoginService();
        var race = new RaceProvider([new MockTranslationProvider("x")]);

        AppAppearanceMode? appearanceCallback = null;
        var vm = new SettingsViewModel(
            store,
            secrets,
            hotkeyCtrl,
            service,
            login,
            raceProvider: race,
            onAppearanceChanged: mode => appearanceCallback = mode);

        // Appearance
        vm.AppAppearance = "dark";
        Assert.Equal(AppAppearanceMode.Dark, appearanceCallback);
        vm.TranslationTextSize = "large";
        Assert.Equal(17.0, vm.PreviewInputFontSize);
        Assert.Equal(19.0, vm.PreviewOutputFontSize);

        // Shortcut recording
        vm.BeginHotkeyRecording();
        Assert.True(vm.IsRecordingHotkey);
        Assert.False(hotkeyMgr.IsRegistered);

        var nextHotkey = new HotkeyConfig(0x4B, HotkeyConfig.ModControl | HotkeyConfig.ModShift);
        Assert.True(vm.CommitRecordedHotkey(nextHotkey));
        Assert.False(vm.IsRecordingHotkey);
        Assert.Equal(nextHotkey, vm.CurrentHotkey);
        Assert.Equal(nextHotkey.VirtualKey, store.Stored.HotkeyVirtualKey);

        // Privacy API key & deny list
        vm.ApiKeyInput = "  my-secret-key  ";
        Assert.True(vm.SaveApiKey());
        Assert.Equal("", vm.ApiKeyInput);
        Assert.Equal("my-secret-key", secrets.Load(SettingsViewModel.LdfyApiKeySecretKey));
        Assert.True(vm.HasSavedApiKey);

        Assert.True(vm.ClearApiKey());
        Assert.False(vm.HasSavedApiKey);

        // Cannot add built-in deny list item as duplicate
        Assert.False(vm.AddUserDenyProcess("WindowsTerminal.exe"));
        Assert.True(vm.AddUserDenyProcess(@"C:\Tools\MyShell.EXE"));
        Assert.Equal(["myshell"], vm.UserDenyList);
        Assert.False(vm.AddUserDenyProcess("myshell"));
        Assert.True(vm.RemoveUserDenyProcess("MYSHELL.exe"));
        Assert.Empty(vm.UserDenyList);
    }

    [Fact]
    public void ResetToDefaults_PreservesKeyLaunchAtLoginAnd5GeometryKeys_AndReappliesAppearanceAndHotkey()
    {
        var store = new MockSettingsStore
        {
            Stored = new AppSettingsModel
            {
                AutoReadSelection = false,
                DefaultTargetLanguageCode = "fr",
                AppAppearance = "dark",
                HotkeyVirtualKey = 0x51,
                HotkeyModifiers = HotkeyConfig.ModAlt,
                ClipboardFallbackDenyList = ["customterm"],
                PanelWidth = 760,
                PanelHeight = 540,
                SourceFraction = 0.44,
                TranslationFraction = 0.32,
                HorizontalTranslationFraction = 0.58,
            },
        };
        var secrets = new MockSecretStore();
        secrets.Save(SettingsViewModel.LdfyApiKeySecretKey, "keep-me");

        var hotkeyMgr = new MockGlobalHotkeyManager();
        using var hotkeyCtrl = new HotkeyConflictController(hotkeyMgr, store.Stored.GetHotkeyConfig());
        hotkeyCtrl.Start();

        var service = new TranslationService(new MockTranslationProvider("x"));
        var login = new MockLaunchAtLoginService();
        login.SetEnabled(true);

        AppAppearanceMode? lastAppearance = null;
        var vm = new SettingsViewModel(
            store,
            secrets,
            hotkeyCtrl,
            service,
            login,
            onAppearanceChanged: mode => lastAppearance = mode);

        vm.ResetToDefaults();

        // Resettable settings restored
        Assert.True(vm.AutoReadSelection);
        Assert.Equal("", vm.DefaultTargetLanguageCode);
        Assert.Equal("system", vm.AppAppearance);
        Assert.Equal(AppAppearanceMode.System, lastAppearance);
        Assert.Equal(HotkeyConfig.Default, vm.CurrentHotkey);
        Assert.Equal(HotkeyConfig.Default, hotkeyMgr.RegisteredConfig);
        Assert.Empty(vm.UserDenyList);

        // API key, launch at login, and 5 geometry keys preserved
        Assert.Equal("keep-me", secrets.Load(SettingsViewModel.LdfyApiKeySecretKey));
        Assert.True(vm.LaunchAtLogin);
        Assert.Equal(760, store.Stored.PanelWidth);
        Assert.Equal(540, store.Stored.PanelHeight);
        Assert.Equal(0.44, store.Stored.SourceFraction);
        Assert.Equal(0.32, store.Stored.TranslationFraction);
        Assert.Equal(0.58, store.Stored.HorizontalTranslationFraction);
    }
}
