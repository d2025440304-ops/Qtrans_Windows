using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task ClearInputAndResult_PreservesOverrides_WhileResetForNewSessionResetsThem()
    {
        var service = new TranslationService(new MockTranslationProvider("你好"));
        using var vm = new MainViewModel(service, debounceOverride: TimeSpan.FromMilliseconds(5));

        vm.SourceLanguageOverride = "ja";
        vm.TargetLanguageOverride = "en";
        vm.TranslateImmediately("こんにちは");
        await AsyncTestWait.WaitUntilAsync(() => vm.ResultText == "你好");

        vm.ClearInputAndResult();
        Assert.Equal("", vm.InputText);
        Assert.Equal("", vm.ResultText);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.Dictionary);
        Assert.False(vm.IsLoading);
        Assert.False(vm.IsCopied);
        // ClearInputAndResult MUST preserve active direction overrides
        Assert.Equal("ja", vm.SourceLanguageOverride);
        Assert.Equal("en", vm.TargetLanguageOverride);
        Assert.Equal("中文 → English", vm.DirectionText);

        // ResetForNewSession MUST reset overrides to default target
        vm.ResetForNewSession("ko");
        Assert.Equal("ko", vm.TargetLanguageOverride);
        Assert.Null(vm.SourceLanguageOverride);
        Assert.Equal("自动检测 → 한국어", vm.DirectionText);
    }

    [Fact]
    public async Task Enrichment_FillsDictionaryForWords_AndSkipsPhrases()
    {
        var entry = new DictionaryEntry(
            "kənˈkərənsē",
            [new DictionarySense("名词", ["并发"])]);
        var service = new TranslationService(new MockTranslationProvider("并发"));
        var lookup = new MockDictionaryLookup((_, _, _, _) => Task.FromResult<DictionaryEntry?>(entry));

        using var vm = new MainViewModel(
            service,
            lookup,
            debounceOverride: TimeSpan.FromMilliseconds(5));

        vm.InputText = "concurrency";
        await AsyncTestWait.WaitUntilAsync(() => vm.Dictionary == entry);
        Assert.Equal("并发", vm.ResultText);
        Assert.Equal(1, lookup.CallCount);

        vm.InputText = "memory management";
        await AsyncTestWait.WaitUntilAsync(() => vm.ResultText == "并发" && !vm.IsLoading);
        await Task.Delay(30);
        Assert.Null(vm.Dictionary);
        Assert.Equal(1, lookup.CallCount);
    }

    [Fact]
    public async Task LookupGate_NewInputCancelsStaleDictionaryEnrichment()
    {
        var staleEntry = new DictionaryEntry(null, [new DictionarySense("名词", ["过期词条"])]);
        var service = new TranslationService(new MockTranslationProvider("译文"));
        var gate = new LookupGate();
        var lookup = new MockDictionaryLookup(async (_, _, _, _) =>
        {
            gate.MarkStarted();
            await gate.WaitForReleaseAsync();
            gate.MarkFinished();
            return staleEntry;
        });

        using var vm = new MainViewModel(
            service,
            lookup,
            debounceOverride: TimeSpan.FromMilliseconds(5));

        vm.InputText = "stale";
        await gate.WaitUntilStartedAsync();

        // Phrase input cancels stale word lookup and does not trigger new enrichment
        vm.InputText = "a whole sentence here";
        Assert.Null(vm.Dictionary);

        gate.Open();
        await gate.WaitUntilFinishedAsync();
        await AsyncTestWait.WaitUntilAsync(() => !vm.IsLoading);
        await Task.Delay(25);

        Assert.Null(vm.Dictionary);
    }

    [Fact]
    public async Task ProviderSuppliedDictionary_SkipsFallbackLookup()
    {
        var entry = new DictionaryEntry(null, [new DictionarySense("名词", ["并发"])]);
        var service = new TranslationService(new MockTranslationProvider("并发", dictionary: entry));
        var lookup = new MockDictionaryLookup((_, _, _, _) =>
            throw new InvalidOperationException("Should not call fallback lookup"));

        using var vm = new MainViewModel(
            service,
            lookup,
            debounceOverride: TimeSpan.FromMilliseconds(5));

        vm.InputText = "concurrency";
        await AsyncTestWait.WaitUntilAsync(() => vm.ResultText == "并发");
        await Task.Delay(30);

        Assert.Equal(entry, vm.Dictionary);
        Assert.Equal(0, lookup.CallCount);
    }

    [Fact]
    public async Task DictionaryLookupFailure_DegradesSilently()
    {
        var service = new TranslationService(new MockTranslationProvider("并发"));
        var lookup = new MockDictionaryLookup((_, _, _, _) =>
            throw new TranslationException(TranslationErrorKind.Network));

        using var vm = new MainViewModel(
            service,
            lookup,
            debounceOverride: TimeSpan.FromMilliseconds(5));

        vm.InputText = "concurrency";
        await AsyncTestWait.WaitUntilAsync(() => vm.ResultText == "并发" && !vm.IsLoading);

        Assert.Equal("并发", vm.ResultText);
        Assert.Null(vm.Dictionary);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task TranslationError_MapsToUniformChineseMessage()
    {
        var service = new TranslationService(new MockTranslationProvider((_, _, _, _) =>
            throw new TranslationException(TranslationErrorKind.Network, "HTTP 503 internal")));

        using var vm = new MainViewModel(service, debounceOverride: TimeSpan.FromMilliseconds(5));
        vm.TranslateImmediately("hello");

        await AsyncTestWait.WaitUntilAsync(() => vm.ErrorMessage is not null);
        Assert.Equal(TranslationException.UserFacingErrorMessage, vm.ErrorMessage);
        Assert.Equal("", vm.ResultText);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public void CycleTargetOverride_FollowsMacOsOrderWithDeduplication()
    {
        var settings = new AppSettingsModel { DefaultTargetLanguageCode = "ja" };
        var service = new TranslationService(new MockTranslationProvider("x"));
        using var vm = new MainViewModel(service, settingsProvider: () => settings, debounceOverride: TimeSpan.FromMilliseconds(20));

        Assert.Null(vm.TargetLanguageOverride);
        vm.CycleTargetOverride();
        Assert.Equal("ja", vm.TargetLanguageOverride);
        vm.CycleTargetOverride();
        Assert.Equal("en", vm.TargetLanguageOverride);
        vm.CycleTargetOverride();
        Assert.Equal("zh-CN", vm.TargetLanguageOverride);
        vm.CycleTargetOverride();
        Assert.Null(vm.TargetLanguageOverride);
    }

    [Fact]
    public void ApplyPresetAndDefaultTarget_UpdatesOverrides()
    {
        var service = new TranslationService(new MockTranslationProvider("x"));
        using var vm = new MainViewModel(service, debounceOverride: TimeSpan.FromMilliseconds(20));

        vm.ApplyPreset(new TranslationPreset(Guid.NewGuid(), "ja", "zh-CN"));
        Assert.Equal("ja", vm.SourceLanguageOverride);
        Assert.Equal("zh-CN", vm.TargetLanguageOverride);

        vm.ApplyDefaultTarget("ko");
        Assert.Null(vm.SourceLanguageOverride);
        Assert.Equal("ko", vm.TargetLanguageOverride);
    }

    [Fact]
    public async Task CopyAndSpeakResult_UseLiveSettingsAndClipboard()
    {
        var settings = new AppSettingsModel { AllowOnlineTtsFallback = false };
        var clipboard = new MockClipboardAccess();
        var speech = new MockSpeechService();
        var service = new TranslationService(new MockTranslationProvider("你好"));

        using var vm = new MainViewModel(
            service,
            dictionaryService: null,
            clipboardAccess: clipboard,
            speechService: speech,
            settingsProvider: () => settings,
            debounceOverride: TimeSpan.FromMilliseconds(5));

        vm.TranslateImmediately("hello");
        await AsyncTestWait.WaitUntilAsync(() => vm.ResultText == "你好");

        Assert.True(vm.CopyResult());
        Assert.Equal("你好", clipboard.Text);
        Assert.True(vm.IsCopied);

        vm.SpeakResult();
        await AsyncTestWait.WaitUntilAsync(() => speech.Calls.Count == 1);
        Assert.Equal(("你好", "zh-CN", false), speech.Calls[0]);

        settings.AllowOnlineTtsFallback = true;
        vm.SpeakResult();
        await AsyncTestWait.WaitUntilAsync(() => speech.Calls.Count == 2);
        Assert.Equal(("你好", "zh-CN", true), speech.Calls[1]);
    }

    [Fact]
    public void FillSelection_EnforcesAgeAndEmptyInput()
    {
        var now = DateTimeOffset.UtcNow;
        var service = new TranslationService(new MockTranslationProvider("你好"));
        using var vm = new MainViewModel(service, debounceOverride: TimeSpan.FromMilliseconds(20));

        // Stale selection (>1.5s) is discarded
        Assert.False(vm.FillSelection("old text", now.AddSeconds(-2)));
        Assert.Equal("", vm.InputText);

        // Fresh selection fills
        Assert.True(vm.FillSelection("hello", now));
        Assert.Equal("hello", vm.InputText);

        // Already has input -> ignored
        Assert.False(vm.FillSelection("other", now));
        Assert.Equal("hello", vm.InputText);
    }
}
