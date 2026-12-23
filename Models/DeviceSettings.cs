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

        /// <summary>
        /// 仅显示 USB 串口设备（过滤主板串口、蓝牙串口等）
        /// </summary>
        public bool UsbPortsOnly { get; set; } = true;

        /// <summary>
        /// 设备插入（热插拔）后自动连接上次的串口
        /// </summary>
        public bool AutoConnect { get; set; } = true;
    }
}
