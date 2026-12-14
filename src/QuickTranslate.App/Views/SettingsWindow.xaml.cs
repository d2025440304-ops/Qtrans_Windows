using System.ComponentModel;
using System.Diagnostics;
using System.Media;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using QuickTranslate.App.Core.ViewModels;
using QuickTranslate.App.Platform;
using QuickTranslate.App.Resources;
using QuickTranslate.Core.Models;

namespace QuickTranslate.App.Views;

/// <summary>
/// 6 页设置窗口（通用 / 翻译 / 外观 / 快捷键 / 隐私 / 关于）。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private readonly ThemeManager _themeManager;
    private readonly string _settingsFilePath;
    private readonly bool _isPortableMode;
    private readonly Action _onVisualSettingsChanged;

    private bool _isInitializingUi;

    public SettingsWindow(
        SettingsViewModel viewModel,
        ThemeManager themeManager,
        string settingsFilePath,
        bool isPortableMode,
        Action onVisualSettingsChanged)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _themeManager = themeManager ?? throw new ArgumentNullException(nameof(themeManager));
        _settingsFilePath = settingsFilePath;
        _isPortableMode = isPortableMode;
        _onVisualSettingsChanged = onVisualSettingsChanged ?? (() => { });

        InitializeComponent();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _themeManager.ThemeChanged += OnThemeChanged;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            DwmBackdropHelper.ApplyToSettingsWindow(hwnd, _themeManager.IsDarkActive);
        };

        PreviewKeyDown += OnSettingsPreviewKeyDown;
        Deactivated += (_, _) =>
        {
            if (_viewModel.IsRecordingHotkey)
            {
                _viewModel.CancelHotkeyRecording();
                SyncHotkeyTab();
            }
        };
        Closed += (_, _) =>
        {
            if (_viewModel.IsRecordingHotkey)
            {
                _viewModel.CancelHotkeyRecording();
            }
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _themeManager.ThemeChanged -= OnThemeChanged;
        };

        PopulateStaticLists();
        SyncAllTabsFromViewModel();
    }

    private void PopulateStaticLists()
    {
        _isInitializingUi = true;
        try
        {
            DefaultTargetCombo.Items.Clear();
            DefaultTargetCombo.Items.Add(new ComboBoxItem { Content = "自动（中英互译）", Tag = string.Empty });
            foreach (var lang in SupportedLanguages.All)
            {
                DefaultTargetCombo.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Code });
            }

            DraftSourceCombo.Items.Clear();
            DraftSourceCombo.Items.Add(new ComboBoxItem { Content = "自动检测", Tag = string.Empty });
            foreach (var lang in SupportedLanguages.All)
            {
                DraftSourceCombo.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Code });
            }
            _viewModel.DraftSourceCode = string.Empty;
            DraftSourceCombo.SelectedIndex = 0;

            DraftTargetCombo.Items.Clear();
            foreach (var lang in SupportedLanguages.All)
            {
                DraftTargetCombo.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Code });
            }
            _viewModel.DraftTargetCode = "zh-CN";
            SelectComboBoxByTag(DraftTargetCombo, _viewModel.DraftTargetCode);

            BuiltInDenyListText.Text = string.Join(" · ", _viewModel.BuiltInDenyList);

            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
            VersionText.Text = version;
            var modeLabel = _isPortableMode ? "（便携模式）" : string.Empty;
            ConfigPathText.Text = $"{_settingsFilePath} {modeLabel}".Trim();
            ConfigPathText.ToolTip = _settingsFilePath;
        }
        finally
        {
            _isInitializingUi = false;
        }
    }

    private void SyncAllTabsFromViewModel()
    {
        _isInitializingUi = true;
        try
        {
            SyncGeneralTab();
            SyncTranslationTab();
            SyncAppearanceTab();
            SyncHotkeyTab();
            SyncPrivacyTab();
        }
        finally
        {
            _isInitializingUi = false;
        }
    }

    private void SyncGeneralTab()
    {
        AutoReadCheckBox.IsChecked = _viewModel.AutoReadSelection;
        ClipboardFallbackCheckBox.IsChecked = _viewModel.EnableClipboardFallback;
        PasteInstantCheckBox.IsChecked = _viewModel.PasteInstantTranslate;
        ShowHintsCheckBox.IsChecked = _viewModel.ShowKeyboardHints;
        SuppressFullscreenCheckBox.IsChecked = _viewModel.SuppressInFullscreen;
        LaunchAtLoginCheckBox.IsChecked = _viewModel.LaunchAtLogin;
        _viewModel.RefreshCacheCount();
        CacheCountText.Text = $"{_viewModel.CacheEntryCount} 条";
    }

    private void SyncTranslationTab()
    {
        SelectComboBoxByTag(DefaultTargetCombo, _viewModel.DefaultTargetLanguageCode);
        RenderPresetsList();
        AddPresetButton.IsEnabled = _viewModel.CanAddPreset;

        LayoutVerticalRadio.IsChecked = _viewModel.PanelLayout != "horizontal";
        LayoutHorizontalRadio.IsChecked = _viewModel.PanelLayout == "horizontal";

        DebounceFastRadio.IsChecked = _viewModel.TranslationDebounce == "fast";
        DebounceBalancedRadio.IsChecked = _viewModel.TranslationDebounce == "balanced";
        DebounceRelaxedRadio.IsChecked = _viewModel.TranslationDebounce == "relaxed";

        ShowDictCheckBox.IsChecked = _viewModel.ShowDictionaryCard;
        AllowOnlineTtsCheckBox.IsChecked = _viewModel.AllowOnlineTtsFallback;

        LdfyDeepLRadio.IsChecked = _viewModel.LdfyEngineType == "1";
        LdfyGoogleRadio.IsChecked = _viewModel.LdfyEngineType == "2";
        LdfyBaiduRadio.IsChecked = _viewModel.LdfyEngineType == "3";
        LdfyYoudaoRadio.IsChecked = _viewModel.LdfyEngineType == "4";
    }

    private void SyncAppearanceTab()
    {
        var appearance = _viewModel.AppAppearance;
        UpdateAppearanceCardSelection(AppearanceSystemCard, AppearanceSystemLabel, appearance == "system");
        UpdateAppearanceCardSelection(AppearanceLightCard, AppearanceLightLabel, appearance == "light");
        UpdateAppearanceCardSelection(AppearanceDarkCard, AppearanceDarkLabel, appearance == "dark");

        var textSize = _viewModel.TranslationTextSize;
        TextCompactRadio.IsChecked = textSize == "compact";
        TextStandardRadio.IsChecked = textSize == "standard";
        TextLargeRadio.IsChecked = textSize == "large";

        PreviewSourceText.FontSize = _viewModel.PreviewInputFontSize;
        PreviewTargetText.FontSize = _viewModel.PreviewOutputFontSize;
    }

    private void UpdateAppearanceCardSelection(Border card, TextBlock label, bool selected)
    {
        card.SetResourceReference(
            Border.BorderBrushProperty,
            selected ? "AccentBrush" : "ControlBorderBrush");
        card.BorderThickness = new Thickness(selected ? 2.0 : 0.75);
        label.SetResourceReference(
            TextBlock.ForegroundProperty,
            selected ? "PrimaryTextBrush" : "SecondaryTextBrush");
        label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void SyncHotkeyTab()
    {
        CurrentHotkeyBadgeText.Text = _viewModel.CurrentHotkey.DisplayText;
        RecordHotkeyButton.Content = _viewModel.IsRecordingHotkey ? "按下组合键…" : "录制新快捷键";
        RecordingHintText.Visibility = _viewModel.IsRecordingHotkey ? Visibility.Visible : Visibility.Collapsed;

        if (string.IsNullOrEmpty(_viewModel.HotkeyError))
        {
            HotkeyStatusText.Text = "生效中";
            HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
            HotkeyErrorText.Visibility = Visibility.Collapsed;
        }
        else
        {
            HotkeyStatusText.Text = "冲突，正在重试";
            HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            HotkeyErrorText.Text = _viewModel.HotkeyError;
            HotkeyErrorText.Visibility = Visibility.Visible;
        }
    }

    private void SyncPrivacyTab()
    {
        if (!string.IsNullOrEmpty(_viewModel.ApiKeyStatus))
        {
            ApiKeyStatusText.Text = _viewModel.ApiKeyStatus;
        }
        else
        {
            ApiKeyStatusText.Text = _viewModel.HasSavedApiKey
                ? "当前状态：已保存 API Key（不在此回显）"
                : "当前状态：未设置 API Key（使用免费 Google / MyMemory 端点）";
        }

        RenderUserDenyList();
    }

    private void RenderPresetsList()
    {
        PresetsListPanel.Children.Clear();
        foreach (var preset in _viewModel.TranslationPresets)
        {
            var capturedId = preset.Id;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = SettingsViewModel.GetPresetDisplayName(preset),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            Grid.SetColumn(label, 0);

            var deleteBtn = new Button
            {
                Content = "删除",
                Style = (Style)FindResource("SettingsButtonStyle"),
                Padding = new Thickness(8, 2, 8, 2),
                FontSize = 11.5,
            };
            deleteBtn.Click += (_, _) => _viewModel.RemovePreset(capturedId);
            Grid.SetColumn(deleteBtn, 1);

            row.Children.Add(label);
            row.Children.Add(deleteBtn);
            PresetsListPanel.Children.Add(row);
        }
    }

    private void RenderUserDenyList()
    {
        UserDenyListPanel.Children.Clear();
        foreach (var entry in _viewModel.UserDenyList)
        {
            var captured = entry;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = captured,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            Grid.SetColumn(label, 0);

            var removeBtn = new Button
            {
                Content = "移除",
                Style = (Style)FindResource("SettingsButtonStyle"),
                Padding = new Thickness(8, 2, 8, 2),
                FontSize = 11.5,
            };
            removeBtn.Click += (_, _) => _viewModel.RemoveUserDenyProcess(captured);
            Grid.SetColumn(removeBtn, 1);

            row.Children.Add(label);
            row.Children.Add(removeBtn);
            UserDenyListPanel.Children.Add(row);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnViewModelPropertyChanged(sender, e));
            return;
        }

        if (_isInitializingUi) return;

        switch (e.PropertyName)
        {
            case nameof(SettingsViewModel.CacheEntryCount):
                CacheCountText.Text = $"{_viewModel.CacheEntryCount} 条";
                break;

            case nameof(SettingsViewModel.TranslationPresets):
            case nameof(SettingsViewModel.CanAddPreset):
                RenderPresetsList();
                AddPresetButton.IsEnabled = _viewModel.CanAddPreset;
                break;

            case nameof(SettingsViewModel.CurrentHotkey):
            case nameof(SettingsViewModel.HotkeyError):
            case nameof(SettingsViewModel.IsRecordingHotkey):
                SyncHotkeyTab();
                break;

            case nameof(SettingsViewModel.ApiKeyStatus):
            case nameof(SettingsViewModel.HasSavedApiKey):
            case nameof(SettingsViewModel.UserDenyList):
                SyncPrivacyTab();
                break;

            case nameof(SettingsViewModel.AppAppearance):
            case nameof(SettingsViewModel.TranslationTextSize):
            case nameof(SettingsViewModel.PreviewInputFontSize):
            case nameof(SettingsViewModel.PreviewOutputFontSize):
                SyncAppearanceTab();
                break;
        }
    }

    private void OnThemeChanged(bool isDark)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        DwmBackdropHelper.ApplyToSettingsWindow(hwnd, isDark);
    }

    // --- Event Handlers ---

    private void OnGeneralCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;

        _viewModel.AutoReadSelection = AutoReadCheckBox.IsChecked == true;
        _viewModel.EnableClipboardFallback = ClipboardFallbackCheckBox.IsChecked == true;
        _viewModel.PasteInstantTranslate = PasteInstantCheckBox.IsChecked == true;
        _viewModel.ShowKeyboardHints = ShowHintsCheckBox.IsChecked == true;
        _viewModel.SuppressInFullscreen = SuppressFullscreenCheckBox.IsChecked == true;
        _onVisualSettingsChanged();
    }

    private void OnLaunchAtLoginClick(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _viewModel.LaunchAtLogin = LaunchAtLoginCheckBox.IsChecked == true;
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e) => _viewModel.ClearCache();
    private void OnRefreshCacheClick(object sender, RoutedEventArgs e) => _viewModel.RefreshCacheCount();

    private void OnDefaultTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (DefaultTargetCombo.SelectedItem is ComboBoxItem item)
        {
            _viewModel.DefaultTargetLanguageCode = item.Tag as string ?? string.Empty;
        }
    }

    private void OnDraftPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (DraftSourceCombo.SelectedItem is ComboBoxItem srcItem)
        {
            _viewModel.DraftSourceCode = srcItem.Tag as string ?? string.Empty;
        }
        if (DraftTargetCombo.SelectedItem is ComboBoxItem tgtItem)
        {
            _viewModel.DraftTargetCode = tgtItem.Tag as string ?? "zh-CN";
        }
        AddPresetButton.IsEnabled = _viewModel.CanAddPreset;
    }

    private void OnAddPresetClick(object sender, RoutedEventArgs e) => _viewModel.AddPreset();

    private void OnPanelLayoutClick(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _viewModel.PanelLayout = LayoutHorizontalRadio.IsChecked == true ? "horizontal" : "vertical";
        _onVisualSettingsChanged();
    }

    private void OnDebounceClick(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (DebounceFastRadio.IsChecked == true) _viewModel.TranslationDebounce = "fast";
        else if (DebounceRelaxedRadio.IsChecked == true) _viewModel.TranslationDebounce = "relaxed";
        else _viewModel.TranslationDebounce = "balanced";
    }

    private void OnTranslationCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _viewModel.ShowDictionaryCard = ShowDictCheckBox.IsChecked == true;
        _viewModel.AllowOnlineTtsFallback = AllowOnlineTtsCheckBox.IsChecked == true;
        _onVisualSettingsChanged();
    }

    private void OnLdfyEngineClick(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (LdfyGoogleRadio.IsChecked == true) _viewModel.LdfyEngineType = "2";
        else if (LdfyBaiduRadio.IsChecked == true) _viewModel.LdfyEngineType = "3";
        else if (LdfyYoudaoRadio.IsChecked == true) _viewModel.LdfyEngineType = "4";
        else _viewModel.LdfyEngineType = "1";
    }

    private void OnAppearanceSystemClick(object sender, RoutedEventArgs e) => _viewModel.AppAppearance = "system";
    private void OnAppearanceLightClick(object sender, RoutedEventArgs e) => _viewModel.AppAppearance = "light";
    private void OnAppearanceDarkClick(object sender, RoutedEventArgs e) => _viewModel.AppAppearance = "dark";

    private void OnTextSizeClick(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (TextCompactRadio.IsChecked == true) _viewModel.TranslationTextSize = "compact";
        else if (TextLargeRadio.IsChecked == true) _viewModel.TranslationTextSize = "large";
        else _viewModel.TranslationTextSize = "standard";
        _onVisualSettingsChanged();
    }

    private void OnRecordHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRecordingHotkey)
        {
            _viewModel.CancelHotkeyRecording();
        }
        else
        {
            _viewModel.BeginHotkeyRecording();
        }
        SyncHotkeyTab();
    }

    private void OnResetHotkeyClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ResetDefaultHotkey();
        SyncHotkeyTab();
    }

    private void OnSettingsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.IsRecordingHotkey)
        {
            return;
        }

        var actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
        if (actualKey == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            _viewModel.CancelHotkeyRecording();
            SyncHotkeyTab();
            e.Handled = true;
            return;
        }

        var vk = (uint)KeyInterop.VirtualKeyFromKey(actualKey);
        if (vk == 0 || HotkeyConfig.IsModifierOnlyKey(vk))
        {
            e.Handled = true;
            return;
        }

        uint mods = 0;
        var kMods = Keyboard.Modifiers;
        if ((kMods & ModifierKeys.Control) != 0) mods |= HotkeyConfig.ModControl;
        if ((kMods & ModifierKeys.Alt) != 0) mods |= HotkeyConfig.ModAlt;
        if ((kMods & ModifierKeys.Shift) != 0) mods |= HotkeyConfig.ModShift;
        if ((kMods & ModifierKeys.Windows) != 0) mods |= HotkeyConfig.ModWin;

        var candidate = new HotkeyConfig(vk, mods);
        if (!candidate.IsValid)
        {
            SystemSounds.Beep.Play();
            e.Handled = true;
            return;
        }

        _viewModel.CommitRecordedHotkey(candidate);
        SyncHotkeyTab();
        e.Handled = true;
    }

    private void OnApiKeyPasswordChanged(object sender, RoutedEventArgs e)
    {
        var pwd = ApiKeyPasswordBox.Password;
        _viewModel.ApiKeyInput = pwd;
        SaveApiKeyButton.IsEnabled = !string.IsNullOrWhiteSpace(pwd);
    }

    private void OnSaveApiKeyClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SaveApiKey())
        {
            ApiKeyPasswordBox.Password = string.Empty;
            SaveApiKeyButton.IsEnabled = false;
        }
    }

    private void OnClearApiKeyClick(object sender, RoutedEventArgs e)
    {
        ApiKeyPasswordBox.Password = string.Empty;
        SaveApiKeyButton.IsEnabled = false;
        _viewModel.ClearApiKey();
    }

    private void OnAddDenyProcessClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.AddUserDenyProcess(NewDenyProcessBox.Text))
        {
            NewDenyProcessBox.Text = string.Empty;
        }
    }

    private void OnOpenHomepageClick(object sender, RoutedEventArgs e) =>
        OpenExternalUrl("https://github.com/d2025440304-ops/Qtrans_Windows");

    private void OnOpenReadmeClick(object sender, RoutedEventArgs e) =>
        OpenExternalUrl("https://github.com/d2025440304-ops/Qtrans_Windows#readme");

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            this,
            "该操作会覆盖当前个性化配置，但不会删除 API Key、关闭登录启动或重置窗口尺寸比例。",
            "恢复默认设置？",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (result == MessageBoxResult.Yes)
        {
            _viewModel.ResetToDefaults();
            SyncAllTabsFromViewModel();
            _onVisualSettingsChanged();
        }
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private static void SelectComboBoxByTag(ComboBox comboBox, string tag)
    {
        foreach (var itemObj in comboBox.Items)
        {
            if (itemObj is ComboBoxItem item &&
                string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }

        if (comboBox.Items.Count > 0)
        {
            comboBox.SelectedIndex = 0;
        }
    }
}
