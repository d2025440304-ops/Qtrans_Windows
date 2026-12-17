using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using QuickTranslate.App.Core.Policies;
using Windows.Win32.UI.Accessibility;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 专用长驻 MTA 后台线程 UIA 选区读取器：
/// - 在 MTA 线程创建 CUIAutomation8 (IUIAutomation2) 并设置 50ms COM 超时；
/// - 依次尝试 TextPattern2 与 TextPattern 读取选中文本；
/// - 外层 120ms 硬超时保护，避免慢应用 COM 卡死主流程。
/// </summary>
public sealed class MtaUiaWorker : IDisposable
{
    private const int UiaTextPatternId = 10014;
    private const int UiaTextPattern2Id = 10024;
    private static readonly TimeSpan OuterTimeout = TimeSpan.FromMilliseconds(350);

    private readonly Channel<UiaReadRequest> _channel;
    private readonly Thread _workerThread;
    private volatile bool _disposed;

    public MtaUiaWorker()
    {
        _channel = Channel.CreateUnbounded<UiaReadRequest>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

        _workerThread = new Thread(WorkerLoop)
        {
            Name = "QuickTranslate.MtaUiaWorker",
            IsBackground = true,
        };
        _workerThread.SetApartmentState(ApartmentState.MTA);
        _workerThread.Start();
    }

    public async Task<string?> ReadSelectedTextAsync(int maxLength, CancellationToken ct)
    {
        if (_disposed || ct.IsCancellationRequested)
        {
            return null;
        }

        var effectiveMax = Math.Clamp(maxLength, 1, SelectionGuard.MaxSelectionLength);
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(OuterTimeout);

        if (!_channel.Writer.TryWrite(new UiaReadRequest(effectiveMax, tcs, timeoutCts.Token)))
        {
            return null;
        }

        try
        {
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
    }

    private void WorkerLoop()
    {
        IUIAutomation2? automation = null;
        try
        {
            automation = CreateAutomation();
            while (_channel.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (_channel.Reader.TryRead(out var request))
                {
                    if (_disposed || request.CancellationToken.IsCancellationRequested)
                    {
                        request.Completion.TrySetResult(null);
                        continue;
                    }

                    automation ??= CreateAutomation();
                    if (automation is null)
                    {
                        request.Completion.TrySetResult(null);
                        continue;
                    }

                    string? text = null;
                    try
                    {
                        text = ReadFocusedSelection(automation, request.MaxLength, request.CancellationToken);
                    }
                    catch (COMException)
                    {
                        ReleaseComObject(ref automation);
                        text = null;
                    }
                    catch
                    {
                        text = null;
                    }

                    request.Completion.TrySetResult(text);
                }
            }
        }
        catch
        {
        }
        finally
        {
            ReleaseComObject(ref automation);
        }
    }

    private static IUIAutomation2? CreateAutomation()
    {
        try
        {
            if (new CUIAutomation8() is IUIAutomation2 uia2)
            {
                uia2.ConnectionTimeout = 150;
                uia2.TransactionTimeout = 150;
                return uia2;
            }
        }
        catch
        {
        }

        return null;
    }

    private static string? ReadFocusedSelection(
        IUIAutomation2 automation,
        int maxLength,
        CancellationToken ct)
    {
        IUIAutomationElement? focused = null;
        object? patternObj = null;
        IUIAutomationTextRangeArray? ranges = null;

        try
        {
            focused = automation.GetFocusedElement();
            if (focused is null || ct.IsCancellationRequested)
            {
                return null;
            }

            try
            {
                patternObj = focused.GetCurrentPattern((UIA_PATTERN_ID)UiaTextPattern2Id);
                if (patternObj is IUIAutomationTextPattern2 textPattern2)
                {
                    ranges = textPattern2.GetSelection();
                }
            }
            catch (COMException)
            {
                ReleaseComObject(ref patternObj);
            }

            if (ranges is null && !ct.IsCancellationRequested)
            {
                ReleaseComObject(ref patternObj);
                try
                {
                    patternObj = focused.GetCurrentPattern((UIA_PATTERN_ID)UiaTextPatternId);
                    if (patternObj is IUIAutomationTextPattern textPattern)
                    {
                        ranges = textPattern.GetSelection();
                    }
                }
                catch (COMException)
                {
                    ReleaseComObject(ref patternObj);
                }
            }

            if (ranges is null || ct.IsCancellationRequested)
            {
                return null;
            }

            var count = ranges.Length;
            if (count <= 0)
            {
                return null;
            }

            var sb = new StringBuilder();
            for (var i = 0; i < count && sb.Length < maxLength; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    return null;
                }

                IUIAutomationTextRange? range = null;
                try
                {
                    range = ranges.GetElement(i);
                    if (range is null)
                    {
                        continue;
                    }

                    var remaining = maxLength - sb.Length;
                    var bstr = range.GetText(remaining);
                    var segment = bstr.ToString();
                    if (!string.IsNullOrEmpty(segment))
                    {
                        sb.Append(segment);
                    }
                }
                finally
                {
                    ReleaseComObject(ref range);
                }
            }

            var result = sb.ToString();
            if (string.IsNullOrWhiteSpace(result))
            {
                return null;
            }

            return SelectionGuard.Truncate(result, maxLength);
        }
        finally
        {
            ReleaseComObject(ref ranges);
            ReleaseComObject(ref patternObj);
            ReleaseComObject(ref focused);
        }
    }

    private static void ReleaseComObject<T>(ref T? comObj) where T : class
    {
        if (comObj is not null)
        {
            try
            {
                if (Marshal.IsComObject(comObj))
                {
                    Marshal.ReleaseComObject(comObj);
                }
            }
            catch
            {
            }
            finally
            {
                comObj = null;
            }
        }
    }

    private readonly record struct UiaReadRequest(
        int MaxLength,
        TaskCompletionSource<string?> Completion,
        CancellationToken CancellationToken);
}
