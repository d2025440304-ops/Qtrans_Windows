using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class RaceProviderAndServiceTests
{
    private sealed class StubProvider : ITranslationProvider
    {
        private readonly Func<string, string?, string, CancellationToken, Task<ProviderOutput>> _handler;

        public string Name { get; }
        public int CallCount { get; private set; }
        public string? LastText { get; private set; }
        public string? LastSource { get; private set; }
        public string? LastTarget { get; private set; }

        public StubProvider(string name, Func<string, string?, string, CancellationToken, Task<ProviderOutput>> handler)
        {
            Name = name;
            _handler = handler;
        }

        public Task<ProviderOutput> TranslateAsync(
            string text,
            string? sourceLanguage,
            string targetLanguage,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastText = text;
            LastSource = sourceLanguage;
            LastTarget = targetLanguage;
            return _handler(text, sourceLanguage, targetLanguage, cancellationToken);
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _ticks;

        public override long GetTimestamp() => _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan delta) => _ticks += delta.Ticks;
    }

    [Fact]
    public async Task RaceProvider_Fastest_Winner_Cancels_Slower_Candidate()
    {
        var slowCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var slow = new StubProvider("slow", async (_, _, _, ct) =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new ProviderOutput("slow", "slow");
            }
            catch (OperationCanceledException)
            {
                slowCanceled.TrySetResult(true);
                throw;
            }
        });

        var fast = new StubProvider("fast", async (_, _, _, ct) =>
        {
            await Task.Delay(15, ct);
            return new ProviderOutput("fast", "fast");
        });

        var race = new RaceProvider([slow, fast], hedgeDelay: TimeSpan.Zero);
        var result = await race.TranslateAsync("hello", "en", "zh-CN");

        Assert.Equal("fast", result.Text);
        Assert.Equal("fast", result.Provider);
        Assert.True(await slowCanceled.Task.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task RaceProvider_HedgeDelay_Skips_Later_Providers_When_Primary_Succeeds_Early()
    {
        var fast = new StubProvider("fast", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("fast", "fast")));
        var later = new StubProvider("later", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("later", "later")));

        var race = new RaceProvider([fast, later], hedgeDelay: TimeSpan.FromMilliseconds(300));
        var result = await race.TranslateAsync("x", null, "en");

        Assert.Equal("fast", result.Text);
        Assert.Equal("fast", result.Provider);
        Assert.Equal(0, later.CallCount);
    }

    [Fact]
    public async Task RaceProvider_Partial_Failure_Returns_Survivor_And_All_Fail_Throws_First_Error()
    {
        var failing = new StubProvider("failing", (_, _, _, _) =>
            throw new TranslationException(TranslationErrorKind.Network));
        var ok = new StubProvider("ok", async (_, _, _, ct) =>
        {
            await Task.Delay(15, ct);
            return new ProviderOutput("ok", "ok");
        });

        var partialRace = new RaceProvider([failing, ok]);
        var partialResult = await partialRace.TranslateAsync("x", null, "en");
        Assert.Equal("ok", partialResult.Text);

        var failing2 = new StubProvider("failing2", (_, _, _, _) =>
            throw new TranslationException(TranslationErrorKind.InvalidResponse));
        var allFailRace = new RaceProvider([failing, failing2]);
        var ex = await Assert.ThrowsAsync<TranslationException>(() =>
            allFailRace.TranslateAsync("x", null, "en"));
        Assert.Equal(TranslationErrorKind.Network, ex.Kind);

        var emptyRace = new RaceProvider([]);
        var emptyEx = await Assert.ThrowsAsync<TranslationException>(() =>
            emptyRace.TranslateAsync("x", null, "en"));
        Assert.Equal(TranslationErrorKind.Network, emptyEx.Kind);
    }

    [Fact]
    public async Task RaceProvider_Trips_Cooldown_On_Error_And_Recovers_After_Cooldown()
    {
        var clock = new FakeTimeProvider();
        var shouldFailFirst = true;

        var primary = new StubProvider("primary", (_, _, _, _) =>
        {
            if (shouldFailFirst)
            {
                throw new TranslationException(TranslationErrorKind.Network);
            }

            return Task.FromResult(new ProviderOutput("from-primary", "primary"));
        });

        var fallback = new StubProvider("fallback", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("from-fallback", "fallback")));

        var race = new RaceProvider(
            [primary, fallback],
            cooldown: TimeSpan.FromSeconds(60),
            hedgeDelay: TimeSpan.Zero,
            timeProvider: clock);

        var r1 = await race.TranslateAsync("hello", "en", "zh-CN");
        Assert.Equal("from-fallback", r1.Text);
        Assert.Equal(1, primary.CallCount);

        // During cooldown: primary must be skipped
        shouldFailFirst = false;
        var r2 = await race.TranslateAsync("hello2", "en", "zh-CN");
        Assert.Equal("from-fallback", r2.Text);
        Assert.Equal(1, primary.CallCount);

        // Advance past 60s cooldown: primary probes again and succeeds
        clock.Advance(TimeSpan.FromSeconds(61));
        var r3 = await race.TranslateAsync("hello3", "en", "zh-CN");
        Assert.Equal("from-primary", r3.Text);
        Assert.Equal(2, primary.CallCount);
    }

    [Fact]
    public async Task RaceProvider_ResetHealth_Clears_Cooldown_Immediately_And_All_Cooling_Probes_All()
    {
        var clock = new FakeTimeProvider();
        var shouldFail = true;

        var p1 = new StubProvider("p1", (_, _, _, _) =>
        {
            if (shouldFail)
            {
                throw new TranslationException(TranslationErrorKind.Network);
            }

            return Task.FromResult(new ProviderOutput("p1", "p1"));
        });
        var p2 = new StubProvider("p2", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("p2", "p2")));

        var race = new RaceProvider([p1, p2], cooldown: TimeSpan.FromSeconds(60), timeProvider: clock);
        Assert.Equal("p2", (await race.TranslateAsync("a", null, "en")).Text);
        Assert.Equal(1, p1.CallCount);

        shouldFail = false;
        race.ResetHealth();
        Assert.Equal("p1", (await race.TranslateAsync("b", null, "en")).Text);
        Assert.Equal(2, p1.CallCount);

        // Single failing provider in cooldown: still probed when all are cooled down
        var soloFailing = new StubProvider("solo", (_, _, _, _) =>
            throw new TranslationException(TranslationErrorKind.Network));
        var soloRace = new RaceProvider([soloFailing], cooldown: TimeSpan.FromSeconds(60), timeProvider: clock);

        await Assert.ThrowsAsync<TranslationException>(() => soloRace.TranslateAsync("x", null, "en"));
        await Assert.ThrowsAsync<TranslationException>(() => soloRace.TranslateAsync("y", null, "en"));
        Assert.Equal(2, soloFailing.CallCount);
    }

    [Fact]
    public async Task RaceProvider_Cancellation_Does_Not_Trip_Circuit_Breaker()
    {
        var clock = new FakeTimeProvider();
        var shouldDelay = true;
        var primary = new StubProvider("primary", async (_, _, _, ct) =>
        {
            if (shouldDelay)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }

            return new ProviderOutput("ok", "primary");
        });
        var fallback = new StubProvider("fallback", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("fallback", "fallback")));

        var race = new RaceProvider(
            [primary, fallback],
            cooldown: TimeSpan.FromSeconds(60),
            hedgeDelay: TimeSpan.FromMilliseconds(250),
            timeProvider: clock);

        using var cts = new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            race.TranslateAsync("hello", "en", "zh-CN", cts.Token));

        // Primary must NOT be cooled down after cancellation
        shouldDelay = false;
        var res = await race.TranslateAsync("hello2", "en", "zh-CN");
        Assert.Equal("ok", res.Text);
        Assert.Equal(2, primary.CallCount);
    }

    [Fact]
    public async Task TranslationService_All_11_MacOs_Parity_Scenarios()
    {
        // 1. Service returns full result
        var service1 = new TranslationService(new StubProvider("mock", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("How does virtual memory work?", "mock"))));
        var r1 = await service1.TranslateAsync("虚拟内存是如何工作的？", targetLanguage: "en");
        Assert.Equal("How does virtual memory work?", r1.TranslatedText);
        Assert.Equal("zh-CN", r1.SourceLanguage);
        Assert.Equal("en", r1.TargetLanguage);
        Assert.Equal("mock", r1.Provider);
        Assert.True(r1.Latency >= TimeSpan.Zero);

        // 2. Auto targets English -> Chinese
        var r2 = await new TranslationService(new StubProvider("mock", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("你好", "mock"))))
            .TranslateAsync("How does virtual memory work?");
        Assert.Equal("en", r2.SourceLanguage);
        Assert.Equal("zh-CN", r2.TargetLanguage);

        // 3. Auto targets Chinese -> English
        var r3 = await new TranslationService(new StubProvider("mock", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("hello", "mock"))))
            .TranslateAsync("虚拟内存是如何工作的？");
        Assert.Equal("zh-CN", r3.SourceLanguage);
        Assert.Equal("en", r3.TargetLanguage);

        // 4. Expands slang for English input ("i love u" -> "i love you" -> "zh-CN")
        var slangRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("我爱你", "rec")));
        var r4 = await new TranslationService(slangRecorder).TranslateAsync("i love u");
        Assert.Equal("i love you", slangRecorder.LastText);
        Assert.Equal("zh-CN", r4.TargetLanguage);

        // 5. Does not expand Chinese input
        var zhRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("hello", "rec")));
        await new TranslationService(zhRecorder).TranslateAsync("我爱你");
        Assert.Equal("我爱你", zhRecorder.LastText);

        // 6. Cache hit skips provider & ClearCache resets count
        var cacheRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("hello", "rec")));
        var cacheService = new TranslationService(cacheRecorder);
        await cacheService.TranslateAsync("你好");
        await cacheService.TranslateAsync("你好");
        Assert.Equal(1, cacheRecorder.CallCount);
        Assert.Equal(1, cacheService.CacheEntryCount);
        cacheService.ClearCache();
        Assert.Equal(0, cacheService.CacheEntryCount);
        await cacheService.TranslateAsync("你好");
        Assert.Equal(2, cacheRecorder.CallCount);

        // 7. Cache is keyed by target language
        var targetRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("x", "rec")));
        var targetService = new TranslationService(targetRecorder);
        await targetService.TranslateAsync("hello world", targetLanguage: "zh-CN");
        await targetService.TranslateAsync("hello world", targetLanguage: "ja");
        Assert.Equal(2, targetRecorder.CallCount);

        // 8. Default target applies to any source
        var defaultRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("こんにちは", "rec")));
        var r8 = await new TranslationService(defaultRecorder)
            .TranslateAsync("How does virtual memory work?", defaultTargetLanguage: "ja");
        Assert.Equal("ja", r8.TargetLanguage);
        Assert.Equal("こんにちは", r8.TranslatedText);
        Assert.Equal(1, defaultRecorder.CallCount);

        // 9. Default target identity skips provider
        var identityRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("不应被调用", "rec")));
        var r9 = await new TranslationService(identityRecorder)
            .TranslateAsync("虚拟内存是如何工作的？", defaultTargetLanguage: "zh-CN");
        Assert.Equal("虚拟内存是如何工作的？", r9.TranslatedText);
        Assert.Equal("zh-CN", r9.SourceLanguage);
        Assert.Equal("zh-CN", r9.TargetLanguage);
        Assert.Equal(0, identityRecorder.CallCount);

        // 10. Explicit target wins over default
        var explicitRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("hello", "rec")));
        var r10 = await new TranslationService(explicitRecorder)
            .TranslateAsync("你好世界，这是一个测试句子啊", targetLanguage: "en", defaultTargetLanguage: "ja");
        Assert.Equal("en", r10.TargetLanguage);
        Assert.Equal(1, explicitRecorder.CallCount);

        // 11. Source lock overrides detection
        var lockRecorder = new StubProvider("rec", (_, _, _, _) =>
            Task.FromResult(new ProviderOutput("hello", "rec")));
        var r11 = await new TranslationService(lockRecorder)
            .TranslateAsync("hello world", sourceLanguage: "ja");
        Assert.Equal("ja", r11.SourceLanguage);
        Assert.Equal("en", r11.TargetLanguage);
        Assert.Equal("ja", lockRecorder.LastSource);
    }

    [Fact]
    public void TranslationService_MakeDefaultProvider_Composes_Three_Providers()
    {
        var race = TranslationService.MakeDefaultProvider(() => null);
        Assert.Equal("google+ldfy+mymemory", race.Name);
    }
}
