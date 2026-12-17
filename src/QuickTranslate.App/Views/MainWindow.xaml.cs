using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.App.Platform;
using QuickTranslate.Core.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.Ime;
using Windows.Win32.UI.WindowsAndMessaging;

namespace QuickTranslate.App.Views;

/// <summary>
/// 主翻译浮窗：
/// - AllowsTransparency="False" + WindowChrome + Win11 DWM Acrylic / Win10 纯色降级；
/// - 自定义 HwndSourceHook 处理 WM_GETMINMAXINFO / WM_NCHITTEST(16×16四角) / WM_DPICHANGED / WM_EXITSIZEMOVE；
/// - 完整 IME 安全按键处理与 DataObject.AddPastingHandler 粘贴即译。
/// </summary>
public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmNcHitTest = 0x0084;
    private const int WmExitSizeMove = 0x0232;
    private const int WmDpiChanged = 0x02E0;

    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private readonly MainViewModel _viewModel;
    private readonly Func<AppSettingsModel> _settingsProvider;
    private readonly Action<double?, double?, double?, double?, double?> _saveGeometryAsync;

    private HwndSource? _hwndSource;
    private double _currentDpiScale = 1.0;
    private bool _syncingInputFromViewModel;
    private bool _pendingPasteInstantTranslate;
    private bool _isExiting;

    private double _sourceFraction;
    private double _translationFraction;
    private double _horizontalTranslationFraction;
    private CancellationTokenSource? _fractionSaveCts;

    public MainWindow(
        MainViewModel viewModel,
        Func<AppSettingsModel> settingsProvider,
        Action<double?, double?, double?, double?, double?> saveGeometryAsync)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _saveGeometryAsync = saveGeometryAsync ?? throw new ArgumentNullException(nameof(saveGeometryAsync));

        InitializeComponent();

        var initialSettings = _settingsProvider();
        _sourceFraction = PaneLayoutMath.SanitizedFraction(initialSettings.SourceFraction, PaneLayoutMath.DefaultSourceFraction);
        _translationFraction = PaneLayoutMath.SanitizedFraction(initialSettings.TranslationFraction, PaneLayoutMath.DefaultTranslationFraction);
        _horizontalTranslationFraction = PaneLayoutMath.SanitizedFraction(initialSettings.HorizontalTranslationFraction, PaneLayoutMath.DefaultHorizontalTranslationFraction);

        DataObject.AddPastingHandler(SourceTextBox, OnSourcePasting);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        DictionaryWordCard.SpeakRequested += () => _viewModel.SpeakResult();

        PrimaryVerticalDivider.FractionDragged += OnPrimaryVerticalDividerDragged;
        PrimaryVerticalDivider.ResetRequested += () =>
        {
            _sourceFraction = PaneLayoutMath.DefaultSourceFraction;
            UpdateSplitLayout();
            ScheduleFractionSave(sourceFraction: _sourceFraction);
        };

        SecondaryVerticalDivider.FractionDragged += OnSecondaryVerticalDividerDragged;
        SecondaryVerticalDivider.ResetRequested += () =>
        {
            _translationFraction = PaneLayoutMath.DefaultTranslationFraction;
            UpdateSplitLayout();
            ScheduleFractionSave(translationFraction: _translationFraction);
        };

        HorizontalPaneDivider.FractionDragged += OnHorizontalDividerDragged;
        HorizontalPaneDivider.ResetRequested += () =>
        {
            _horizontalTranslationFraction = PaneLayoutMath.DefaultHorizontalTranslationFraction;
            UpdateSplitLayout();
            ScheduleFractionSave(horizontalTranslationFraction: _horizontalTranslationFraction);
        };

        SourceInitialized += OnMainWindowSourceInitialized;
        Activated += (_, _) => UpdateSourceFocusBorder();
        Deactivated += (_, _) => UpdateSourceFocusBorder();
        PreviewMouseDown += (_, _) => UserInteracted?.Invoke();
        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closing += OnMainWindowClosing;

        ApplySettingsVisuals();
        SyncAllFromViewModel();
    }

    public event Action? UserInteracted;
    public event Action? CloseRequested;
    public event Action? OpenSettingsRequested;
    public event Action<double, double>? WindowResized;

    public double CurrentDpiScale => _currentDpiScale;

    public void MarkExiting()
    {
        _isExiting = true;
    }

    public void ApplyThemeSurface(bool isDark)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        DwmBackdropHelper.ApplyToMainWindow(hwnd, isDark);

        if (DwmBackdropHelper.IsWin11BackdropSupported)
        {
            Background = Brushes.Transparent;
            WindowSurfaceBorder.SetResourceReference(Border.BackgroundProperty, "Win11PanelTintBrush");
            WindowSurfaceBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            WindowSurfaceBorder.SetResourceReference(Border.BackgroundProperty, "Win10PanelBackgroundBrush");
            WindowSurfaceBorder.SetResourceReference(Border.BorderBrushProperty, "Win10WindowBorderBrush");
            WindowSurfaceBorder.BorderThickness = new Thickness(1);
        }
    }

    public void ApplySettingsVisuals()
    {
        var settings = _settingsProvider();
        FooterHintsBar.Visibility = settings.ShowKeyboardHints ? Visibility.Visible : Visibility.Collapsed;

        var (inputSize, outputSize) = AppSettingsModel.GetFontSizes(settings.GetTextSizeMode());
        SourceTextBox.FontSize = inputSize;
        SourcePlaceholder.FontSize = inputSize;
        ResultTextBox.FontSize = outputSize;
        EmptyStateView.FontSize = Math.Max(11, outputSize - 1);
        SelectionNoticeText.FontSize = Math.Max(11, outputSize - 2.5);

        UpdateSplitLayout();
    }

    public void FocusSourceInput()
    {
        Dispatcher.BeginInvoke(() =>
        {
            SourceTextBox.Focus();
            Keyboard.Focus(SourceTextBox);
            SourceTextBox.CaretIndex = SourceTextBox.Text.Length;
            UpdateSourceFocusBorder();
        });
    }

    private void OnMainWindowSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var dpi = PInvoke.GetDpiForWindow(new HWND(hwnd));
        if (dpi > 0)
        {
            _currentDpiScale = dpi / 96.0;
        }

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_isExiting)
        {
            e.Cancel = true;
            CloseRequested?.Invoke();
        }
        else
        {
            _hwndSource?.RemoveHook(WndProc);
            _fractionSaveCts?.Cancel();
            _fractionSaveCts?.Dispose();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmGetMinMaxInfo:
                HandleMinMaxInfo(lParam);
                handled = true;
                return IntPtr.Zero;

            case WmNcHitTest:
                var hit = HandleNcHitTest(hwnd, lParam);
                if (hit != 0)
                {
                    handled = true;
                    return new IntPtr(hit);
                }
                return IntPtr.Zero;

            case WmDpiChanged:
                HandleDpiChanged(hwnd, wParam, lParam);
                handled = true;
                return IntPtr.Zero;

            case WmExitSizeMove:
                HandleExitSizeMove();
                return IntPtr.Zero;

            default:
                return IntPtr.Zero;
        }
    }

    private void HandleMinMaxInfo(IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var scale = _currentDpiScale > 0 ? _currentDpiScale : 1.0;

        mmi.ptMinTrackSize.x = (int)Math.Round(WindowPlacementMath.MinWidthDip * scale);
        mmi.ptMinTrackSize.y = (int)Math.Round(WindowPlacementMath.MinHeightDip * scale);
        mmi.ptMaxTrackSize.x = (int)Math.Round(WindowPlacementMath.MaxWidthDip * scale);
        mmi.ptMaxTrackSize.y = (int)Math.Round(WindowPlacementMath.MaxHeightDip * scale);

        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
    }

    private int HandleNcHitTest(IntPtr hwnd, IntPtr lParam)
    {
        if (!PInvoke.GetWindowRect(new HWND(hwnd), out var rect))
        {
            return 0;
        }

        var raw = lParam.ToInt64();
        int screenX = unchecked((short)(raw & 0xFFFF));
        int screenY = unchecked((short)((raw >> 16) & 0xFFFF));

        var scale = _currentDpiScale > 0 ? _currentDpiScale : 1.0;
        var cornerSize = Math.Max(8, (int)Math.Round(16.0 * scale));

        var onLeft = screenX >= rect.left && screenX < rect.left + cornerSize;
        var onRight = screenX <= rect.right && screenX > rect.right - cornerSize;
        var onTop = screenY >= rect.top && screenY < rect.top + cornerSize;
        var onBottom = screenY <= rect.bottom && screenY > rect.bottom - cornerSize;

        if (onTop && onLeft) return HtTopLeft;
        if (onTop && onRight) return HtTopRight;
        if (onBottom && onLeft) return HtBottomLeft;
        if (onBottom && onRight) return HtBottomRight;

        return 0;
    }

    private unsafe void HandleDpiChanged(IntPtr hwnd, IntPtr wParam, IntPtr lParam)
    {
        var newDpi = (int)(wParam.ToInt64() & 0xFFFF);
        if (newDpi > 0)
        {
            _currentDpiScale = newDpi / 96.0;
        }

        var rect = (RECT*)lParam;
        if (rect is not null)
        {
            PInvoke.SetWindowPos(
                new HWND(hwnd),
                HWND.Null,
                rect->left,
                rect->top,
                rect->right - rect->left,
                rect->bottom - rect->top,
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        }

        UpdateSplitLayout();
    }

    private void HandleExitSizeMove()
    {
        if (!IsLoaded || !IsVisible)
        {
            return;
        }

        var w = ActualWidth;
        var h = ActualHeight;
        if (w >= WindowPlacementMath.MinWidthDip && w <= WindowPlacementMath.MaxWidthDip &&
            h >= WindowPlacementMath.MinHeightDip && h <= WindowPlacementMath.MaxHeightDip)
        {
            WindowResized?.Invoke(w, h);
        }
    }

    // --- HeaderBar Interactions ---

    private void OnHeaderBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject dep && FindAncestorButton(dep) is not null)
        {
            return;
        }

        UserInteracted?.Invoke();
        try
        {
            DragMove();
        }
        catch
        {
        }
    }

    private void OnDirectionButtonClick(object sender, RoutedEventArgs e)
    {
        UserInteracted?.Invoke();
        var menu = BuildDirectionContextMenu();
        menu.PlacementTarget = DirectionButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private ContextMenu BuildDirectionContextMenu()
    {
        var menu = new ContextMenu();
        var settings = _settingsProvider();
        var defaultTarget = settings.EffectiveDefaultTargetLanguageCode;
        var presets = settings.TranslationPresets;

        var defaultTitle = defaultTarget is not null
            ? $"自动检测 → {SupportedLanguages.GetDisplayName(defaultTarget)}"
            : "自动检测（中英互译）";

        menu.Items.Add(CreateDirectionMenuItem(
            defaultTitle,
            isChecked: _viewModel.SourceLanguageOverride is null && _viewModel.TargetLanguageOverride is null,
            onClick: () =>
            {
                _viewModel.SourceLanguageOverride = null;
                _viewModel.TargetLanguageOverride = null;
            }));

        if (defaultTarget is not null)
        {
            menu.Items.Add(CreateDirectionMenuItem(
                $"默认：{SupportedLanguages.GetDisplayName(defaultTarget)}",
                isChecked: _viewModel.SourceLanguageOverride is null &&
                           string.Equals(_viewModel.TargetLanguageOverride, defaultTarget, StringComparison.OrdinalIgnoreCase),
                onClick: () =>
                {
                    _viewModel.SourceLanguageOverride = null;
                    _viewModel.TargetLanguageOverride = defaultTarget;
                }));
        }

        if (presets.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var preset in presets)
            {
                var captured = preset;
                menu.Items.Add(CreateDirectionMenuItem(
                    captured.DisplayName,
                    isChecked: string.Equals(_viewModel.SourceLanguageOverride, captured.SourceCode, StringComparison.OrdinalIgnoreCase) &&
                               string.Equals(_viewModel.TargetLanguageOverride, captured.TargetCode, StringComparison.OrdinalIgnoreCase),
                    onClick: () => _viewModel.ApplyPreset(captured)));
            }
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(CreateDirectionMenuItem(
            "中文 → English",
            isChecked: _viewModel.SourceLanguageOverride is null &&
                       string.Equals(_viewModel.TargetLanguageOverride, "en", StringComparison.OrdinalIgnoreCase),
            onClick: () =>
            {
                _viewModel.SourceLanguageOverride = null;
                _viewModel.TargetLanguageOverride = "en";
            }));

        menu.Items.Add(CreateDirectionMenuItem(
            "English → 中文",
            isChecked: _viewModel.SourceLanguageOverride is null &&
                       string.Equals(_viewModel.TargetLanguageOverride, "zh-CN", StringComparison.OrdinalIgnoreCase),
            onClick: () =>
            {
                _viewModel.SourceLanguageOverride = null;
                _viewModel.TargetLanguageOverride = "zh-CN";
            }));

        return menu;
    }

    private static MenuItem CreateDirectionMenuItem(string header, bool isChecked, Action onClick)
    {
        var item = new MenuItem
        {
            Header = header,
            IsChecked = isChecked,
        };
        item.Click += (_, _) => onClick();
        return item;
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs e)
    {
        UserInteracted?.Invoke();
        OpenSettingsRequested?.Invoke();
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    // --- Source / Translation Interactions ---

    private void OnClearInputClick(object sender, RoutedEventArgs e)
    {
        UserInteracted?.Invoke();
        _viewModel.ClearInputAndResult();
        FocusSourceInput();
    }

    private void OnCopyResultClick(object sender, RoutedEventArgs e)
    {
        UserInteracted?.Invoke();
        _viewModel.CopyResult();
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        UserInteracted?.Invoke();
        _viewModel.TranslateImmediately(_viewModel.InputText);
    }

    private void OnSourcePasting(object sender, DataObjectPastingEventArgs e)
    {
        UserInteracted?.Invoke();
        if (e.DataObject.GetDataPresent(DataFormats.UnicodeText) || e.DataObject.GetDataPresent(DataFormats.Text))
        {
            _pendingPasteInstantTranslate = true;
        }
    }

    private void OnSourceTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingInputFromViewModel)
        {
            return;
        }

        UserInteracted?.Invoke();
        var text = SourceTextBox.Text ?? string.Empty;
        SourcePlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearInputButton.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var isPaste = _pendingPasteInstantTranslate;
        _pendingPasteInstantTranslate = false;

        if (isPaste && _settingsProvider().PasteInstantTranslate && !string.IsNullOrWhiteSpace(text))
        {
            _viewModel.TranslateImmediately(text);
        }
        else
        {
            _viewModel.InputText = text;
        }
    }

    private void OnSourceFocusChanged(object sender, KeyboardFocusChangedEventArgs e) => UpdateSourceFocusBorder();

    private void UpdateSourceFocusBorder()
    {
        var focusedAndActive = SourceTextBox.IsKeyboardFocusWithin && IsActive;
        SourceBoxBorder.SetResourceReference(
            Border.BorderBrushProperty,
            focusedAndActive ? "FocusBorderBrush" : "PaneBorderBrush");
        SourceBoxBorder.BorderThickness = new Thickness(focusedAndActive ? 1.0 : 0.5);
    }

    // --- IME-Safe Keyboard Handling ---

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        UserInteracted?.Invoke();

        var modifiers = Keyboard.Modifiers;
        var actualKey = e.Key == Key.System ? e.SystemKey : e.Key;

        if (actualKey == Key.Escape)
        {
            if (IsImeComposing(e))
            {
                return;
            }

            e.Handled = true;
            CloseRequested?.Invoke();
            return;
        }

        if (modifiers == ModifierKeys.Control && actualKey == Key.W)
        {
            e.Handled = true;
            CloseRequested?.Invoke();
            return;
        }

        if (modifiers == ModifierKeys.Control && actualKey == Key.OemComma)
        {
            e.Handled = true;
            OpenSettingsRequested?.Invoke();
            return;
        }

        if (modifiers == ModifierKeys.Control && actualKey == Key.L)
        {
            e.Handled = true;
            _viewModel.CycleTargetOverride();
            return;
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && actualKey == Key.C)
        {
            e.Handled = _viewModel.CopyResult();
            return;
        }

        if (modifiers == ModifierKeys.Control && actualKey == Key.C)
        {
            if (Keyboard.FocusedElement is TextBox focusedBox && focusedBox.SelectionLength > 0)
            {
                return; // 保留选中文字复制优先级
            }

            if (!string.IsNullOrEmpty(_viewModel.ResultText))
            {
                e.Handled = _viewModel.CopyResult();
            }
            return;
        }

        if (actualKey == Key.Return)
        {
            if ((modifiers == ModifierKeys.Shift || modifiers == ModifierKeys.Alt) &&
                SourceTextBox.IsKeyboardFocusWithin)
            {
                InsertNewlineAtCaret();
                e.Handled = true;
                return;
            }

            if (modifiers == ModifierKeys.Control)
            {
                if (!string.IsNullOrWhiteSpace(_viewModel.InputText))
                {
                    _viewModel.TranslateImmediately(_viewModel.InputText);
                    e.Handled = true;
                }
                return;
            }

            if (modifiers == ModifierKeys.None)
            {
                if (IsImeComposing(e))
                {
                    return;
                }

                if (Keyboard.FocusedElement is Button focusedBtn && !ReferenceEquals(focusedBtn, RetryButton))
                {
                    return;
                }

                if (SourceTextBox.IsKeyboardFocusWithin || !string.IsNullOrWhiteSpace(_viewModel.InputText))
                {
                    if (!string.IsNullOrWhiteSpace(_viewModel.InputText))
                    {
                        _viewModel.TranslateImmediately(_viewModel.InputText);
                    }
                    e.Handled = true;
                }
            }
        }
    }

    private void InsertNewlineAtCaret()
    {
        var text = SourceTextBox.Text ?? string.Empty;
        var selStart = SourceTextBox.SelectionStart;
        var selLen = SourceTextBox.SelectionLength;

        var next = string.Concat(
            text.AsSpan(0, selStart),
            "\n",
            text.AsSpan(selStart + selLen));

        SourceTextBox.Text = next;
        SourceTextBox.CaretIndex = selStart + 1;
    }

    private bool IsImeComposing(KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed || e.ImeProcessedKey != Key.None)
        {
            return true;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var himc = PInvoke.ImmGetContext(new HWND(hwnd));
        if (himc.IsNull)
        {
            return false;
        }

        try
        {
            unsafe
            {
                var bytes = PInvoke.ImmGetCompositionString(himc, IME_COMPOSITION_STRING.GCS_COMPSTR, null, 0);
                return bytes > 0;
            }
        }
        finally
        {
            PInvoke.ImmReleaseContext(new HWND(hwnd), himc);
        }
    }

    // --- ViewModel Sync ---

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnViewModelPropertyChanged(sender, e));
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(MainViewModel.InputText):
                SyncInputTextFromViewModel();
                break;

            case nameof(MainViewModel.ResultText):
            case nameof(MainViewModel.IsLoading):
            case nameof(MainViewModel.ErrorMessage):
            case nameof(MainViewModel.SelectionNotice):
                SyncTranslationState();
                break;

            case nameof(MainViewModel.DirectionText):
                DirectionTextBlock.Text = _viewModel.DirectionText;
                break;

            case nameof(MainViewModel.IsCopied):
                SyncCopyButtonState();
                break;

            case nameof(MainViewModel.Dictionary):
                DictionaryWordCard.Entry = _viewModel.Dictionary;
                UpdateSplitLayout();
                break;
        }
    }

    private void SyncAllFromViewModel()
    {
        SyncInputTextFromViewModel();
        DirectionTextBlock.Text = _viewModel.DirectionText;
        SyncTranslationState();
        SyncCopyButtonState();
        DictionaryWordCard.Entry = _viewModel.Dictionary;
        UpdateSplitLayout();
    }

    private void SyncInputTextFromViewModel()
    {
        var vmText = _viewModel.InputText ?? string.Empty;
        if (!string.Equals(SourceTextBox.Text, vmText, StringComparison.Ordinal))
        {
            _syncingInputFromViewModel = true;
            try
            {
                SourceTextBox.Text = vmText;
                SourceTextBox.CaretIndex = vmText.Length;
            }
            finally
            {
                _syncingInputFromViewModel = false;
            }
        }

        SourcePlaceholder.Visibility = vmText.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearInputButton.Visibility = vmText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncTranslationState()
    {
        var hasResult = !string.IsNullOrEmpty(_viewModel.ResultText);
        var isLoading = _viewModel.IsLoading;
        var error = _viewModel.ErrorMessage;
        var notice = _viewModel.SelectionNotice;

        UpdatingIndicator.Visibility = isLoading && hasResult ? Visibility.Visible : Visibility.Collapsed;
        CopyResultButton.Visibility = hasResult ? Visibility.Visible : Visibility.Collapsed;

        LoadingStateView.Visibility = isLoading && !hasResult ? Visibility.Visible : Visibility.Collapsed;
        ErrorStateView.Visibility = !isLoading && !string.IsNullOrEmpty(error) ? Visibility.Visible : Visibility.Collapsed;
        var showEmpty = !isLoading && string.IsNullOrEmpty(error) && !hasResult;
        EmptyStateContainer.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrEmpty(notice))
        {
            SelectionNoticeText.Text = notice;
            SelectionNoticeText.Visibility = Visibility.Visible;
            EmptyStateView.Visibility = Visibility.Collapsed;
        }
        else
        {
            SelectionNoticeText.Text = string.Empty;
            SelectionNoticeText.Visibility = Visibility.Collapsed;
            EmptyStateView.Visibility = Visibility.Visible;
        }
        ResultTextBox.Visibility = hasResult ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrEmpty(error))
        {
            ErrorMessageText.Text = error;
        }

        if (!string.Equals(ResultTextBox.Text, _viewModel.ResultText, StringComparison.Ordinal))
        {
            ResultTextBox.Text = _viewModel.ResultText;
        }

        ResultTextBox.Opacity = isLoading ? 0.45 : 1.0;
    }

    private void SyncCopyButtonState()
    {
        if (_viewModel.IsCopied)
        {
            CopyIconText.Text = "\uE73E";
            CopyLabelText.Text = "已复制";
            CopyIconText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
            CopyLabelText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        }
        else
        {
            CopyIconText.Text = "\uE8C8";
            CopyLabelText.Text = "复制";
            CopyIconText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            CopyLabelText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        }
    }

    // --- Split Layout Math (Vertical & Horizontal) ---

    private void OnSplitHostSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSplitLayout();

    private void OnPrimaryVerticalDividerDragged(double startFraction, double deltaY)
    {
        var hasDict = HasVisibleDictionary();
        var dividerCount = hasDict ? 2 : 1;
        var usableHeight = Math.Max(SplitHost.ActualHeight - PaneLayoutMath.DividerSize * dividerCount, 0);

        _sourceFraction = PaneLayoutMath.UpdatedSourceFraction(startFraction, deltaY, usableHeight, hasDict);
        UpdateSplitLayout();
        ScheduleFractionSave(sourceFraction: _sourceFraction);
    }

    private void OnSecondaryVerticalDividerDragged(double startFraction, double deltaY)
    {
        var hasDict = HasVisibleDictionary();
        if (!hasDict) return;

        var usableHeight = Math.Max(SplitHost.ActualHeight - PaneLayoutMath.DividerSize * 2, 0);
        var currentHeights = PaneLayoutMath.ResolveHeights(usableHeight, hasDictionary: true, _sourceFraction, _translationFraction);

        _translationFraction = PaneLayoutMath.UpdatedTranslationFraction(
            startFraction,
            deltaY,
            usableHeight,
            currentHeights.Source);
        UpdateSplitLayout();
        ScheduleFractionSave(translationFraction: _translationFraction);
    }

    private void OnHorizontalDividerDragged(double startFraction, double deltaX)
    {
        var usableWidth = Math.Max(SplitHost.ActualWidth - PaneLayoutMath.DividerSize, 0);
        _horizontalTranslationFraction = PaneLayoutMath.UpdatedHorizontalTranslationFraction(startFraction, deltaX, usableWidth);
        UpdateSplitLayout();
        ScheduleFractionSave(horizontalTranslationFraction: _horizontalTranslationFraction);
    }

    private bool HasVisibleDictionary()
    {
        var settings = _settingsProvider();
        return settings.ShowDictionaryCard && _viewModel.Dictionary is { IsEmpty: false };
    }

    private void UpdateSplitLayout()
    {
        var width = SplitHost.ActualWidth;
        var height = SplitHost.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var settings = _settingsProvider();
        var isHorizontal = settings.GetPanelLayoutMode() == PanelLayoutMode.Horizontal;
        var hasDict = HasVisibleDictionary();

        SplitHost.RowDefinitions.Clear();
        SplitHost.ColumnDefinitions.Clear();

        ResetPaneAlignment(SourcePane);
        ResetPaneAlignment(TranslationPane);
        ResetPaneAlignment(DictionaryPane);

        if (!isHorizontal)
        {
            HorizontalPaneDivider.Visibility = Visibility.Collapsed;
            StaticHorizontalDictDivider.Visibility = Visibility.Collapsed;

            var dividerCount = hasDict ? 2 : 1;
            var usableHeight = Math.Max(height - PaneLayoutMath.DividerSize * dividerCount, 0);
            var heights = PaneLayoutMath.ResolveHeights(usableHeight, hasDict, _sourceFraction, _translationFraction);

            SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(heights.Source) });
            SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PaneLayoutMath.DividerSize) });
            SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(heights.Translation) });

            Grid.SetRow(SourcePane, 0);
            Grid.SetColumn(SourcePane, 0);
            Grid.SetColumnSpan(SourcePane, 1);

            PrimaryVerticalDivider.CurrentFraction = _sourceFraction;
            PrimaryVerticalDivider.Visibility = Visibility.Visible;
            Grid.SetRow(PrimaryVerticalDivider, 1);
            Grid.SetColumn(PrimaryVerticalDivider, 0);
            Grid.SetColumnSpan(PrimaryVerticalDivider, 1);

            Grid.SetRow(TranslationPane, 2);
            Grid.SetColumn(TranslationPane, 0);
            Grid.SetColumnSpan(TranslationPane, 1);

            if (hasDict)
            {
                SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PaneLayoutMath.DividerSize) });
                SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(heights.Dictionary) });

                SecondaryVerticalDivider.CurrentFraction = _translationFraction;
                SecondaryVerticalDivider.Visibility = Visibility.Visible;
                Grid.SetRow(SecondaryVerticalDivider, 3);
                Grid.SetColumn(SecondaryVerticalDivider, 0);
                Grid.SetColumnSpan(SecondaryVerticalDivider, 1);

                DictionaryPane.Visibility = Visibility.Visible;
                Grid.SetRow(DictionaryPane, 4);
                Grid.SetColumn(DictionaryPane, 0);
                Grid.SetColumnSpan(DictionaryPane, 1);
            }
            else
            {
                SecondaryVerticalDivider.Visibility = Visibility.Collapsed;
                DictionaryPane.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            PrimaryVerticalDivider.Visibility = Visibility.Collapsed;
            SecondaryVerticalDivider.Visibility = Visibility.Collapsed;

            var dictHeight = hasDict ? PaneLayoutMath.ResolveHorizontalDictionaryHeight(height) : 0;
            var topHeight = Math.Max(height - (hasDict ? dictHeight + PaneLayoutMath.DividerSize : 0), 0);
            var usableWidth = Math.Max(width - PaneLayoutMath.DividerSize, 0);
            var widths = PaneLayoutMath.ResolveWidths(usableWidth, _horizontalTranslationFraction);

            SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(topHeight) });
            if (hasDict)
            {
                SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PaneLayoutMath.DividerSize) });
                SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(dictHeight) });
            }

            SplitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths.Translation) });
            SplitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PaneLayoutMath.DividerSize) });
            SplitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths.Source) });

            Grid.SetRow(TranslationPane, 0);
            Grid.SetColumn(TranslationPane, 0);
            Grid.SetColumnSpan(TranslationPane, 1);

            HorizontalPaneDivider.CurrentFraction = _horizontalTranslationFraction;
            HorizontalPaneDivider.Visibility = Visibility.Visible;
            Grid.SetRow(HorizontalPaneDivider, 0);
            Grid.SetColumn(HorizontalPaneDivider, 1);

            Grid.SetRow(SourcePane, 0);
            Grid.SetColumn(SourcePane, 2);
            Grid.SetColumnSpan(SourcePane, 1);

            if (hasDict)
            {
                StaticHorizontalDictDivider.Visibility = Visibility.Visible;
                Grid.SetRow(StaticHorizontalDictDivider, 1);
                Grid.SetColumn(StaticHorizontalDictDivider, 0);
                Grid.SetColumnSpan(StaticHorizontalDictDivider, 3);

                DictionaryPane.Visibility = Visibility.Visible;
                Grid.SetRow(DictionaryPane, 2);
                Grid.SetColumn(DictionaryPane, 0);
                Grid.SetColumnSpan(DictionaryPane, 3);
            }
            else
            {
                StaticHorizontalDictDivider.Visibility = Visibility.Collapsed;
                DictionaryPane.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static void ResetPaneAlignment(FrameworkElement element)
    {
        element.HorizontalAlignment = HorizontalAlignment.Stretch;
        element.VerticalAlignment = VerticalAlignment.Stretch;
        element.Width = double.NaN;
        element.Height = double.NaN;
    }

    private void ScheduleFractionSave(
        double? sourceFraction = null,
        double? translationFraction = null,
        double? horizontalTranslationFraction = null)
    {
        _fractionSaveCts?.Cancel();
        _fractionSaveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _fractionSaveCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    _saveGeometryAsync(null, null, sourceFraction, translationFraction, horizontalTranslationFraction);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
    }

    private static Button? FindAncestorButton(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is Button btn)
            {
                return btn;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }
}
