using SyncLight.Models;
using SyncLight.Services.ScreenCapture;
using System.Drawing;
using System.Windows.Forms;

namespace SyncLight.Common
{
    /// <summary>
    /// 屏幕边缘取色：
    /// - 通过 ScreenCaptureSession 只截取需要的边缘条带（优先 DXGI，失败自动回退 GDI）
    /// - 可选自动检测并跳过上下/左右黑边（全屏视频、游戏的 letterbox / pillarbox）
    /// - 按灯珠数量与布局把条带像素采样为灯珠颜色
    /// </summary>
    public class ScreenEdgeColor : IDisposable
    {
        private readonly object _sync = new();
        private bool _disposed;

        // 屏幕与捕获会话状态
        private string _screenKey = string.Empty;
        private Screen? _screen;
        private Rectangle _sessionBounds;
        private ScreenCaptureSession? _session;

        // 每条边的条带缓冲（以 ScreenEdge 枚举值索引）
        private readonly byte[]?[] _stripBuffers = new byte[]?[4];
        private readonly int[] _stripWidths = new int[4];
        private readonly int[] _stripHeights = new int[4];
        private readonly int[] _stripStrides = new int[4];
        private string _appliedGeometryKey = string.Empty;

        // 黑边探测状态
        private const int ProbeIntervalMs = 600;
        private const int ProbeCount = 6;
        private readonly byte[][] _probeBuffers = new byte[ProbeCount][];
        private int[] _probeStrides = new int[ProbeCount];
        private string _probeGeometryKey = string.Empty;
        private bool _probeValid;
        private long _lastProbeTick;
        private bool _barsValid;
        private (int Top, int Bottom, int Left, int Right) _bars;

        private static readonly ScreenEdge[] EdgeOrder =
        {
            ScreenEdge.Right, ScreenEdge.Top, ScreenEdge.Left, ScreenEdge.Bottom
        };

        public string CaptureBackend => _session?.BackendName ?? "None";

        /// <summary>
        /// 按取样配置把灯珠颜色写入 destination（至少需要 settings.LedCount 个元素）。
        /// </summary>
        public void FillScreenColors(SamplingSettings settings, Color[] destination)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            var cfg = settings.Clone();
            cfg.Normalize();

            var screen = ResolveScreen(cfg.ScreenDeviceName);
            var bounds = screen.Bounds;
            int screenWidth = bounds.Width;
            int screenHeight = bounds.Height;
            if (screenWidth <= 0 || screenHeight <= 0)
                return;

            lock (_sync)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(ScreenEdgeColor));

                if (_screen == null || !string.Equals(_screenKey, screen.DeviceName, StringComparison.OrdinalIgnoreCase) ||
                    _sessionBounds != bounds)
                {
                    ResetScreenState(screen);
                }

                int maxInset = Math.Max(0, Math.Min(screenWidth, screenHeight) - 1);
                int edgeOffset = Math.Clamp(cfg.EdgeOffset, 0, maxInset);

                // 黑边检测（低频刷新，结果有缓存）
                if (cfg.AutoCropBlackBars)
                {
                    if (!_barsValid || Environment.TickCount64 - _lastProbeTick >= ProbeIntervalMs)
                        DetectBlackBars(cfg, screenWidth, screenHeight);
                }
                else if (_barsValid)
                {
                    _barsValid = false;
                    _bars = default;
                }

                var bars = _barsValid ? _bars : default;
                int maxVerticalInset = Math.Max(0, screenHeight / 2 - 1);
                int maxHorizontalInset = Math.Max(0, screenWidth / 2 - 1);
                int topInset = Math.Clamp(bars.Top + edgeOffset, 0, maxVerticalInset);
                int bottomInset = Math.Clamp(bars.Bottom + edgeOffset, 0, maxVerticalInset);
                int leftInset = Math.Clamp(bars.Left + edgeOffset, 0, maxHorizontalInset);
                int rightInset = Math.Clamp(bars.Right + edgeOffset, 0, maxHorizontalInset);
                int depth = Math.Clamp(cfg.SampleDepth, 1, Math.Max(1, Math.Min(screenWidth, screenHeight) - edgeOffset));

                var plan = LayoutCalculator.Build(cfg, screenWidth, screenHeight);
                bool needTop = false, needRight = false, needBottom = false, needLeft = false;
                foreach (var segment in plan)
                {
                    switch (segment.Edge)
                    {
                        case ScreenEdge.Top: needTop = true; break;
                        case ScreenEdge.Right: needRight = true; break;
                        case ScreenEdge.Bottom: needBottom = true; break;
                        case ScreenEdge.Left: needLeft = true; break;
                    }
                }

                var rects = new List<Rectangle>(4);
                var buffers = new List<byte[]>(4);
                var edges = new List<ScreenEdge>(4);

                foreach (var edge in EdgeOrder)
                {
                    bool needed = edge switch
                    {
                        ScreenEdge.Top => needTop,
                        ScreenEdge.Right => needRight,
                        ScreenEdge.Bottom => needBottom,
                        _ => needLeft
                    };
                    if (!needed)
                        continue;

                    Rectangle rect;
                    switch (edge)
                    {
                        case ScreenEdge.Top:
                            rect = new Rectangle(0, topInset, screenWidth, Math.Max(1, Math.Min(depth, screenHeight - topInset)));
                            break;
                        case ScreenEdge.Bottom:
                        {
                            int height = Math.Max(1, Math.Min(depth, screenHeight - bottomInset));
                            rect = new Rectangle(0, Math.Max(0, screenHeight - bottomInset - height), screenWidth, height);
                            break;
                        }
                        case ScreenEdge.Left:
                            rect = new Rectangle(leftInset, 0, Math.Max(1, Math.Min(depth, screenWidth - leftInset)), screenHeight);
                            break;
                        default:
                        {
                            int width = Math.Max(1, Math.Min(depth, screenWidth - rightInset));
                            rect = new Rectangle(Math.Max(0, screenWidth - rightInset - width), 0, width, screenHeight);
                            break;
                        }
                    }

                    int required = rect.Width * rect.Height * 4;
                    ref byte[]? buffer = ref _stripBuffers[(int)edge];
                    if (buffer == null || buffer.Length < required)
                        buffer = new byte[required];

                    rects.Add(rect);
                    buffers.Add(buffer);
                    edges.Add(edge);
                }

                if (rects.Count == 0)
                    return;

                string geometryKey = $"{screenWidth}x{screenHeight}|{topInset},{bottomInset},{leftInset},{rightInset}|{depth}|{(needTop ? 1 : 0)}{(needRight ? 1 : 0)}{(needBottom ? 1 : 0)}{(needLeft ? 1 : 0)}";
                bool geometryChanged = geometryKey != _appliedGeometryKey;

                _session ??= new ScreenCaptureSession(screen);
                var outcome = _session.Capture(rects, buffers, geometryChanged ? 40 : 0, out var strides);
                if (outcome == CaptureOutcome.Failed)
                {
                    DisposeSession();
                    return;
                }

                if (outcome == CaptureOutcome.Success)
                {
                    for (int i = 0; i < edges.Count; i++)
                    {
                        int index = (int)edges[i];
                        _stripWidths[index] = rects[i].Width;
                        _stripHeights[index] = rects[i].Height;
                        _stripStrides[index] = strides[i];
                    }
                    _appliedGeometryKey = geometryKey;
                }
                else if (geometryChanged)
                {
                    // 桌面静止时 DXGI 不会立刻给新帧：重置捕获会话，下一帧重新初始化即可拿到最新画面
                    _session?.Reset();
                    return;
                }

                int ledCount = Math.Min(cfg.LedCount, destination.Length);
                foreach (var segment in plan)
                {
                    int edgeIndex = (int)segment.Edge;
                    byte[]? data = _stripBuffers[edgeIndex];
                    if (data == null || _stripWidths[edgeIndex] <= 0 || _stripHeights[edgeIndex] <= 0)
                        continue;

                    int stride = _stripStrides[edgeIndex];
                    int width = _stripWidths[edgeIndex];
                    int height = _stripHeights[edgeIndex];

                    for (int local = 0; local < segment.Count; local++)
                    {
                        int ledIndex = segment.LedStart + local;
                        if (ledIndex >= ledCount)
                            break;

                        double ratio = LayoutCalculator.GetRatio(segment, local);
                        destination[ledIndex] = SampleFromBuffer(data, stride, segment.Edge, ratio, width, height);
                    }
                }
            }
        }

        /// <summary>
        /// 兼容旧接口：返回按灯珠顺序排列的颜色列表
        /// </summary>
        public List<Color> GetScreenColor(SamplingSettings settings)
        {
            var cfg = settings.Clone();
            cfg.Normalize();
            var colors = new Color[cfg.LedCount];
            FillScreenColors(cfg, colors);
            return colors.ToList();
        }

        private void ResetScreenState(Screen screen)
        {
            DisposeSession();
            _screen = screen;
            _screenKey = screen.DeviceName;
            _sessionBounds = screen.Bounds;
            Array.Clear(_stripBuffers, 0, _stripBuffers.Length);
            Array.Clear(_stripWidths, 0, _stripWidths.Length);
            Array.Clear(_stripHeights, 0, _stripHeights.Length);
            Array.Clear(_stripStrides, 0, _stripStrides.Length);
            _appliedGeometryKey = string.Empty;
            _probeGeometryKey = string.Empty;
            _probeValid = false;
            _barsValid = false;
            _bars = default;
            _lastProbeTick = 0;
        }

        private void DisposeSession()
        {
            try { _session?.Dispose(); } catch { /* ignored */ }
            _session = null;
        }

        #region 黑边检测

        private void DetectBlackBars(SamplingSettings cfg, int screenWidth, int screenHeight)
        {
            if (_session == null || _screen == null)
                return;

            // 3 条竖直探测线 + 3 条水平探测线
            var rects = new List<Rectangle>(ProbeCount);
            int[] xs = { Math.Max(1, screenWidth / 4), Math.Max(1, screenWidth / 2), Math.Max(1, screenWidth * 3 / 4) };
            int[] ys = { Math.Max(1, screenHeight / 4), Math.Max(1, screenHeight / 2), Math.Max(1, screenHeight * 3 / 4) };
            for (int i = 0; i < 3; i++)
                rects.Add(new Rectangle(Math.Min(xs[i], screenWidth - 1), 0, 1, screenHeight));
            for (int i = 0; i < 3; i++)
                rects.Add(new Rectangle(0, Math.Min(ys[i], screenHeight - 1), screenWidth, 1));

            var buffers = new List<byte[]>(ProbeCount);
            for (int i = 0; i < ProbeCount; i++)
            {
                int required = rects[i].Width * rects[i].Height * 4;
                if (_probeBuffers[i] == null || _probeBuffers[i].Length < required)
                    _probeBuffers[i] = new byte[required];
                buffers.Add(_probeBuffers[i]);
            }

            string probeKey = $"{screenWidth}x{screenHeight}";
            bool firstProbe = _probeGeometryKey != probeKey || !_probeValid;
            var outcome = _session.Capture(rects, buffers, firstProbe ? 40 : 0, out var strides);
            _lastProbeTick = Environment.TickCount64;

            if (outcome == CaptureOutcome.Success)
            {
                _probeStrides = strides;
                _probeGeometryKey = probeKey;
                _probeValid = true;
            }
            else if (outcome == CaptureOutcome.NoChange && _probeValid && _probeGeometryKey == probeKey)
            {
                // 桌面静止，复用上次探测数据
            }
            else
            {
                return;
            }

            int level = cfg.BlackBarLevel;
            int limitY = Math.Max(1, (int)(screenHeight * 0.4));
            int limitX = Math.Max(1, (int)(screenWidth * 0.4));

            int top = 0;
            while (top < limitY && VerticalProbesBlack(top, level))
                top++;
            if (top >= limitY)
                top = 0;

            int bottom = 0;
            while (bottom < limitY && VerticalProbesBlack(screenHeight - 1 - bottom, level))
                bottom++;
            if (bottom >= limitY)
                bottom = 0;

            int left = 0;
            while (left < limitX && HorizontalProbesBlack(left, level))
                left++;
            if (left >= limitX)
                left = 0;

            int right = 0;
            while (right < limitX && HorizontalProbesBlack(screenWidth - 1 - right, level))
                right++;
            if (right >= limitX)
                right = 0;

            // 防止裁掉超过 80% 的画面
            if (top + bottom > screenHeight * 0.8)
            {
                top = 0;
                bottom = 0;
            }
            if (left + right > screenWidth * 0.8)
            {
                left = 0;
                right = 0;
            }

            _bars = (top, bottom, left, right);
            _barsValid = true;
        }

        private bool VerticalProbesBlack(int y, int level)
        {
            for (int i = 0; i < 3; i++)
            {
                var buffer = _probeBuffers[i];
                int stride = _probeStrides[i];
                int idx = y * stride;
                if (idx + 2 >= buffer.Length)
                    return false;
                if (buffer[idx] > level || buffer[idx + 1] > level || buffer[idx + 2] > level)
                    return false;
            }
            return true;
        }

        private bool HorizontalProbesBlack(int x, int level)
        {
            for (int i = 3; i < 6; i++)
            {
                var buffer = _probeBuffers[i];
                int idx = x * 4;
                if (idx + 2 >= buffer.Length)
                    return false;
                if (buffer[idx] > level || buffer[idx + 1] > level || buffer[idx + 2] > level)
                    return false;
            }
            return true;
        }

        #endregion

        private static Color SampleFromBuffer(byte[] buffer, int stride, ScreenEdge edge, double ratio, int width, int height)
        {
            int r = 0, g = 0, b = 0, n = 0;
            bool horizontal = edge is ScreenEdge.Top or ScreenEdge.Bottom;

            if (horizontal)
            {
                int x = Math.Clamp((int)Math.Round(ratio * (width - 1)), 0, width - 1);
                for (int dy = 0; dy < height; dy++)
                {
                    int idx = dy * stride + x * 4;
                    if (idx + 2 >= buffer.Length)
                        break;
                    b += buffer[idx];
                    g += buffer[idx + 1];
                    r += buffer[idx + 2];
                    n++;
                }
            }
            else
            {
                int y = Math.Clamp((int)Math.Round(ratio * (height - 1)), 0, height - 1);
                for (int dx = 0; dx < width; dx++)
                {
                    int idx = y * stride + dx * 4;
                    if (idx + 2 >= buffer.Length)
                        break;
                    b += buffer[idx];
                    g += buffer[idx + 1];
                    r += buffer[idx + 2];
                    n++;
                }
            }

            if (n == 0)
                return Color.Black;

            return Color.FromArgb(255, r / n, g / n, b / n);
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

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;
                _disposed = true;
                DisposeSession();
            }
        }
    }
}
