using QuickTranslate.Core.Models;

namespace QuickTranslate.Core.Providers;

/// <summary>
/// 错峰并发竞速 Provider + 60 秒熔断冷却（对齐 macOS RaceProvider）。
/// </summary>
public sealed class RaceProvider : ITranslationProvider
{
    private readonly IReadOnlyList<ITranslationProvider> _providers;
    private readonly TimeSpan _hedgeDelay;
    private readonly HealthBoard _health;

    public string Name => string.Join("+", _providers.Select(p => p.Name));

    public RaceProvider(
        IReadOnlyList<ITranslationProvider> providers,
        TimeSpan? cooldown = null,
        TimeSpan? hedgeDelay = null,
        TimeProvider? timeProvider = null)
    {
        _providers = providers;
        _hedgeDelay = hedgeDelay ?? TimeSpan.Zero;
        _health = new HealthBoard(cooldown ?? TimeSpan.FromSeconds(60), timeProvider ?? TimeProvider.System);
    }

    /// <summary>
    /// 网络或代理切换时清空熔断状态，立即恢复首选端点试探。
    /// </summary>
    public void ResetHealth() => _health.Reset();

    public async Task<ProviderOutput> TranslateAsync(
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_providers.Count == 0)
        {
            throw new TranslationException(TranslationErrorKind.Network);
        }

        var candidates = _health.GetAvailableIndices(_providers.Count);
        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var tasks = new List<Task<(bool Success, ProviderOutput? Output, Exception? Error)>>(candidates.Count);
        for (var offset = 0; offset < candidates.Count; offset++)
        {
            var index = candidates[offset];
            var provider = _providers[index];
            var delaySteps = offset;
            tasks.Add(RunCandidateAsync(provider, index, delaySteps, text, sourceLanguage, targetLanguage, raceCts.Token));
        }

        Exception? firstError = null;
        var pending = new List<Task<(bool Success, ProviderOutput? Output, Exception? Error)>>(tasks);

        while (pending.Count > 0)
        {
            var finished = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(finished);

            var outcome = await finished.ConfigureAwait(false);
            if (outcome.Success && outcome.Output is not null)
            {
                await raceCts.CancelAsync().ConfigureAwait(false);
                return outcome.Output;
            }

            if (outcome.Error is not null && firstError is null)
            {
                firstError = outcome.Error;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw firstError ?? new TranslationException(TranslationErrorKind.Network);
    }

    private async Task<(bool Success, ProviderOutput? Output, Exception? Error)> RunCandidateAsync(
        ITranslationProvider provider,
        int index,
        int delaySteps,
        string text,
        string? sourceLanguage,
        string targetLanguage,
        CancellationToken ct)
    {
        try
        {
            if (delaySteps > 0 && _hedgeDelay > TimeSpan.Zero)
            {
                for (var step = 0; step < delaySteps; step++)
                {
                    await Task.Delay(_hedgeDelay, ct).ConfigureAwait(false);
                }
            }

            var output = await provider.TranslateAsync(text, sourceLanguage, targetLanguage, ct).ConfigureAwait(false);
            _health.RecordSuccess(index);
            return (true, output, null);
        }
        catch (OperationCanceledException ex)
        {
            return (false, null, ex);
        }
        catch (Exception ex)
        {
            _health.RecordFailure(index);
            return (false, null, ex);
        }
    }

    private sealed class HealthBoard
    {
        private readonly object _gate = new();
        private readonly Dictionary<int, long> _lastFailureTicks = new();
        private readonly TimeSpan _cooldown;
        private readonly TimeProvider _timeProvider;

        public HealthBoard(TimeSpan cooldown, TimeProvider timeProvider)
        {
            _cooldown = cooldown;
            _timeProvider = timeProvider;
        }

        public List<int> GetAvailableIndices(int count)
        {
            lock (_gate)
            {
                var now = _timeProvider.GetTimestamp();
                var available = new List<int>(count);

                for (var i = 0; i < count; i++)
                {
                    if (_lastFailureTicks.TryGetValue(i, out var failedAt) &&
                        _timeProvider.GetElapsedTime(failedAt, now) < _cooldown)
                    {
                        continue;
                    }

                    available.Add(i);
                }

                if (available.Count == 0)
                {
                    for (var i = 0; i < count; i++)
                    {
                        available.Add(i);
                    }
                }

                return available;
            }
        }

        public void RecordFailure(int index)
        {
            lock (_gate)
            {
                _lastFailureTicks[index] = _timeProvider.GetTimestamp();
            }
        }

        public void RecordSuccess(int index)
        {
            lock (_gate)
            {
                _lastFailureTicks.Remove(index);
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _lastFailureTicks.Clear();
            }
        }
    }
}
