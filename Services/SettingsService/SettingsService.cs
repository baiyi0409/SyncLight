using Newtonsoft.Json;
using System.Diagnostics;
using System.IO;
using SyncLight.Models;

namespace SyncLight.Services.SettingsService
{
    public interface ISettingsService
    {
        AppSettings Current { get; }

        string FilePath { get; }

        /// <summary>
        /// 将 Current 写入磁盘
        /// </summary>
        void Save();
    }

    /// <summary>
    /// 简单的 JSON 配置持久化，位置：%APPDATA%\SyncLight\settings.json
    /// </summary>
    public sealed class SettingsService : ISettingsService
    {
        private readonly object _sync = new();

        public AppSettings Current { get; private set; }

        public string FilePath { get; }

        public SettingsService()
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SyncLight");
            FilePath = Path.Combine(dir, "settings.json");
            Current = Load();
        }

        private AppSettings Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return new AppSettings();

                var json = File.ReadAllText(FilePath);
                if (string.IsNullOrWhiteSpace(json))
                    return new AppSettings();

                var settings = JsonConvert.DeserializeObject<AppSettings>(json) ?? new AppSettings();
                settings.Normalize();
                return settings;
            }
            catch (Exception ex)
            {
                // 配置损坏时回退到默认值，不阻塞启动
                Debug.WriteLine($"Failed to load settings: {ex.Message}");
                return new AppSettings();
            }
        }

        public void Save()
        {
            lock (_sync)
            {
                try
                {
                    Current.Normalize();
                    var dir = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);

                    var json = JsonConvert.SerializeObject(Current, Formatting.Indented);

                    // 先写临时文件再替换，避免写入中断导致配置损坏
                    var tempPath = FilePath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, FilePath, overwrite: true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to save settings: {ex.Message}");
                }
            }
        }
    }
}
