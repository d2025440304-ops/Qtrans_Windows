using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Coordinator;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class Gate2AdversarialAppProbeTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.75)]
    [InlineData(2.5)]
    public void WindowPlacementMath_ExtremeDpiAndTinyMonitor_NeverOverflowsWorkArea(double dpiScale)
    {
        var standard = new MonitorWorkArea(0, 0, 1920, 1040, dpiScale);
        var rect = WindowPlacementMath.ComputePlacement(standard, 468, 368, "vertical");
        Assert.True(rect.X >= standard.PixelLeft);
        Assert.True(rect.Y >= standard.PixelTop);
        Assert.True(rect.X + rect.Width <= standard.PixelRight);
        Assert.True(rect.Y + rect.Height <= standard.PixelBottom);

        var tiny = new MonitorWorkArea(100, 100, 300, 250, dpiScale);
        var tinyRect = WindowPlacementMath.ComputePlacement(tiny, 680, 500, "horizontal");
        Assert.Equal(100, tinyRect.X);
        Assert.Equal(100, tinyRect.Y);
        Assert.Equal(200, tinyRect.Width);
        Assert.Equal(150, tinyRect.Height);

        var zero = new MonitorWorkArea(50, 60, 50, 60, dpiScale);
        var zeroRect = WindowPlacementMath.ComputePlacement(zero, 468, 368, "vertical");
        Assert.Equal(50, zeroRect.X);
        Assert.Equal(60, zeroRect.Y);
        Assert.Equal(0, zeroRect.Width);
        Assert.Equal(0, zeroRect.Height);
    }

    [Fact]
    public void PaneLayoutMath_ExtremeSmallAndInvalidSizes_StayFiniteAndNonNegative()
    {
        var zero = PaneLayoutMath.ResolveHeights(0, true, 0.38, 0.36);
        Assert.Equal(new PaneHeights(0, 0, 0), zero);

        var nan = PaneLayoutMath.ResolveHeights(double.NaN, true, double.NaN, double.PositiveInfinity);
        Assert.Equal(new PaneHeights(0, 0, 0), nan);

        var small = PaneLayoutMath.ResolveHeights(60, true, 0.38, 0.36);
        Assert.InRange(Math.Abs((small.Source + small.Translation + small.Dictionary) - 60), 0, 0.001);
        Assert.True(small.Source > 0 && small.Translation > 0 && small.Dictionary > 0);
    }

    [Fact]
    public void AppSettingsModel_NullCollectionsAndCorruptJson_RecoverWithoutCrash()
    {
        var nullCollections = AppSettingsModel.FromJson("""
        {
          "translationPresets": null,
          "clipboardFallbackDenyList": null,
          "panelWidth": 520,
          "panelHeight": 410,
          "sourceFraction": 0.42,
          "translationFraction": 0.33,
          "horizontalTranslationFraction": 0.55
        }
        """);

        Assert.Empty(nullCollections.TranslationPresets);
        Assert.Empty(nullCollections.ClipboardFallbackDenyList);
        Assert.Equal(520, nullCollections.PanelWidth);
        Assert.Equal(410, nullCollections.PanelHeight);

        nullCollections.ResetToDefaults();
        Assert.Equal(520, nullCollections.PanelWidth);
        Assert.Equal(410, nullCollections.PanelHeight);
        Assert.Equal(0.42, nullCollections.SourceFraction);
        Assert.Equal(0.33, nullCollections.TranslationFraction);
        Assert.Equal(0.55, nullCollections.HorizontalTranslationFraction);
    }

    [Fact]
    public async Task AppCoordinator_RapidDoubleHotkey_LeavesWindowHiddenWithZeroPendingTranslation()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(50, ct);
                return new SelectionPayload("selected", DateTimeOffset.UtcNow);
            },
        };

        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("译文")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm);

        var first = coordinator.OnHotkeyPressedAsync();
        var second = coordinator.OnHotkeyPressedAsync();
        await Task.WhenAll(first, second);

        Assert.Equal(CoordinatorState.Hidden, coordinator.State);
        Assert.Equal(string.Empty, vm.InputText);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task AppCoordinator_HideRaceBetweenLockExitAndFillSelection_MustNotPopulateHiddenWindow()
    {
        var window = new HookableWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader
        {
            Handler = (_, _, _) => Task.FromResult<SelectionPayload?>(
                new SelectionPayload("delayed selection", DateTimeOffset.UtcNow)),
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(
            new TranslationService(new MockTranslationProvider("延迟译文")),
            debounceOverride: TimeSpan.FromMilliseconds(5));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        // Deterministically simulate Hide() arriving on the UI thread immediately after
        // ShowOrActivateInternalAsync exits lock(_gate) and before FillSelection executes.
        window.OnPromote = () => coordinator.Hide();

        await coordinator.OnHotkeyPressedAsync();

        Assert.Equal(CoordinatorState.Hidden, coordinator.State);
        Assert.Equal(string.Empty, vm.InputText);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public void SettingsViewModel_ResetToDefaultsWhenDefaultHotkeyConflicts_MustNotDesyncCurrentHotkeyFromActiveHotkey()
    {
        var customHotkey = new HotkeyConfig(0x4B, HotkeyConfig.ModControl | HotkeyConfig.ModShift);
        var store = new MockSettingsStore
        {
            Stored = new AppSettingsModel
            {
                HotkeyVirtualKey = customHotkey.VirtualKey,
                HotkeyModifiers = customHotkey.Modifiers,
            },
        };
        var secrets = new MockSecretStore();
        var hotkeyMgr = new MockGlobalHotkeyManager
        {
            RegisterPredicate = cfg => cfg != HotkeyConfig.Default,
        };
        using var hotkeyCtrl = new HotkeyConflictController(hotkeyMgr, customHotkey);
        hotkeyCtrl.Start(customHotkey);

        var service = new TranslationService(new MockTranslationProvider("x"));
        var login = new MockLaunchAtLoginService();
        var vm = new SettingsViewModel(store, secrets, hotkeyCtrl, service, login);

        vm.ResetToDefaults();

        // ActiveHotkey remains Ctrl+Shift+K because Ctrl+Alt+M failed to register;
        // persisted/displayed CurrentHotkey should not silently diverge from ActiveHotkey.
        Assert.Equal(hotkeyCtrl.ActiveHotkey, vm.CurrentHotkey);
        Assert.Equal(hotkeyCtrl.ActiveHotkey, store.Stored.GetHotkeyConfig());
    }

    [Fact]
    public async Task SettingsViewModel_ConcurrentUpdatePanelGeometryAndReads_RemainThreadSafeAndBounded()
    {
        var store = new MockSettingsStore();
        var secrets = new MockSecretStore();
        using var hotkeyCtrl = new HotkeyConflictController(new MockGlobalHotkeyManager());
        var service = new TranslationService(new MockTranslationProvider("x"));
        var login = new MockLaunchAtLoginService();
        var vm = new SettingsViewModel(store, secrets, hotkeyCtrl, service, login);

        var tasks = new List<Task>();
        for (var t = 0; t < 8; t++)
        {
            var workerId = t;
            tasks.Add(Task.Run(() =>
            {
                for (var i = 0; i < 50; i++)
                {
                    vm.UpdatePanelGeometry(
                        width: 500 + ((workerId * 10 + i) % 300),
                        height: 400 + ((workerId * 10 + i) % 200),
                        sourceFraction: 0.35 + ((i % 10) * 0.01),
                        translationFraction: 0.32 + ((i % 10) * 0.01),
                        horizontalTranslationFraction: 0.45 + ((i % 10) * 0.01));

                    var snapshot = vm.CurrentSettings;
                    Assert.InRange(snapshot.PanelWidth, WindowPlacementMath.MinWidthDip, WindowPlacementMath.MaxWidthDip);
                    Assert.InRange(snapshot.PanelHeight, WindowPlacementMath.MinHeightDip, WindowPlacementMath.MaxHeightDip);
                    Assert.InRange(snapshot.SourceFraction, 0.051, 0.949);
                    Assert.InRange(snapshot.TranslationFraction, 0.051, 0.949);
                    Assert.InRange(snapshot.HorizontalTranslationFraction, 0.051, 0.949);
                }
            }));
        }

        await Task.WhenAll(tasks);
        Assert.Equal(400, store.SaveCalls);
    }

    [Fact]
    public async Task AppCoordinator_ConcurrentShowHideActivateAndUserInteraction_NeverThrowsOrCorruptsState()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(5, ct);
                return new SelectionPayload("concurrent", DateTimeOffset.UtcNow);
            },
        };

        using var vm = new MainViewModel(
            new TranslationService(new MockTranslationProvider("并发")),
            debounceOverride: TimeSpan.FromMilliseconds(2));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm);

        var tasks = new List<Task>();
        for (var i = 0; i < 40; i++)
        {
            var idx = i;
            tasks.Add(Task.Run(async () =>
            {
                switch (idx % 4)
                {
                    case 0:
                        await coordinator.OnHotkeyPressedAsync();
                        break;
                    case 1:
                        await coordinator.ShowOrActivateAsync();
                        break;
                    case 2:
                        coordinator.NotifyUserInteracted();
                        break;
                    default:
                        coordinator.Hide();
                        break;
                }
            }));
        }

        await Task.WhenAll(tasks);
        coordinator.Hide();
        Assert.Equal(CoordinatorState.Hidden, coordinator.State);
    }

    private sealed class HookableWindowManager : IWindowManager
    {
        public bool IsVisible { get; private set; }
        public double CurrentDpiScale => 1.0;
        public Action? OnPromote { get; set; }

        public event Action? UserInteracted { add { } remove { } }
        public event Action? CloseRequested { add { } remove { } }
        public event Action<double, double>? WindowResized;

        public void EnsurePrewarmed() { }

        public void ShowNoActivate(PixelRect targetRect) => IsVisible = true;

        public void PromoteToForegroundAndFocus() => OnPromote?.Invoke();

        public void Hide() => IsVisible = false;

        public void ResizeToWidthKeepingCenter(double dipWidth) => WindowResized?.Invoke(dipWidth, 368);

        public MonitorWorkArea GetActiveMonitorAtCursor() => new(0, 0, 1920, 1040, 1.0);
    }
}
