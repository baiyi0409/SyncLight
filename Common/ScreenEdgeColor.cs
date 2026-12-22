using SyncLight.Models;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SyncLight.Common
{
    /// <summary>
    /// 屏幕边缘取色：只截取所选屏幕四周的窄条带，按灯珠数量分配每条边的灯珠并逐颗取样。
    /// </summary>
    public class ScreenEdgeColor : IDisposable
    {
        private readonly object _sync = new();
        private readonly Dictionary<ScreenEdge, StripBuffer> _buffers = new();
        private bool _disposed;

        /// <summary>
        /// 每条边复用的位图缓冲，避免每帧重复分配
        /// </summary>
        private sealed class StripBuffer : IDisposable
        {
            public Bitmap? Bitmap;
            public Graphics? Graphics;
            public byte[] Pixels = Array.Empty<byte>();
            public int Width;
            public int Height;
            public int Stride;

            public void EnsureSize(int width, int height)
            {
                if (Bitmap != null && Width == width && Height == height)
                    return;

                Dispose();
                Width = width;
                Height = height;
                Bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                Graphics = Graphics.FromImage(Bitmap);
            }

            public void Dispose()
            {
                Graphics?.Dispose();
                Bitmap?.Dispose();
                Graphics = null;
                Bitmap = null;
            }
        }

        /// <summary>
        /// 按取样配置获取一圈灯珠颜色。返回的颜色数量等于 settings.LedCount。
        /// 布局顺序由 <see cref="LayoutCalculator"/> 决定。
        /// </summary>
        public List<Color> GetScreenColor(SamplingSettings settings)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            // 快照一份，避免调用方在取样过程中修改参数
            var cfg = settings.Clone();
            cfg.Normalize();

            var screen = ResolveScreen(cfg.ScreenDeviceName);
            var bounds = screen.Bounds;
            int screenWidth = bounds.Width;
            int screenHeight = bounds.Height;

            int maxInset = Math.Max(0, Math.Min(screenWidth, screenHeight) - 1);
            int offset = Math.Clamp(cfg.EdgeOffset, 0, maxInset);
            int maxDepth = Math.Max(1, Math.Min(screenWidth, screenHeight) - offset);
            int depth = Math.Clamp(cfg.SampleDepth, 1, maxDepth);

            var segments = LayoutCalculator.Build(cfg, screenWidth, screenHeight);

            lock (_sync)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(ScreenEdgeColor));

                var colors = new Color[cfg.LedCount];
                foreach (var segment in segments)
                {
                    if (segment.Count <= 0)
                        continue;

                    // 每条边只截一次图，然后从缓冲里给该段的灯珠取样
                    var buffer = CaptureEdge(segment.Edge, bounds, screenWidth, screenHeight, offset, depth);

                    for (int local = 0; local < segment.Count; local++)
                    {
                        int ledIndex = segment.LedStart + local;
                        if (ledIndex >= colors.Length)
                            break;

                        double ratio = LayoutCalculator.GetRatio(segment, local);
                        colors[ledIndex] = SampleFromBuffer(buffer, segment.Edge, ratio, cfg.SaturationFactor);
                    }
                }

                return colors.ToList();
            }
        }

        private StripBuffer CaptureEdge(ScreenEdge edge, Rectangle bounds, int screenWidth, int screenHeight,
            int offset, int depth)
        {
            int srcX, srcY, stripWidth, stripHeight;
            switch (edge)
            {
                case ScreenEdge.Top:
                    srcX = bounds.X;
                    srcY = bounds.Y + offset;
                    stripWidth = screenWidth;
                    stripHeight = Math.Min(depth, screenHeight - offset);
                    break;
                case ScreenEdge.Bottom:
                    srcX = bounds.X;
                    srcY = bounds.Y + screenHeight - offset - depth;
                    stripWidth = screenWidth;
                    stripHeight = Math.Min(depth, screenHeight - offset);
                    break;
                case ScreenEdge.Left:
                    srcX = bounds.X + offset;
                    srcY = bounds.Y;
                    stripWidth = Math.Min(depth, screenWidth - offset);
                    stripHeight = screenHeight;
                    break;
                default: // Right
                    srcX = bounds.X + screenWidth - offset - depth;
                    srcY = bounds.Y;
                    stripWidth = Math.Min(depth, screenWidth - offset);
                    stripHeight = screenHeight;
                    break;
            }

            return Capture(edge, srcX, srcY, stripWidth, stripHeight);
        }

        private static Color SampleFromBuffer(StripBuffer buffer, ScreenEdge edge, double ratio, float saturationFactor)
        {
            int r = 0, g = 0, b = 0, n = 0;
            bool horizontal = edge is ScreenEdge.Top or ScreenEdge.Bottom;

            if (horizontal)
            {
                int x = Math.Clamp((int)Math.Round(ratio * (buffer.Width - 1)), 0, buffer.Width - 1);
                for (int dy = 0; dy < buffer.Height; dy++)
                {
                    int idx = dy * buffer.Stride + x * 4;
                    b += buffer.Pixels[idx];
                    g += buffer.Pixels[idx + 1];
                    r += buffer.Pixels[idx + 2];
                    n++;
                }
            }
            else
            {
                int y = Math.Clamp((int)Math.Round(ratio * (buffer.Height - 1)), 0, buffer.Height - 1);
                for (int dx = 0; dx < buffer.Width; dx++)
                {
                    int idx = y * buffer.Stride + dx * 4;
                    b += buffer.Pixels[idx];
                    g += buffer.Pixels[idx + 1];
                    r += buffer.Pixels[idx + 2];
                    n++;
                }
            }

            if (n == 0)
                return Color.Black;

            var color = Color.FromArgb(255, r / n, g / n, b / n);
            return Math.Abs(saturationFactor - 1f) < 0.001f ? color : AdjustSaturation(color, saturationFactor);
        }

        /// <summary>
        /// 截取一条边带到缓冲位图并拷贝像素数据。调用方需持有 _sync 锁。
        /// </summary>
        private StripBuffer Capture(ScreenEdge edge, int srcX, int srcY, int width, int height)
        {
            if (!_buffers.TryGetValue(edge, out var buffer))
            {
                buffer = new StripBuffer();
                _buffers[edge] = buffer;
            }

            buffer.EnsureSize(width, height);

            try
            {
                buffer.Graphics!.CopyFromScreen(srcX, srcY, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);

                var data = buffer.Bitmap!.LockBits(
                    new Rectangle(0, 0, width, height),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);

                try
                {
                    int stride = Math.Abs(data.Stride);
                    int required = stride * height;
                    if (buffer.Pixels.Length < required)
                        buffer.Pixels = new byte[required];

                    Marshal.Copy(data.Scan0, buffer.Pixels, 0, required);
                    buffer.Stride = stride;
                }
                finally
                {
                    buffer.Bitmap.UnlockBits(data);
                }
            }
            catch (Exception)
            {
                // 截图失败（例如锁屏、显卡驱动异常）时返回黑色，避免读到旧数据或越界
                int stride = Math.Max(buffer.Stride, width * 4);
                int required = stride * height;
                if (buffer.Pixels.Length < required)
                    buffer.Pixels = new byte[required];
                Array.Clear(buffer.Pixels, 0, buffer.Pixels.Length);
                buffer.Stride = stride;
            }

            return buffer;
        }

        private static Screen ResolveScreen(string? deviceName)
        {
            var screens = Screen.AllScreens;
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                var match = screens.FirstOrDefault(s =>
                    string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return match;
            }

            return Screen.PrimaryScreen ?? screens.First();
        }

        /// <summary>
        /// 调整颜色的饱和度。
        /// </summary>
        /// <param name="color">原始颜色</param>
        /// <param name="factor">饱和度系数 (1.0=不变, &gt;1.0=增加, &lt;1.0=降低)</param>
        private static Color AdjustSaturation(Color color, float factor)
        {
            if ((color.R == color.G && color.G == color.B) || color.A == 0)
                return color;

            // 1. RGB 转 HSL
            float r = color.R / 255f;
            float g = color.G / 255f;
            float b = color.B / 255f;

            float max = Math.Max(Math.Max(r, g), b);
            float min = Math.Min(Math.Min(r, g), b);
            float l = (max + min) / 2f;
            float h, s;

            if (max == min)
            {
                h = 0;
                s = 0;
            }
            else
            {
                float d = max - min;
                s = l > 0.5f ? d / (2f - max - min) : d / (max + min);

                if (max == r)
                    h = (g - b) / d + (g < b ? 6f : 0f);
                else if (max == g)
                    h = (b - r) / d + 2f;
                else
                    h = (r - g) / d + 4f;

                h /= 6f;
            }

            // 2. 调整饱和度
            s *= factor;
            if (s > 1f) s = 1f;
            if (s < 0f) s = 0f;

            // 3. HSL 转 RGB
            float rNew, gNew, bNew;

            if (s == 0)
            {
                rNew = gNew = bNew = l;
            }
            else
            {
                float q = l < 0.5f ? l * (1f + s) : l + s - l * s;
                float p = 2f * l - q;

                rNew = HueToRgb(p, q, h + 1f / 3f);
                gNew = HueToRgb(p, q, h);
                bNew = HueToRgb(p, q, h - 1f / 3f);
            }

            return Color.FromArgb(
                color.A,
                Math.Clamp((int)(rNew * 255f + 0.5f), 0, 255),
                Math.Clamp((int)(gNew * 255f + 0.5f), 0, 255),
                Math.Clamp((int)(bNew * 255f + 0.5f), 0, 255));
        }

        private static float HueToRgb(float p, float q, float t)
        {
            if (t < 0f) t += 1f;
            if (t > 1f) t -= 1f;
            if (t < 1f / 6f) return p + (q - p) * 6f * t;
            if (t < 1f / 2f) return q;
            if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
            return p;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;
                _disposed = true;
                foreach (var buffer in _buffers.Values)
                    buffer.Dispose();
                _buffers.Clear();
            }
        }
    }
}
