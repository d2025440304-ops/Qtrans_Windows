using Microsoft.Win32;
using QuickTranslate.App.Core.Contracts;

namespace QuickTranslate.App.Platform;

/// <summary>
/// HKCU 登录时启动注册表管理（包含路径迁移自动校准）。
/// </summary>
public sealed class LaunchAtLoginService : ILaunchAtLoginService
{
    private const string RunSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "QuickTranslate";

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunSubKeyPath, writable: false);
                var val = key?.GetValue(ValueName) as string;
                return !string.IsNullOrWhiteSpace(val);
            }
            catch
            {
                return false;
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunSubKeyPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                var command = BuildCommand();
                if (!string.IsNullOrEmpty(command))
                {
                    key.SetValue(ValueName, command, RegistryValueKind.String);
                }
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
        }
    }

    public void ReconcilePathIfEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunSubKeyPath, writable: true);
            if (key?.GetValue(ValueName) is not string existing || string.IsNullOrWhiteSpace(existing))
            {
                return;
            }

            var expected = BuildCommand();
            if (!string.IsNullOrEmpty(expected) &&
                !string.Equals(existing.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(ValueName, expected, RegistryValueKind.String);
            }
        }
        catch
        {
        }
    }

    private static string BuildCommand()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        return $"\"{path}\"";
    }
}
