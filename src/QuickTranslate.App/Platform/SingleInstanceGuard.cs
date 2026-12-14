using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Policies;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 用户 SID 隔离的单实例 Mutex + Named Pipe IPC（支持 SHOW / TAKEOVER / --quit / --takeover）。
/// </summary>
public sealed class SingleInstanceGuard : ISingleInstanceGuard, IDisposable
{
    private const int PipeConnectRetries = 5;
    private const int PipeRetryDelayMs = 100;

    private readonly string _mutexName;
    private readonly string _pipeName;
    private Mutex? _mutex;
    private CancellationTokenSource? _pipeServerCts;
    private bool _disposed;

    public SingleInstanceGuard()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? "Default";
        _mutexName = $"Local\\QuickTranslate_SingleInstance_{sid}";
        _pipeName = $"QuickTranslate_IPC_{sid}";
    }

    public event Action? ShowRequested;
    public event Action? TakeoverRequested;

    public SingleInstanceOutcome AcquireOrSignal(string[] args, TimeSpan takeoverWait)
    {
        if (SingleInstanceLaunchGuard.IsTestHost())
        {
            return SingleInstanceOutcome.AcquiredPrimary;
        }

        var mode = SingleInstanceLaunchGuard.ParseLaunchMode(args);
        if (mode == LaunchMode.Quit)
        {
            return HandleQuitMode(takeoverWait);
        }

        var mutex = new Mutex(initiallyOwned: false, _mutexName);
        if (TryAcquireMutexNow(mutex))
        {
            _mutex = mutex;
            StartPipeServer();
            return SingleInstanceOutcome.AcquiredPrimary;
        }

        if (mode == LaunchMode.Takeover)
        {
            TrySendIpcCommandWithRetries(SingleInstanceLaunchGuard.TakeoverMessage);

            if (TryWaitForMutex(mutex, takeoverWait))
            {
                _mutex = mutex;
                StartPipeServer();
                return SingleInstanceOutcome.AcquiredPrimary;
            }

            mutex.Dispose();
            return SingleInstanceOutcome.TakeoverTimedOut;
        }

        TrySendIpcCommandWithRetries(SingleInstanceLaunchGuard.ShowMessage);
        mutex.Dispose();
        return SingleInstanceOutcome.SignaledExistingAndExit;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pipeServerCts?.Cancel();
        _pipeServerCts?.Dispose();
        _pipeServerCts = null;

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
            }
            finally
            {
                _mutex.Dispose();
                _mutex = null;
            }
        }
    }

    private SingleInstanceOutcome HandleQuitMode(TimeSpan takeoverWait)
    {
        using var mutex = new Mutex(initiallyOwned: false, _mutexName);
        if (TryAcquireMutexNow(mutex))
        {
            try
            {
                mutex.ReleaseMutex();
            }
            catch
            {
            }
            return SingleInstanceOutcome.QuitCompleted;
        }

        TrySendIpcCommandWithRetries(SingleInstanceLaunchGuard.TakeoverMessage);

        if (TryWaitForMutex(mutex, takeoverWait))
        {
            try
            {
                mutex.ReleaseMutex();
            }
            catch
            {
            }
            return SingleInstanceOutcome.QuitCompleted;
        }

        return SingleInstanceOutcome.TakeoverTimedOut;
    }

    private static bool TryAcquireMutexNow(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    private static bool TryWaitForMutex(Mutex mutex, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            var remaining = timeout - sw.Elapsed;
            var slice = remaining > TimeSpan.FromMilliseconds(100)
                ? TimeSpan.FromMilliseconds(100)
                : remaining;

            try
            {
                if (mutex.WaitOne(slice, exitContext: false))
                {
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
        }

        return false;
    }

    private void TrySendIpcCommandWithRetries(string command)
    {
        for (var i = 0; i < PipeConnectRetries; i++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
                client.Connect(PipeRetryDelayMs);
                var bytes = Encoding.UTF8.GetBytes(command + "\n");
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
                return;
            }
            catch
            {
                if (i + 1 < PipeConnectRetries)
                {
                    Thread.Sleep(PipeRetryDelayMs);
                }
            }
        }
    }

    private void StartPipeServer()
    {
        _pipeServerCts?.Cancel();
        _pipeServerCts?.Dispose();
        _pipeServerCts = new CancellationTokenSource();
        var token = _pipeServerCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested && !_disposed)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 4,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    var cmd = line?.Trim();

                    if (string.Equals(cmd, SingleInstanceLaunchGuard.ShowMessage, StringComparison.OrdinalIgnoreCase))
                    {
                        ShowRequested?.Invoke();
                    }
                    else if (string.Equals(cmd, SingleInstanceLaunchGuard.TakeoverMessage, StringComparison.OrdinalIgnoreCase))
                    {
                        TakeoverRequested?.Invoke();
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    if (!token.IsCancellationRequested)
                    {
                        try
                        {
                            await Task.Delay(50, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                    }
                }
            }
        }, CancellationToken.None);
    }
}
