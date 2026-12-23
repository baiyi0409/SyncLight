using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SyncLight.Common
{
    /// <summary>
    /// 读取显示器友好名称：
    /// 1. 优先通过 WMI WmiMonitorID（制造商 + 产品名，如 "AOC Q27G40E"）并与 EnumDisplayDevices 的硬件 ID 匹配
    /// 2. 失败时尝试解析注册表 EDID 中的产品名
    /// 3. 再不济回退到非通用的设备描述
    /// </summary>
    public static class MonitorNames
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;

            public uint StateFlags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        private sealed class WmiMonitor
        {
            public string InstanceName = string.Empty;
            public string Name = string.Empty;
            public string Manufacturer = string.Empty;
        }

        private static readonly object CacheLock = new();
        private static List<WmiMonitor>? _cachedMonitors;
        private static long _cacheTick;

        /// <summary>
        /// 获取显示器友好名称（如 "AOC Q27G40E"、"DELL U2720Q"），拿不到时返回空字符串
        /// </summary>
        public static string GetFriendlyName(string screenDeviceName)
        {
            try
            {
                var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                bool hasDeviceInfo = EnumDisplayDevices(screenDeviceName, 0, ref device, 0);

                // 1. WMI WmiMonitorID（最可靠）
                if (hasDeviceInfo)
                {
                    string hardwareId = ExtractHardwareId(device.DeviceID);
                    string wmiName = FindWmiName(hardwareId);
                    if (!string.IsNullOrWhiteSpace(wmiName))
                        return wmiName;
                }

                // 2. 注册表 EDID
                if (hasDeviceInfo)
                {
                    string? edidName = TryReadEdidProductName(device.DeviceKey);
                    if (!string.IsNullOrWhiteSpace(edidName))
                        return edidName.Trim();

                    // 3. 非通用设备描述
                    string deviceString = device.DeviceString?.Trim() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(deviceString) &&
                        !deviceString.Contains("Generic", StringComparison.OrdinalIgnoreCase) &&
                        !deviceString.Contains("通用", StringComparison.Ordinal))
                    {
                        return deviceString;
                    }
                }
            }
            catch
            {
                // 忽略读取失败
            }

            return string.Empty;
        }

        private static string ExtractHardwareId(string? deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                return string.Empty;

            // 形如 MONITOR\AOCB430\{4d36e96e-...}\0005 或 DISPLAY\AOCB430\...
            var parts = deviceId.Split('\\');
            return parts.Length >= 2 ? parts[1].Trim() : string.Empty;
        }

        private static string FindWmiName(string hardwareId)
        {
            var monitors = GetWmiMonitors();
            if (monitors.Count == 0)
                return string.Empty;

            WmiMonitor? match = null;
            if (!string.IsNullOrWhiteSpace(hardwareId))
            {
                match = monitors.FirstOrDefault(m =>
                    m.InstanceName.Contains("\\" + hardwareId + "\\", StringComparison.OrdinalIgnoreCase));
            }
            if (match == null && monitors.Count == 1)
                match = monitors[0];
            if (match == null || string.IsNullOrWhiteSpace(match.Name))
                return string.Empty;

            if (!string.IsNullOrWhiteSpace(match.Manufacturer) &&
                !match.Name.StartsWith(match.Manufacturer, StringComparison.OrdinalIgnoreCase))
            {
                return $"{match.Manufacturer} {match.Name}";
            }

            return match.Name;
        }

        private static List<WmiMonitor> GetWmiMonitors()
        {
            lock (CacheLock)
            {
                long now = Environment.TickCount64;
                if (_cachedMonitors != null && now - _cacheTick < 5000)
                    return _cachedMonitors;

                var result = new List<WmiMonitor>();
                try
                {
                    var scope = new ManagementScope(@"\\.\root\wmi");
                    using var searcher = new ManagementObjectSearcher(scope,
                        new ObjectQuery("SELECT InstanceName, UserFriendlyName, ManufacturerName FROM WmiMonitorID"));
                    using var collection = searcher.Get();

                    foreach (ManagementObject item in collection)
                    {
                        try
                        {
                            result.Add(new WmiMonitor
                            {
                                InstanceName = item["InstanceName"]?.ToString() ?? string.Empty,
                                Name = DecodeMonitorString(item["UserFriendlyName"]),
                                Manufacturer = DecodeMonitorString(item["ManufacturerName"])
                            });
                        }
                        catch
                        {
                            // 单个显示器读取失败不影响其它
                        }
                    }
                }
                catch
                {
                    // WMI 不可用时返回空列表
                }

                _cachedMonitors = result;
                _cacheTick = now;
                return result;
            }
        }

        private static string DecodeMonitorString(object? value)
        {
            if (value == null)
                return string.Empty;

            try
            {
                if (value is Array array && array.Length > 0)
                {
                    var builder = new StringBuilder();
                    object first = array.GetValue(0)!;

                    if (first is byte)
                    {
                        // 字节形式：按 UTF-16LE 解码，遇到 0 结束
                        for (int i = 0; i + 1 < array.Length; i += 2)
                        {
                            ushort code = (ushort)((byte)array.GetValue(i)! | ((byte)array.GetValue(i + 1)! << 8));
                            if (code == 0)
                                break;
                            builder.Append((char)code);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < array.Length; i++)
                        {
                            ushort code = Convert.ToUInt16(array.GetValue(i));
                            if (code == 0)
                                break;
                            builder.Append((char)code);
                        }
                    }

                    return builder.ToString().Trim();
                }

                return value.ToString()?.Trim() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string? TryReadEdidProductName(string? deviceKey)
        {
            if (string.IsNullOrWhiteSpace(deviceKey))
                return null;

            try
            {
                string path = deviceKey;
                const string machinePrefix = @"\Registry\Machine\";
                if (path.StartsWith(machinePrefix, StringComparison.OrdinalIgnoreCase))
                    path = path.Substring(machinePrefix.Length);

                using var key = OpenDeviceParametersKey(path);
                if (key == null)
                    return null;

                var edid = key.GetValue("EDID") as byte[];
                if (edid == null || edid.Length < 128)
                    return null;

                // EDID 的 4 个 18 字节描述符块，0xFC 表示显示器名称
                for (int offset = 54; offset <= 108; offset += 18)
                {
                    if (edid[offset] == 0 && edid[offset + 1] == 0 && edid[offset + 2] == 0 && edid[offset + 3] == 0xFC)
                    {
                        var nameBytes = new List<byte>();
                        for (int i = 5; i < 18; i++)
                        {
                            byte b = edid[offset + i];
                            if (b == 0x0A || b == 0x00)
                                break;
                            nameBytes.Add(b);
                        }

                        if (nameBytes.Count > 0)
                        {
                            string name = Encoding.ASCII.GetString(nameBytes.ToArray()).Trim();
                            if (!string.IsNullOrWhiteSpace(name))
                                return name;
                        }
                    }
                }
            }
            catch
            {
                // 读取 EDID 失败
            }

            return null;
        }

        private static RegistryKey? OpenDeviceParametersKey(string path)
        {
            using var baseKey = Registry.LocalMachine.OpenSubKey(path);
            if (baseKey != null)
            {
                var edidKey = baseKey.OpenSubKey("Device Parameters");
                if (edidKey != null)
                    return edidKey;
                if (baseKey.GetValue("EDID") != null)
                    return Registry.LocalMachine.OpenSubKey(path);
            }

            using var direct = Registry.LocalMachine.OpenSubKey(path + @"\Device Parameters");
            return direct;
        }
    }
}
