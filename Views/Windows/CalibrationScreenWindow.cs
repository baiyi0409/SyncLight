using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace SyncLight.Views.Windows
{
    /// <summary>
    /// 校准屏幕：全屏显示测试图案（空格/左键切换图案，Esc/右键关闭），
    /// 配合正在运行的屏幕追光，用肉眼确认边数、方向、颜色与采集范围是否正确。
    /// </summary>
    public sealed class CalibrationScreenWindow : Window
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private static readonly IntPtr HwndTopmost = new(-1);

        private readonly System.Drawing.Rectangle _screenBounds;
        private readonly CalibrationCanvas _canvas = new();

        public CalibrationScreenWindow(System.Drawing.Rectangle screenBounds)
        {
            _screenBounds = screenBounds;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Black;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0;
            Top = 0;
            Cursor = Cursors.Arrow;
            Content = _canvas;

            SourceInitialized += OnSourceInitialized;
            Loaded += (_, _) => Focus();
            PreviewKeyDown += OnKeyDown;
            MouseLeftButtonDown += (_, e) =>
            {
                _canvas.NextPattern();
                e.Handled = true;
            };
            MouseRightButtonDown += (_, e) =>
            {
                Close();
                e.Handled = true;
            };
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && _screenBounds.Width > 0 && _screenBounds.Height > 0)
            {
                SetWindowPos(hwnd, HwndTopmost,
                    _screenBounds.X, _screenBounds.Y, _screenBounds.Width, _screenBounds.Height,
                    SwpNoActivate | SwpShowWindow);
            }
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Space || e.Key == Key.Right)
            {
                e.Handled = true;
                _canvas.NextPattern();
            }
            else if (e.Key == Key.Left)
            {
                e.Handled = true;
                _canvas.PreviousPattern();
            }
        }

        private enum Pattern
        {
            Quadrants,
            EdgeBands,
            RainbowGradient,
            White,
            Black
        }

        private sealed class CalibrationCanvas : FrameworkElement
        {
            private Pattern _pattern = Pattern.Quadrants;

            public void NextPattern()
            {
                _pattern = (Pattern)(((int)_pattern + 1) % Enum.GetValues(typeof(Pattern)).Length);
                InvalidateVisual();
            }

            public void PreviousPattern()
            {
                int count = Enum.GetValues(typeof(Pattern)).Length;
                _pattern = (Pattern)(((int)_pattern - 1 + count) % count);
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);

                double w = ActualWidth;
                double h = ActualHeight;
                if (w < 10 || h < 10)
                    return;

                switch (_pattern)
                {
                    case Pattern.Quadrants:
                        DrawQuadrants(dc, w, h);
                        break;
                    case Pattern.EdgeBands:
                        DrawEdgeBands(dc, w, h);
                        break;
                    case Pattern.RainbowGradient:
                        DrawRainbow(dc, w, h);
                        break;
                    case Pattern.White:
                        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                        break;
                    default:
                        dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
                        break;
                }

                DrawHint(dc, w, h);
            }

            private static void DrawQuadrants(DrawingContext dc, double w, double h)
            {
                double hw = w / 2, hh = h / 2;
                dc.DrawRectangle(BrushOf(255, 0, 0), null, new Rect(0, 0, hw, hh));
                dc.DrawRectangle(BrushOf(0, 200, 0), null, new Rect(hw, 0, hw, hh));
                dc.DrawRectangle(BrushOf(0, 80, 255), null, new Rect(0, hh, hw, hh));
                dc.DrawRectangle(BrushOf(255, 220, 0), null, new Rect(hw, hh, hw, hh));
            }

            private static void DrawEdgeBands(DrawingContext dc, double w, double h)
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
                double band = Math.Max(24, Math.Min(w, h) * 0.12);
                dc.DrawRectangle(BrushOf(255, 0, 0), null, new Rect(0, 0, w, band));               // 上：红
                dc.DrawRectangle(BrushOf(0, 200, 0), null, new Rect(w - band, 0, band, h));          // 右：绿
                dc.DrawRectangle(BrushOf(0, 80, 255), null, new Rect(0, h - band, w, band));         // 下：蓝
                dc.DrawRectangle(BrushOf(255, 220, 0), null, new Rect(0, 0, band, h));               // 左：黄
            }

            private static void DrawRainbow(DrawingContext dc, double w, double h)
            {
                var brush = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5)
                };
                for (int i = 0; i <= 6; i++)
                {
                    var c = HsvToColor(i * 60.0, 1.0, 1.0);
                    brush.GradientStops.Add(new GradientStop(c, i / 6.0));
                }
                brush.Freeze();
                dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
            }

            private void DrawHint(DrawingContext dc, double w, double h)
            {
                string patternName = _pattern switch
                {
                    Pattern.Quadrants => "四色象限（上左红 / 上右绿 / 下左蓝 / 下右黄）",
                    Pattern.EdgeBands => "边缘色带（上红 / 右绿 / 下蓝 / 左黄）",
                    Pattern.RainbowGradient => "水平彩虹渐变",
                    Pattern.White => "纯白",
                    _ => "纯黑"
                };

                var typeface = new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"),
                    FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

                string text = $"校准屏幕  ·  {patternName}  ·  空格/左键切换图案  ·  Esc/右键关闭";
                var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    typeface, 16, Brushes.White, ppd);

                double boxWidth = ft.Width + 28;
                double boxHeight = ft.Height + 14;
                var box = new Rect((w - boxWidth) / 2.0, 16, boxWidth, boxHeight);
                var bg = new SolidColorBrush(Color.FromArgb(190, 0, 0, 0));
                bg.Freeze();
                dc.DrawRoundedRectangle(bg, null, box, 8, 8);
                dc.DrawText(ft, new Point(box.X + 14, box.Y + 7));
            }

            private static Brush BrushOf(byte r, byte g, byte b)
            {
                var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
                brush.Freeze();
                return brush;
            }

            private static Color HsvToColor(double h, double s, double v)
            {
                h = ((h % 360.0) + 360.0) % 360.0;
                double c = v * s;
                double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
                double m = v - c;
                double r = 0, g = 0, b = 0;
                switch ((int)(h / 60.0))
                {
                    case 0: r = c; g = x; break;
                    case 1: r = x; g = c; break;
                    case 2: g = c; b = x; break;
                    case 3: g = x; b = c; break;
                    case 4: r = x; b = c; break;
                    default: r = c; b = x; break;
                }
                return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
            }
        }
    }
}
