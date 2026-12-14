using System.Windows;
using Microsoft.Win32;
using QuickTranslate.App.Core.Models;

namespace QuickTranslate.App.Resources;

/// <summary>
/// 主题与文字尺寸管理器（system 跟随 AppsUseLightTheme + SystemEvents.UserPreferenceChanged）。
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private readonly Application _app;
    private AppAppearanceMode _mode = AppAppearanceMode.System;
    private ResourceDictionary? _activeThemeDictionary;
    private bool _disposed;

    public ThemeManager(Application app)
    {
        _app = app ?? throw new ArgumentNullException(nameof(app));
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public bool IsDarkActive { get; private set; }

    public event Action<bool>? ThemeChanged;

    public void ApplyAppearance(AppAppearanceMode mode)
    {
        _mode = mode;
        var isDark = mode switch
        {
            AppAppearanceMode.Dark => true,
            AppAppearanceMode.Light => false,
            _ => IsSystemAppsDarkMode(),
        };

        ApplyThemeResources(isDark);
    }

    public static bool IsSystemAppsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey, writable: false);
            if (key?.GetValue(AppsUseLightThemeValue) is int value)
            {
                return value == 0;
            }
        }
        catch
        {
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || _mode != AppAppearanceMode.System)
        {
            return;
        }

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            _app.Dispatcher.BeginInvoke(() =>
            {
                if (!_disposed && _mode == AppAppearanceMode.System)
                {
                    ApplyAppearance(AppAppearanceMode.System);
                }
            });
        }
    }

    private void ApplyThemeResources(bool isDark)
    {
        var uri = new Uri(
            isDark
                ? "pack://application:,,,/Resources/ThemeDark.xaml"
                : "pack://application:,,,/Resources/ThemeLight.xaml",
            UriKind.Absolute);

        var nextDict = new ResourceDictionary { Source = uri };
        var merged = _app.Resources.MergedDictionaries;

        if (_activeThemeDictionary is not null)
        {
            merged.Remove(_activeThemeDictionary);
        }

        merged.Insert(0, nextDict);
        _activeThemeDictionary = nextDict;

        var changed = IsDarkActive != isDark;
        IsDarkActive = isDark;
        if (changed || ThemeChanged is not null)
        {
            ThemeChanged?.Invoke(isDark);
        }
    }
}
