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
    public async Task TranslationService_Expands_English_Slang_Caches_And_Supports_Identity()
    {
        string? capturedText = null;
        var provider = new StubProvider("stub", (text, _, _, _) =>
        {
            capturedText = text;
            return Task.FromResult(new ProviderOutput("谢谢", "stub"));
        });

        var service = new TranslationService(provider);

        // Slang expansion on English input + cache fill
        var r1 = await service.TranslateAsync("thx u");
        Assert.Equal("thank you", capturedText);
        Assert.Equal("谢谢", r1.TranslatedText);
        Assert.Equal("zh-CN", r1.TargetLanguage);
        Assert.Equal(1, service.CacheEntryCount);

        // Second call hits cache without invoking provider
        var r2 = await service.TranslateAsync("thx u");
        Assert.Equal("谢谢", r2.TranslatedText);
        Assert.Equal(1, provider.CallCount);

        // Identity shortcut when detected source == defaultTargetLanguage
        var r3 = await service.TranslateAsync("hello world", defaultTargetLanguage: "en");
        Assert.Equal("hello world", r3.TranslatedText);
        Assert.Equal(1, provider.CallCount);
    }
}
