namespace SyncLight.Common
{
    /// <summary>
    /// Adalight 协议的全局默认值/约束，供配置与界面共用
    /// </summary>
    public static class AdalightDefaults
    {
        public const int DefaultBaudRate = 115200;

        public const int DefaultLedCount = 180;

        public const int MinLedCount = 1;

        public const int MaxLedCount = 2048;
    }
}
