using System.Net;
using System.Text;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class ProviderHttpTests
{
    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public int RequestCount { get; private set; }
        public List<Uri?> RequestUris { get; } = [];
        public List<string?> AuthorizationHeaders { get; } = [];

        public MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestUris.Add(request.RequestUri);
            AuthorizationHeaders.Add(request.Headers.Authorization?.ToString());
            return _handler(request, cancellationToken);
        }
    }

    private sealed class StubDictionaryEnricher : ILocalDictionaryEnricher
    {
        public int CallCount { get; private set; }
        public string? LastWord { get; private set; }
        private readonly Func<string, DictionaryEntry?, DictionaryEntry?> _fn;

        public StubDictionaryEnricher(Func<string, DictionaryEntry?, DictionaryEntry?> fn)
        {
            _fn = fn;
        }

        public DictionaryEntry? Enrich(string word, DictionaryEntry? onlineEntry)
        {
            CallCount++;
            LastWord = word;
            return _fn(word, onlineEntry);
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, string json) =>
        new(code)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    [Fact]
    public async Task GoogleTranslateProvider_Retries_On_Http500_And_Succeeds_On_Second_Attempt()
    {
        var attempt = 0;
        var handler = new MockHttpMessageHandler((_, _) =>
        {
            attempt++;
            if (attempt == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """[[["你好","hello"]],"null","en"]""".Replace("\"null\"", "null")));
        });
        using var client = new HttpClient(handler);
        var provider = new GoogleTranslateProvider(() => client, () => false);

        var result = await provider.TranslateAsync("hello", "en", "zh-CN");

        Assert.Equal("你好", result.Text);
        Assert.Equal("google", result.Provider);
        Assert.Null(result.Dictionary);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task GoogleTranslateProvider_Does_Not_Retry_On_InvalidResponse_Or_EmptyResult()
    {
        var malformedHandler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, "not-json")));
        using var malformedClient = new HttpClient(malformedHandler);
        var provider1 = new GoogleTranslateProvider(() => malformedClient);

        var ex1 = await Assert.ThrowsAsync<TranslationException>(() =>
            provider1.TranslateAsync("hello", "en", "zh-CN"));
        Assert.Equal(TranslationErrorKind.InvalidResponse, ex1.Kind);
        Assert.Equal(1, malformedHandler.RequestCount);

        var emptyHandler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, """[[],null,"en"]""")));
        using var emptyClient = new HttpClient(emptyHandler);
        var provider2 = new GoogleTranslateProvider(() => emptyClient);

        var ex2 = await Assert.ThrowsAsync<TranslationException>(() =>
            provider2.TranslateAsync("hello", "en", "zh-CN"));
        Assert.Equal(TranslationErrorKind.EmptyResult, ex2.Kind);
        Assert.Equal(1, emptyHandler.RequestCount);
    }

    [Fact]
    public async Task GoogleTranslateProvider_Propagates_Cancellation_Without_Retry()
    {
        var handler = new MockHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return JsonResponse(HttpStatusCode.OK, """[[["你好","hello"]],null,"en"]""");
        });
        using var client = new HttpClient(handler);
        var provider = new GoogleTranslateProvider(() => client);

        using var cts = new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.TranslateAsync("hello", "en", "zh-CN", cts.Token));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task GoogleTranslateProvider_Applies_ILocalDictionaryEnricher_Only_In_WordMode()
    {
        var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, """[[["并发","concurrency"]],null,"en"]""")));
        using var client = new HttpClient(handler);
        var enricher = new StubDictionaryEnricher((_, _) =>
            new DictionaryEntry("kənˈkʌrənsi", [new DictionarySense("名词", ["并发"])]));

        var provider = new GoogleTranslateProvider(() => client, () => true, enricher);

        var wordResult = await provider.TranslateAsync("concurrency", "en", "zh-CN");
        Assert.NotNull(wordResult.Dictionary);
        Assert.Equal("kənˈkʌrənsi", wordResult.Dictionary.Phonetic);
        Assert.Equal(1, enricher.CallCount);

        var phraseResult = await provider.TranslateAsync("memory management", "en", "zh-CN");
        Assert.Null(phraseResult.Dictionary);
        Assert.Equal(1, enricher.CallCount);
    }

    [Fact]
    public async Task LdfyTranslateProvider_Missing_ApiKey_Throws_Network_Without_HttpCall()
    {
        var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"code":200,"data":{"translatedText":"ok"}}""")));
        using var client = new HttpClient(handler);
        var provider = new LdfyTranslateProvider(() => "   ", () => LdfyEngine.DeepL, () => client);

        var ex = await Assert.ThrowsAsync<TranslationException>(() =>
            provider.TranslateAsync("hello", "en", "zh-CN"));
        Assert.Equal(TranslationErrorKind.Network, ex.Kind);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task LdfyTranslateProvider_Retries_On_Http500_And_Reads_Engine_Live()
    {
        var currentEngine = LdfyEngine.DeepL;
        var bodies = new List<string>();
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            bodies.Add(await req.Content!.ReadAsStringAsync(ct));
            if (bodies.Count == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            }

            return JsonResponse(HttpStatusCode.OK, """{"code":200,"data":{"translatedText":"你好"}}""");
        });
        using var client = new HttpClient(handler);
        var provider = new LdfyTranslateProvider(() => "secret-key", () => currentEngine, () => client);

        var res1 = await provider.TranslateAsync("hello", "en", "zh-CN");
        Assert.Equal("你好", res1.Text);
        Assert.Equal("ldfy", res1.Provider);
        Assert.Equal(2, handler.RequestCount);
        Assert.All(handler.AuthorizationHeaders, h => Assert.Equal("Bearer secret-key", h));
        Assert.Contains("\"type\":\"1\"", bodies[0]);

        currentEngine = LdfyEngine.Youdao;
        await provider.TranslateAsync("world", "en", "zh-CN");
        Assert.Contains("\"type\":\"4\"", bodies[2]);
    }

    [Fact]
    public async Task MyMemoryProvider_Concatenates_MultiChunk_Responses_And_Retries_Network()
    {
        var chunkIndex = 0;
        var handler = new MockHttpMessageHandler((_, _) =>
        {
            chunkIndex++;
            if (chunkIndex == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            var text = chunkIndex == 2 ? "第一段" : "第二段";
            return Task.FromResult(JsonResponse(HttpStatusCode.OK,
                $$"""{"responseData":{"translatedText":"{{text}}"},"responseStatus":200}"""));
        });
        using var client = new HttpClient(handler);
        var provider = new MyMemoryProvider(httpClientFactory: () => client);

        var longInput = new string('a', 470) + ". " + new string('b', 100);
        var output = await provider.TranslateAsync(longInput, "en", "zh-CN");

        Assert.Equal("第一段第二段", output.Text);
        Assert.Equal("mymemory", output.Provider);
        Assert.Equal(3, handler.RequestCount);
    }

    [Fact]
    public async Task DictionaryService_LiveLookup_Enriches_And_Degrades_Silently_On_Error()
    {
        var statusCode = HttpStatusCode.OK;
        var body = """[[["并发性","concurrency"],[null,null,"Bìngfā xìng","kənˈkərənsē"]],null,"en"]""";
        var handler = new MockHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(statusCode, body)));
        using var client = new HttpClient(handler);
        var enricher = new StubDictionaryEnricher((_, online) =>
            new DictionaryEntry(online?.Phonetic, [new DictionarySense("名词", ["并发"])]));

        var dictService = new DictionaryService(() => client, enricher);

        var ok = await dictService.LookupAsync("concurrency", "en", "zh-CN");
        Assert.NotNull(ok);
        Assert.Equal("kənˈkərənsē", ok.Phonetic);
        Assert.Single(ok.Senses);

        statusCode = HttpStatusCode.InternalServerError;
        var fallback = await dictService.LookupAsync("concurrency", "en", "zh-CN");
        Assert.NotNull(fallback);
        Assert.Null(fallback.Phonetic);

        var plainFailService = new DictionaryService(() => client);
        Assert.Null(await plainFailService.LookupAsync("concurrency", "en", "zh-CN"));

        statusCode = HttpStatusCode.OK;
        body = "not json";
        Assert.Null(await plainFailService.LookupAsync("concurrency", "en", "zh-CN"));
    }

    [Fact]
    public async Task DictionaryService_Propagates_Caller_Cancellation()
    {
        var handler = new MockHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return JsonResponse(HttpStatusCode.OK, "[]");
        });
        using var client = new HttpClient(handler);
        var dictService = new DictionaryService(() => client);

        using var cts = new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            dictService.LookupAsync("concurrency", "en", "zh-CN", cts.Token));
    }
}
