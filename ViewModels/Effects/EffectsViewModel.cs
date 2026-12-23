using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncLight.Common;
using SyncLight.Enums;
using SyncLight.Models;
using SyncLight.Services.LightEngine;
using SyncLight.Services.LightingSession;
using SyncLight.Services.ScreenRangeOverlay;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui;
using Wpf.Ui.Controls;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace SyncLight.ViewModels.Effects
{
    public partial class EffectsViewModel : ObservableObject, IDisposable
    {
        private readonly ISnackbarService _snackbarService;
        private readonly LightingCoordinator _coordinator;
        private readonly ScreenRangeOverlay _rangeOverlay = new();

        private bool _initializing = true;
        private bool _updatingFromCoordinator;
        private bool _suppressColorUpdate;
        private long _lastPreviewTick;
        private bool _disposed;

        public EffectsViewModel(ISnackbarService snackbarService, LightingCoordinator coordinator)
        {
            _snackbarService = snackbarService;
            _coordinator = coordinator;

            InitPresets();

            _coordinator.Engine.FrameRendered += OnFrameRendered;
            _coordinator.ActiveEffectChanged += OnActiveEffectChanged;
            _coordinator.SolidColorChanged += OnSolidColorChanged;
            _coordinator.SettingsApplied += OnSettingsApplied;

            LoadFromSettings();
            _initializing = false;
        }

        #region 亮度

        [ObservableProperty]
        private double _brightnessPercent = 100;

        partial void OnBrightnessPercentChanged(double value)
        {
            if (_initializing)
                return;
            _coordinator.Settings.Sampling.Brightness = Math.Clamp(value / 100.0, 0.0, 1.0);
            _coordinator.SaveAndApply();
        }

        #endregion

        #region 纯色灯光

        public ObservableCollection<System.Windows.Media.Color> LightEffectColors { get; } = new()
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

        [ObservableProperty]
        private string _colorHex = "#FFFFFF";

        [ObservableProperty]
        private object? _selectedSwatch;

        [ObservableProperty]
        private Brush _solidPreviewBrush = Brushes.White;

        [ObservableProperty]
        private System.Windows.Media.Color _wheelColor = Colors.White;

        partial void OnWheelColorChanged(System.Windows.Media.Color value)
        {
            if (_initializing || _suppressColorUpdate)
                return;

            SetColor(value, updateHex: true);
        }

        partial void OnColorHexChanged(string value)
        {
            if (_initializing || _suppressColorUpdate)
                return;

            if (TryParseHexColor(value, out var color))
            {
                SetColor(color, updateHex: false);
            }
        }

        partial void OnSelectedSwatchChanged(object? value)
        {
            if (_initializing || _suppressColorUpdate || _updatingFromCoordinator)
                return;

            if (value is System.Windows.Media.Color color)
            {
                SetColor(color, updateHex: true);
            }
        }

        private void SetColor(System.Windows.Media.Color mediaColor, bool updateHex)
        {
            _suppressColorUpdate = true;
            try
            {
                WheelColor = mediaColor;

                if (updateHex)
                    ColorHex = $"#{mediaColor.R:X2}{mediaColor.G:X2}{mediaColor.B:X2}";

                SelectedSwatch = FindSwatch(mediaColor);
                // 选择纯色时清除情景模式的选中状态，保证各灯效模式互斥
                SelectedPreset = null;
            }
            finally
            {
                _suppressColorUpdate = false;
            }

            var brush = new SolidColorBrush(mediaColor);
            brush.Freeze();
            SolidPreviewBrush = brush;

            var color = System.Drawing.Color.FromArgb(mediaColor.R, mediaColor.G, mediaColor.B);
            _coordinator.SetSolidColor(color);

            // 已连接时选择颜色即切换到纯色模式
            if (_coordinator.IsConnected && _coordinator.ActiveEffect != ActiveEffect.SolidColor)
            {
                _coordinator.StartSolid(color);
            }
        }

        [RelayCommand]
        private async Task PickScreenColorAsync()
        {
            try
            {
                var picked = await ScreenColorPicker.PickAsync();
                if (picked is System.Drawing.Color color)
                {
                    SetColor(System.Windows.Media.Color.FromRgb(color.R, color.G, color.B), updateHex: true);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Screen color picker failed: " + ex.Message);
            }
        }

        private static bool TryParseHexColor(string? text, out System.Windows.Media.Color color)
        {
            color = Colors.White;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string input = text.Trim();
            if (!input.StartsWith("#"))
                input = "#" + input;
            string part = input.Substring(1);

            try
            {
                if (part.Length == 3)
                {
                    byte r = Convert.ToByte(new string(part[0], 2), 16);
                    byte g = Convert.ToByte(new string(part[1], 2), 16);
                    byte b = Convert.ToByte(new string(part[2], 2), 16);
                    color = System.Windows.Media.Color.FromRgb(r, g, b);
                    return true;
                }
                if (part.Length == 6)
                {
                    byte r = Convert.ToByte(part.Substring(0, 2), 16);
                    byte g = Convert.ToByte(part.Substring(2, 2), 16);
                    byte b = Convert.ToByte(part.Substring(4, 2), 16);
                    color = System.Windows.Media.Color.FromRgb(r, g, b);
                    return true;
                }
                if (part.Length == 8)
                {
                    byte r = Convert.ToByte(part.Substring(2, 2), 16);
                    byte g = Convert.ToByte(part.Substring(4, 2), 16);
                    byte b = Convert.ToByte(part.Substring(6, 2), 16);
                    color = System.Windows.Media.Color.FromRgb(r, g, b);
                    return true;
                }
            }
            catch
            {
                // 格式错误
            }
            return false;
        }

        #endregion

        #region 屏幕追光

        [ObservableProperty]
        private bool _isSyncEnabled;

        [ObservableProperty]
        private Visibility _syncSettingsVisibility = Visibility.Collapsed;

        [ObservableProperty]
        private int _edgeOffset = 5;

        [ObservableProperty]
        private int _sampleDepth = 1;

        [ObservableProperty]
        private bool _autoCropBlackBars = true;

        [ObservableProperty]
        private int _blackBarLevel = 8;

        [ObservableProperty]
        private bool _showSyncRange;

        [ObservableProperty]
        private double _smoothing;

        [ObservableProperty]
        private int _targetFps = 60;

        partial void OnSmoothingChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.Smoothing = Math.Clamp(value, 0.0, 0.9);
            _coordinator.SaveAndApply();
        }

        partial void OnTargetFpsChanged(int value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.TargetFps = Math.Clamp(value, 5, 120);
            _coordinator.SaveAndApply();
        }

        partial void OnAutoCropBlackBarsChanged(bool value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.AutoCropBlackBars = value;
            _coordinator.SaveAndApply();
            UpdateOverlay();
        }

        partial void OnBlackBarLevelChanged(int value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.BlackBarLevel = Math.Clamp(value, 0, 255);
            _coordinator.SaveAndApply();
            UpdateOverlay();
        }

        partial void OnIsSyncEnabledChanged(bool value)
        {
            if (_initializing || _updatingFromCoordinator)
                return;

            if (value)
            {
                if (!_coordinator.StartSync())
                {
                    SetFlag(() => IsSyncEnabled = false);
                    ShowSnackbar("屏幕追光", "请先在“设备”页连接灯带", ControlAppearance.Caution);
                    return;
                }
            }
            else if (_coordinator.ActiveEffect == ActiveEffect.ScreenSync)
            {
                _coordinator.StopEffects();
            }

            UpdateOverlay();
        }

        partial void OnEdgeOffsetChanged(int value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.EdgeOffset = Math.Clamp(value, 0, 512);
            _coordinator.SaveAndApply();
            UpdateOverlay();
        }

        partial void OnSampleDepthChanged(int value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.SampleDepth = Math.Clamp(value, 1, 64);
            _coordinator.SaveAndApply();
            UpdateOverlay();
        }

        partial void OnShowSyncRangeChanged(bool value)
        {
            if (_initializing) return;
            UpdateOverlay();
        }

        private void UpdateOverlay()
        {
            if (_coordinator.ActiveEffect == ActiveEffect.ScreenSync && ShowSyncRange)
                _rangeOverlay.Show(_coordinator.BuildSamplingSettings());
            else
                _rangeOverlay.Hide();
        }

        #endregion

        #region 声光律动

        [ObservableProperty]
        private bool _isMicEnabled;

        [ObservableProperty]
        private Visibility _micSettingsVisibility = Visibility.Collapsed;

        [ObservableProperty]
        private double _micGainPercent = 100;

        public IReadOnlyList<string> AudioSourceOptions { get; } = new[] { "系统声音", "麦克风" };

        public IReadOnlyList<string> AudioModeOptions { get; } = new[]
        {
            "频谱律动", "能量脉冲", "节拍心跳", "频谱流动", "流星坠落", "星点闪烁"
        };

        [ObservableProperty]
        private int _selectedAudioSourceIndex;

        [ObservableProperty]
        private int _selectedAudioModeIndex;

        [ObservableProperty]
        private string _audioColor1Hex = "#FF35A7FF";

        [ObservableProperty]
        private string _audioColor2Hex = "#FF9B6BFF";

        [ObservableProperty]
        private string _audioColor3Hex = "#FFFF6B6B";

        [ObservableProperty]
        private System.Windows.Media.Color _audioColor1Value = System.Windows.Media.Color.FromRgb(0x35, 0xA7, 0xFF);

        [ObservableProperty]
        private System.Windows.Media.Color _audioColor2Value = System.Windows.Media.Color.FromRgb(0x9B, 0x6B, 0xFF);

        [ObservableProperty]
        private System.Windows.Media.Color _audioColor3Value = System.Windows.Media.Color.FromRgb(0xFF, 0x6B, 0x6B);

        partial void OnSelectedAudioSourceIndexChanged(int value)
        {
            if (_initializing || _updatingFromCoordinator)
                return;

            var mode = value == 1 ? AudioSourceMode.Microphone : AudioSourceMode.System;
            _coordinator.Settings.Sampling.AudioSource = mode;
            _coordinator.SaveAndApply();

            // 正在运行时切换音源，重启音频采集
            if (_coordinator.ActiveEffect == ActiveEffect.Mic && !_coordinator.RestartAudio())
            {
                ShowSnackbar("声光律动", "切换音频来源失败：未找到可用的音频设备", ControlAppearance.Caution);
            }
        }

        partial void OnSelectedAudioModeIndexChanged(int value)
        {
            if (_initializing || _updatingFromCoordinator)
                return;

            _coordinator.Settings.Sampling.AudioMode =
                (AudioEffectMode)Math.Clamp(value, (int)AudioEffectMode.SpectrumBars, (int)AudioEffectMode.StarTwinkle);
            _coordinator.SaveAndApply();
        }

        partial void OnAudioColor1HexChanged(string value)
        {
            if (_initializing || _suppressColorUpdate) return;
            if (TryParseHexColor(value, out var color)) ApplyAudioColor(1, color, updateHex: false);
        }

        partial void OnAudioColor2HexChanged(string value)
        {
            if (_initializing || _suppressColorUpdate) return;
            if (TryParseHexColor(value, out var color)) ApplyAudioColor(2, color, updateHex: false);
        }

        partial void OnAudioColor3HexChanged(string value)
        {
            if (_initializing || _suppressColorUpdate) return;
            if (TryParseHexColor(value, out var color)) ApplyAudioColor(3, color, updateHex: false);
        }

        partial void OnAudioColor1ValueChanged(System.Windows.Media.Color value)
        {
            if (_initializing || _suppressColorUpdate) return;
            ApplyAudioColor(1, value, updateHex: true);
        }

        partial void OnAudioColor2ValueChanged(System.Windows.Media.Color value)
        {
            if (_initializing || _suppressColorUpdate) return;
            ApplyAudioColor(2, value, updateHex: true);
        }

        partial void OnAudioColor3ValueChanged(System.Windows.Media.Color value)
        {
            if (_initializing || _suppressColorUpdate) return;
            ApplyAudioColor(3, value, updateHex: true);
        }

        private void ApplyAudioColor(int index, System.Windows.Media.Color color, bool updateHex)
        {
            string hex = $"#FF{color.R:X2}{color.G:X2}{color.B:X2}";
            _suppressColorUpdate = true;
            try
            {
                switch (index)
                {
                    case 1:
                        if (updateHex) AudioColor1Hex = hex;
                        AudioColor1Value = System.Windows.Media.Color.FromRgb(color.R, color.G, color.B);
                        break;
                    case 2:
                        if (updateHex) AudioColor2Hex = hex;
                        AudioColor2Value = System.Windows.Media.Color.FromRgb(color.R, color.G, color.B);
                        break;
                    default:
                        if (updateHex) AudioColor3Hex = hex;
                        AudioColor3Value = System.Windows.Media.Color.FromRgb(color.R, color.G, color.B);
                        break;
                }
            }
            finally
            {
                _suppressColorUpdate = false;
            }

            var s = _coordinator.Settings.Sampling;
            switch (index)
            {
                case 1: s.AudioColor1 = hex; break;
                case 2: s.AudioColor2 = hex; break;
                default: s.AudioColor3 = hex; break;
            }
            _coordinator.SaveAndApply();
        }

        private static System.Windows.Media.Color ParseColorOrDefault(string? hex, System.Windows.Media.Color fallback)
        {
            if (TryParseHexColor(hex, out var color))
                return System.Windows.Media.Color.FromRgb(color.R, color.G, color.B);
            return fallback;
        }

        partial void OnIsMicEnabledChanged(bool value)
        {
            if (_initializing || _updatingFromCoordinator)
                return;

            if (value)
            {
                if (!_coordinator.StartMic())
                {
                    SetFlag(() => IsMicEnabled = false);
                    ShowSnackbar("声光律动", "请确认已连接灯带，且所选音频来源（系统声音/麦克风）可用", ControlAppearance.Caution);
                }
            }
            else if (_coordinator.ActiveEffect == ActiveEffect.Mic)
            {
                _coordinator.StopEffects();
            }
        }

        partial void OnMicGainPercentChanged(double value)
        {
            if (_initializing) return;
            _coordinator.Settings.Sampling.MicGain = Math.Clamp(value / 100.0, 0.1, 4.0);
            _coordinator.SaveAndApply();
        }

        #endregion

        #region 情景模式

        public ObservableCollection<LightEffect> PresetEffects { get; } = new();

        [ObservableProperty]
        private LightEffect? _selectedPreset;

        [ObservableProperty]
        private string _activeEffectText = "未开启";

        private void InitPresets()
        {
            PresetEffects.Clear();
            var presets = new (int Id, string Icon, string Name)[]
            {
                (2, "CloudEdit24", "彩虹跳跃"),
                (3, "Beach24", "海浪潮汐"),
                (4, "Flash24", "电闪雷鸣"),
                (5, "HeartPulse24", "呼吸心跳"),
                (6, "Fire24", "火焰燃烧"),
                (7, "BuildingLightHouse20", "南极光彩"),
                (8, "Blur24", "粒子碰撞"),
                (9, "TreeEvergreen20", "圣诞节日"),
                (10, "ArrowSync24", "变换莫测"),
                (12, "WeatherSunny24", "浓情夏日"),
                (13, "SoundSource24", "北极冰山"),
            };

            foreach (var p in presets)
            {
                PresetEffects.Add(new LightEffect
                {
                    Id = p.Id,
                    Icon = p.Icon,
                    Name = p.Name,
                    Type = LightEffectsEnum.EmbeddedMode
                });
            }
        }

        partial void OnSelectedPresetChanged(LightEffect? value)
        {
            if (_initializing || _updatingFromCoordinator || value == null)
                return;

            if (!_coordinator.StartEmbedded(value.Id))
            {
                // 推迟到当前选中变更处理完成后再清除，避免 ListBox 在绑定回写过程中把选中状态写回
                var dispatcher = System.Windows.Application.Current?.Dispatcher
                    ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
                dispatcher.BeginInvoke(() => SetFlag(() => SelectedPreset = null));
                ShowSnackbar("情景模式", "请先在“设备”页连接灯带", ControlAppearance.Caution);
            }
        }

        #endregion

        #region 预览与状态

        [ObservableProperty]
        private IReadOnlyList<System.Drawing.Color> _previewColors = Array.Empty<System.Drawing.Color>();

        [ObservableProperty]
        private string _fpsText = string.Empty;

        private void OnFrameRendered(object? sender, LightFrameEventArgs e)
        {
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
            dispatcher?.BeginInvoke(() =>
            {
                PreviewColors = copy;
                FpsText = fps > 0 ? $"{fps:F0} FPS" : string.Empty;
            });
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
                IsSyncEnabled = effect == ActiveEffect.ScreenSync;
                IsMicEnabled = effect == ActiveEffect.Mic;
                if (effect != ActiveEffect.Embedded)
                    SelectedPreset = null;

                // 各灯效模式互斥：仅纯色模式（或未开启时）保留当前预设色块的选中标记
                if (effect == ActiveEffect.SolidColor || effect == ActiveEffect.None)
                {
                    var solidColor = _coordinator.SolidColor;
                    SelectedSwatch = FindSwatch(System.Windows.Media.Color.FromRgb(
                        solidColor.R, solidColor.G, solidColor.B));
                }
                else
                {
                    SelectedSwatch = null;
                }

                ActiveEffectText = effect switch
                {
                    ActiveEffect.ScreenSync => "屏幕追光",
                    ActiveEffect.SolidColor => "纯色灯光",
                    ActiveEffect.Mic => "声光律动",
                    ActiveEffect.Embedded => SelectedPreset != null ? $"情景模式 · {SelectedPreset.Name}" : "情景模式",
                    ActiveEffect.Calibration => "色彩校准",
                    ActiveEffect.MappingTest => "映射测试",
                    _ => "未开启"
                };

                SyncSettingsVisibility = IsSyncEnabled ? Visibility.Visible : Visibility.Collapsed;
                MicSettingsVisibility = IsMicEnabled ? Visibility.Visible : Visibility.Collapsed;

                if (effect == ActiveEffect.Embedded && SelectedPreset != null)
                    ActiveEffectText = $"情景模式 · {SelectedPreset.Name}";
            }
            finally
            {
                _updatingFromCoordinator = false;
            }

            UpdateOverlay();
        }

        private void SetFlag(Action setter)
        {
            _updatingFromCoordinator = true;
            try { setter(); }
            finally { _updatingFromCoordinator = false; }
        }

        private void OnSettingsApplied(object? sender, EventArgs e)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(ApplyExternalSettings);
                return;
            }
            ApplyExternalSettings();
        }

        private void ApplyExternalSettings()
        {
            var sampling = _coordinator.Settings.Sampling;
            _initializing = true;
            try
            {
                if (Math.Abs(BrightnessPercent - sampling.Brightness * 100.0) > 0.01)
                    BrightnessPercent = sampling.Brightness * 100.0;
                if (EdgeOffset != sampling.EdgeOffset)
                    EdgeOffset = sampling.EdgeOffset;
                if (SampleDepth != sampling.SampleDepth)
                    SampleDepth = sampling.SampleDepth;
                if (Math.Abs(MicGainPercent - sampling.MicGain * 100.0) > 0.01)
                    MicGainPercent = sampling.MicGain * 100.0;
                if (AutoCropBlackBars != sampling.AutoCropBlackBars)
                    AutoCropBlackBars = sampling.AutoCropBlackBars;
                if (BlackBarLevel != sampling.BlackBarLevel)
                    BlackBarLevel = sampling.BlackBarLevel;
                if (Math.Abs(Smoothing - sampling.Smoothing) > 0.001)
                    Smoothing = sampling.Smoothing;
                if (TargetFps != sampling.TargetFps)
                    TargetFps = sampling.TargetFps;

                int sourceIndex = sampling.AudioSource == AudioSourceMode.Microphone ? 1 : 0;
                if (SelectedAudioSourceIndex != sourceIndex)
                    SelectedAudioSourceIndex = sourceIndex;
                int modeIndex = Math.Clamp((int)sampling.AudioMode, 0, AudioModeOptions.Count - 1);
                if (SelectedAudioModeIndex != modeIndex)
                    SelectedAudioModeIndex = modeIndex;

                if (!string.Equals(AudioColor1Hex, sampling.AudioColor1, StringComparison.OrdinalIgnoreCase))
                {
                    AudioColor1Hex = sampling.AudioColor1;
                    AudioColor1Value = ParseColorOrDefault(sampling.AudioColor1, AudioColor1Value);
                }
                if (!string.Equals(AudioColor2Hex, sampling.AudioColor2, StringComparison.OrdinalIgnoreCase))
                {
                    AudioColor2Hex = sampling.AudioColor2;
                    AudioColor2Value = ParseColorOrDefault(sampling.AudioColor2, AudioColor2Value);
                }
                if (!string.Equals(AudioColor3Hex, sampling.AudioColor3, StringComparison.OrdinalIgnoreCase))
                {
                    AudioColor3Hex = sampling.AudioColor3;
                    AudioColor3Value = ParseColorOrDefault(sampling.AudioColor3, AudioColor3Value);
                }
            }
            finally
            {
                _initializing = false;
            }

            if (_rangeOverlay.IsVisible)
                _rangeOverlay.Update(_coordinator.BuildSamplingSettings());
        }

        private void OnSolidColorChanged(object? sender, EventArgs e)
        {
            if (_updatingFromCoordinator || _suppressColorUpdate)
                return;

            var c = _coordinator.SolidColor;
            var media = System.Windows.Media.Color.FromRgb(c.R, c.G, c.B);
            _suppressColorUpdate = true;
            try
            {
                WheelColor = media;
                ColorHex = $"#{media.R:X2}{media.G:X2}{media.B:X2}";
                SelectedSwatch = FindSwatch(media);
                var brush = new SolidColorBrush(media);
                brush.Freeze();
                SolidPreviewBrush = brush;
            }
            finally
            {
                _suppressColorUpdate = false;
            }
        }

        /// <summary>
        /// 找到与当前颜色完全一致的预设色块；没有匹配时返回 null 以清除选中状态
        /// </summary>
        private object? FindSwatch(System.Windows.Media.Color color)
        {
            foreach (var swatch in LightEffectColors)
            {
                if (swatch.A == color.A && swatch.R == color.R && swatch.G == color.G && swatch.B == color.B)
                    return swatch;
            }
            return null;
        }

        private void LoadFromSettings()
        {
            var sampling = _coordinator.Settings.Sampling;
            BrightnessPercent = Math.Clamp(sampling.Brightness * 100.0, 0.0, 100.0);
            EdgeOffset = Math.Clamp(sampling.EdgeOffset, 0, 512);
            SampleDepth = Math.Clamp(sampling.SampleDepth, 1, 64);
            AutoCropBlackBars = sampling.AutoCropBlackBars;
            BlackBarLevel = Math.Clamp(sampling.BlackBarLevel, 0, 255);
            Smoothing = Math.Clamp(sampling.Smoothing, 0.0, 0.9);
            TargetFps = Math.Clamp(sampling.TargetFps, 5, 120);
            MicGainPercent = Math.Clamp(sampling.MicGain * 100.0, 10.0, 400.0);
            SelectedAudioSourceIndex = sampling.AudioSource == AudioSourceMode.Microphone ? 1 : 0;
            SelectedAudioModeIndex = Math.Clamp((int)sampling.AudioMode, 0, AudioModeOptions.Count - 1);
            AudioColor1Hex = sampling.AudioColor1;
            AudioColor2Hex = sampling.AudioColor2;
            AudioColor3Hex = sampling.AudioColor3;
            AudioColor1Value = ParseColorOrDefault(sampling.AudioColor1, AudioColor1Value);
            AudioColor2Value = ParseColorOrDefault(sampling.AudioColor2, AudioColor2Value);
            AudioColor3Value = ParseColorOrDefault(sampling.AudioColor3, AudioColor3Value);
            ShowSyncRange = false;

            var solid = _coordinator.SolidColor;
            var media = System.Windows.Media.Color.FromRgb(solid.R, solid.G, solid.B);
            _suppressColorUpdate = true;
            try
            {
                WheelColor = media;
                ColorHex = $"#{media.R:X2}{media.G:X2}{media.B:X2}";
                SelectedSwatch = FindSwatch(media);
                var brush = new SolidColorBrush(media);
                brush.Freeze();
                SolidPreviewBrush = brush;
            }
            finally
            {
                _suppressColorUpdate = false;
            }

            ApplyActiveEffect(_coordinator.ActiveEffect);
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

        #endregion

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _coordinator.Engine.FrameRendered -= OnFrameRendered;
            _coordinator.ActiveEffectChanged -= OnActiveEffectChanged;
            _coordinator.SolidColorChanged -= OnSolidColorChanged;
            _coordinator.SettingsApplied -= OnSettingsApplied;
            _rangeOverlay.Dispose();
        }
    }
}
