using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SyncLight.Common;
using SyncLight.Models;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using FontFamily = System.Windows.Media.FontFamily;
using FlowDirection = System.Windows.FlowDirection;
using DColor = System.Drawing.Color;
using WColor = System.Windows.Media.Color;

namespace SyncLight.Services.ScreenRangeOverlay
{
    /// <summary>
    /// 在所选屏幕上叠加显示屏幕追光的采样范围（只读、鼠标穿透，不影响操作）。
    /// </summary>
    public sealed class ScreenRangeOverlay : IDisposable
    {
        private RangeOverlayWindow? _window;

        public bool IsVisible => _window?.IsVisible == true;

        public void Show(SamplingSettings settings)
        {
            var screen = ResolveScreen(settings.ScreenDeviceName);
            var bounds = screen.Bounds;

            if (_window == null)
            {
                _window = new RangeOverlayWindow();
                _window.UpdateContent(settings, bounds);
                _window.Show();
            }
            else
            {
                _window.UpdateContent(settings, bounds);
                if (!_window.IsVisible)
                    _window.Show();
            }
        }

        public void Update(SamplingSettings settings)
        {
            if (_window == null || !_window.IsVisible)
                return;
            var screen = ResolveScreen(settings.ScreenDeviceName);
            _window.UpdateContent(settings, screen.Bounds);
        }

        public void Hide()
        {
            _window?.Hide();
        }

        private static System.Windows.Forms.Screen ResolveScreen(string? deviceName)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                var match = screens.FirstOrDefault(s =>
                    string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return match;
            }
            return System.Windows.Forms.Screen.PrimaryScreen ?? screens.First();
        }

        public void Dispose()
        {
            try { _window?.Close(); } catch { /* ignored */ }
            _window = null;
        }
    }

    internal sealed class RangeOverlayWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;
        private const int WsExLayered = 0x00080000;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int WmNcHitTest = 0x0084;
        private const int HtTransparent = -1;

        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const uint WdaExcludeFromCapture = 0x00000011;

        private const int RgnOr = 2;
        private const int RgnDiff = 4;

        /// <summary>外框描边可见宽度（DIP）</summary>
        private const double RegionRingThickness = 1.5;

        private static readonly IntPtr HwndTopmost = new(-1);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int nLeft, int nTop, int nRight, int nBottom);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateEllipticRgn(int l, int t, int r, int b);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);

        [DllImport("gdi32.dll")]
        private static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int iMode);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private readonly RangeCanvas _canvas = new();
        private Rectangle _bounds;
        private HwndSource? _source;

        public RangeOverlayWindow()
        {
            // 显式清空 WPF-UI 的隐式 Window 样式，避免其模板自带的 1px 外框
            Style = new Style(typeof(Window));
            WindowStyle = WindowStyle.None;
            // 不使用分层窗口：分层窗口无法排除在屏幕捕获之外，会污染边缘取色；
            // 改用非分层窗口 + 窗口区域（只保留边条描边、灯珠点与说明文字）
            AllowsTransparency = false;
            Background = new SolidColorBrush(Color.FromRgb(0, 190, 255));
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Focusable = false;
            IsHitTestVisible = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0;
            Top = 0;
            Content = _canvas;
            SourceInitialized += OnSourceInitialized;
            Loaded += (_, _) =>
            {
                ExcludeFromCapture();
                ApplyRegion();
            };
            _canvas.SizeChanged += (_, _) => ApplyRegion();
        }

        public void UpdateContent(SamplingSettings settings, Rectangle bounds)
        {
            _bounds = bounds;
            _canvas.Settings = settings;
            _canvas.ScreenWidth = bounds.Width;
            _canvas.ScreenHeight = bounds.Height;
            _canvas.InvalidateVisual();
            ApplyBounds();
            ApplyRegion();
            Dispatcher.BeginInvoke(new Action(ApplyRegion));
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            exStyle &= ~WsExLayered;
            exStyle |= WsExTransparent | WsExToolWindow | WsExNoActivate;
            SetWindowLong(hwnd, GwlExStyle, exStyle);
            _source = HwndSource.FromHwnd(hwnd);
            _source?.AddHook(WndProc);

            // 在窗口首次显示前先排除屏幕捕获，并清空窗口区域，
            // 避免窗口显示瞬间的全屏黑帧被追光采样截到并长期缓存下来
            ExcludeFromCapture();
            IntPtr emptyRgn = CreateRectRgn(0, 0, 0, 0);
            if (emptyRgn != IntPtr.Zero && SetWindowRgn(hwnd, emptyRgn, false) == 0)
                DeleteObject(emptyRgn);

            ApplyBounds();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmNcHitTest)
            {
                handled = true;
                return new IntPtr(HtTransparent);
            }
            return IntPtr.Zero;
        }

        private void ExcludeFromCapture()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
                return;
            SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
        }

        private void ApplyBounds()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || _bounds.Width <= 0 || _bounds.Height <= 0)
                return;

            SetWindowPos(hwnd, HwndTopmost, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
                SwpNoActivate | SwpShowWindow);
        }

        /// <summary>
        /// 将窗口裁剪为仅包含需要显示的区域（边条描边、灯珠圆点、说明文字），
        /// 其余区域不属于窗口，既能看到桌面，也能被屏幕捕获排除在外。
        /// </summary>
        private void ApplyRegion()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            double w = _canvas.ActualWidth;
            double h = _canvas.ActualHeight;
            if (w < 4 || h < 4)
                return;

            var geometry = _canvas.ComputeGeometry(w, h);
            if (geometry == null)
                return;

            var dpi = VisualTreeHelper.GetDpi(_canvas);
            double scaleX = dpi.DpiScaleX;
            double scaleY = dpi.DpiScaleY;
            IntPtr total = CreateRectRgn(0, 0, 0, 0);

            double ring = RegionRingThickness / 2.0;
            foreach (var rect in geometry.Strips)
            {
                var outer = Rect.Inflate(rect, ring, ring);
                var outerPx = ToPhysical(outer, scaleX, scaleY, w * scaleX, h * scaleY);
                IntPtr outerRgn = CreateRectRgn(outerPx.Left, outerPx.Top, outerPx.Right, outerPx.Bottom);

                var inner = Rect.Inflate(rect, -ring, -ring);
                if (inner.Width > 0.5 && inner.Height > 0.5)
                {
                    var innerPx = ToPhysical(inner, scaleX, scaleY, w * scaleX, h * scaleY);
                    IntPtr innerRgn = CreateRectRgn(innerPx.Left, innerPx.Top, innerPx.Right, innerPx.Bottom);
                    if (innerRgn != IntPtr.Zero)
                    {
                        CombineRgn(outerRgn, outerRgn, innerRgn, RgnDiff);
                        DeleteObject(innerRgn);
                    }
                }

                CombineRgn(total, total, outerRgn, RgnOr);
                DeleteObject(outerRgn);
            }

            foreach (var (center, radius, _) in geometry.Dots)
            {
                double r = radius + 0.6;
                var dotRect = new Rect(center.X - r, center.Y - r, r * 2, r * 2);
                var px = ToPhysical(dotRect, scaleX, scaleY, w * scaleX, h * scaleY);
                IntPtr dotRgn = CreateEllipticRgn(px.Left, px.Top, px.Right, px.Bottom);
                CombineRgn(total, total, dotRgn, RgnOr);
                DeleteObject(dotRgn);
            }

            if (geometry.LabelRect.Width > 1 && geometry.LabelRect.Height > 1)
            {
                var label = Rect.Inflate(geometry.LabelRect, 1, 1);
                var px = ToPhysical(label, scaleX, scaleY, w * scaleX, h * scaleY);
                int corner = Math.Max(2, (int)Math.Round(12 * Math.Min(scaleX, scaleY)));
                IntPtr labelRgn = CreateRoundRectRgn(px.Left, px.Top, px.Right, px.Bottom, corner, corner);
                CombineRgn(total, total, labelRgn, RgnOr);
                DeleteObject(labelRgn);
            }

            SetWindowRgn(hwnd, total, true);
        }

        private static (int Left, int Top, int Right, int Bottom) ToPhysical(
            Rect rect, double scaleX, double scaleY, double maxWidth, double maxHeight)
        {
            int left = (int)Math.Round(rect.Left * scaleX);
            int top = (int)Math.Round(rect.Top * scaleY);
            int right = (int)Math.Round(rect.Right * scaleX);
            int bottom = (int)Math.Round(rect.Bottom * scaleY);
            int maxW = (int)Math.Round(maxWidth);
            int maxH = (int)Math.Round(maxHeight);
            left = Math.Clamp(left, 0, Math.Max(0, maxW));
            top = Math.Clamp(top, 0, Math.Max(0, maxH));
            right = Math.Clamp(right, 0, Math.Max(0, maxW));
            bottom = Math.Clamp(bottom, 0, Math.Max(0, maxH));
            return (left, top, Math.Max(left, right), Math.Max(top, bottom));
        }
    }

    internal sealed class OverlayGeometry
    {
        public List<Rect> Strips { get; } = new();

        public List<(Point Center, double Radius, WColor Color)> Dots { get; } = new();

        public Rect LabelRect { get; set; }

        public string LabelText { get; set; } = string.Empty;
    }

    internal sealed class RangeCanvas : FrameworkElement
    {
        public SamplingSettings? Settings { get; set; }

        public int ScreenWidth { get; set; }

        public int ScreenHeight { get; set; }

        /// <summary>
        /// 计算叠加层各元素的显示几何（DIP），供绘制与窗口区域裁剪共用。
        /// </summary>
        public OverlayGeometry? ComputeGeometry(double w, double h)
        {
            if (w < 4 || h < 4)
                return null;

            int screenWidth = ScreenWidth > 0 ? ScreenWidth : 1920;
            int screenHeight = ScreenHeight > 0 ? ScreenHeight : 1080;

            var cfg = (Settings ?? new SamplingSettings()).Clone();
            cfg.Normalize();

            double sx = w / screenWidth;
            double sy = h / screenHeight;

            int maxInset = Math.Max(0, Math.Min(screenWidth, screenHeight) - 1);
            int offset = Math.Clamp(cfg.EdgeOffset, 0, maxInset);
            int maxDepth = Math.Max(1, Math.Min(screenWidth, screenHeight) - offset);
            int depth = Math.Clamp(cfg.SampleDepth, 1, maxDepth);

            double offX = offset * sx;
            double offY = offset * sy;
            double depX = Math.Max(1.0, depth * sx);
            double depY = Math.Max(1.0, depth * sy);

            var geometry = new OverlayGeometry();
            geometry.Strips.Add(new Rect(0, offY, w, depY));                 // Top
            geometry.Strips.Add(new Rect(w - offX - depX, 0, depX, h));      // Right
            geometry.Strips.Add(new Rect(offX, 0, depX, h));                 // Left
            if (cfg.Edge == Enums.EdgeEnum.FourSides)
                geometry.Strips.Add(new Rect(0, h - offY - depY, w, depY));  // Bottom

            // 灯珠取样位置（橙 → 蓝渐变表示序号方向）
            var plan = LayoutCalculator.Build(cfg, screenWidth, screenHeight);
            int total = Math.Max(1, cfg.LedCount);
            foreach (var segment in plan)
            {
                for (int local = 0; local < segment.Count; local++)
                {
                    int index = segment.LedStart + local;
                    double ratio = LayoutCalculator.GetRatio(segment, local);
                    Point point = segment.Edge switch
                    {
                        ScreenEdge.Top => new Point(ratio * w, offY + depY / 2.0),
                        ScreenEdge.Bottom => new Point(ratio * w, h - offY - depY / 2.0),
                        ScreenEdge.Left => new Point(offX + depX / 2.0, ratio * h),
                        _ => new Point(w - offX - depX / 2.0, ratio * h)
                    };

                    double t = total > 1 ? (double)index / (total - 1) : 0.5;
                    var c = Lerp(DColor.FromArgb(255, 255, 122, 24), DColor.FromArgb(255, 77, 141, 255), t);
                    double radius = Math.Clamp(Math.Min(w, h) / total * 0.5, 2.0, 4.0);
                    geometry.Dots.Add((point, radius, WColor.FromRgb(c.R, c.G, c.B)));
                }
            }

            // 左上角说明文字
            var typeface = new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var text = new FormattedText(
                $"屏幕追光采样范围  ·  内缩 {offset}px  ·  厚度 {depth}px  ·  {cfg.LedCount} 颗",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                14,
                Brushes.White,
                pixelsPerDip);
            geometry.LabelText = text.Text;
            geometry.LabelRect = new Rect(12, 12, text.Width + 20, text.Height + 12);

            return geometry;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double w = ActualWidth;
            double h = ActualHeight;
            var geometry = ComputeGeometry(w, h);
            if (geometry == null)
                return;

            var fill = new SolidColorBrush(Color.FromArgb(255, 0, 190, 255));
            var stroke = new SolidColorBrush(Color.FromArgb(255, 0, 190, 255));
            fill.Freeze();
            stroke.Freeze();
            var pen = new Pen(stroke, 1.4);
            pen.Freeze();

            foreach (var rect in geometry.Strips)
                dc.DrawRectangle(fill, pen, rect);

            // 灯珠取样点
            foreach (var (center, radius, dotColor) in geometry.Dots)
            {
                var brush = new SolidColorBrush(dotColor);
                brush.Freeze();
                dc.DrawEllipse(brush, null, center, radius, radius);
            }

            // 左上角说明文字（不透明底色，避免非分层窗口出现透明混合异常）
            var labelBrush = new SolidColorBrush(WColor.FromRgb(24, 26, 32));
            labelBrush.Freeze();
            dc.DrawRoundedRectangle(labelBrush, null, geometry.LabelRect, 6, 6);

            var typeface = new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var text = new FormattedText(
                geometry.LabelText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                14,
                Brushes.White,
                pixelsPerDip);
            dc.DrawText(text, new Point(22, 18));
        }

        private static DColor Lerp(DColor a, DColor b, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return DColor.FromArgb(
                255,
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }
    }
}
