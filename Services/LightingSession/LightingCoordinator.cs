using System.Drawing;
using SyncLight.Common;
using SyncLight.Models;
using SyncLight.Services.LightEngine;
using SyncLight.Services.SettingsService;

namespace SyncLight.Services.LightingSession
{
    /// <summary>
    /// 当前正在运行的灯效类型
    /// </summary>
    public enum ActiveEffect
    {
        None,
        SolidColor,
        ScreenSync,
        Mic,
        Embedded,
        Calibration,
        MappingTest
    }

    /// <summary>
    /// 灯光会话协调器：持有共享的设备、引擎和配置，供各页面（设备/灯效/辅助）共用。
    /// </summary>
    public sealed class LightingCoordinator : IDisposable
    {
        private readonly ISettingsService _settingsService;
        private readonly Adalight _device;
        private readonly ScreenEdgeColor _sampler;
        private readonly SyncLight.Services.LightEngine.LightEngine _engine;
        private readonly object _sync = new();

        private SolidColorSource? _solidSource;
        private Color _solidColor = Color.White;
        private ActiveEffect _activeEffect = ActiveEffect.None;
        private bool _disposed;

        public LightingCoordinator(
            ISettingsService settingsService,
            Adalight device,
            ScreenEdgeColor sampler,
            SyncLight.Services.LightEngine.LightEngine engine)
        {
            _settingsService = settingsService;
            _device = device;
            _sampler = sampler;
            _engine = engine;

            _device.StateChanged += OnDeviceStateChanged;
        }

        public ISettingsService SettingsService => _settingsService;

        public AppSettings Settings => _settingsService.Current;

        public Adalight Device => _device;

        public SyncLight.Services.LightEngine.LightEngine Engine => _engine;

        public ScreenEdgeColor Sampler => _sampler;

        /// <summary>
        /// 配置保存并同步到引擎后触发（UI 线程）
        /// </summary>
        public event EventHandler? SettingsApplied;

        /// <summary>
        /// 当前灯效变化时触发
        /// </summary>
        public event EventHandler<ActiveEffect>? ActiveEffectChanged;

        /// <summary>
        /// 纯色颜色变化时触发
        /// </summary>
        public event EventHandler? SolidColorChanged;

        public ActiveEffect ActiveEffect
        {
            get { lock (_sync) return _activeEffect; }
        }

        public Color SolidColor
        {
            get { lock (_sync) return _solidColor; }
        }

        public bool IsConnected => _device.Connected;

        /// <summary>
        /// 生成当前取样/处理参数快照
        /// </summary>
        public SamplingSettings BuildSamplingSettings()
        {
            var snapshot = _settingsService.Current.Sampling.Clone();
            snapshot.Normalize();
            return snapshot;
        }

        /// <summary>
        /// 保存配置并把最新参数推给引擎与设备
        /// </summary>
        public void SaveAndApply()
        {
            _settingsService.Save();
            _engine.UpdateSettings(BuildSamplingSettings());
            _device.ColorOrder = _settingsService.Current.Sampling.ColorOrder;
            SettingsApplied?.Invoke(this, EventArgs.Empty);
        }

        #region 连接管理

        public async Task<(bool Ok, string Error)> ConnectAsync(string port, int baudRate, int ledCount)
        {
            return await Task.Run(() =>
            {
                try
                {
                    _device.AutoReconnect = _settingsService.Current.Device.AutoReconnect;
                    _device.ColorOrder = _settingsService.Current.Sampling.ColorOrder;
                    _device.Configure(port, baudRate, ledCount);
                    bool ok = _device.Connect();
                    return (ok, ok ? string.Empty : _device.LastError);
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
            });
        }

        public async Task DisconnectAsync()
        {
            StopEffects();
            await Task.Run(() => _device.Disconnect(reset: true));
        }

        private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
        {
            if (e.State == DeviceConnectionState.Disconnected && !_device.AutoReconnect)
            {
                // 设备被主动断开（DisconnectAsync 已经先停止灯效，这里兜底）
                StopEffects();
            }
        }

        #endregion

        #region 灯效控制

        public bool StartSync()
        {
            if (!_device.Connected)
                return false;

            lock (_sync)
                _solidSource = null;

            _engine.Start(new ScreenSyncSource(_sampler));
            SetActiveEffect(ActiveEffect.ScreenSync);
            return true;
        }

        public bool StartSolid(Color color)
        {
            if (!_device.Connected)
                return false;

            SolidColorSource source;
            lock (_sync)
            {
                _solidColor = color;
                source = new SolidColorSource(color);
                _solidSource = source;
            }

            _engine.Start(source);
            SetActiveEffect(ActiveEffect.SolidColor);
            SolidColorChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary>
        /// 更新纯色颜色：若纯色模式正在运行则实时生效
        /// </summary>
        public void SetSolidColor(Color color)
        {
            SolidColorSource? source;
            lock (_sync)
            {
                _solidColor = color;
                source = _solidSource;
            }

            source?.SetColor(color);
            SolidColorChanged?.Invoke(this, EventArgs.Empty);
        }

        public bool StartMic()
        {
            if (!_device.Connected)
                return false;

            var mic = new MicSyncSource();
            if (!mic.Started)
            {
                mic.Dispose();
                return false;
            }

            lock (_sync)
                _solidSource = null;

            _engine.Start(mic);
            SetActiveEffect(ActiveEffect.Mic);
            return true;
        }

        public bool StartEmbedded(int mode)
        {
            if (!_device.Connected)
                return false;

            lock (_sync)
                _solidSource = null;

            bool ok = _engine.StartEmbedded(mode);
            if (ok)
                SetActiveEffect(ActiveEffect.Embedded);
            return ok;
        }

        public bool StartCalibration()
        {
            if (!_device.Connected)
                return false;

            lock (_sync)
                _solidSource = null;

            _engine.Start(new CalibrationSource());
            SetActiveEffect(ActiveEffect.Calibration);
            return true;
        }

        public bool StartMappingTest()
        {
            if (!_device.Connected)
                return false;

            lock (_sync)
                _solidSource = null;

            _engine.Start(new MappingTestSource());
            SetActiveEffect(ActiveEffect.MappingTest);
            return true;
        }

        public void StopEffects()
        {
            _engine.Stop();
            lock (_sync)
                _solidSource = null;
            SetActiveEffect(ActiveEffect.None);
        }

        private void SetActiveEffect(ActiveEffect effect)
        {
            bool changed;
            lock (_sync)
            {
                changed = _activeEffect != effect;
                _activeEffect = effect;
            }

            if (changed)
                ActiveEffectChanged?.Invoke(this, effect);
        }

        #endregion

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _device.StateChanged -= OnDeviceStateChanged;
            _engine.Dispose();
        }
    }
}
