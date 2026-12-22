namespace SyncLight.Models
{
    /// <summary>
    /// 应用配置（保存在 %APPDATA%\SyncLight\settings.json）
    /// </summary>
    public sealed class AppSettings
    {
        public int Version { get; set; } = 1;

        public DeviceSettings Device { get; set; } = new();

        public SamplingSettings Sampling { get; set; } = new();

        public AppearanceSettings Appearance { get; set; } = new();

        public void Normalize()
        {
            Device ??= new DeviceSettings();
            Sampling ??= new SamplingSettings();
            Appearance ??= new AppearanceSettings();

            Device.Port = (Device.Port ?? string.Empty).Trim();
            if (Device.BaudRate < 300 || Device.BaudRate > 4_000_000)
                Device.BaudRate = 115200;

            Sampling.Normalize();
            Appearance.Normalize();
        }
    }
}
