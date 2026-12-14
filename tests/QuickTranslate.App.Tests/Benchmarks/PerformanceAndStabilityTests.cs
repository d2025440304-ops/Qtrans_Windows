using System.Diagnostics;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Coordinator;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.Core.Cache;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.App.Tests.Benchmarks;

public sealed class PerformanceAndStabilityTests
{
    [Fact]
    public void OfflineLanguageDetector_1000Iterations_MeetsLatencyBudget()
    {
        var detector = new OfflineLanguageDetector();
        var samples = new (string Text, string Expected)[]
        {
            ("Hello world, how does concurrency work today?", "en"),
            ("页面设置与虚拟内存方面的性能优化", "zh-CN"),
            ("繁體中文與資料庫記憶體管理測試", "zh-TW"),
            ("こんにちは、今日の天気はとても良いです。", "ja"),
            ("안녕하세요, 오늘 동시성 테스트를 진행합니다.", "ko"),
            ("Bonjour tout le monde, comment fonctionne cette application aujourd'hui ?", "fr"),
            ("Hallo, wie funktioniert diese Anwendung heute?", "de"),
            ("Hola, ¿cómo funciona esta aplicación hoy?", "es"),
            ("Ciao a tutti, come funziona oggi questa applicazione?", "it"),
            ("Olá, como funciona esta aplicação hoje?", "pt"),
            ("Привет мир, как работает это приложение сегодня?", "ru"),
            ("使用 std::vector 管理动态数组", "zh-CN"),
        };

        // Warm-up JIT
        foreach (var (text, expected) in samples)
        {
            Assert.Equal(expected, detector.Detect(text));
        }

        const int iterations = 1_000;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            var (text, expected) = samples[i % samples.Length];
            var detected = detector.Detect(text);
            if (!string.Equals(detected, expected, StringComparison.Ordinal))
            {
                Assert.Fail($"Unexpected detection for sample '{text}': '{detected}' != '{expected}'");
            }
        }
        sw.Stop();

        Assert.True(
            sw.ElapsedMilliseconds < 2_000,
            $"OfflineLanguageDetector 1,000 iterations took {sw.ElapsedMilliseconds}ms (budget < 2000ms).");
    }

    [Fact]
    public void SlangExpander_1000Iterations_MeetsLatencyBudget()
    {
        var expander = new SlangExpander();
        var samples = new (string Input, string Expected)[]
        {
            ("idk tbh imo btw", "I don't know to be honest in my opinion by the way"),
            ("thx u pls gimme that rn", "thank you please give me that right now"),
            ("brb gotta go ttyl", "be right back got to go talk to you later"),
            ("guest urbane u2 r2d2", "guest urbane u2 r2d2"),
            ("i love u", "i love you"),
        };

        foreach (var (input, expected) in samples)
        {
            Assert.Equal(expected, expander.Expand(input));
        }

        const int iterations = 1_000;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            var (input, expected) = samples[i % samples.Length];
            var expanded = expander.Expand(input);
            if (!string.Equals(expanded, expected, StringComparison.Ordinal))
            {
                Assert.Fail($"Unexpected expansion for '{input}': '{expanded}' != '{expected}'");
            }
        }
        sw.Stop();

        Assert.True(
            sw.ElapsedMilliseconds < 1_000,
            $"SlangExpander 1,000 iterations took {sw.ElapsedMilliseconds}ms (budget < 1000ms).");
    }

    [Fact]
    public void WindowPlacementAndPaneLayoutMath_10000Iterations_MeetsLatencyBudget()
    {
        var monitors = new[]
        {
            new MonitorWorkArea(0, 0, 1920, 1040, 1.0),
            new MonitorWorkArea(1920, 0, 4480, 1400, 1.25),
            new MonitorWorkArea(-2560, 0, 0, 1440, 1.5),
            new MonitorWorkArea(0, 1080, 3840, 3160, 2.0),
        };

        // Warm-up
        _ = WindowPlacementMath.ComputePlacement(monitors[0], 468, 368, "vertical");
        _ = WindowPlacementMath.ResizeWidthKeepingCenter(new PixelRect(100, 100, 468, 368), 680, monitors[0]);
        _ = PaneLayoutMath.ResolveHeights(320, true, 0.38, 0.36);
        _ = PaneLayoutMath.ResolveWidths(640, 0.50);

        const int iterations = 10_000;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            var monitor = monitors[i & 3];
            var layout = (i & 1) == 0 ? "vertical" : "horizontal";
            var rect = WindowPlacementMath.ComputePlacement(monitor, 468, 368, layout);
            var resized = WindowPlacementMath.ResizeWidthKeepingCenter(rect, 720, monitor);
            var heights = PaneLayoutMath.ResolveHeights(320 + (i % 80), (i % 3) == 0, 0.38, 0.36);
            var widths = PaneLayoutMath.ResolveWidths(640 + (i % 120), 0.50);

            if (resized.Width <= 0 || heights.Source <= 0 || widths.Translation <= 0)
            {
                Assert.Fail("Invalid layout geometry computed.");
            }
        }
        sw.Stop();

        Assert.True(
            sw.ElapsedMilliseconds < 1_000,
            $"WindowPlacementMath & PaneLayoutMath 10,000 iterations took {sw.ElapsedMilliseconds}ms (budget < 1000ms).");
    }

    [Fact]
    public async Task AppCoordinator_500CycleRapidShowHideCaptureRace_RemainsStableAndBounded()
    {
        var window = new MockWindowManager();
        var foreground = new MockForegroundPolicy();
        TaskCompletionSource? captureStartedGate = null;
        TaskCompletionSource? releaseCaptureGate = null;

        var reader = new MockSelectionReader
        {
            Handler = async (_, _, ct) =>
            {
                if (captureStartedGate is not null && releaseCaptureGate is not null)
                {
                    captureStartedGate.TrySetResult();
                    await releaseCaptureGate.Task.ConfigureAwait(false);
                    return ct.IsCancellationRequested
                        ? null
                        : new SelectionPayload("stale_after_hide", DateTimeOffset.UtcNow);
                }

                return ct.IsCancellationRequested
                    ? null
                    : new SelectionPayload("hello", DateTimeOffset.UtcNow);
            },
        };
        var settings = new AppSettingsModel { AutoReadSelection = true };
        var service = new TranslationService(new MockTranslationProvider("你好"));

        using var vm = new MainViewModel(service, debounceOverride: TimeSpan.Zero);
        using var coordinator = new AppCoordinator(window, foreground, reader, vm, () => settings);

        // Warm-up cycle before measuring baseline heap
        await coordinator.OnHotkeyPressedAsync();
        await coordinator.OnHotkeyPressedAsync();
        Assert.Equal(CoordinatorState.Hidden, coordinator.State);

        var baselineBytes = MeasureManagedHeapBytes();
        var previousToken = coordinator.CurrentSessionToken;

        const int cycles = 500;
        for (var i = 0; i < cycles; i++)
        {
            if (i % 3 == 0)
            {
                // Start async capture, wait until state == Capturing, then hide before completion
                captureStartedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                releaseCaptureGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var showTask = coordinator.OnHotkeyPressedAsync();
                await captureStartedGate.Task;
                coordinator.Hide();
                releaseCaptureGate.TrySetResult();
                await showTask;

                Assert.Equal(CoordinatorState.Hidden, coordinator.State);
                Assert.Equal(string.Empty, vm.InputText);
                captureStartedGate = null;
                releaseCaptureGate = null;
            }
            else if (i % 3 == 1)
            {
                // Start async capture, simulate user interaction mid-capture, then hide
                captureStartedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                releaseCaptureGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var showTask = coordinator.ShowOrActivateAsync();
                await captureStartedGate.Task;
                window.SimulateUserInteraction();
                releaseCaptureGate.TrySetResult();
                await showTask;
                Assert.Equal(string.Empty, vm.InputText);
                coordinator.Hide();
                Assert.Equal(CoordinatorState.Hidden, coordinator.State);
                captureStartedGate = null;
                releaseCaptureGate = null;
            }
            else
            {
                // Full hotkey toggle open -> selection filled -> hotkey toggle closed
                await coordinator.OnHotkeyPressedAsync();
                Assert.Equal(CoordinatorState.ActiveReady, coordinator.State);
                Assert.Equal("hello", vm.InputText);
                await coordinator.OnHotkeyPressedAsync();
                Assert.Equal(CoordinatorState.Hidden, coordinator.State);
            }

            var currentToken = coordinator.CurrentSessionToken;
            Assert.True(currentToken > previousToken, "Session token must remain strictly monotonic.");
            previousToken = currentToken;
        }

        Assert.Equal(CoordinatorState.Hidden, coordinator.State);

        var afterBytes = MeasureManagedHeapBytes();
        var growthBytes = afterBytes - baselineBytes;
        Assert.True(
            growthBytes < 8 * 1024 * 1024,
            $"Managed heap grew by {growthBytes / 1024.0:F1} KB after {cycles} coordinator cycles (limit < 8192 KB).");
    }

    [Fact]
    public async Task MainViewModelAndCache_500CycleRapidTranslateAndReset_EnforcesCacheAndHeapBounds()
    {
        var cache = new TranslationCache(capacity: 200);
        var provider = new MockTranslationProvider((text, _, _, _) =>
            Task.FromResult(new ProviderOutput($"译_{text}", "mock")));
        var service = new TranslationService(provider, cache: cache);

        using var vm = new MainViewModel(service, debounceOverride: TimeSpan.Zero);

        // Warm-up
        vm.TranslateImmediately("warmup");
        await AsyncTestWait.WaitUntilAsync(() => !vm.IsLoading && vm.ResultText == "译_warmup");
        vm.ResetForNewSession(null);

        var baselineBytes = MeasureManagedHeapBytes();

        const int cycles = 500;
        for (var i = 0; i < cycles; i++)
        {
            var tokenText = $"hello_{i}";
            vm.TranslateImmediately(tokenText);
            await AsyncTestWait.WaitUntilAsync(() => !vm.IsLoading && vm.ResultText == $"译_{tokenText}");

            if ((i & 1) == 0)
            {
                vm.ResetForNewSession(null);
            }
            else
            {
                vm.ClearInputAndResult();
            }

            Assert.Equal(string.Empty, vm.InputText);
            Assert.Equal(string.Empty, vm.ResultText);
            Assert.True(cache.Count <= 200, $"TranslationCache exceeded capacity 200 (actual: {cache.Count}).");
        }

        Assert.Equal(200, cache.Count);

        var afterBytes = MeasureManagedHeapBytes();
        var growthBytes = afterBytes - baselineBytes;
        Assert.True(
            growthBytes < 10 * 1024 * 1024,
            $"Managed heap grew by {growthBytes / 1024.0:F1} KB after {cycles} translate/reset cycles (limit < 10240 KB).");
    }

    private static long MeasureManagedHeapBytes()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }
}
