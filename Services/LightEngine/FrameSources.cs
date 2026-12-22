using System.Diagnostics;
using System.Drawing;
using SyncLight.Common;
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
            var colors = _sampler.GetScreenColor(settings);
            int count = Math.Min(buffer.Length, colors.Count);
            for (int i = 0; i < count; i++)
                buffer[i] = colors[i];
            return count > 0;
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
    /// 拾音律动帧源：按麦克风音量点亮一条音量柱（绿 → 黄 → 红）。
    /// </summary>
    public sealed class MicSyncSource : IFrameSource, IDisposable
    {
        private readonly AudioLevelMonitor _monitor = new();
        private double _display;

        public MicSyncSource()
        {
            _monitor.Start();
        }

        public bool Started => _monitor.IsRunning;

        public bool Render(Color[] buffer, SamplingSettings settings, CancellationToken token)
        {
            double level = Math.Clamp(_monitor.Level * settings.MicGain, 0.0, 1.0);

            // 起音快、回落慢，避免灯光抖动
            _display = level > _display
                ? _display * 0.4 + level * 0.6
                : _display * 0.88 + level * 0.12;

            int count = buffer.Length;
            int lit = (int)Math.Round(Math.Clamp(_display, 0.0, 1.0) * count);
            for (int i = 0; i < count; i++)
            {
                if (i < lit)
                {
                    double p = count > 1 ? (double)i / (count - 1) : 0.0;
                    byte r = (byte)(255 * Math.Clamp(p * 2.0, 0, 1));
                    byte g = (byte)(255 * Math.Clamp(2.0 - p * 2.0, 0, 1));
                    buffer[i] = Color.FromArgb(255, r, g, 30);
                }
                else
                {
                    buffer[i] = Color.FromArgb(255, 8, 8, 8);
                }
            }
            return true;
        }

        public void Dispose()
        {
            _monitor.Dispose();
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
}
