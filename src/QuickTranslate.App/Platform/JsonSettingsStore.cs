using System.IO;
using System.Text;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Models;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 原子写入 JSON 设置存储（支持 .portable 便携模式与损坏 JSON 安全回退）。
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly object _gate = new();

    public JsonSettingsStore()
        : this(
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
    {
    }

    public JsonSettingsStore(string baseDirectory, string localAppData)
    {
        var resolution = SettingsPathResolver.Resolve(baseDirectory, localAppData);
        SettingsFilePath = resolution.SettingsFilePath;
        IsPortableMode = resolution.IsPortableMode;
    }

    public string SettingsFilePath { get; }
    public bool IsPortableMode { get; }

    public AppSettingsModel Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    return new AppSettingsModel();
                }

                var json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                return AppSettingsModel.FromJson(json);
            }
            catch
            {
                return new AppSettingsModel();
            }
        }
    }

    public void Save(AppSettingsModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_gate)
        {
            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            settings.Sanitize();
            var json = settings.ToJson();
            var tempPath = $"{SettingsFilePath}.{Guid.NewGuid():N}.tmp";

            try
            {
                File.WriteAllText(tempPath, json, Encoding.UTF8);
                File.Move(tempPath, SettingsFilePath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                }
            }
        }
    }
}
