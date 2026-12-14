using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Policies;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 双阶段混合划词读取器：
/// Stage 1: 专用 MTA UIA 线程读取（零剪贴板触碰）；
/// Stage 2: 仅在 UIA 为空且通过安全护栏（开启回退、非提权、非终端/远程桌面黑名单）时执行安全剪贴板回退。
/// </summary>
public sealed class HybridSelectionReader : ISelectionReader
{
    private readonly MtaUiaWorker _uiaWorker;
    private readonly ClipboardFallback _clipboardFallback;

    public HybridSelectionReader(
        MtaUiaWorker uiaWorker,
        ClipboardFallback clipboardFallback)
    {
        _uiaWorker = uiaWorker ?? throw new ArgumentNullException(nameof(uiaWorker));
        _clipboardFallback = clipboardFallback ?? throw new ArgumentNullException(nameof(clipboardFallback));
    }

    public async Task<SelectionPayload?> ReadSelectionAsync(
        ForegroundTarget target,
        SelectionReadOptions options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);

        if (ct.IsCancellationRequested)
        {
            return null;
        }

        var uiaText = await _uiaWorker.ReadSelectedTextAsync(options.MaxLength, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(uiaText))
        {
            return new SelectionPayload(
                SelectionGuard.Truncate(uiaText, options.MaxLength),
                DateTimeOffset.UtcNow);
        }

        if (ct.IsCancellationRequested)
        {
            return null;
        }

        var isDenyListed = ForegroundPolicyEvaluator.IsClipboardFallbackBlocked(
            target.ProcessName,
            options.UserDenyList);

        if (!SelectionGuard.CanRunClipboardFallback(
            autoReadSelection: true,
            enableClipboardFallback: options.EnableClipboardFallback,
            isElevatedTarget: target.IsElevated,
            isDenyListedProcess: isDenyListed,
            uiaText: uiaText))
        {
            return null;
        }

        var fallbackText = await _clipboardFallback.TryCopySelectionAsync(options.MaxLength, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(fallbackText))
        {
            return null;
        }

        return new SelectionPayload(
            SelectionGuard.Truncate(fallbackText, options.MaxLength),
            DateTimeOffset.UtcNow);
    }
}
