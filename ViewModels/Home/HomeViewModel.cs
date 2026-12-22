using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncLight.Common;
using SyncLight.Enums;
using SyncLight.Models;
using SyncLight.Services.LightEngine;
using SyncLight.Services.SettingsService;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Forms;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace SyncLight.ViewModels.Home
{
    public partial class HomeViewModel : ObservableObject, IHomeViewModel
    {
        private readonly ISnackbarService _snackbarService;
        private readonly Adalight _adalight;
        private readonly ScreenEdgeColor _screenEdge;
        private readonly ISettingsService _settingsService;
        private readonly LightEngine _engine;

        private bool _initializing = true;
        private bool _suppressPersist;

        private System.Drawing.Color _lastSolidColor = System.Drawing.Color.White;
        private SolidColorSource? _solidSource;

        private long _lastPreviewTick;

        public HomeViewModel(
            ISnackbarService snackbarService,
            Adalight adalight,
            ScreenEdgeColor screenEdge,
            ISettingsService settingsService,
            LightEngine engine)
        {
            _snackbarService = snackbarService;
            _adalight = adalight;
            _screenEdge = screenEdge;
            _settingsService = settingsService;
            _engine = engine;

            _adalight.StateChanged += OnDeviceStateChanged;
            _engine.FrameRendered += OnFrameRendered;

            InitAllScreens();
            InitLightEffects();
            InitLightEffectColors();
            LoadAvailablePorts(null);
            LoadSettingsFromService();

            _initializing = false;
            UpdateActiveSampling();
        }

        #region 设备设置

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

        public bool IsDeviceConfigEditable => !Dev_IsOpen && !IsBusy;

        partial void OnDev_PortChanged(string value)
        {
            if (_suppressPersist || _initializing)
                return;
            if (value == "未检测到")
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
            var ports = SerialPortDiscovery.GetPorts();

            var target = preferredPort;
            if (string.IsNullOrWhiteSpace(target))
                target = ports.FirstOrDefault()?.PortName ?? string.Empty;

            // 已保存但当前未检测到的端口也放进去，避免下拉框里看不到当前值
            if (!string.IsNullOrWhiteSpace(target) &&
                ports.All(p => !string.Equals(p.PortName, target, StringComparison.OrdinalIgnoreCase)))
            {
                ports.Insert(0, new SerialPortInfo { PortName = target, Description = "未检测到" });
            }

            var previousSuppress = _suppressPersist;
            _suppressPersist = true;
            AvailablePorts = new ObservableCollection<SerialPortInfo>(ports);
            Dev_Port = target;
            _suppressPersist = previousSuppress;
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
        }

        [RelayCommand]
        private async Task SwitchAdaLightAsync()
        {
            if (IsBusy)
                return;

            var state = _adalight.State;
            if (state is DeviceConnectionState.Connected
                or DeviceConnectionState.Connecting
                or DeviceConnectionState.Faulted)
            {
                await DisconnectAsync();
            }
            else
            {
                await ConnectAsync();
            }
        }

        private async Task ConnectAsync()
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
                bool ok = await Task.Run(() =>
                {
                    try
                    {
                        _adalight.AutoReconnect = _settingsService.Current.Device.AutoReconnect;
                        _adalight.ColorOrder = SelectedColorOrder;
                        _adalight.Configure(portName, baudRate, ledCount);
                        return _adalight.Connect();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("Connect failed: " + ex);
                        return false;
                    }
                });

                if (ok)
                {
                    PersistDeviceSettings();
                    UpdateActiveSampling();
                    ShowSnackbar("设备连接", "连接成功", ControlAppearance.Success);
                }
                else
                {
                    var reason = string.IsNullOrWhiteSpace(_adalight.LastError) ? "未知错误" : _adalight.LastError;
                    ShowSnackbar("设备连接", $"连接失败：{reason}", ControlAppearance.Danger);
                }
            }
            finally
            {
                IsBusy = false;
                Dev_IsOpen = _adalight.Connected;
                if (!Dev_IsOpen)
                    Dev_StatusText = "未连接";
            }
        }

        private async Task DisconnectAsync()
        {
            IsBusy = true;
            try
            {
                _engine.Stop();
                _solidSource = null;

                await Task.Run(() => _adalight.Disconnect(reset: true));

                SelectedItem = null;
                LightEffect_BorderIsVisible = Visibility.Hidden;
                FpsText = string.Empty;

                ShowSnackbar("设备连接", "已断开连接", ControlAppearance.Secondary);
            }
            finally
            {
                IsBusy = false;
                Dev_IsOpen = _adalight.Connected;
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
                    // 引擎保持运行，等待自动重连成功后自动恢复输出
                    Dev_IsOpen = false;
                    Dev_StatusText = _adalight.AutoReconnect ? "连接异常（重连中…）" : "连接异常";
                    ShowSnackbar("设备异常", e.Message ?? "串口写入失败", ControlAppearance.Danger);
                    break;

                case DeviceConnectionState.Disconnected:
                    Dev_IsOpen = false;
                    _engine.Stop();
                    _solidSource = null;
                    Dev_StatusText = "未连接";
                    FpsText = string.Empty;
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
                _snackbarService.Show(
                    title: title,
                    message: message,
                    appearance: appearance,
                    icon: null,
                    timeout: TimeSpan.FromSeconds(3));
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

            var device = _settingsService.Current.Device;
            device.Port = Dev_Port ?? string.Empty;
            if (int.TryParse(Dev_BaudRateText?.Trim(), out int baudRate) && baudRate >= 300 && baudRate <= 4_000_000)
                device.BaudRate = baudRate;

            _settingsService.Save();
        }

        #endregion

        #region 追光与布局设置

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
            ApplySamplingSettings();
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
            ApplySamplingSettings();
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

            ApplySamplingSettings();
        }

        [ObservableProperty]
        private ObservableCollection<ScreenItem> _allScreens = new();

        [ObservableProperty]
        private ScreenItem? _selectedScreen;

        partial void OnSelectedScreenChanged(ScreenItem? value)
        {
            if (_initializing)
                return;
            ApplySamplingSettings();
        }

        private void InitAllScreens()
        {
            var screens = Screen.AllScreens
                .Select((screen, index) => new ScreenItem
                {
                    Index = index + 1,
                    DeviceName = screen.DeviceName,
                    DisplayName = $"屏幕 {index + 1}" + (screen.Primary ? "（主屏）" : ""),
                    Bounds = screen.Bounds,
                    WorkingArea = screen.WorkingArea,
                    IsPrimary = screen.Primary,
                    Resolution = $"{screen.Bounds.Width}x{screen.Bounds.Height}"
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

        #endregion

        #region 辅助设置 / 校准

        /// <summary>
        /// 当前取样与处理参数快照，供布局示意图和引擎共用
        /// </summary>
        [ObservableProperty]
        private SamplingSettings _currentSampling = new();

        [ObservableProperty]
        private double _saturationFactor = 2.0;

        partial void OnSaturationFactorChanged(double value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private int _edgeOffset = 5;

        partial void OnEdgeOffsetChanged(int value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private int _sampleDepth = 1;

        partial void OnSampleDepthChanged(int value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private double _gamma = 1.0;

        partial void OnGammaChanged(double value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private double _brightnessPercent = 100;

        partial void OnBrightnessPercentChanged(double value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private double _smoothingPercent = 0;

        partial void OnSmoothingPercentChanged(double value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private int _blackThreshold = 0;

        partial void OnBlackThresholdChanged(int value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private int _targetFps = 60;

        partial void OnTargetFpsChanged(int value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        public IReadOnlyList<ColorOrderEnum> ColorOrders { get; } = Enum.GetValues<ColorOrderEnum>();

        [ObservableProperty]
        private ColorOrderEnum _selectedColorOrder = ColorOrderEnum.RGB;

        partial void OnSelectedColorOrderChanged(ColorOrderEnum value)
        {
            if (_initializing) return;
            _adalight.ColorOrder = value;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private double _gainRPercent = 100;

        partial void OnGainRPercentChanged(double value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private double _gainGPercent = 100;

        partial void OnGainGPercentChanged(double value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        [ObservableProperty]
        private double _gainBPercent = 100;

        partial void OnGainBPercentChanged(double value)
        {
            if (_initializing) return;
            ApplySamplingSettings();
        }

        /// <summary>
        /// 实时取色预览（处理后输出颜色）
        /// </summary>
        [ObservableProperty]
        private IReadOnlyList<System.Drawing.Color> _previewColors = Array.Empty<System.Drawing.Color>();

        [ObservableProperty]
        private string _fpsText = string.Empty;

        /// <summary>
        /// 把界面上的布局/校准参数写回配置、保存，并刷新快照与引擎
        /// </summary>
        private void ApplySamplingSettings()
        {
            if (_initializing || _suppressPersist)
                return;

            var s = _settingsService.Current.Sampling;
            s.Edge = SelectedEdge;
            s.Direction = SelectedDirection;
            s.LedCount = Math.Clamp(LightAmount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
            s.ScreenDeviceName = SelectedScreen?.DeviceName;

            s.EdgeOffset = Math.Clamp(EdgeOffset, 0, 512);
            s.SampleDepth = Math.Clamp(SampleDepth, 1, 64);
            s.SaturationFactor = (float)Math.Clamp(SaturationFactor, 0.0, 4.0);
            s.Gamma = Math.Clamp(Gamma, 0.2, 3.0);
            s.Brightness = Math.Clamp(BrightnessPercent / 100.0, 0.0, 1.0);
            s.Smoothing = Math.Clamp(SmoothingPercent / 100.0, 0.0, 0.9);
            s.BlackThreshold = Math.Clamp(BlackThreshold, 0, 255);
            s.TargetFps = Math.Clamp(TargetFps, 5, 120);
            s.ColorOrder = SelectedColorOrder;
            s.GainR = Math.Clamp(GainRPercent / 100.0, 0.0, 2.0);
            s.GainG = Math.Clamp(GainGPercent / 100.0, 0.0, 2.0);
            s.GainB = Math.Clamp(GainBPercent / 100.0, 0.0, 2.0);

            _settingsService.Save();
            UpdateActiveSampling();
        }

        private void UpdateActiveSampling()
        {
            var persisted = _settingsService.Current.Sampling;
            var snapshot = new SamplingSettings
            {
                ScreenDeviceName = SelectedScreen?.DeviceName,
                Edge = SelectedEdge,
                Direction = SelectedDirection,
                LedCount = Math.Clamp(LightAmount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount),
                EdgeOffset = persisted.EdgeOffset,
                SampleDepth = persisted.SampleDepth,
                SaturationFactor = persisted.SaturationFactor,
                Gamma = persisted.Gamma,
                Brightness = persisted.Brightness,
                BlackThreshold = persisted.BlackThreshold,
                Smoothing = persisted.Smoothing,
                TargetFps = persisted.TargetFps,
                ColorOrder = persisted.ColorOrder,
                GainR = persisted.GainR,
                GainG = persisted.GainG,
                GainB = persisted.GainB
            };
            snapshot.Normalize();

            CurrentSampling = snapshot;
            _engine.UpdateSettings(snapshot);
            _adalight.ColorOrder = snapshot.ColorOrder;
        }

        private void LoadSettingsFromService()
        {
            var settings = _settingsService.Current;
            var sampling = settings.Sampling;

            Dev_BaudRateText = settings.Device.BaudRate.ToString();
            LightAmount = Math.Clamp(sampling.LedCount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
            SelectedEdge = sampling.Edge;
            SelectedDirection = sampling.Direction;

            EdgeOffset = Math.Clamp(sampling.EdgeOffset, 0, 512);
            SampleDepth = Math.Clamp(sampling.SampleDepth, 1, 64);
            SaturationFactor = Math.Clamp(sampling.SaturationFactor, 0.0, 4.0);
            Gamma = Math.Clamp(sampling.Gamma, 0.2, 3.0);
            BrightnessPercent = Math.Clamp(sampling.Brightness * 100.0, 0.0, 100.0);
            SmoothingPercent = Math.Clamp(sampling.Smoothing * 100.0, 0.0, 90.0);
            BlackThreshold = Math.Clamp(sampling.BlackThreshold, 0, 255);
            TargetFps = Math.Clamp(sampling.TargetFps, 5, 120);
            SelectedColorOrder = sampling.ColorOrder;
            GainRPercent = Math.Clamp(sampling.GainR * 100.0, 0.0, 200.0);
            GainGPercent = Math.Clamp(sampling.GainG * 100.0, 0.0, 200.0);
            GainBPercent = Math.Clamp(sampling.GainB * 100.0, 0.0, 200.0);

            SelectedScreen = AllScreens.FirstOrDefault(s =>
                                 string.Equals(s.DeviceName, sampling.ScreenDeviceName, StringComparison.OrdinalIgnoreCase))
                             ?? AllScreens.FirstOrDefault(s => s.IsPrimary)
                             ?? AllScreens.FirstOrDefault();

            LoadAvailablePorts(settings.Device.Port);
        }

        #endregion

        #region 灯效设置

        [ObservableProperty]
        private ObservableCollection<LightEffect> lightEffects = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SelectedTabIndex))]
        private LightEffect? _selectedItem;

        private void InitLightEffects()
        {
            LightEffects = new ObservableCollection<LightEffect>()
            {
                new LightEffect(){ Id=0, Icon="ScreenSearch24", Name="屏幕追光",Type=LightEffectsEnum.SyncMode },
                new LightEffect(){ Id=1, Icon="MicPulse24", Name="拾音律动",Type=LightEffectsEnum.MicMode },
                new LightEffect(){ Id=2, Icon="CloudEdit24", Name="彩虹跳跃",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=3, Icon="Beach24", Name="海浪潮汐",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=4, Icon="Flash24", Name="电闪雷鸣",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=5, Icon="HeartPulse24", Name="呼吸心跳",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=6, Icon="Fire24", Name="火焰燃烧",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=7, Icon="BuildingLightHouse20", Name="南极光彩",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=8, Icon="Blur24", Name="粒子碰撞",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=9, Icon="TreeEvergreen20", Name="圣诞节日",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=10, Icon="ArrowSync24", Name="变换莫测",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=11, Icon="Color24", Name="纯色灯光",Type=LightEffectsEnum.ColorMode },
                new LightEffect(){ Id=12, Icon="WeatherSunny24", Name="浓情夏日",Type=LightEffectsEnum.EmbeddedMode },
                new LightEffect(){ Id=13, Icon="SoundSource24", Name="北极冰山",Type=LightEffectsEnum.EmbeddedMode },
            };
        }

        [RelayCommand]
        private void GetEmbeddedLightEffect(LightEffect? item)
        {
            if (item == null)
            {
                LightEffect_BorderIsVisible = Visibility.Hidden;
                return;
            }

            if (!_adalight.Connected)
            {
                SelectedItem = null;
                LightEffect_BorderIsVisible = Visibility.Hidden;
                return;
            }

            LightEffect_BorderIsVisible = Visibility.Hidden;
            _solidSource = null;

            switch (item.Type)
            {
                case LightEffectsEnum.SyncMode:
                    _engine.Start(new ScreenSyncSource(_screenEdge));
                    break;

                case LightEffectsEnum.EmbeddedMode:
                    _engine.StartEmbedded(item.Id);
                    break;

                case LightEffectsEnum.ColorMode:
                    _solidSource = new SolidColorSource(_lastSolidColor);
                    _engine.Start(_solidSource);
                    LightEffect_BorderIsVisible = Visibility.Visible;
                    break;

                case LightEffectsEnum.MicMode:
                    var mic = new MicSyncSource();
                    if (!mic.Started)
                    {
                        mic.Dispose();
                        ShowSnackbar("拾音律动", "未检测到可用的麦克风设备", ControlAppearance.Caution);
                        SelectedItem = null;
                        return;
                    }
                    _engine.Start(mic);
                    break;
            }
        }

        /// <summary>
        /// 灯带映射测试：起点红色、终点蓝色、白色光点沿灯带方向移动
        /// </summary>
        [RelayCommand]
        private void StartMappingTest()
        {
            if (!_adalight.Connected)
            {
                ShowSnackbar("映射测试", "请先连接设备", ControlAppearance.Caution);
                return;
            }

            SelectedItem = null;
            LightEffect_BorderIsVisible = Visibility.Hidden;
            _solidSource = null;
            _engine.Start(new MappingTestSource());
            ShowSnackbar("映射测试", "起点红色、终点蓝色，白色光点沿灯带方向移动", ControlAppearance.Secondary);
        }

        [ObservableProperty]
        private Visibility lightEffect_BorderIsVisible = Visibility.Hidden;

        public int SelectedTabIndex => SelectedItem?.Type switch
        {
            LightEffectsEnum.SyncMode => 0,
            LightEffectsEnum.MicMode => 1,
            LightEffectsEnum.ColorMode => 2,
            _ => 0
        };

        [ObservableProperty]
        private ObservableCollection<System.Windows.Media.Color> _lightEffectColors = new();

        private void InitLightEffectColors()
        {
            LightEffectColors = new ObservableCollection<System.Windows.Media.Color>()
            {
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FF0000"),
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FFF700"),
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#00FF00"),
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#00D3FF"),
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#0000FF"),
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#CE00FF"),
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FF5A00"),
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FFFFFF")
            };
        }

        public void UpdateSolidColor(byte r, byte g, byte b)
        {
            UpdateSolidColor(System.Drawing.Color.FromArgb(r, g, b));
        }

        private void UpdateSolidColor(System.Drawing.Color color)
        {
            _lastSolidColor = color;
            _solidSource?.SetColor(color);
        }

        private void OnFrameRendered(object? sender, LightFrameEventArgs e)
        {
            // 预览刷新限流，避免高频刷 UI
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref _lastPreviewTick);
            if (now - last < 120)
                return;
            if (Interlocked.CompareExchange(ref _lastPreviewTick, now, last) != last)
                return;

            var source = e.Colors;
            var copy = new System.Drawing.Color[source.Length];
            Array.Copy(source, copy, source.Length);
            double fps = e.Fps;

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null)
                return;

            dispatcher.BeginInvoke(() =>
            {
                PreviewColors = copy;
                FpsText = fps > 0 ? $"{fps:F0} FPS" : string.Empty;
            });
        }

        #endregion
    }
}
