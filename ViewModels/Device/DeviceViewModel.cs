using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncLight.Common;
using SyncLight.Enums;
using SyncLight.Models;
using SyncLight.Services.DeviceWatcher;
using SyncLight.Services.LightingSession;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Forms;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace SyncLight.ViewModels.Device
{
    public partial class DeviceViewModel : ObservableObject, IDisposable
    {
        private readonly ISnackbarService _snackbarService;
        private readonly LightingCoordinator _coordinator;
        private readonly DeviceChangeMonitor _deviceChangeMonitor;

        private bool _initializing = true;
        private bool _suppressPersist;
        private bool _userDisconnected;
        private bool _disposed;

        public DeviceViewModel(ISnackbarService snackbarService, LightingCoordinator coordinator, DeviceChangeMonitor deviceChangeMonitor)
        {
            _snackbarService = snackbarService;
            _coordinator = coordinator;
            _deviceChangeMonitor = deviceChangeMonitor;

            _coordinator.Device.StateChanged += OnDeviceStateChanged;
            _deviceChangeMonitor.DevicesChanged += OnDevicesChanged;

            InitAllScreens();
            LoadSettingsFromService();

            _initializing = false;
            UpdateSamplingSnapshot();

            // 启动时如果保存的串口存在且开启了自动连接，则自动连接
            if (AutoConnect && !string.IsNullOrWhiteSpace(Dev_Port))
            {
                var allPorts = SerialPortDiscovery.GetPorts(false);
                bool presentUsb = allPorts.Any(p =>
                    p.IsUsbSerial && string.Equals(p.PortName, Dev_Port, StringComparison.OrdinalIgnoreCase));
                if (presentUsb)
                {
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await ConnectAsync(silent: true));
                }
            }
        }

        public Adalight Device => _coordinator.Device;

        #region 设备连接

        public IReadOnlyList<int> BaudRates { get; } = new[]
        {
            9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600, 1000000
        };

        [ObservableProperty]
        private ObservableCollection<SerialPortInfo> _availablePorts = new();

        [ObservableProperty]
        private string _dev_Port = string.Empty;

        [ObservableProperty]
        private string _dev_BaudRateText = AdalightDefaults.DefaultBaudRate.ToString();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsDeviceConfigEditable))]
        private bool _dev_IsOpen;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsDeviceConfigEditable))]
        private bool _isBusy;

        [ObservableProperty]
        private string _dev_StatusText = "未连接";

        [ObservableProperty]
        private bool _usbPortsOnly = true;

        [ObservableProperty]
        private bool _autoConnect = true;

        public bool IsDeviceConfigEditable => !Dev_IsOpen && !IsBusy;

        partial void OnUsbPortsOnlyChanged(bool value)
        {
            if (_initializing)
                return;

            _coordinator.Settings.Device.UsbPortsOnly = value;
            _coordinator.SettingsService.Save();

            var previousSuppress = _suppressPersist;
            _suppressPersist = true;
            LoadAvailablePorts(Dev_Port);
            _suppressPersist = previousSuppress;
        }

        partial void OnAutoConnectChanged(bool value)
        {
            if (_initializing)
                return;

            _coordinator.Settings.Device.AutoConnect = value;
            _coordinator.SettingsService.Save();
        }

        partial void OnDev_PortChanged(string value)
        {
            if (_suppressPersist || _initializing)
                return;
            PersistDeviceSettings();
        }

        partial void OnDev_BaudRateTextChanged(string value)
        {
            if (_suppressPersist || _initializing)
                return;
            PersistDeviceSettings();
        }

        private void LoadAvailablePorts(string? preferredPort)
        {
            var allPorts = SerialPortDiscovery.GetPorts(false);
            var ports = UsbPortsOnly ? allPorts.Where(p => p.IsUsbSerial).ToList() : allPorts;

            var target = preferredPort;
            if (string.IsNullOrWhiteSpace(target))
                target = ports.FirstOrDefault()?.PortName ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(target) &&
                ports.All(p => !string.Equals(p.PortName, target, StringComparison.OrdinalIgnoreCase)))
            {
                var existing = allPorts.FirstOrDefault(p => string.Equals(p.PortName, target, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    // 当前端口存在但不是 USB 串口（被过滤掉了），仍然显示出来避免用户困惑
                    ports.Insert(0, new SerialPortInfo
                    {
                        PortName = existing.PortName,
                        Description = string.IsNullOrWhiteSpace(existing.Description) ? "非 USB 串口" : existing.Description + "（非 USB）",
                        Vid = existing.Vid,
                        Pid = existing.Pid,
                        IsUsbSerial = existing.IsUsbSerial
                    });
                }
                else
                {
                    ports.Insert(0, new SerialPortInfo { PortName = target, Description = "未检测到" });
                }
            }

            var previousSuppress = _suppressPersist;
            _suppressPersist = true;
            AvailablePorts = new ObservableCollection<SerialPortInfo>(ports);
            Dev_Port = target;
            _suppressPersist = previousSuppress;
        }

        private void OnDevicesChanged(object? sender, EventArgs e)
        {
            var previousSuppress = _suppressPersist;
            _suppressPersist = true;
            LoadAvailablePorts(Dev_Port);
            RefreshScreens();
            _suppressPersist = previousSuppress;

            var allPorts = SerialPortDiscovery.GetPorts(false);
            var selectedPort = allPorts.FirstOrDefault(p => string.Equals(p.PortName, Dev_Port, StringComparison.OrdinalIgnoreCase));
            bool selectedPresent = selectedPort != null;

            // 设备被拔出：让串口层进入故障重连状态（重连逻辑会在设备重新插入后自动恢复）
            if (_coordinator.Device.State == DeviceConnectionState.Connected && !selectedPresent)
            {
                _coordinator.Device.NotifyPortLost();
                return;
            }

            // USB 设备插入：自动连接保存的串口
            if (!_coordinator.Device.Connected && !IsBusy && AutoConnect && !_userDisconnected &&
                selectedPresent && selectedPort!.IsUsbSerial)
            {
                _ = ConnectAsync(silent: true);
            }
        }

        [RelayCommand]
        private void RefreshPorts()
        {
            if (Dev_IsOpen || IsBusy)
                return;

            var previousSuppress = _suppressPersist;
            _suppressPersist = true;
            LoadAvailablePorts(Dev_Port);
            RefreshScreens();
            _suppressPersist = previousSuppress;

            PersistDeviceSettings();
            UpdateSamplingSnapshot();
        }

        [RelayCommand]
        private async Task SwitchAdaLightAsync()
        {
            if (IsBusy)
                return;

            var state = _coordinator.Device.State;
            if (state is DeviceConnectionState.Connected
                or DeviceConnectionState.Connecting
                or DeviceConnectionState.Faulted)
            {
                await DisconnectAsync();
            }
            else
            {
                _userDisconnected = false;
                await ConnectAsync();
            }
        }

        private async Task ConnectAsync(bool silent = false)
        {
            if (string.IsNullOrWhiteSpace(Dev_Port))
            {
                Dev_IsOpen = false;
                ShowSnackbar("设备连接", "请先选择串口", ControlAppearance.Caution);
                return;
            }

            if (!int.TryParse(Dev_BaudRateText?.Trim(), out int baudRate) || baudRate < 300 || baudRate > 4_000_000)
            {
                Dev_IsOpen = false;
                ShowSnackbar("设备连接", "波特率无效，请输入 300 ~ 4000000 之间的整数", ControlAppearance.Caution);
                return;
            }

            int ledCount = Math.Clamp(LightAmount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
            string portName = Dev_Port.Trim();

            IsBusy = true;
            Dev_IsOpen = false;
            Dev_StatusText = "连接中…";

            try
            {
                var (ok, error) = await _coordinator.ConnectAsync(portName, baudRate, ledCount);

                if (ok)
                {
                    _userDisconnected = false;
                    PersistDeviceSettings();
                    UpdateSamplingSnapshot();
                    if (!silent)
                        ShowSnackbar("设备连接", "连接成功", ControlAppearance.Success);
                }
                else if (!silent)
                {
                    var reason = string.IsNullOrWhiteSpace(error) ? "未知错误" : error;
                    ShowSnackbar("设备连接", $"连接失败：{reason}", ControlAppearance.Danger);
                }
            }
            finally
            {
                IsBusy = false;
                Dev_IsOpen = _coordinator.Device.Connected;
                if (!Dev_IsOpen)
                    Dev_StatusText = "未连接";
            }
        }

        private async Task DisconnectAsync()
        {
            IsBusy = true;
            _userDisconnected = true;
            try
            {
                await _coordinator.DisconnectAsync();
                ShowSnackbar("设备连接", "已断开连接", ControlAppearance.Secondary);
            }
            finally
            {
                IsBusy = false;
                Dev_IsOpen = _coordinator.Device.Connected;
            }
        }

        private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                HandleDeviceStateChanged(e);
            else
                dispatcher.BeginInvoke(() => HandleDeviceStateChanged(e));
        }

        private void HandleDeviceStateChanged(DeviceStateChangedEventArgs e)
        {
            switch (e.State)
            {
                case DeviceConnectionState.Connected:
                    Dev_IsOpen = true;
                    Dev_StatusText = "已连接";
                    if (!string.IsNullOrEmpty(e.Message))
                        ShowSnackbar("设备连接", e.Message, ControlAppearance.Success);
                    break;

                case DeviceConnectionState.Faulted:
                    Dev_IsOpen = false;
                    Dev_StatusText = _coordinator.Device.AutoReconnect ? "连接异常（重连中…）" : "连接异常";
                    ShowSnackbar("设备异常", e.Message ?? "串口写入失败", ControlAppearance.Danger);
                    break;

                case DeviceConnectionState.Disconnected:
                    Dev_IsOpen = false;
                    Dev_StatusText = "未连接";
                    break;

                case DeviceConnectionState.Connecting:
                    Dev_StatusText = "连接中…";
                    break;
            }
        }

        private void ShowSnackbar(string title, string message, ControlAppearance appearance)
        {
            try
            {
                _snackbarService.Show(title, message, appearance, icon: null, timeout: TimeSpan.FromSeconds(3));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Snackbar failed: " + ex.Message);
            }
        }

        private void PersistDeviceSettings()
        {
            if (_initializing || _suppressPersist)
                return;

            var device = _coordinator.Settings.Device;
            device.Port = Dev_Port ?? string.Empty;
            if (int.TryParse(Dev_BaudRateText?.Trim(), out int baudRate) && baudRate >= 300 && baudRate <= 4_000_000)
                device.BaudRate = baudRate;

            _coordinator.SettingsService.Save();
        }

        #endregion

        #region 灯带基本设置

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SelectedEdgeDisplayText))]
        private EdgeEnum _selectedEdge = EdgeEnum.ThreeSides;

        public string SelectedEdgeDisplayText => SelectedEdge switch
        {
            EdgeEnum.ThreeSides => "三边",
            EdgeEnum.FourSides => "四边",
            _ => ""
        };

        partial void OnSelectedEdgeChanged(EdgeEnum value)
        {
            if (_initializing)
                return;
            ApplySampling();
        }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SelectedDirectionDisplayText))]
        private DirectionEnum _selectedDirection = DirectionEnum.LeftToRight;

        public string SelectedDirectionDisplayText => SelectedDirection switch
        {
            DirectionEnum.LeftToRight => "从左到右",
            DirectionEnum.RightToLeft => "从右到左",
            _ => "",
        };

        partial void OnSelectedDirectionChanged(DirectionEnum value)
        {
            if (_initializing)
                return;
            ApplySampling();
        }

        [ObservableProperty]
        private int _lightAmount = AdalightDefaults.DefaultLedCount;

        partial void OnLightAmountChanged(int value)
        {
            int clamped = Math.Clamp(value, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
            if (clamped != value)
            {
                LightAmount = clamped;
                return;
            }

            if (_initializing)
                return;
            ApplySampling();
        }

        [ObservableProperty]
        private ObservableCollection<ScreenItem> _allScreens = new();

        [ObservableProperty]
        private ScreenItem? _selectedScreen;

        partial void OnSelectedScreenChanged(ScreenItem? value)
        {
            if (_initializing)
                return;
            ApplySampling();
        }

        /// <summary>
        /// 当前布局/取样快照，供布局示意图绑定
        /// </summary>
        [ObservableProperty]
        private SamplingSettings _currentSampling = new();

        private void InitAllScreens()
        {
            var screens = Screen.AllScreens
                .Select((screen, index) =>
                {
                    string friendly = MonitorNames.GetFriendlyName(screen.DeviceName);
                    string displayName = string.IsNullOrWhiteSpace(friendly)
                        ? $"屏幕 {index + 1}"
                        : friendly;

                    return new ScreenItem
                    {
                        Index = index + 1,
                        DeviceName = screen.DeviceName,
                        DisplayName = displayName,
                        Bounds = screen.Bounds,
                        WorkingArea = screen.WorkingArea,
                        IsPrimary = screen.Primary,
                        Resolution = $"{screen.Bounds.Width}x{screen.Bounds.Height}"
                    };
                })
                .ToList();

            AllScreens = new ObservableCollection<ScreenItem>(screens);
        }

        private void RefreshScreens()
        {
            var currentDeviceName = SelectedScreen?.DeviceName;
            InitAllScreens();

            SelectedScreen = AllScreens.FirstOrDefault(s =>
                                 string.Equals(s.DeviceName, currentDeviceName, StringComparison.OrdinalIgnoreCase))
                             ?? AllScreens.FirstOrDefault(s => s.IsPrimary)
                             ?? AllScreens.FirstOrDefault();
        }

        private void LoadSettingsFromService()
        {
            var settings = _coordinator.Settings;
            var sampling = settings.Sampling;

            Dev_BaudRateText = settings.Device.BaudRate.ToString();
            UsbPortsOnly = settings.Device.UsbPortsOnly;
            AutoConnect = settings.Device.AutoConnect;
            LightAmount = Math.Clamp(sampling.LedCount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
            SelectedEdge = sampling.Edge;
            SelectedDirection = sampling.Direction;

            SelectedScreen = AllScreens.FirstOrDefault(s =>
                                 string.Equals(s.DeviceName, sampling.ScreenDeviceName, StringComparison.OrdinalIgnoreCase))
                             ?? AllScreens.FirstOrDefault(s => s.IsPrimary)
                             ?? AllScreens.FirstOrDefault();

            LoadAvailablePorts(settings.Device.Port);
        }

        private void ApplySampling()
        {
            var s = _coordinator.Settings.Sampling;
            s.Edge = SelectedEdge;
            s.Direction = SelectedDirection;
            s.LedCount = Math.Clamp(LightAmount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
            s.ScreenDeviceName = SelectedScreen?.DeviceName;

            _coordinator.SaveAndApply();
            UpdateSamplingSnapshot();
        }

        private void UpdateSamplingSnapshot()
        {
            CurrentSampling = _coordinator.BuildSamplingSettings();
        }

        [RelayCommand]
        private void StartMappingTest()
        {
            if (!_coordinator.IsConnected)
            {
                ShowSnackbar("映射测试", "请先连接设备", ControlAppearance.Caution);
                return;
            }

            if (_coordinator.StartMappingTest())
            {
                ShowSnackbar("映射测试", "起点红色、终点蓝色，白色光点沿灯带方向移动", ControlAppearance.Secondary);
            }
        }

        #endregion

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _coordinator.Device.StateChanged -= OnDeviceStateChanged;
            _deviceChangeMonitor.DevicesChanged -= OnDevicesChanged;
        }
    }
}
