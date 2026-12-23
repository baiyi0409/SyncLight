using System.Diagnostics;
using System.Drawing;
using SyncLight.Common;
using SyncLight.Enums;
using SyncLight.Models;

namespace SyncLight.Services.LightEngine
{
    /// <summary>
    /// 屏幕追光帧源：每次渲染从选定屏幕边缘取色。
    /// </summary>
    public sealed class ScreenSyncSource : IFrameSource
    {
        private readonly ScreenEdgeColor _sampler;

        public ScreenSyncSource(ScreenEdgeColor sampler)
        {
            _sampler = sampler;
        }

        public bool Render(Color[] buffer, SamplingSettings settings, CancellationToken token)
        {
            _sampler.FillScreenColors(settings, buffer);
            return buffer.Length > 0;
        }
    }

    /// <summary>
    /// 纯色帧源：颜色可在运行中修改。
    /// </summary>
    public sealed class SolidColorSource : IFrameSource
    {
        private readonly object _sync = new();
        private Color _color;

        public SolidColorSource(Color color)
        {
            _color = color;
        }

        public void SetColor(Color color)
        {
            lock (_sync)
                _color = color;
        }

        public bool Render(Color[] buffer, SamplingSettings settings, CancellationToken token)
        {
            Color color;
            lock (_sync)
                color = _color;
            Array.Fill(buffer, color);
            return true;
        }
    }

    /// <summary>
    /// 灯带映射测试图案：起点(index 0)红色、终点蓝色，白色光点沿灯带方向移动。
    /// 用于确认物理灯带的起点位置与粘贴方向。
    /// </summary>
    public sealed class MappingTestSource : IFrameSource
    {
        private static readonly Color Dim = Color.FromArgb(255, 16, 16, 24);
        private readonly Stopwatch _watch = Stopwatch.StartNew();

        public bool Render(Color[] buffer, SamplingSettings settings, CancellationToken token)
        {
            int count = buffer.Length;
            Array.Fill(buffer, Dim);
            if (count > 0)
                buffer[0] = Color.Red;
            if (count > 1)
                buffer[count - 1] = Color.Blue;

            if (count > 2)
            {
                int pos = (int)(_watch.ElapsedMilliseconds / 35 % count);
                if (pos > 0 && pos < count - 1)
                    buffer[pos] = Color.White;
            }
            return true;
        }
    }

    /// <summary>
    /// 色彩校准帧源：按灯带物理顺序均分为 4 段，依次输出 红 / 绿 / 蓝 / 白，
    /// 让灯带颜色照到墙上后便于肉眼比对和调整颜色参数。
    /// </summary>
    public sealed class CalibrationSource : IFrameSource
    {
        public static readonly Color[] ZoneColors =
        {
            Color.FromArgb(255, 255, 0, 0),
            Color.FromArgb(255, 0, 255, 0),
            Color.FromArgb(255, 0, 0, 255),
            Color.FromArgb(255, 255, 255, 255)
        };

        public bool Render(Color[] buffer, SamplingSettings settings, CancellationToken token)
        {
            int count = buffer.Length;
            for (int i = 0; i < count; i++)
            {
                int zone = Math.Min(3, i * 4 / count);
                buffer[i] = ZoneColors[zone];
            }
            return true;
        }
    }

    /// <summary>
    /// 声光律动帧源：基于系统声音（WASAPI 回环）或麦克风的 FFT 频谱/音量/节拍，
    /// 支持多种灯效模式与三种可配置颜色。
    /// </summary>
    public sealed class AudioSyncSource : IFrameSource, IDisposable
    {
        private readonly AudioCaptureEngine _engine = new();
        private readonly float[] _bands = new float[AudioCaptureEngine.BandCount];

        private float[] _tail = Array.Empty<float>();
        private float[] _starPhases = Array.Empty<float>();
        private Random? _random;
        private float _time;
        private float _peakPos;
        private float _peakHold;
        private float _flash;
        private float _cometHead;

        public AudioSyncSource(AudioSourceMode sourceMode)
        {
            Started = _engine.Start(sourceMode);
        }

        public bool Started { get; }

        public bool Render(Color[] buffer, SamplingSettings settings, CancellationToken token)
        {
            _engine.Snapshot(_bands, out float volume, out bool beat, out float dt);

            volume = Math.Clamp(volume * (float)settings.MicGain, 0f, 1f);
            dt = Math.Clamp(dt, 0.001f, 0.1f);
            _time += dt;

            Color c1 = ParseHex(settings.AudioColor1, Color.FromArgb(255, 53, 167, 255));
            Color c2 = ParseHex(settings.AudioColor2, Color.FromArgb(255, 155, 107, 255));
            Color c3 = ParseHex(settings.AudioColor3, Color.FromArgb(255, 255, 107, 107));

            int count = buffer.Length;
            if (count <= 0)
                return true;

            switch (settings.AudioMode)
            {
                case AudioEffectMode.EnergyPulse:
                    RenderEnergyPulse(buffer, count, volume);
                    break;

                case AudioEffectMode.Heartbeat:
                    RenderHeartbeat(buffer, count, volume, beat, dt, c1, c3);
                    break;

                case AudioEffectMode.SpectrumFlow:
                    RenderSpectrumFlow(buffer, count, c1, c2, c3, dt);
                    break;

                case AudioEffectMode.CometRain:
                    RenderCometRain(buffer, count, volume, beat, dt, c1, c2, c3);
                    break;

                case AudioEffectMode.StarTwinkle:
                    RenderStarTwinkle(buffer, count, volume, beat, dt, c1, c2, c3);
                    break;

                default:
                    RenderSpectrumBars(buffer, count, volume, dt, c1, c2, c3);
                    break;
            }

            return true;
        }

        /// <summary>
        /// 频谱律动：经典 VU 音量柱 + 峰值保持，三色渐变。
        /// </summary>
        private void RenderSpectrumBars(Color[] buffer, int count, float volume, float dt, Color c1, Color c2, Color c3)
        {
            float lit = volume * count;

            if (lit > _peakPos)
            {
                _peakPos = lit;
                _peakHold = 0.35f;
            }
            else
            {
                _peakHold -= dt;
                if (_peakHold <= 0f)
                    _peakPos = Math.Max(0f, _peakPos - dt * count * 0.7f);
            }

            Color dim = Color.FromArgb(255, 10, 10, 14);
            for (int i = 0; i < count; i++)
            {
                if (i < lit)
                {
                    double t = count > 1 ? (double)i / (count - 1) : 0.5;
                    Color c = t < 0.5
                        ? Lerp(c1, c2, t * 2.0)
                        : Lerp(c2, c3, (t - 0.5) * 2.0);
                    buffer[i] = c;
                }
                else if (i == (int)_peakPos - 1 && _peakPos > 1f)
                {
                    buffer[i] = c3;
                }
                else
                {
                    buffer[i] = dim;
                }
            }
        }

        /// <summary>
        /// 能量脉冲：随音量呼吸旋转的彩虹。
        /// </summary>
        private void RenderEnergyPulse(Color[] buffer, int count, float volume)
        {
            float v = Math.Min(1f, volume * 1.2f);
            float hueOffset = volume * 270f;
            for (int i = 0; i < count; i++)
            {
                float hue = (i * (360f / count) + hueOffset) % 360f;
                var (r, g, b) = HsvToRgb(hue, 0.9f, v);
                buffer[i] = Color.FromArgb(255, r, g, b);
            }
        }

        /// <summary>
        /// 节拍心跳：节拍瞬间闪亮，随后缓慢回落。
        /// </summary>
        private void RenderHeartbeat(Color[] buffer, int count, float volume, bool beat, float dt, Color c1, Color c3)
        {
            if (beat)
                _flash = 1f;
            _flash = Math.Max(0f, _flash - dt * 4.2f);

            float intensity = Math.Min(1f, volume * 0.65f + _flash);
            float pulse = 0.85f + 0.15f * (float)Math.Sin(_time * 3.0);
            Color baseColor = Lerp(c1, c3, _flash);
            for (int i = 0; i < count; i++)
            {
                double edge = 1.0 - Math.Abs((double)i / Math.Max(1, count - 1) - 0.5) * 0.6;
                double k = intensity * pulse * edge;
                buffer[i] = Color.FromArgb(255,
                    (int)Math.Clamp(baseColor.R * k, 0, 255),
                    (int)Math.Clamp(baseColor.G * k, 0, 255),
                    (int)Math.Clamp(baseColor.B * k, 0, 255));
            }
        }

        /// <summary>
        /// 频谱流动：每个位置对应一个频段，三色渐变随时间流动。
        /// </summary>
        private void RenderSpectrumFlow(Color[] buffer, int count, Color c1, Color c2, Color c3, float dt)
        {
            float phase = (_time * 0.25f) % 1f;
            for (int i = 0; i < count; i++)
            {
                float bandValue = SampleBand(i, count);
                float energy = Math.Min(1f, bandValue * 1.15f);

                double t = ((double)i / Math.Max(1, count - 1) + phase) % 1.0;
                Color c = t < 0.5 ? Lerp(c1, c2, t * 2.0) : Lerp(c2, c3, (t - 0.5) * 2.0);

                buffer[i] = Color.FromArgb(255,
                    (int)Math.Clamp(c.R * energy, 0, 255),
                    (int)Math.Clamp(c.G * energy, 0, 255),
                    (int)Math.Clamp(c.B * energy, 0, 255));
            }
        }

        /// <summary>
        /// 流星坠落：节拍触发一颗沿灯带滑落的彗星，带拖尾。
        /// </summary>
        private void RenderCometRain(Color[] buffer, int count, float volume, bool beat, float dt, Color c1, Color c2, Color c3)
        {
            if (_tail.Length != count)
                _tail = new float[count];

            float decay = (float)Math.Exp(-dt * 3.2);
            for (int i = 0; i < count; i++)
                _tail[i] *= decay;

            if (beat && _cometHead <= 0f)
                _cometHead = 0.001f;
            else if (beat && _cometHead > count * 0.35f)
                _cometHead = 0.001f;

            if (_cometHead > 0f)
            {
                _cometHead += dt * count * (0.55f + volume * 0.9f);
                int pos = (int)_cometHead;
                if (pos >= count)
                {
                    _cometHead = 0f;
                }
                else
                {
                    _tail[pos] = 1f;
                    if (pos - 1 >= 0)
                        _tail[pos - 1] = Math.Max(_tail[pos - 1], 0.65f);
                }
            }

            Color dim = Color.FromArgb(255, 6, 6, 10);
            for (int i = 0; i < count; i++)
            {
                float brightness = _tail[i];
                if (brightness <= 0.02f)
                {
                    buffer[i] = dim;
                    continue;
                }

                double t = count > 1 ? (double)i / (count - 1) : 0.5;
                Color trail = t < 0.5 ? Lerp(c1, c2, t * 2.0) : Lerp(c2, c3, (t - 0.5) * 2.0);
                Color c = Lerp(trail, c3, brightness * 0.3);
                buffer[i] = Color.FromArgb(255,
                    (int)Math.Clamp(c.R * brightness, 0, 255),
                    (int)Math.Clamp(c.G * brightness, 0, 255),
                    (int)Math.Clamp(c.B * brightness, 0, 255));
            }
        }

        /// <summary>
        /// 星点闪烁：跟随频谱明暗闪烁的星星，节拍时整体提亮。
        /// </summary>
        private void RenderStarTwinkle(Color[] buffer, int count, float volume, bool beat, float dt, Color c1, Color c2, Color c3)
        {
            if (_starPhases.Length != count)
            {
                _random ??= new Random();
                _starPhases = new float[count];
                for (int i = 0; i < count; i++)
                    _starPhases[i] = (float)_random.NextDouble() * 6.2832f;
            }

            if (beat)
                _flash = 1f;
            _flash = Math.Max(0f, _flash - dt * 2.5f);

            for (int i = 0; i < count; i++)
            {
                float bandValue = SampleBand(i, count);
                float twinkle = 0.35f + 0.65f * (float)Math.Pow((Math.Sin(_time * 2.2f + _starPhases[i]) + 1.0) * 0.5, 2.5);
                float brightness = Math.Clamp(twinkle * (0.35f + bandValue * 1.1f + volume * 0.25f) + _flash * 0.35f, 0f, 1f);

                double t = count > 1 ? (double)i / (count - 1) : 0.5;
                Color c = t < 0.5 ? Lerp(c1, c2, t * 2.0) : Lerp(c2, c3, (t - 0.5) * 2.0);

                buffer[i] = Color.FromArgb(255,
                    (int)Math.Clamp(c.R * brightness, 0, 255),
                    (int)Math.Clamp(c.G * brightness, 0, 255),
                    (int)Math.Clamp(c.B * brightness, 0, 255));
            }
        }

        private float SampleBand(int ledIndex, int ledCount)
        {
            if (ledCount <= 1)
                return _bands[AudioCaptureEngine.BandCount / 2];

            double pos = (double)ledIndex / (ledCount - 1) * (AudioCaptureEngine.BandCount - 1);
            int b0 = Math.Clamp((int)pos, 0, AudioCaptureEngine.BandCount - 1);
            int b1 = Math.Min(b0 + 1, AudioCaptureEngine.BandCount - 1);
            float frac = (float)(pos - b0);
            return _bands[b0] * (1f - frac) + _bands[b1] * frac;
        }

        private static Color Lerp(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return Color.FromArgb(255,
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        private static (byte R, byte G, byte B) HsvToRgb(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            float c = v * s;
            float x = c * (1f - Math.Abs((h / 60f) % 2f - 1f));
            float m = v - c;
            float r = 0, g = 0, b = 0;
            switch ((int)(h / 60f))
            {
                case 0: r = c; g = x; break;
                case 1: r = x; g = c; break;
                case 2: g = c; b = x; break;
                case 3: g = x; b = c; break;
                case 4: r = x; b = c; break;
                default: r = c; b = x; break;
            }
            return ((byte)Math.Round((r + m) * 255f), (byte)Math.Round((g + m) * 255f), (byte)Math.Round((b + m) * 255f));
        }

        /// <summary>
        /// 解析 #RGB / #RRGGBB / #AARRGGBB 颜色字符串（无字符串分配）
        /// </summary>
        private static Color ParseHex(string? text, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(text))
                return fallback;

            ReadOnlySpan<char> span = text.AsSpan().Trim();
            if (span.Length > 0 && span[0] == '#')
                span = span.Slice(1);

            try
            {
                if (span.Length == 3)
                {
                    int r = HexNibble(span[0]);
                    int g = HexNibble(span[1]);
                    int b = HexNibble(span[2]);
                    if (r < 0 || g < 0 || b < 0)
                        return fallback;
                    return Color.FromArgb(255, r * 17, g * 17, b * 17);
                }

                if (span.Length == 6)
                {
                    if (!TryHexByte(span.Slice(0, 2), out byte r) || !TryHexByte(span.Slice(2, 2), out byte g) ||
                        !TryHexByte(span.Slice(4, 2), out byte b))
                        return fallback;
                    return Color.FromArgb(255, r, g, b);
                }

                if (span.Length == 8)
                {
                    if (!TryHexByte(span.Slice(2, 2), out byte r) || !TryHexByte(span.Slice(4, 2), out byte g) ||
                        !TryHexByte(span.Slice(6, 2), out byte b))
                        return fallback;
                    return Color.FromArgb(255, r, g, b);
                }
            }
            catch
            {
                // 忽略格式错误
            }

            return fallback;
        }

        private static int HexNibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private static bool TryHexByte(ReadOnlySpan<char> span, out byte value)
        {
            value = 0;
            int hi = HexNibble(span[0]);
            int lo = HexNibble(span[1]);
            if (hi < 0 || lo < 0)
                return false;
            value = (byte)((hi << 4) | lo);
            return true;
        }

        public void Dispose()
        {
            _engine.Dispose();
        }
    }
}
