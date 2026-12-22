namespace SyncLight.Models
{
    /// <summary>
    /// 串口设备配置
    /// </summary>
    public sealed class DeviceSettings
    {
        /// <summary>
        /// 串口名称，例如 COM3
        /// </summary>
        public string Port { get; set; } = string.Empty;

        /// <summary>
        /// 波特率
        /// </summary>
        public int BaudRate { get; set; } = 115200;

        /// <summary>
        /// 写入失败后是否自动重连
        /// </summary>
        public bool AutoReconnect { get; set; } = true;
    }
}
