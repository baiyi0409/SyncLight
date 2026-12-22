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

        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private static readonly IntPtr HwndTopmost = new(-1);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        private readonly RangeCanvas _canvas = new();
        private Rectangle _bounds;
        private bool _positioned;

        public RangeOverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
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
        }

        public void UpdateContent(SamplingSettings settings, Rectangle bounds)
        {
            _bounds = bounds;
            _canvas.Settings = settings;
            _canvas.ScreenWidth = bounds.Width;
            _canvas.ScreenHeight = bounds.Height;
            _canvas.InvalidateVisual();
            ApplyBounds();
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            exStyle |= WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate;
            SetWindowLong(hwnd, GwlExStyle, exStyle);
            ApplyBounds();
        }

        private void ApplyBounds()
        {
            if (_positioned == false)
                _positioned = true;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || _bounds.Width <= 0 || _bounds.Height <= 0)
                return;

            SetWindowPos(hwnd, HwndTopmost, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
                SwpNoActivate | SwpShowWindow);
        }
    }

    internal sealed class RangeCanvas : FrameworkElement
    {
        public SamplingSettings? Settings { get; set; }

        public int ScreenWidth { get; set; }

        public int ScreenHeight { get; set; }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double w = ActualWidth;
            double h = ActualHeight;
            int screenWidth = ScreenWidth > 0 ? ScreenWidth : 1920;
            int screenHeight = ScreenHeight > 0 ? ScreenHeight : 1080;
            if (w < 4 || h < 4)
                return;

            var cfg = (Settings ?? new SamplingSettings()).Clone();
            cfg.Normalize();

            double sx = w / screenWidth;
            double sy = h / screenHeight;

            int maxInset = Math.Max(0, Math.Min(screenWidth, screenHeight) - 1);
            int offset = Math.Clamp(cfg.EdgeOffset, 0, maxInset);
            int maxDepth = Math.Max(1, Math.Min(screenWidth, screenHeight) - offset);
            int depth = Math.Clamp(cfg.SampleDepth, 1, maxDepth);

            var fill = new SolidColorBrush(Color.FromArgb(64, 0, 190, 255));
            var stroke = new SolidColorBrush(Color.FromArgb(230, 0, 190, 255));
            fill.Freeze();
            stroke.Freeze();
            var pen = new Pen(stroke, 1.4);
            pen.Freeze();

            double offX = offset * sx;
            double offY = offset * sy;
            double depX = Math.Max(1.0, depth * sx);
            double depY = Math.Max(1.0, depth * sy);

            var strips = new List<Rect>
            {
                new(0, offY, w, depY),                 // Top
                new(w - offX - depX, 0, depX, h),      // Right
                new(offX, 0, depX, h),                 // Left
            };
            if (cfg.Edge == Enums.EdgeEnum.FourSides)
                strips.Add(new Rect(0, h - offY - depY, w, depY)); // Bottom

            foreach (var rect in strips)
                dc.DrawRectangle(fill, pen, rect);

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
                    var brush = new SolidColorBrush(WColor.FromRgb(c.R, c.G, c.B));
                    brush.Freeze();
                    double radius = Math.Clamp(Math.Min(w, h) / total * 0.5, 2.0, 4.0);
                    dc.DrawEllipse(brush, null, point, radius, radius);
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

            var labelRect = new Rect(12, 12, text.Width + 20, text.Height + 12);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), null, labelRect, 6, 6);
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
