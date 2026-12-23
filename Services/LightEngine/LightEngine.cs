using System.Diagnostics;
using System.Drawing;
using SyncLight.Common;
using SyncLight.Models;

namespace SyncLight.Services.LightEngine
{
    public sealed class LightFrameEventArgs : EventArgs
    {
        public LightFrameEventArgs(Color[] colors, double fps)
        {
            Colors = colors;
            Fps = fps;
        }

        /// <summary>
        /// 处理后的输出颜色（数组由引擎复用，事件处理方不要持有引用）
        /// </summary>
        public Color[] Colors { get; }

        public double Fps { get; }
    }

    /// <summary>
    /// 灯光引擎：统一管理灯效生命周期与后台循环，
    /// 负责 帧源 → 帧处理（亮度/增益/Gamma/黑场/平滑）→ Adalight 发送。
    /// </summary>
    public sealed class LightEngine : IDisposable
    {
        private readonly Adalight _device;
        private readonly object _sync = new();

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private IFrameSource? _source;
        private SamplingSettings _settings = new();

        // 仅循环线程访问的帧缓冲，按灯珠数量按需重建
        private Color[] _raw = Array.Empty<Color>();
        private Color[] _output = Array.Empty<Color>();
        private Color[] _previous = Array.Empty<Color>();
        private bool _hasPrevious;
        private double _fps;

        private volatile bool _blackout;
        private bool _disposed;

        public event EventHandler<LightFrameEventArgs>? FrameRendered;

        public LightEngine(Adalight device)
        {
            _device = device;
        }

        public bool IsRunning
        {
            get { lock (_sync) return _cts != null; }
        }

        /// <summary>
        /// 临时黑屏开关：开启后循环仍运行，但输出全黑
        /// </summary>
        public bool Blackout
        {
            get => _blackout;
            set => _blackout = value;
        }

        /// <summary>
        /// 更新取样/处理参数快照（线程安全，循环下一帧生效）
        /// </summary>
        public void UpdateSettings(SamplingSettings settings)
        {
            var clone = settings.Clone();
            clone.Normalize();
            lock (_sync)
                _settings = clone;
        }

        /// <summary>
        /// 使用指定帧源开始输出
        /// </summary>
        public void Start(IFrameSource source)
        {
            Stop();

            lock (_sync)
            {
                _source = source;
                _hasPrevious = false;
                _fps = 0;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _loopTask = Task.Run(() => LoopAsync(token));
            }
        }

        /// <summary>
        /// 切换到设备内置灯效模式（由设备自主运行，不再发送帧）
        /// </summary>
        public bool StartEmbedded(int mode)
        {
            Stop();
            return _device.GetEmbeddedMode(mode);
        }

        /// <summary>
        /// 停止当前灯效并释放帧源资源
        /// </summary>
        public void Stop()
        {
            CancellationTokenSource? cts;
            Task? task;
            IFrameSource? source;

            lock (_sync)
            {
                cts = _cts;
                task = _loopTask;
                source = _source;
                _cts = null;
                _loopTask = null;
                _source = null;
                _hasPrevious = false;
            }

            if (cts != null)
            {
                try { cts.Cancel(); } catch { /* ignored */ }
            }

            try { task?.Wait(500); } catch { /* ignored */ }

            cts?.Dispose();

            if (source is IDisposable disposable)
            {
                try { disposable.Dispose(); } catch { /* ignored */ }
            }
        }

        private async Task LoopAsync(CancellationToken token)
        {
            var clock = Stopwatch.StartNew();
            long lastWorkStart = 0;

            while (!token.IsCancellationRequested)
            {
                SamplingSettings settings;
                IFrameSource? source;
                lock (_sync)
                {
                    settings = _settings;
                    source = _source;
                }

                if (source == null)
                    break;

                if (!_device.Connected)
                {
                    _hasPrevious = false;
                    try { await Task.Delay(100, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    continue;
                }

                lastWorkStart = clock.ElapsedMilliseconds;
                try
                {
                    int count = Math.Clamp(settings.LedCount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);

                    // 运行中修改灯珠数/颜色顺序时同步到设备
                    if (_device.LedCount != count)
                        _device.TrySetLedCount(count);
                    if (_device.ColorOrder != settings.ColorOrder)
                        _device.ColorOrder = settings.ColorOrder;

                    if (_raw.Length != count)
                    {
                        _raw = new Color[count];
                        _output = new Color[count];
                        _previous = new Color[count];
                        _hasPrevious = false;
                    }

                    if (source.Render(_raw, settings, token))
                    {
                        ProcessFrame(_raw, _output, settings, count);

                        if (_blackout)
                            Array.Clear(_output, 0, _output.Length);

                        _device.UpdateColors(_output, update: true);
                        UpdateFps(clock, lastWorkStart);
                        RaiseFrameRendered(_output, _fps);
                    }

                    double serialMs = (6 + 3 * count) * 10.0 * 1000.0 / Math.Max(1, _device.Speed);
                    double targetMs = 1000.0 / Math.Max(1, settings.TargetFps);
                    int spent = (int)(clock.ElapsedMilliseconds - lastWorkStart);
                    int delay = (int)Math.Clamp(Math.Max(serialMs, targetMs) - spent, 1, 500);

                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("LightEngine loop error: " + ex.Message);
                    try { await Task.Delay(100, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        /// <summary>
        /// 帧处理链（顺序与主流灯控软件一致）：
        /// 饱和度(Vibrance) → 色相偏移 → 亮度 → Gamma → RGB 通道增益 → 黑场阈值 → 最小亮度下限 → 时间平滑
        /// </summary>
        private void ProcessFrame(Color[] src, Color[] dst, SamplingSettings s, int count)
        {
            double gamma = Math.Max(0.01, s.Gamma);
            bool applyGamma = Math.Abs(gamma - 1.0) > 0.001;
            double brightness = s.Brightness;
            double smooth = _hasPrevious ? s.Smoothing : 0.0;
            int blackThreshold = s.BlackThreshold;
            int minBrightness = s.MinBrightness;
            float satFactor = s.SaturationFactor;
            bool applySat = Math.Abs(satFactor - 1f) > 0.001f;
            double hueShift = s.HueShift;
            bool applyHue = Math.Abs(hueShift) > 0.01;
            bool applyHsl = applySat || applyHue;
            double gainR = s.GainR;
            double gainG = s.GainG;
            double gainB = s.GainB;

            for (int i = 0; i < count; i++)
            {
                var c = src[i];
                double r = c.R / 255.0;
                double g = c.G / 255.0;
                double b = c.B / 255.0;

                // 1. 饱和度 / 色相
                if (applyHsl)
                {
                    AdjustHsl(r, g, b, applySat ? satFactor : 1f, applyHue ? hueShift : 0.0, out r, out g, out b);
                }

                // 2. 亮度
                if (Math.Abs(brightness - 1.0) > 0.0001)
                {
                    r *= brightness;
                    g *= brightness;
                    b *= brightness;
                }

                // 3. Gamma（数值越大中间调越亮）
                if (applyGamma)
                {
                    r = Math.Pow(Math.Clamp(r, 0.0, 1.0), 1.0 / gamma);
                    g = Math.Pow(Math.Clamp(g, 0.0, 1.0), 1.0 / gamma);
                    b = Math.Pow(Math.Clamp(b, 0.0, 1.0), 1.0 / gamma);
                }

                // 4. RGB 通道增益
                r = Math.Clamp(r * gainR, 0.0, 1.0);
                g = Math.Clamp(g * gainG, 0.0, 1.0);
                b = Math.Clamp(b * gainB, 0.0, 1.0);

                // 5. 黑场阈值
                if (blackThreshold > 0 && Math.Max(r, Math.Max(g, b)) * 255.0 <= blackThreshold)
                {
                    r = g = b = 0;
                }

                // 6. 最小亮度下限
                if (minBrightness > 0)
                {
                    double minValue = minBrightness / 255.0;
                    if (r < minValue && g < minValue && b < minValue)
                    {
                        r = g = b = minValue;
                    }
                }

                // 7. 时间平滑
                if (smooth > 0.0)
                {
                    var p = _previous[i];
                    double keep = smooth;
                    double add = 1.0 - smooth;
                    r = p.R / 255.0 * keep + r * add;
                    g = p.G / 255.0 * keep + g * add;
                    b = p.B / 255.0 * keep + b * add;
                }

                var result = Color.FromArgb(
                    255,
                    (int)Math.Round(Math.Clamp(r, 0.0, 1.0) * 255.0),
                    (int)Math.Round(Math.Clamp(g, 0.0, 1.0) * 255.0),
                    (int)Math.Round(Math.Clamp(b, 0.0, 1.0) * 255.0));

                dst[i] = result;
                _previous[i] = result;
            }

            _hasPrevious = true;
        }

        private static void AdjustHsl(double r, double g, double b, double saturationMultiplier, double hueShiftDegrees,
            out double outR, out double outG, out double outB)
        {
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double l = (max + min) / 2.0;
            double h = 0.0;
            double sat = 0.0;

            if (max - min > 1e-9)
            {
                double d = max - min;
                sat = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

                if (max == r)
                    h = (g - b) / d + (g < b ? 6.0 : 0.0);
                else if (max == g)
                    h = (b - r) / d + 2.0;
                else
                    h = (r - g) / d + 4.0;

                h *= 60.0;
            }

            sat = Math.Clamp(sat * saturationMultiplier, 0.0, 1.0);
            h = (h + hueShiftDegrees) % 360.0;
            if (h < 0)
                h += 360.0;

            if (sat <= 1e-9)
            {
                outR = outG = outB = l;
                return;
            }

            double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * sat;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = l - c / 2.0;

            double rr = 0, gg = 0, bb = 0;
            switch ((int)(h / 60.0))
            {
                case 0: rr = c; gg = x; break;
                case 1: rr = x; gg = c; break;
                case 2: gg = c; bb = x; break;
                case 3: gg = x; bb = c; break;
                case 4: rr = x; bb = c; break;
                default: rr = c; bb = x; break;
            }

            outR = rr + m;
            outG = gg + m;
            outB = bb + m;
        }

        private void UpdateFps(Stopwatch clock, long lastWorkStart)
        {
            if (lastWorkStart <= 0)
                return;

            double dt = clock.ElapsedMilliseconds - lastWorkStart;
            _fps = dt > 0.5 ? 1000.0 / dt : 1000.0;
        }

        private void RaiseFrameRendered(Color[] colors, double fps)
        {
            try
            {
                FrameRendered?.Invoke(this, new LightFrameEventArgs(colors, fps));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("FrameRendered handler error: " + ex.Message);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Stop();
        }
    }
}
