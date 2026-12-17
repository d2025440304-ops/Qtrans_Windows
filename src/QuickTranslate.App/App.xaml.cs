using System.Windows;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Coordinator;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.App.Platform;
using QuickTranslate.App.Resources;
using QuickTranslate.App.Tray;
using QuickTranslate.App.Views;
using QuickTranslate.Core.Network;
using QuickTranslate.Core.Providers;
using QuickTranslate.Core.Services;

namespace QuickTranslate.App;

/// <summary>
/// 应用组合根：单实例仲裁、预热窗口、全局热键、托盘图标、主题与网络韧性编排。
/// </summary>
public partial class App : Application
{
    private SingleInstanceGuard? _singleInstanceGuard;
    private ThemeManager? _themeManager;
    private ProxyAwareHttpClientPool? _httpClientPool;
    private RaceProvider? _raceProvider;
    private Win32HotkeyManager? _hotkeyManager;
    private HotkeyConflictController? _hotkeyController;
    private MtaUiaWorker? _uiaWorker;
    private ClipboardFallback? _clipboardFallback;
    private HybridSpeechService? _speechService;
    private VirtualDesktopHelper? _virtualDesktopHelper;
    private WpfWindowManager? _windowManager;
    private MainViewModel? _mainViewModel;
    private SettingsViewModel? _settingsViewModel;
    private AppCoordinator? _coordinator;
    private TrayIconManager? _trayIconManager;
    private NetworkChangeMonitor? _networkMonitor;
    private JsonSettingsStore? _settingsStore;
    private SettingsWindow? _settingsWindow;
    private string? _lastNotifiedHotkeyError;
    private bool _shuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceGuard = new SingleInstanceGuard();
        var outcome = _singleInstanceGuard.AcquireOrSignal(e.Args, TimeSpan.FromSeconds(5));
        if (outcome != SingleInstanceOutcome.AcquiredPrimary)
        {
            _singleInstanceGuard.Dispose();
            _singleInstanceGuard = null;
            Shutdown(outcome == SingleInstanceOutcome.TakeoverTimedOut ? 1 : 0);
            return;
        }

        _settingsStore = new JsonSettingsStore();
        var launchAtLogin = new LaunchAtLoginService();
        launchAtLogin.ReconcilePathIfEnabled();

        var secretStore = new CachedSecretStore(new CredentialManagerSecretStore());
        _httpClientPool = new ProxyAwareHttpClientPool();

        var detector = new OfflineLanguageDetector();
        var dictionaryService = new DictionaryService(() => _httpClientPool.Current);

        _themeManager = new ThemeManager(this);
        _hotkeyManager = new Win32HotkeyManager(Dispatcher);

        var initialSettings = _settingsStore.Load();
        initialSettings.Sanitize();

        _hotkeyController = new HotkeyConflictController(
            _hotkeyManager,
            initialSettings.GetHotkeyConfig(),
            onHotkeyPersisted: cfg =>
            {
                if (_settingsViewModel is not null)
                {
                    var s = _settingsViewModel.CurrentSettings;
                    s.SetHotkeyConfig(cfg);
                    _settingsStore.Save(s);
                }
            });

        _raceProvider = TranslationService.MakeDefaultProvider(
            ldfyApiKeyProvider: () => secretStore.Load(SettingsViewModel.LdfyApiKeySecretKey),
            ldfyEngineProvider: () => (_settingsViewModel?.CurrentSettings ?? initialSettings).GetLdfyEngine(),
            showDictionaryProvider: () => (_settingsViewModel?.CurrentSettings ?? initialSettings).ShowDictionaryCard,
            httpClientFactory: () => _httpClientPool.Current,
            detector: detector);

        var translationService = new TranslationService(_raceProvider, detector);

        _settingsViewModel = new SettingsViewModel(
            _settingsStore,
            secretStore,
            _hotkeyController,
            translationService,
            launchAtLogin,
            _raceProvider,
            onAppearanceChanged: mode => _themeManager.ApplyAppearance(mode),
            onPanelLayoutChanged: layout =>
            {
                if (_windowManager is null || _settingsViewModel is null) return;
                if (layout == PanelLayoutMode.Horizontal &&
                    _windowManager.IsVisible &&
                    _settingsViewModel.CurrentSettings.PanelWidth < WindowPlacementMath.HorizontalMinWidthDip)
                {
                    _settingsViewModel.UpdatePanelGeometry(width: WindowPlacementMath.HorizontalExpandedWidthDip);
                    _windowManager.ResizeToWidthKeepingCenter(WindowPlacementMath.HorizontalExpandedWidthDip);
                }
                _windowManager.RefreshVisualSettings();
            });

        _themeManager.ApplyAppearance(_settingsViewModel.CurrentSettings.GetAppearanceMode());

        var clipboardAccess = new Win32ClipboardAccess();
        _speechService = new HybridSpeechService(_httpClientPool);

        _mainViewModel = new MainViewModel(
            translationService,
            dictionaryService,
            clipboardAccess,
            _speechService,
            settingsProvider: () => _settingsViewModel.CurrentSettings,
            uiDispatcher: action => Dispatcher.BeginInvoke(action));

        _virtualDesktopHelper = new VirtualDesktopHelper();
        _windowManager = new WpfWindowManager(
            Dispatcher,
            windowFactory: () =>
            {
                var mainWin = new MainWindow(
                    _mainViewModel,
                    settingsProvider: () => _settingsViewModel.CurrentSettings,
                    saveGeometryAsync: (w, h, sf, tf, htf) =>
                        Task.Run(() => _settingsViewModel.UpdatePanelGeometry(w, h, sf, tf, htf)));
                mainWin.OpenSettingsRequested += OpenSettingsWindow;
                return mainWin;
            },
            _virtualDesktopHelper,
            _themeManager);

        _windowManager.WindowResized += (w, h) =>
            Task.Run(() => _settingsViewModel.UpdatePanelGeometry(width: w, height: h));

        var foregroundPolicy = new Win32ForegroundPolicy();
        _uiaWorker = new MtaUiaWorker();
        _clipboardFallback = new ClipboardFallback(
            clipboardAccess,
            hotkeyProvider: () => _settingsViewModel.CurrentSettings.GetHotkeyConfig());
        var selectionReader = new HybridSelectionReader(_uiaWorker, _clipboardFallback);

        _coordinator = new AppCoordinator(
            _windowManager,
            foregroundPolicy,
            selectionReader,
            _mainViewModel,
            settingsProvider: () => _settingsViewModel.CurrentSettings);

        _hotkeyManager.HotkeyPressed += async () =>
        {
            try
            {
                await _coordinator.OnHotkeyPressedAsync();
            }
            catch
            {
            }
        };

        _singleInstanceGuard.ShowRequested += () =>
            Dispatcher.BeginInvoke(() => _ = _coordinator.ShowOrActivateAsync());
        _singleInstanceGuard.TakeoverRequested += () =>
            Dispatcher.BeginInvoke(ShutdownGracefully);

        _trayIconManager = new TrayIconManager(
            onOpenRequested: () => _ = _coordinator.ShowOrActivateAsync(),
            onSettingsRequested: OpenSettingsWindow,
            onExitRequested: ShutdownGracefully,
            getDefaultTargetLanguage: () => _settingsViewModel.DefaultTargetLanguageCode,
            setDefaultTargetLanguage: code =>
            {
                _settingsViewModel.DefaultTargetLanguageCode = code;
                _mainViewModel.ApplyDefaultTarget(
                    _settingsViewModel.CurrentSettings.EffectiveDefaultTargetLanguageCode);
            },
            getHotkeyState: () => (_hotkeyController.ActiveHotkey, _hotkeyController.HotkeyError));

        _hotkeyController.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(HotkeyConflictController.ActiveHotkey) or nameof(HotkeyConflictController.HotkeyError))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _trayIconManager?.UpdateTooltip();
                    NotifyHotkeyStatusIfChanged();
                });
            }
        };

        _networkMonitor = new NetworkChangeMonitor();
        _networkMonitor.NetworkOrProxyChanged += () =>
        {
            _httpClientPool.Refresh();
            _raceProvider.ResetHealth();
        };

        _windowManager.EnsurePrewarmed();
        _hotkeyController.Start(_settingsViewModel.CurrentSettings.GetHotkeyConfig());
        _trayIconManager.Initialize();
        NotifyHotkeyStatusIfChanged();
        _networkMonitor.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DisposeResources();
        base.OnExit(e);
    }

    private void NotifyHotkeyStatusIfChanged()
    {
        if (_shuttingDown || _hotkeyController is null || _trayIconManager is null)
        {
            return;
        }

        var currentError = _hotkeyController.HotkeyError;
        if (!string.IsNullOrEmpty(currentError))
        {
            if (!string.Equals(_lastNotifiedHotkeyError, currentError, StringComparison.Ordinal))
            {
                _lastNotifiedHotkeyError = currentError;
                _trayIconManager.ShowBalloonNotification(
                    "QuickTranslate 快捷键不可用",
                    currentError,
                    isWarning: true);
            }
        }
        else if (_lastNotifiedHotkeyError is not null)
        {
            _lastNotifiedHotkeyError = null;
            _trayIconManager.ShowBalloonNotification(
                "QuickTranslate 快捷键已恢复",
                $"全局快捷键 {_hotkeyController.ActiveHotkey.DisplayText} 已就绪。",
                isWarning: false);
        }
    }

    private void OpenSettingsWindow()
    {
        if (_shuttingDown || _settingsViewModel is null || _themeManager is null || _settingsStore is null)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Show();
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _settingsViewModel,
            _themeManager,
            _settingsStore.SettingsFilePath,
            _settingsStore.IsPortableMode,
            onVisualSettingsChanged: () => _windowManager?.RefreshVisualSettings());

        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShutdownGracefully()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;

        _windowManager?.MarkExiting();
        _settingsWindow?.Close();
        DisposeResources();
        Shutdown(0);
    }

    private void DisposeResources()
    {
        _networkMonitor?.Dispose();
        _networkMonitor = null;

        _trayIconManager?.Dispose();
        _trayIconManager = null;

        _coordinator?.Dispose();
        _coordinator = null;

        _hotkeyController?.Dispose();
        _hotkeyController = null;

        _hotkeyManager?.Dispose();
        _hotkeyManager = null;

        _windowManager?.Dispose();
        _windowManager = null;

        _virtualDesktopHelper?.Dispose();
        _virtualDesktopHelper = null;

        _mainViewModel?.Dispose();
        _mainViewModel = null;

        _clipboardFallback?.Dispose();
        _clipboardFallback = null;

        _uiaWorker?.Dispose();
        _uiaWorker = null;

        _speechService?.Dispose();
        _speechService = null;

        _httpClientPool?.Dispose();
        _httpClientPool = null;

        _themeManager?.Dispose();
        _themeManager = null;

        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
    }
}
