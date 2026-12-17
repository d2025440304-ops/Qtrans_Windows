using QuickTranslate.App.Core.Models;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Services;

namespace QuickTranslate.App.Core.Contracts;

public interface IGlobalHotkeyManager
{
    event Action? HotkeyPressed;
    bool TryRegister(HotkeyConfig config, out string? error);
    void Unregister();
    bool IsRegistered { get; }
}

public interface IForegroundPolicy
{
    ForegroundTarget CaptureForegroundTarget();
    bool IsFullscreenSuppressed(bool suppressInFullscreen);
}

public interface ISelectionReader
{
    Task<SelectionPayload?> ReadSelectionAsync(
        ForegroundTarget target,
        SelectionReadOptions options,
        CancellationToken ct);

    async Task<SelectionReadResult> ReadSelectionWithStatusAsync(
        ForegroundTarget target,
        SelectionReadOptions options,
        CancellationToken ct)
    {
        var payload = await ReadSelectionAsync(target, options, ct).ConfigureAwait(false);
        var outcome = payload is not null && !string.IsNullOrWhiteSpace(payload.Text)
            ? SelectionReadOutcome.Captured
            : SelectionReadOutcome.NoSelection;
        return new SelectionReadResult(payload, outcome);
    }
}

public interface IClipboardAccess
{
    bool TryReadText(out string? text);
    bool TryWriteText(string text);
    ClipboardSnapshot? CaptureSafeSnapshot(int maxBytesPerFormat);
    bool TryRestoreSnapshotWithPrivacyMarkers(ClipboardSnapshot snapshot);
    uint GetSequenceNumber();
}

public interface IWindowManager
{
    bool IsVisible { get; }
    void EnsurePrewarmed();
    void ShowNoActivate(PixelRect targetRect);
    void PromoteToForegroundAndFocus();
    void Hide();
    void ResizeToWidthKeepingCenter(double dipWidth);
    MonitorWorkArea GetActiveMonitorAtCursor();
    double CurrentDpiScale { get; }
    event Action? UserInteracted;
    event Action? CloseRequested;
    event Action<double, double>? WindowResized;
}

public interface ISecretStore
{
    string? Load(string key);
    bool Save(string key, string value);
    bool Delete(string key);
}

public interface ISettingsStore
{
    string SettingsFilePath { get; }
    bool IsPortableMode { get; }
    AppSettingsModel Load();
    void Save(AppSettingsModel settings);
}

public interface ISpeechService
{
    Task SpeakAsync(string text, string languageCode, bool allowOnlineFallback, CancellationToken ct);
    void Stop();
}

public interface ILaunchAtLoginService
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
    void ReconcilePathIfEnabled();
}

public interface INetworkChangeMonitor
{
    event Action? NetworkOrProxyChanged;
    void Start();
}

public interface ISingleInstanceGuard
{
    event Action? ShowRequested;
    event Action? TakeoverRequested;
    SingleInstanceOutcome AcquireOrSignal(string[] args, TimeSpan takeoverWait);
}

/// <summary>
/// 词典渐进查询抽象（封装 DictionaryService，便于测试注入可控异步闸门）。
/// </summary>
public interface IDictionaryLookup
{
    Task<DictionaryEntry?> LookupAsync(
        string word,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default);
}

public sealed class DictionaryServiceLookup : IDictionaryLookup
{
    private readonly DictionaryService _service;

    public DictionaryServiceLookup(DictionaryService service)
    {
        _service = service;
    }

    public Task<DictionaryEntry?> LookupAsync(
        string word,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default) =>
        _service.LookupAsync(word, sourceLanguage, targetLanguage, cancellationToken);
}
