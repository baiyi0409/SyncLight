using System.Diagnostics;
using System.Drawing;
using Microsoft.Win32;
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
    /// 同时负责总开关（开灯/关灯）、睡眠唤醒恢复与注销清理。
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
        private int _lastEmbeddedMode;
        private bool _disposed;

        // 总开关状态
        private bool _lightsOn = true;
        private ActiveEffect _effectBeforeOff = ActiveEffect.None;

        // 睡眠/唤醒状态
        private bool _suspended;
        private bool _connectedBeforeSuspend;
        private ActiveEffect _effectBeforeSuspend = ActiveEffect.None;
        private int _embeddedModeBeforeSuspend;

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

            try
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                SystemEvents.SessionEnding += OnSessionEnding;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Subscribe power events failed: " + ex.Message);
            }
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

        /// <summary>
        /// 开灯/关灯状态变化时触发
        /// </summary>
        public event EventHandler<bool>? LightsOnChanged;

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
        /// 灯带总开关：关灯后停止灯效并向设备发送全黑帧，开灯恢复之前的灯效
        /// </summary>
        public bool LightsOn
        {
            get { lock (_sync) return _lightsOn; }
        }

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

            EnsureLightsOn();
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

            EnsureLightsOn();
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

            var audioSource = _settingsService.Current.Sampling.AudioSource;
            var source = new AudioSyncSource(audioSource);
            if (!source.Started)
            {
                source.Dispose();
                return false;
            }

            lock (_sync)
                _solidSource = null;

            EnsureLightsOn();
            _engine.Start(source);
            SetActiveEffect(ActiveEffect.Mic);
            return true;
        }

        /// <summary>
        /// 重启声光律动（切换系统声音/麦克风来源时使用）
        /// </summary>
        public bool RestartAudio()
        {
            if (ActiveEffect != ActiveEffect.Mic)
                return false;
            return StartMic();
        }

        public bool StartEmbedded(int mode)
        {
            if (!_device.Connected)
                return false;

            lock (_sync)
                _solidSource = null;

            bool ok = _engine.StartEmbedded(mode);
            if (ok)
            {
                lock (_sync)
                    _lastEmbeddedMode = mode;
                EnsureLightsOn();
                SetActiveEffect(ActiveEffect.Embedded);
            }
            return ok;
        }

        public bool StartCalibration()
        {
            if (!_device.Connected)
                return false;

            lock (_sync)
                _solidSource = null;

            EnsureLightsOn();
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

            EnsureLightsOn();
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

        private void RestoreEffect(ActiveEffect effect, int embeddedMode)
        {
            switch (effect)
            {
                case ActiveEffect.ScreenSync:
                    StartSync();
                    break;
                case ActiveEffect.SolidColor:
                    StartSolid(SolidColor);
                    break;
                case ActiveEffect.Mic:
                    StartMic();
                    break;
                case ActiveEffect.Embedded:
                    StartEmbedded(embeddedMode);
                    break;
                case ActiveEffect.Calibration:
                    StartCalibration();
                    break;
                case ActiveEffect.MappingTest:
                    StartMappingTest();
                    break;
            }
        }

        private void EnsureLightsOn()
        {
            bool changed = false;
            lock (_sync)
            {
                if (!_lightsOn)
                {
                    _lightsOn = true;
                    changed = true;
                }
            }

            if (changed)
                LightsOnChanged?.Invoke(this, true);
        }

        private void SetActiveEffect(ActiveEffect effect)
        {
            bool changed;
            int embeddedMode;
            lock (_sync)
            {
                changed = _activeEffect != effect;
                _activeEffect = effect;
                embeddedMode = _lastEmbeddedMode;
            }

            if (changed)
                ActiveEffectChanged?.Invoke(this, effect);
        }

        #endregion

        #region 总开关

        /// <summary>
        /// 开灯/关灯。关灯：停止灯效并向设备发一帧全黑；开灯：恢复关灯前的灯效。
        /// </summary>
        public void SetLightsOn(bool on)
        {
            bool already;
            lock (_sync)
                already = _lightsOn == on;
            if (already)
                return;

            if (!on)
            {
                var previousEffect = ActiveEffect;
                StopEffects();

                if (_device.Connected)
                {
                    int count = Math.Max(1, _device.LedCount);
                    var black = new Color[count];
                    _device.UpdateColors(black, update: true);
                }

                lock (_sync)
                {
                    _effectBeforeOff = previousEffect;
                    _lightsOn = false;
                }

                LightsOnChanged?.Invoke(this, false);
            }
            else
            {
                ActiveEffect previousEffect;
                int embeddedMode;
                lock (_sync)
                {
                    _lightsOn = true;
                    previousEffect = _effectBeforeOff;
                    _effectBeforeOff = ActiveEffect.None;
                    embeddedMode = _lastEmbeddedMode;
                }

                LightsOnChanged?.Invoke(this, true);

                if (_device.Connected && previousEffect != ActiveEffect.None)
                    RestoreEffect(previousEffect, embeddedMode);
            }
        }

        public void ToggleLights() => SetLightsOn(!LightsOn);

        #endregion

        #region 睡眠 / 唤醒 / 注销

        private static void DispatchToUi(Action action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                action();
                return;
            }
            dispatcher.BeginInvoke(action);
        }

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            try
            {
                if (e.Mode == PowerModes.Suspend)
                {
                    lock (_sync)
                    {
                        _connectedBeforeSuspend = _device.Connected;
                        _effectBeforeSuspend = _activeEffect;
                        _embeddedModeBeforeSuspend = _lastEmbeddedMode;
                        _suspended = true;
                    }

                    if (!_connectedBeforeSuspend)
                        return;

                    // 挂起前停止灯效并向设备发送黑屏、关闭串口，避免设备悬空亮着
                    Task.Run(() =>
                    {
                        try
                        {
                            StopEffects();
                            _engine.Stop();
                            _device.Disconnect(reset: true);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine("Suspend cleanup failed: " + ex.Message);
                        }
                    });
                }
                else if (e.Mode == PowerModes.Resume)
                {
                    bool wasSuspended;
                    bool wasConnected;
                    ActiveEffect effect;
                    int embeddedMode;
                    lock (_sync)
                    {
                        wasSuspended = _suspended;
                        wasConnected = _connectedBeforeSuspend;
                        effect = _effectBeforeSuspend;
                        embeddedMode = _embeddedModeBeforeSuspend;
                        _suspended = false;
                        _connectedBeforeSuspend = false;
                    }

                    if (!wasSuspended || !wasConnected)
                        return;

                    DispatchToUi(async () =>
                    {
                        try
                        {
                            // 等待 USB 串口在唤醒后重新枚举
                            await Task.Delay(1800);
                            var current = _settingsService.Current;
                            string port = current.Device.Port;
                            if (string.IsNullOrWhiteSpace(port))
                                return;

                            int ledCount = Math.Clamp(current.Sampling.LedCount,
                                AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
                            var (ok, _) = await ConnectAsync(port, current.Device.BaudRate, ledCount);
                            if (ok)
                                RestoreEffect(effect, embeddedMode);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine("Resume restore failed: " + ex.Message);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("PowerModeChanged handler error: " + ex.Message);
            }
        }

        private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
        {
            try
            {
                StopEffects();
                _engine.Stop();
                if (_device.Connected)
                    _device.Disconnect(reset: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SessionEnding cleanup failed: " + ex.Message);
            }
        }

        #endregion

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            try
            {
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.SessionEnding -= OnSessionEnding;
            }
            catch
            {
                // ignored
            }

            _device.StateChanged -= OnDeviceStateChanged;
            _engine.Dispose();
        }
    }
}
