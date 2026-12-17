using System.Diagnostics;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;

namespace QuickTranslate.App.Tests;

internal sealed class MockTranslationProvider : ITranslationProvider
{
    private readonly Func<string, string?, string, CancellationToken, Task<ProviderOutput>> _handler;

    public string Name { get; }
    public int CallCount { get; private set; }

    public MockTranslationProvider(
        string result = "你好",
        string name = "mock",
        DictionaryEntry? dictionary = null)
        : this((_, _, _, _) => Task.FromResult(new ProviderOutput(result, name, dictionary)), name)
    {
    }

    public MockTranslationProvider(
        Func<string, string?, string, CancellationToken, Task<ProviderOutput>> handler,
        string name = "mock")
    {
        _handler = handler;
        Name = name;
    }

    public Task<ProviderOutput> TranslateAsync(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        return _handler(text, sourceLanguage, targetLanguage, cancellationToken);
    }
}

internal sealed class MockDictionaryLookup : IDictionaryLookup
{
    private readonly Func<string, string?, string, CancellationToken, Task<DictionaryEntry?>> _handler;

    public int CallCount { get; private set; }

    public MockDictionaryLookup(
        Func<string, string?, string, CancellationToken, Task<DictionaryEntry?>> handler)
    {
        _handler = handler;
    }

    public Task<DictionaryEntry?> LookupAsync(
        string word,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        return _handler(word, sourceLanguage, targetLanguage, cancellationToken);
    }
}

/// <summary>
/// 可控异步闸门（1:1 复刻 macOS WordModeTests.LookupGate），确定性测试并发取消。
/// </summary>
internal sealed class LookupGate
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void MarkStarted() => _started.TrySetResult();
    public Task WaitUntilStartedAsync() => _started.Task;
    public Task WaitForReleaseAsync() => _release.Task;
    public void Open() => _release.TrySetResult();
    public void MarkFinished() => _finished.TrySetResult();
    public Task WaitUntilFinishedAsync() => _finished.Task;
}

internal sealed class MockGlobalHotkeyManager : IGlobalHotkeyManager
{
    public event Action? HotkeyPressed;
    public Func<HotkeyConfig, bool>? RegisterPredicate { get; set; }
    public HotkeyConfig? RegisteredConfig { get; private set; }
    public int TryRegisterCalls { get; private set; }
    public int UnregisterCalls { get; private set; }
    public bool IsRegistered => RegisteredConfig.HasValue;

    public bool TryRegister(HotkeyConfig config, out string? error)
    {
        TryRegisterCalls++;
        var allowed = RegisterPredicate?.Invoke(config) ?? true;
        if (allowed)
        {
            RegisteredConfig = config;
            error = null;
            return true;
        }

        error = "Conflict";
        return false;
    }

    public void Unregister()
    {
        UnregisterCalls++;
        RegisteredConfig = null;
    }

    public void SimulatePress() => HotkeyPressed?.Invoke();
}

internal sealed class MockForegroundPolicy : IForegroundPolicy
{
    public ForegroundTarget Target { get; set; } = new(100, 1234, "notepad.exe", false, DateTimeOffset.UtcNow);
    public bool FullscreenSuppressed { get; set; }

    public ForegroundTarget CaptureForegroundTarget() => Target;

    public bool IsFullscreenSuppressed(bool suppressInFullscreen) =>
        suppressInFullscreen && FullscreenSuppressed;
}

internal sealed class MockSelectionReader : ISelectionReader
{
    public Func<ForegroundTarget, SelectionReadOptions, CancellationToken, Task<SelectionPayload?>>? Handler { get; set; }
    public Func<ForegroundTarget, SelectionReadOptions, CancellationToken, Task<SelectionReadResult>>? StatusHandler { get; set; }
    public int CallCount { get; private set; }

    public Task<SelectionPayload?> ReadSelectionAsync(
        ForegroundTarget target,
        SelectionReadOptions options,
        CancellationToken ct)
    {
        CallCount++;
        return Handler is not null
            ? Handler(target, options, ct)
            : Task.FromResult<SelectionPayload?>(null);
    }

    public async Task<SelectionReadResult> ReadSelectionWithStatusAsync(
        ForegroundTarget target,
        SelectionReadOptions options,
        CancellationToken ct)
    {
        if (StatusHandler is not null)
        {
            CallCount++;
            return await StatusHandler(target, options, ct).ConfigureAwait(false);
        }

        var payload = await ReadSelectionAsync(target, options, ct).ConfigureAwait(false);
        var outcome = payload is not null && !string.IsNullOrWhiteSpace(payload.Text)
            ? SelectionReadOutcome.Captured
            : SelectionReadOutcome.NoSelection;
        return new SelectionReadResult(payload, outcome);
    }
}

internal sealed class MockClipboardAccess : IClipboardAccess
{
    public string? Text { get; set; }
    public bool WriteShouldSucceed { get; set; } = true;
    public uint SequenceNumber { get; set; } = 1;

    public bool TryReadText(out string? text)
    {
        text = Text;
        return text is not null;
    }

    public bool TryWriteText(string text)
    {
        if (!WriteShouldSucceed) return false;
        Text = text;
        SequenceNumber++;
        return true;
    }

    public ClipboardSnapshot? CaptureSafeSnapshot(int maxBytesPerFormat) =>
        new([], SequenceNumber);

    public bool TryRestoreSnapshotWithPrivacyMarkers(ClipboardSnapshot snapshot) => true;

    public uint GetSequenceNumber() => SequenceNumber;
}

internal sealed class MockWindowManager : IWindowManager
{
    public bool IsVisible { get; private set; }
    public int EnsurePrewarmedCalls { get; private set; }
    public int ShowNoActivateCalls { get; private set; }
    public int PromoteCalls { get; private set; }
    public int HideCalls { get; private set; }
    public PixelRect? LastShownRect { get; private set; }
    public MonitorWorkArea Monitor { get; set; } = new(0, 0, 1920, 1040, 1.0);
    public double CurrentDpiScale => Monitor.DpiScale;
    public List<string> CallLog { get; } = [];

    public event Action? UserInteracted;
    public event Action? CloseRequested;
    public event Action<double, double>? WindowResized;

    public void EnsurePrewarmed()
    {
        EnsurePrewarmedCalls++;
        CallLog.Add(nameof(EnsurePrewarmed));
    }

    public void ShowNoActivate(PixelRect targetRect)
    {
        ShowNoActivateCalls++;
        LastShownRect = targetRect;
        IsVisible = true;
        CallLog.Add(nameof(ShowNoActivate));
    }

    public void PromoteToForegroundAndFocus()
    {
        PromoteCalls++;
        CallLog.Add(nameof(PromoteToForegroundAndFocus));
    }

    public void Hide()
    {
        HideCalls++;
        IsVisible = false;
        CallLog.Add(nameof(Hide));
    }

    public void ResizeToWidthKeepingCenter(double dipWidth)
    {
        CallLog.Add(nameof(ResizeToWidthKeepingCenter));
        WindowResized?.Invoke(dipWidth, 368);
    }

    public MonitorWorkArea GetActiveMonitorAtCursor() => Monitor;

    public void SimulateUserInteraction() => UserInteracted?.Invoke();
    public void SimulateCloseRequested() => CloseRequested?.Invoke();
}

internal sealed class MockSecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _data = new(StringComparer.Ordinal);
    public int LoadCalls { get; private set; }
    public int SaveCalls { get; private set; }
    public int DeleteCalls { get; private set; }
    public bool FailOperations { get; set; }

    public string? Load(string key)
    {
        LoadCalls++;
        return _data.TryGetValue(key, out var val) ? val : null;
    }

    public bool Save(string key, string value)
    {
        SaveCalls++;
        if (FailOperations) return false;
        _data[key] = value;
        return true;
    }

    public bool Delete(string key)
    {
        DeleteCalls++;
        if (FailOperations) return false;
        _data.Remove(key);
        return true;
    }
}

internal sealed class MockSettingsStore : ISettingsStore
{
    public string SettingsFilePath { get; set; } = "/tmp/settings.json";
    public bool IsPortableMode { get; set; }
    public AppSettingsModel Stored { get; set; } = new();
    public int SaveCalls { get; private set; }

    public AppSettingsModel Load() => Stored.Clone();

    public void Save(AppSettingsModel settings)
    {
        SaveCalls++;
        Stored = settings.Clone();
    }
}

internal sealed class MockSpeechService : ISpeechService
{
    public List<(string Text, string LanguageCode, bool AllowOnlineFallback)> Calls { get; } = [];
    public int StopCalls { get; private set; }

    public Task SpeakAsync(string text, string languageCode, bool allowOnlineFallback, CancellationToken ct)
    {
        Calls.Add((text, languageCode, allowOnlineFallback));
        return Task.CompletedTask;
    }

    public void Stop() => StopCalls++;
}

internal sealed class MockLaunchAtLoginService : ILaunchAtLoginService
{
    public bool IsEnabled { get; private set; }
    public int ReconcileCalls { get; private set; }

    public void SetEnabled(bool enabled) => IsEnabled = enabled;
    public void ReconcilePathIfEnabled() => ReconcileCalls++;
}

internal static class AsyncTestWait
{
    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var maxWait = timeout ?? TimeSpan.FromSeconds(2);
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed >= maxWait)
            {
                throw new TimeoutException($"Condition was not met within {maxWait.TotalMilliseconds}ms.");
            }
            await Task.Delay(5);
        }
    }
}
