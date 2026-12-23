using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncLight.Models;
using SyncLight.Services.LightingSession;
using SyncLight.Views.Windows;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui;
using Wpf.Ui.Controls;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace SyncLight.ViewModels.Tools
{
    public sealed class CalibrationZone
    {
        public string Title { get; init; } = string.Empty;

        public Brush Brush { get; init; } = Brushes.Transparent;
    }

    public partial class ToolsViewModel : ObservableObject, IDisposable
    {
        private readonly ISnackbarService _snackbarService;
        private readonly LightingCoordinator _coordinator;

        private bool _initializing = true;
        private bool _updatingFromCoordinator;
        private bool _disposed;
        private CalibrationScreenWindow? _calibrationScreen;

        public ToolsViewModel(ISnackbarService snackbarService, LightingCoordinator coordinator)
        {
            _snackbarService = snackbarService;
            _coordinator = coordinator;

            Zones = new List<CalibrationZone>
            {
                new() { Title = "区域 1 · 红", Brush = MakeBrush(255, 0, 0) },
                new() { Title = "区域 2 · 绿", Brush = MakeBrush(0, 255, 0) },
                new() { Title = "区域 3 · 蓝", Brush = MakeBrush(0, 0, 255) },
                new() { Title = "区域 4 · 白", Brush = MakeBrush(255, 255, 255) },
            };

            _coordinator.ActiveEffectChanged += OnActiveEffectChanged;
            _coordinator.SettingsApplied += OnSettingsApplied;

            LoadFromSettings();
            _initializing = false;
            ApplyActiveEffect(_coordinator.ActiveEffect);
        }

        public IReadOnlyList<CalibrationZone> Zones { get; }

        [ObservableProperty]
        private bool _isCalibrationEnabled;

        [ObservableProperty]
        private Visibility _calibrationHintVisibility = Visibility.Collapsed;

        [ObservableProperty]
        private string _ledCountText = string.Empty;

        [ObservableProperty]
        private double _saturationFactor = 2.0;

        [ObservableProperty]
        private double _hueShift;

        [ObservableProperty]
        private int _minBrightness;

        [ObservableProperty]
        private double _gamma = 1.0;

        [ObservableProperty]
        private double _gainRPercent = 100;

        [ObservableProperty]
        private double _gainGPercent = 100;

        [ObservableProperty]
        private double _gainBPercent = 100;

        partial void OnIsCalibrationEnabledChanged(bool value)
        {
            if (_initializing || _updatingFromCoordinator)
                return;

            if (value)
            {
                if (!_coordinator.StartCalibration())
                {
                    SetFlag(() => IsCalibrationEnabled = false);
                    ShowSnackbar("色彩校准", "请先在“设备”页连接灯带", ControlAppearance.Caution);
                }
            }
            else if (_coordinator.ActiveEffect == ActiveEffect.Calibration)
            {
                _coordinator.StopEffects();
            }
        }

        partial void OnSaturationFactorChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.SaturationFactor = (float)Math.Clamp(value, 0.0, 4.0);
            _coordinator.SaveAndApply();
        }

        partial void OnHueShiftChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.HueShift = Math.Clamp(value, -180.0, 180.0);
            _coordinator.SaveAndApply();
        }

        partial void OnMinBrightnessChanged(int value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.MinBrightness = Math.Clamp(value, 0, 255);
            _coordinator.SaveAndApply();
        }

        partial void OnGammaChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.Gamma = Math.Clamp(value, 0.2, 3.0);
            _coordinator.SaveAndApply();
        }

        partial void OnGainRPercentChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.GainR = Math.Clamp(value / 100.0, 0.0, 2.0);
            _coordinator.SaveAndApply();
        }

        partial void OnGainGPercentChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.GainG = Math.Clamp(value / 100.0, 0.0, 2.0);
            _coordinator.SaveAndApply();
        }

        partial void OnGainBPercentChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.GainB = Math.Clamp(value / 100.0, 0.0, 2.0);
            _coordinator.SaveAndApply();
        }

        [RelayCommand]
        private void ResetColorCalibration()
        {
            var defaults = new SamplingSettings();
            var s = _coordinator.Settings.Sampling;
            s.SaturationFactor = defaults.SaturationFactor;
            s.HueShift = defaults.HueShift;
            s.MinBrightness = defaults.MinBrightness;
            s.Gamma = defaults.Gamma;
            s.GainR = defaults.GainR;
            s.GainG = defaults.GainG;
            s.GainB = defaults.GainB;

            _coordinator.SaveAndApply();
            ShowSnackbar("色彩校准", "已恢复默认颜色参数", ControlAppearance.Secondary);
        }

        /// <summary>
        /// 打开全屏校准屏幕：显示测试图案，配合屏幕追光用肉眼确认边数、方向与颜色
        /// </summary>
        [RelayCommand]
        private void OpenCalibrationScreen()
        {
            if (_calibrationScreen != null)
            {
                _calibrationScreen.Activate();
                return;
            }

            // 已连接且当前没有在跑屏幕追光/校准时，自动开启屏幕追光，校准图案会实时映射到灯带
            if (_coordinator.IsConnected &&
                _coordinator.ActiveEffect is not (ActiveEffect.ScreenSync or ActiveEffect.Calibration or ActiveEffect.MappingTest))
            {
                _coordinator.StartSync();
            }

            var sampling = _coordinator.Settings.Sampling;
            var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s =>
                             string.Equals(s.DeviceName, sampling.ScreenDeviceName, StringComparison.OrdinalIgnoreCase))
                         ?? System.Windows.Forms.Screen.PrimaryScreen
                         ?? System.Windows.Forms.Screen.AllScreens.First();

            var window = new CalibrationScreenWindow(screen.Bounds);
            _calibrationScreen = window;
            window.Closed += (_, _) => _calibrationScreen = null;
            window.Show();
        }

        private void OnActiveEffectChanged(object? sender, ActiveEffect effect)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                ApplyActiveEffect(effect);
            else
                dispatcher.BeginInvoke(() => ApplyActiveEffect(effect));
        }

        private void ApplyActiveEffect(ActiveEffect effect)
        {
            _updatingFromCoordinator = true;
            try
            {
                IsCalibrationEnabled = effect == ActiveEffect.Calibration;
                CalibrationHintVisibility = IsCalibrationEnabled ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _updatingFromCoordinator = false;
            }
        }

        private void OnSettingsApplied(object? sender, EventArgs e)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(ReloadFromSettings);
                return;
            }
            ReloadFromSettings();
        }

        private void LoadFromSettings()
        {
            var sampling = _coordinator.Settings.Sampling;
            SaturationFactor = Math.Clamp(sampling.SaturationFactor, 0.0, 4.0);
            HueShift = Math.Clamp(sampling.HueShift, -180.0, 180.0);
            MinBrightness = Math.Clamp(sampling.MinBrightness, 0, 255);
            Gamma = Math.Clamp(sampling.Gamma, 0.2, 3.0);
            GainRPercent = Math.Clamp(sampling.GainR * 100.0, 0.0, 200.0);
            GainGPercent = Math.Clamp(sampling.GainG * 100.0, 0.0, 200.0);
            GainBPercent = Math.Clamp(sampling.GainB * 100.0, 0.0, 200.0);
            LedCountText = $"当前灯带共 {sampling.LedCount} 颗灯珠，按序号均分为 4 段输出";
        }

        private void ReloadFromSettings()
        {
            var wasInitializing = _initializing;
            _initializing = true;
            try
            {
                LoadFromSettings();
            }
            finally
            {
                _initializing = wasInitializing;
            }
        }

        private void SetFlag(Action setter)
        {
            _updatingFromCoordinator = true;
            try { setter(); }
            finally { _updatingFromCoordinator = false; }
        }

        private static Brush MakeBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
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

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try { _calibrationScreen?.Close(); } catch { /* ignored */ }
            _coordinator.ActiveEffectChanged -= OnActiveEffectChanged;
            _coordinator.SettingsApplied -= OnSettingsApplied;
        }
    }
}
