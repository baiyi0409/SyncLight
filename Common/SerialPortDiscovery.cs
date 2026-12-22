using Microsoft.Win32;
using System.IO.Ports;

namespace SyncLight.Common
{
    public sealed class SerialPortInfo
    {
        public string PortName { get; init; } = string.Empty;

        public string Description { get; init; } = string.Empty;

        public string DisplayName => string.IsNullOrWhiteSpace(Description)
            ? PortName
            : $"{PortName}  {Description}";

        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// 枚举本机串口，并尽量从注册表读取友好名称（如 USB-SERIAL CH340）
    /// </summary>
    public static class SerialPortDiscovery
    {
        private const string SerialClassKey =
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e978-e325-11ce-bfc1-08002be10318}";

        public static List<SerialPortInfo> GetPorts()
        {
            var names = new List<string>();
            try
            {
                names = SerialPort.GetPortNames()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(GetPortNumber)
                    .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                // 忽略枚举异常，返回空列表
            }

            var descriptions = ReadFriendlyNames();

            return names.Select(name => new SerialPortInfo
            {
                PortName = name,
                Description = descriptions.TryGetValue(name, out var desc) ? desc : string.Empty
            }).ToList();
        }

        private static int GetPortNumber(string portName)
        {
            if (portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(portName.AsSpan(3), out var number))
                return number;
            return int.MaxValue;
        }

        private static Dictionary<string, string> ReadFriendlyNames()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var classKey = Registry.LocalMachine.OpenSubKey(SerialClassKey);
                if (classKey == null)
                    return result;

                foreach (var subKeyName in classKey.GetSubKeyNames())
                {
                    try
                    {
                        using var subKey = classKey.OpenSubKey(subKeyName);
                        if (subKey == null)
                            continue;

                        var portName = subKey.GetValue("PortName") as string;
                        if (string.IsNullOrWhiteSpace(portName))
                            continue;

                        var friendly = subKey.GetValue("FriendlyName") as string;
                        if (string.IsNullOrWhiteSpace(friendly))
                            friendly = subKey.GetValue("DriverDesc") as string;

                        if (!string.IsNullOrWhiteSpace(friendly))
                            result[portName] = friendly;
                    }
                    catch
                    {
                        // 单个设备键读取失败不影响其它端口
                    }
                }
            }
            catch
            {
                // 无权限或非 Windows 环境时忽略，仅显示端口名
            }

            return result;
        }
    }
}
