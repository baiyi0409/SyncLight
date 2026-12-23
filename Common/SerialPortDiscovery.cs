using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace SyncLight.Common
{
    public sealed class SerialPortInfo
    {
        public string PortName { get; init; } = string.Empty;

        public string Description { get; init; } = string.Empty;

        /// <summary>
        /// USB 设备 VID（十六进制 4 位，非 USB 串口为空）
        /// </summary>
        public string Vid { get; init; } = string.Empty;

        /// <summary>
        /// USB 设备 PID（十六进制 4 位，非 USB 串口为空）
        /// </summary>
        public string Pid { get; init; } = string.Empty;

        /// <summary>
        /// 是否为 USB 串口设备（排除主板自带串口、蓝牙串口等）
        /// </summary>
        public bool IsUsbSerial { get; init; }

        public string DisplayName => string.IsNullOrWhiteSpace(Description)
            ? PortName
            : $"{PortName}  {Description}";

        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// 枚举本机串口：通过 WMI 读取 USB VID/PID 与设备名称，支持只显示 USB 串口
    /// </summary>
    public static class SerialPortDiscovery
    {
        private const string SerialClassKey =
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e978-e325-11ce-bfc1-08002be10318}";

        private static readonly Regex PortNameRegex = new(@"\((COM\d+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex VidPidRegex = new(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled);
        private static readonly Regex TrailingPortRegex = new(@"\s*\(COM\d+\)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// 获取串口列表。usbOnly 为 true 时只返回 USB 串口设备。
        /// </summary>
        public static List<SerialPortInfo> GetPorts(bool usbOnly)
        {
            var all = GetAllPorts();
            if (!usbOnly)
                return all;

            return all.Where(p => p.IsUsbSerial).ToList();
        }

        private static List<SerialPortInfo> GetAllPorts()
        {
            var map = new Dictionary<string, SerialPortInfo>(StringComparer.OrdinalIgnoreCase);

            // 1. WMI 查询所有含 (COMx) 的即插即用设备，能拿到 PNPDeviceID（含 VID/PID）和友好名称
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, PNPDeviceID, Description FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
                using var results = searcher.Get();

                foreach (ManagementObject item in results)
                {
                    try
                    {
                        string name = item["Name"]?.ToString() ?? string.Empty;
                        string pnp = item["PNPDeviceID"]?.ToString() ?? string.Empty;
                        string desc = item["Description"]?.ToString() ?? string.Empty;

                        var portMatch = PortNameRegex.Match(name);
                        if (!portMatch.Success)
                            continue;

                        string portName = portMatch.Groups[1].Value.ToUpperInvariant();
                        string vid = string.Empty;
                        string pid = string.Empty;
                        var vp = VidPidRegex.Match(pnp);
                        if (vp.Success)
                        {
                            vid = vp.Groups[1].Value.ToUpperInvariant();
                            pid = vp.Groups[2].Value.ToUpperInvariant();
                        }

                        bool isUsb = pnp.StartsWith("USB", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(vid);

                        string friendly = TrailingPortRegex.Replace(name, string.Empty).Trim();
                        if (string.IsNullOrWhiteSpace(friendly))
                            friendly = desc;

                        map[portName] = new SerialPortInfo
                        {
                            PortName = portName,
                            Description = friendly,
                            Vid = vid,
                            Pid = pid,
                            IsUsbSerial = isUsb
                        };
                    }
                    catch
                    {
                        // 单个设备条目读取失败不影响其它端口
                    }
                }
            }
            catch
            {
                // WMI 不可用时回退到普通枚举
            }

            // 2. 用 SerialPort.GetPortNames + 注册表友好名称补齐 WMI 未覆盖的端口（含非 USB 串口）
            var registryNames = ReadFriendlyNames();
            try
            {
                foreach (var portName in SerialPort.GetPortNames())
                {
                    string key = portName.ToUpperInvariant();
                    if (map.ContainsKey(key))
                        continue;

                    registryNames.TryGetValue(portName, out var desc);
                    map[key] = new SerialPortInfo
                    {
                        PortName = key,
                        Description = desc ?? string.Empty,
                        IsUsbSerial = false
                    };
                }
            }
            catch
            {
                // 忽略枚举异常
            }

            return map.Values
                .OrderBy(p => GetPortNumber(p.PortName))
                .ThenBy(p => p.PortName, StringComparer.OrdinalIgnoreCase)
                .ToList();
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
                using var classKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SerialClassKey);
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
                // 无权限或非 Windows 环境时忽略
            }

            return result;
        }
    }
}
