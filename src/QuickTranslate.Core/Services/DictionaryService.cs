using System.Text.Json;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Providers;

namespace QuickTranslate.Core.Services;

/// <summary>
/// 单词词典服务（对齐 macOS DictionaryService）。
/// 解析 Google gtx dt=bd / dt=rm 响应，提供单词判定与异步渐进补齐。
/// </summary>
public sealed class DictionaryService
{
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(3);
    private readonly Func<string, string?, string, CancellationToken, Task<DictionaryEntry?>> _lookupFunc;
    private readonly ILocalDictionaryEnricher? _enricher;

    public DictionaryService(
        Func<HttpClient>? httpClientFactory = null,
        ILocalDictionaryEnricher? enricher = null)
    {
        var factory = httpClientFactory ?? (() => SharedDefaultHttpClient.Instance);
        _enricher = enricher;
        _lookupFunc = (word, source, target, ct) => LiveLookupAsync(factory(), word, source, target, ct);
    }

    public DictionaryService(
        Func<string, string?, string, CancellationToken, Task<DictionaryEntry?>> lookupFunc,
        ILocalDictionaryEnricher? enricher = null)
    {
        _lookupFunc = lookupFunc;
        _enricher = enricher;
    }

    public async Task<DictionaryEntry?> LookupAsync(
        string word,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        var entry = await _lookupFunc(word, sourceLanguage, targetLanguage, cancellationToken).ConfigureAwait(false);
        return _enricher is not null ? _enricher.Enrich(word, entry) : entry;
    }

    /// <summary>
    /// 单词判定：去空白后 1..32 字符、无空白换行、至少包含 1 个字母。
    /// </summary>
    public static bool IsWordLike(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 32)
        {
            return false;
        }

        var hasLetter = false;
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                return false;
            }

            if (char.IsLetter(ch))
            {
                hasLetter = true;
            }
        }

        return hasLetter;
    }

    public static Uri MakeUrl(string word, string? sourceLanguage, string targetLanguage) =>
        GoogleTranslateProvider.MakeUrl(word, sourceLanguage, targetLanguage, includeDictionary: true);

    public static DictionaryEntry? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement);
    }

    public static DictionaryEntry? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new TranslationException(TranslationErrorKind.InvalidResponse);
        }

        string? phonetic = null;
        var senses = new List<DictionarySense>();

        var len = root.GetArrayLength();
        if (len > 0 && root[0].ValueKind == JsonValueKind.Array)
        {
            foreach (var segment in root[0].EnumerateArray())
            {
                if (segment.ValueKind != JsonValueKind.Array || segment.GetArrayLength() < 3)
                {
                    continue;
                }

                if (segment[0].ValueKind != JsonValueKind.Null || segment[1].ValueKind != JsonValueKind.Null)
                {
                    continue;
                }

                var sourcePhonetic = segment.GetArrayLength() >= 4 && segment[3].ValueKind == JsonValueKind.String
                    ? segment[3].GetString()
                    : null;
                var targetPhonetic = segment[2].ValueKind == JsonValueKind.String
                    ? segment[2].GetString()
                    : null;

                if (!string.IsNullOrEmpty(sourcePhonetic))
                {
                    phonetic = sourcePhonetic;
                }
                else if (!string.IsNullOrEmpty(targetPhonetic) && string.IsNullOrEmpty(phonetic))
                {
                    phonetic = targetPhonetic;
                }
            }
        }

        for (var i = 1; i < len; i++)
        {
            var element = root[i];
            if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() == 0)
            {
                continue;
            }

            var first = element[0];
            if (first.ValueKind == JsonValueKind.Array &&
                first.GetArrayLength() >= 2 &&
                first[0].ValueKind == JsonValueKind.String &&
                first[1].ValueKind == JsonValueKind.Array)
            {
                senses.AddRange(ParseSenses(element));
            }
        }

        return senses.Count == 0 && string.IsNullOrEmpty(phonetic)
            ? null
            : new DictionaryEntry(phonetic, senses);
    }

    private static IEnumerable<DictionarySense> ParseSenses(JsonElement board)
    {
        foreach (var group in board.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array || group.GetArrayLength() < 2)
            {
                continue;
            }

            if (group[0].ValueKind != JsonValueKind.String || group[1].ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var pos = group[0].GetString();
            if (string.IsNullOrEmpty(pos))
            {
                continue;
            }

            var meanings = new List<string>();
            foreach (var item in group[1].EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var val = item.GetString();
                    if (!string.IsNullOrEmpty(val))
                    {
                        meanings.Add(val);
                    }
                }
            }

            if (meanings.Count > 0)
            {
                yield return new DictionarySense(LocalizePartOfSpeech(pos), meanings);
            }
        }
    }

    public static string LocalizePartOfSpeech(string partOfSpeech) => partOfSpeech switch
    {
        "noun" => "名词",
        "verb" => "动词",
        "adjective" => "形容词",
        "adverb" => "副词",
        "preposition" => "介词",
        "pronoun" => "代词",
        "conjunction" => "连词",
        "interjection" or "exclamation" => "感叹词",
        "numeral" => "数词",
        "article" => "冠词",
        "phrase" => "短语",
        "prefix" => "前缀",
        "suffix" => "后缀",
        _ => partOfSpeech,
    };

    private static async Task<DictionaryEntry?> LiveLookupAsync(
        HttpClient client,
        string word,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(LookupTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, MakeUrl(word, sourceLanguage, targetLanguage));
            request.Headers.TryAddWithoutValidation("User-Agent", GoogleTranslateProvider.DefaultUserAgent);

            using var response = await client.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return Parse(json);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
