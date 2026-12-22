using Newtonsoft.Json;
using System.Diagnostics;
using System.IO;
using SyncLight.Models;
using Timer = System.Threading.Timer;

namespace SyncLight.Services.SettingsService
{
    public interface ISettingsService : IDisposable
    {
        AppSettings Current { get; }

        string FilePath { get; }

        /// <summary>
        /// 将 Current 写入磁盘（短时间内的多次调用会合并为一次写入）
        /// </summary>
        void Save();
    }

    /// <summary>
    /// 简单的 JSON 配置持久化，位置：%APPDATA%\SyncLight\settings.json
    /// </summary>
    public sealed class SettingsService : ISettingsService
    {
        private readonly object _sync = new();
        private Timer? _saveTimer;
        private bool _disposed;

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
                if (_disposed)
                    return;

                _saveTimer ??= new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
                _saveTimer.Change(300, Timeout.Infinite);
            }
        }

        private void SaveNow()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;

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

        public void Dispose()
        {
            Timer? timer;
            lock (_sync)
            {
                timer = _saveTimer;
                _saveTimer = null;
                if (timer != null)
                    timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            timer?.Dispose();

            // 退出前把尚未落盘的修改写入
            lock (_sync)
            {
                if (_disposed)
                    return;
                Current.Normalize();
                try
                {
                    var dir = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);

                    var json = JsonConvert.SerializeObject(Current, Formatting.Indented);
                    var tempPath = FilePath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, FilePath, overwrite: true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to save settings on exit: {ex.Message}");
                }
                _disposed = true;
            }
        }
    }
}
