using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Coordinator;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class AppCoordinatorTests
{
    [Fact]
    public async Task FullscreenSuppressed_StaysHiddenOnHotkey()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy { FullscreenSuppressed = true };
        var reader = new MockSelectionReader();
        var settings = new AppSettingsModel { SuppressInFullscreen = true };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.OnHotkeyPressedAsync();

        Assert.Equal(CoordinatorState.Hidden, coordinator.State);
        Assert.Equal(0, window.ShowNoActivateCalls);
        Assert.Equal(0, reader.CallCount);
    }

    [Fact]
    public async Task ShowOrActivate_BypassesFullscreenAndFocusesWithoutTogglingClosed()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy { FullscreenSuppressed = true };
        var reader = new MockSelectionReader();
        var settings = new AppSettingsModel { SuppressInFullscreen = true, AutoReadSelection = false };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.ShowOrActivateAsync();
        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
        Assert.Equal(1, window.ShowNoActivateCalls);
        Assert.Equal(1, window.PromoteCalls);

        // Calling ShowOrActivateAsync again does NOT close the window; it promotes focus
        await coordinator.ShowOrActivateAsync();
        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
        Assert.Equal(0, window.HideCalls);
        Assert.Equal(2, window.PromoteCalls);
    }

    [Fact]
    public async Task OnHotkeyPressed_TogglesClosedWhenAlreadyActive()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader();
        var settings = new AppSettingsModel { AutoReadSelection = false };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.OnHotkeyPressedAsync();
        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);

        await coordinator.OnHotkeyPressedAsync();
        Assert.Equal(CoordinatorState.Hidden, coordinator.State);
        Assert.Equal(1, window.HideCalls);
    }

    [Fact]
    public async Task ElevatedTarget_SkipsSelectionReaderAndPromotesImmediately()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy
        {
            Target = new ForegroundTarget(200, 999, "taskmgr.exe", IsElevated: true, DateTimeOffset.UtcNow),
        };
        var reader = new MockSelectionReader();
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.OnHotkeyPressedAsync();

        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
        Assert.Equal(0, reader.CallCount);
        Assert.Equal(1, window.ShowNoActivateCalls);
        Assert.Equal(1, window.PromoteCalls);
    }

    [Fact]
    public async Task TwoPhaseReveal_CapturesSelectionPromotesAndTranslates()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy
        {
            Target = new ForegroundTarget(101, 42, "chrome.exe", IsElevated: false, DateTimeOffset.UtcNow),
        };
        var reader = new MockSelectionReader
        {
            Handler = (_, _, _) => Task.FromResult<SelectionPayload?>(
                new SelectionPayload("hello", DateTimeOffset.UtcNow)),
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(
            new TranslationService(new MockTranslationProvider("你好")),
            debounceOverride: TimeSpan.FromMilliseconds(5));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.OnHotkeyPressedAsync();

        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
        Assert.Equal([nameof(IWindowManager.ShowNoActivate), nameof(IWindowManager.PromoteToForegroundAndFocus)], window.CallLog);
        Assert.Equal("hello", vm.InputText);
        await AsyncTestWait.WaitUntilAsync(() => vm.ResultText == "你好");
    }

    [Fact]
    public async Task UserInteractionDuringCapture_CancelsCaptureAndPreventsOverwrite()
    {
        var captureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCapture = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader
        {
            Handler = async (_, _, ct) =>
            {
                captureStarted.TrySetResult();
                await releaseCapture.Task;
                return ct.IsCancellationRequested
                    ? null
                    : new SelectionPayload("stale captured", DateTimeOffset.UtcNow);
            },
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(
            new TranslationService(new MockTranslationProvider("你好")),
            debounceOverride: TimeSpan.FromMilliseconds(20));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        var hotkeyTask = coordinator.OnHotkeyPressedAsync();
        await captureStarted.Task;
        Assert.Equal(CoordinatorState.Capturing, coordinator.State);

        // User clicks / interacts with the window while capture is in flight
        window.SimulateUserInteraction();
        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);

        releaseCapture.TrySetResult();
        await hotkeyTask;

        Assert.Equal("", vm.InputText);
    }

    [Fact]
    public async Task StaleSelectionOver1500ms_IsDiscarded()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader
        {
            Handler = (_, _, _) => Task.FromResult<SelectionPayload?>(
                new SelectionPayload("expired selection", DateTimeOffset.UtcNow.AddSeconds(-2))),
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.OnHotkeyPressedAsync();

        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
        Assert.Equal("", vm.InputText);
    }

    [Fact]
    public async Task UserTypingDuringCapture_CancelsCaptureAndPreservesTypedText()
    {
        var captureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCapture = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader
        {
            Handler = async (_, _, _) =>
            {
                captureStarted.TrySetResult();
                await releaseCapture.Task;
                return new SelectionPayload("late selection", DateTimeOffset.UtcNow);
            },
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(
            new TranslationService(new MockTranslationProvider("你好")),
            debounceOverride: TimeSpan.FromMilliseconds(50));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        var hotkeyTask = coordinator.OnHotkeyPressedAsync();
        await captureStarted.Task;
        Assert.Equal(CoordinatorState.Capturing, coordinator.State);

        vm.InputText = "user typed";
        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);

        releaseCapture.TrySetResult();
        await hotkeyTask;

        Assert.Equal("user typed", vm.InputText);
    }

    [Fact]
    public async Task HotkeyHideDuringCapture_IncrementsSessionTokenAndDiscardsLatePayload()
    {
        var captureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCapture = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        var reader = new MockSelectionReader
        {
            Handler = async (_, _, _) =>
            {
                captureStarted.TrySetResult();
                await releaseCapture.Task;
                return new SelectionPayload("stale after hide", DateTimeOffset.UtcNow);
            },
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        var showTask = coordinator.OnHotkeyPressedAsync();
        await captureStarted.Task;
        var tokenDuringCapture = coordinator.CurrentSessionToken;

        // Pressing hotkey again during capture hides the window and invalidates sessionToken
        await coordinator.OnHotkeyPressedAsync();
        Assert.Equal(CoordinatorState.Hidden, coordinator.State);
        Assert.True(coordinator.CurrentSessionToken > tokenDuringCapture);

        releaseCapture.TrySetResult();
        await showTask;

        Assert.Equal(CoordinatorState.Hidden, coordinator.State);
        Assert.Equal("", vm.InputText);
    }

    [Fact]
    public async Task ElevatedTarget_RevealsPanelAndSetsUipiNotice()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy
        {
            Target = new ForegroundTarget(200, 999, "notepad.exe", IsElevated: true, DateTimeOffset.UtcNow),
        };
        var reader = new MockSelectionReader();
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.OnHotkeyPressedAsync();

        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
        Assert.True(window.IsVisible);
        Assert.NotNull(vm.SelectionNotice);
        Assert.Contains("UIPI", vm.SelectionNotice);
    }

    [Theory]
    [InlineData(SelectionReadOutcome.NoSelection, "未取到选中文本")]
    [InlineData(SelectionReadOutcome.ClipboardBlockedByPolicy, "未取到选中文本")]
    [InlineData(SelectionReadOutcome.ClipboardBlockedByUnsafeData, "未取到选中文本")]
    [InlineData(SelectionReadOutcome.UipiBlocked, "UIPI")]
    public async Task CaptureFailure_StillRevealsPanelAndDisplaysNotice_ClearedOnTyping(
        SelectionReadOutcome outcome,
        string expectedSubstring)
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy
        {
            Target = new ForegroundTarget(101, 42, "notepad.exe", IsElevated: false, DateTimeOffset.UtcNow),
        };
        var reader = new MockSelectionReader
        {
            StatusHandler = (_, _, _) => Task.FromResult(new SelectionReadResult(null, outcome)),
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        using var vm = new MainViewModel(new TranslationService(new MockTranslationProvider("你好")));
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        await coordinator.OnHotkeyPressedAsync();

        Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
        Assert.True(window.IsVisible);
        Assert.Equal(1, window.ShowNoActivateCalls);
        Assert.Equal(1, window.PromoteCalls);
        Assert.NotNull(vm.SelectionNotice);
        Assert.Contains(expectedSubstring, vm.SelectionNotice);

        vm.InputText = "hello";
        Assert.Null(vm.SelectionNotice);
    }
}
