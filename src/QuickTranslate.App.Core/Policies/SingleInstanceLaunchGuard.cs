using System.Reflection;

namespace QuickTranslate.App.Core.Policies;

public enum LaunchMode
{
    Normal,
    Takeover,
    Quit,
}

/// <summary>
/// 单实例启动守卫纯逻辑（CLI 参数解析 + 测试宿主防误杀判定）。
/// 对齐 macOS AppLaunchGuardTests.swift，防止测试宿主误发 TAKEOVER 信号杀掉正式实例或并行测试宿主。
/// </summary>
public static class SingleInstanceLaunchGuard
{
    public const string TakeoverArg = "--takeover";
    public const string QuitArg = "--quit";
    public const string ShowMessage = "SHOW";
    public const string TakeoverMessage = "TAKEOVER";

    public static LaunchMode ParseLaunchMode(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return LaunchMode.Normal;
        }

        var hasTakeover = false;
        foreach (var arg in args)
        {
            if (string.Equals(arg, QuitArg, StringComparison.OrdinalIgnoreCase))
            {
                return LaunchMode.Quit;
            }

            if (string.Equals(arg, TakeoverArg, StringComparison.OrdinalIgnoreCase))
            {
                hasTakeover = true;
            }
        }

        return hasTakeover ? LaunchMode.Takeover : LaunchMode.Normal;
    }

    public static bool IsTestHost()
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["DOTNET_RUNNING_IN_TEST"] = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_TEST"),
            ["VSTEST_HOST_DEBUG"] = Environment.GetEnvironmentVariable("VSTEST_HOST_DEBUG"),
        };
        var assemblyName = Assembly.GetEntryAssembly()?.GetName().Name;
        return IsTestHost(env, assemblyName);
    }

    public static bool IsTestHost(
        IReadOnlyDictionary<string, string?>? environment,
        string? entryAssemblyName = null)
    {
        if (environment is not null)
        {
            if (TryGetIgnoreCase(environment, "DOTNET_RUNNING_IN_TEST", out var inTest) &&
                (string.Equals(inTest, "true", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(inTest, "1", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (TryGetIgnoreCase(environment, "VSTEST_HOST_DEBUG", out var vsDebug) &&
                !string.IsNullOrWhiteSpace(vsDebug))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(entryAssemblyName))
        {
            if (entryAssemblyName.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
                entryAssemblyName.Contains("vstest", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool CanParticipateInTakeover(
        IReadOnlyDictionary<string, string?>? environment,
        string? entryAssemblyName = null) =>
        !IsTestHost(environment, entryAssemblyName);

    private static bool TryGetIgnoreCase(
        IReadOnlyDictionary<string, string?> dictionary,
        string key,
        out string? value)
    {
        if (dictionary.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in dictionary)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }
}
