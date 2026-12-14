using System.IO;
using System.Media;
using System.Net.Http;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.Core.Models;
using QuickTranslate.Core.Network;
using QuickTranslate.Core.Providers;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 100% 纯内存混合语音朗读服务（绝不向 %TEMP% 写入任何音频文件）：
/// 1. 优先匹配 WinRT OneCore 本地语音（SpeechSynthesizer.AllVoices），WAV 内存流播放；
/// 2. 缺失本地语言包且 allowOnlineFallback == true 时，经 ProxyAwareHttpClientPool 拉取 Google TTS MP3（≤200 字符边界截断 + 32 条 FIFO 内存缓存），
///    通过 InMemoryRandomAccessStream + MediaPlayer 播放；
/// 3. 无音频设备或 WinRT 媒体组件缺失时优雅静默降级。
/// </summary>
public sealed class HybridSpeechService : ISpeechService, IDisposable
{
    private const int MaxOnlineTtsLength = 200;
    private const int CacheCapacity = 32;
    private static readonly TimeSpan OnlineTimeout = TimeSpan.FromSeconds(4);

    private readonly ProxyAwareHttpClientPool _httpClientPool;
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, byte[]> _audioCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _cacheOrder = new();

    private readonly object _playbackGate = new();
    private SoundPlayer? _soundPlayer;
    private MemoryStream? _wavStream;
    private MediaPlayer? _mediaPlayer;
    private MediaSource? _mediaSource;
    private InMemoryRandomAccessStream? _mp3Stream;
    private bool _disposed;

    public HybridSpeechService(ProxyAwareHttpClientPool httpClientPool)
    {
        _httpClientPool = httpClientPool ?? throw new ArgumentNullException(nameof(httpClientPool));
    }

    public async Task SpeakAsync(string text, string languageCode, bool allowOnlineFallback, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested)
        {
            return;
        }

        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return;
        }

        Stop();
        using var cancelReg = ct.Register(Stop);

        var voiceLocale = SupportedLanguages.GetVoiceLocale(languageCode);
        var localVoice = FindLocalVoice(voiceLocale);

        if (localVoice is not null)
        {
            var wavBytes = await SynthesizeLocalWavAsync(localVoice, trimmed, ct).ConfigureAwait(false);
            if (wavBytes is not null && wavBytes.Length > 0 && !ct.IsCancellationRequested && !_disposed)
            {
                PlayWavInMemory(wavBytes);
                return;
            }
        }

        if (!allowOnlineFallback || ct.IsCancellationRequested || _disposed)
        {
            return;
        }

        var mp3Bytes = await FetchOnlineTtsAsync(trimmed, languageCode, voiceLocale, ct).ConfigureAwait(false);
        if (mp3Bytes is not null && mp3Bytes.Length > 0 && !ct.IsCancellationRequested && !_disposed)
        {
            await PlayMp3InMemoryAsync(mp3Bytes, ct).ConfigureAwait(false);
        }
    }

    public void Stop()
    {
        lock (_playbackGate)
        {
            StopLocked();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_playbackGate)
        {
            StopLocked();
            _soundPlayer?.Dispose();
            _soundPlayer = null;
            _mediaPlayer?.Dispose();
            _mediaPlayer = null;
        }
    }

    private void StopLocked()
    {
        try
        {
            _soundPlayer?.Stop();
        }
        catch
        {
        }

        _wavStream?.Dispose();
        _wavStream = null;

        try
        {
            if (_mediaPlayer is not null)
            {
                _mediaPlayer.Pause();
                _mediaPlayer.Source = null;
            }
        }
        catch
        {
        }

        _mediaSource?.Dispose();
        _mediaSource = null;

        _mp3Stream?.Dispose();
        _mp3Stream = null;
    }

    private void PlayWavInMemory(byte[] wavBytes)
    {
        lock (_playbackGate)
        {
            if (_disposed) return;
            StopLocked();

            try
            {
                var ms = new MemoryStream(wavBytes, writable: false);
                var player = _soundPlayer ??= new SoundPlayer();
                player.Stream = ms;
                _wavStream = ms;
                player.Play();
            }
            catch
            {
                _wavStream?.Dispose();
                _wavStream = null;
            }
        }
    }

    private async Task PlayMp3InMemoryAsync(byte[] mp3Bytes, CancellationToken ct)
    {
        InMemoryRandomAccessStream? ras = null;
        try
        {
            ras = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(mp3Bytes);
                await writer.StoreAsync().AsTask(ct).ConfigureAwait(false);
                await writer.FlushAsync().AsTask(ct).ConfigureAwait(false);
                writer.DetachStream();
            }

            ras.Seek(0);
            if (ct.IsCancellationRequested || _disposed)
            {
                ras.Dispose();
                return;
            }

            lock (_playbackGate)
            {
                if (_disposed || ct.IsCancellationRequested)
                {
                    ras.Dispose();
                    return;
                }

                StopLocked();
                var player = _mediaPlayer ??= new MediaPlayer();
                var source = MediaSource.CreateFromStream(ras, "audio/mpeg");
                _mp3Stream = ras;
                _mediaSource = source;
                ras = null;
                player.Source = source;
                player.Play();
            }
        }
        catch
        {
            ras?.Dispose();
        }
    }

    private static VoiceInformation? FindLocalVoice(string voiceLocale)
    {
        try
        {
            var voices = SpeechSynthesizer.AllVoices;
            if (voices is null || voices.Count == 0)
            {
                return null;
            }

            foreach (var voice in voices)
            {
                if (string.Equals(voice.Language, voiceLocale, StringComparison.OrdinalIgnoreCase))
                {
                    return voice;
                }
            }

            var prefix = GetPrimaryLanguageTag(voiceLocale);
            foreach (var voice in voices)
            {
                if (string.Equals(GetPrimaryLanguageTag(voice.Language), prefix, StringComparison.OrdinalIgnoreCase))
                {
                    // 中文简繁避免交叉误匹配
                    if (string.Equals(prefix, "zh", StringComparison.OrdinalIgnoreCase))
                    {
                        var wantsTw = voiceLocale.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
                                      voiceLocale.Contains("HK", StringComparison.OrdinalIgnoreCase);
                        var voiceIsTw = voice.Language.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
                                        voice.Language.Contains("HK", StringComparison.OrdinalIgnoreCase) ||
                                        voice.Language.Contains("Hant", StringComparison.OrdinalIgnoreCase);
                        if (wantsTw != voiceIsTw)
                        {
                            continue;
                        }
                    }

                    return voice;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static async Task<byte[]?> SynthesizeLocalWavAsync(
        VoiceInformation voice,
        string text,
        CancellationToken ct)
    {
        try
        {
            using var synth = new SpeechSynthesizer();
            synth.Voice = voice;
            using var stream = await synth.SynthesizeTextToStreamAsync(text).AsTask(ct).ConfigureAwait(false);
            var size = stream.Size;
            if (size == 0 || size > 16 * 1024 * 1024)
            {
                return null;
            }

            var bytes = new byte[(int)size];
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)bytes.Length).AsTask(ct).ConfigureAwait(false);
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private async Task<byte[]?> FetchOnlineTtsAsync(
        string text,
        string languageCode,
        string voiceLocale,
        CancellationToken ct)
    {
        var truncated = TruncateAtBoundary(text, MaxOnlineTtsLength);
        if (truncated.Length == 0)
        {
            return null;
        }

        var tl = ResolveOnlineTtsLanguage(languageCode, voiceLocale);
        var cacheKey = $"{tl}|{truncated}";
        lock (_cacheGate)
        {
            if (_audioCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(OnlineTimeout);

            var url = $"https://translate.google.com/translate_tts?ie=UTF-8&client=tw-ob&tl={Uri.EscapeDataString(tl)}&q={Uri.EscapeDataString(truncated)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", GoogleTranslateProvider.DefaultUserAgent);

            using var response = await _httpClientPool.Current
                .SendAsync(request, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            lock (_cacheGate)
            {
                if (!_audioCache.ContainsKey(cacheKey))
                {
                    if (_cacheOrder.Count >= CacheCapacity && _cacheOrder.TryDequeue(out var oldest))
                    {
                        _audioCache.Remove(oldest);
                    }
                    _cacheOrder.Enqueue(cacheKey);
                }
                _audioCache[cacheKey] = bytes;
            }

            return bytes;
        }
        catch
        {
            return null;
        }
    }

    internal static string TruncateAtBoundary(string text, int maxLength)
    {
        var trimmed = text.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        var cut = maxLength;
        if (char.IsHighSurrogate(trimmed[cut - 1]))
        {
            cut--;
        }

        // 优先在句末标点或空白边界截断，避免从单词中间截断
        var minAcceptable = Math.Max(1, cut / 2);
        for (var i = cut - 1; i >= minAcceptable; i--)
        {
            var ch = trimmed[i];
            if (char.IsWhiteSpace(ch) || ch is '.' or ',' or ';' or '!' or '?' or '。' or '，' or '；' or '！' or '？')
            {
                cut = i + 1;
                break;
            }
        }

        return trimmed[..cut].Trim();
    }

    private static string ResolveOnlineTtsLanguage(string languageCode, string voiceLocale)
    {
        if (string.Equals(languageCode, "zh-CN", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(languageCode, "zh-TW", StringComparison.OrdinalIgnoreCase))
        {
            return languageCode;
        }

        return GetPrimaryLanguageTag(string.IsNullOrWhiteSpace(languageCode) ? voiceLocale : languageCode);
    }

    private static string GetPrimaryLanguageTag(string locale)
    {
        var dash = locale.IndexOf('-');
        return dash > 0 ? locale[..dash] : locale;
    }
}
