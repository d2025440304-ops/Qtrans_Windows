using System.Net.NetworkInformation;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.System.Registry;
using QuickTranslate.App.Core.Contracts;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 网络与系统代理变更监听（NetworkAddressChanged + HKCU Internet Settings 注册表监听，300ms 防抖）。
/// </summary>
public sealed class NetworkChangeMonitor : INetworkChangeMonitor, IDisposable
{
    private const string InternetSettingsSubKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(300);

    private readonly object _gate = new();
    private CancellationTokenSource? _debounceCts;
    private ManualResetEvent? _stopEvent;
    private Thread? _watchThread;
    private bool _started;
    private bool _disposed;

    public event Action? NetworkOrProxyChanged;

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
            _stopEvent = new ManualResetEvent(initialState: false);
        }

        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

        _watchThread = new Thread(WatchRegistryLoop)
        {
            Name = "QuickTranslate.ProxyMonitor",
            IsBackground = true,
        };
        _watchThread.Start();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        if (_started)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }

        _stopEvent?.Set();
        _stopEvent?.Dispose();
        _stopEvent = null;
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => ScheduleDebouncedSignal();

    private void ScheduleDebouncedSignal()
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed) return;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _debounceCts = cts;
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(DebounceDelay, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_disposed)
                {
                    NetworkOrProxyChanged?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
    }

    private void WatchRegistryLoop()
    {
        if (PInvoke.RegOpenKeyEx(
            Microsoft.Win32.Registry.CurrentUser.Handle,
            InternetSettingsSubKey,
            0,
            REG_SAM_FLAGS.KEY_NOTIFY,
            out SafeRegistryHandle hKey) != 0)
        {
            return;
        }

        using (hKey)
        using (var regEvent = new AutoResetEvent(initialState: false))
        {
            while (!_disposed)
            {
                var stopEvent = _stopEvent;
                if (stopEvent is null) return;

                var err = PInvoke.RegNotifyChangeKeyValue(
                    hKey,
                    bWatchSubtree: true,
                    REG_NOTIFY_FILTER.REG_NOTIFY_CHANGE_LAST_SET,
                    regEvent.SafeWaitHandle,
                    fAsynchronous: true);

                if (err != 0)
                {
                    return;
                }

                try
                {
                    var signaled = WaitHandle.WaitAny([regEvent, stopEvent]);
                    if (signaled != 0 || _disposed)
                    {
                        return;
                    }

                    ScheduleDebouncedSignal();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }
    }
}
