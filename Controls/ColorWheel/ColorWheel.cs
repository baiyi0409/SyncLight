using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace SyncLight.Controls
{
    /// <summary>
    /// HSV 色盘：角度为色相（Hue），半径为饱和度（Saturation），明度沿用当前颜色的 V。
    /// 支持点击、拖动取色，双向绑定 <see cref="Color"/>。
    /// </summary>
    public sealed class ColorWheel : FrameworkElement
    {
        private const double Padding = 10;

        public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
            nameof(Color), typeof(Color), typeof(ColorWheel),
            new FrameworkPropertyMetadata(
                Colors.White,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnColorChanged));

        private double _hue;
        private double _sat;
        private double _val = 1.0;
        private bool _updatingFromSelf;
        private bool _dragging;

        private WriteableBitmap? _wheelBitmap;
        private int _bitmapSize;

        public ColorWheel()
        {
            Cursor = Cursors.Hand;
            Focusable = true;
            SnapsToDevicePixels = true;
        }

        public Color Color
        {
            get => (Color)GetValue(ColorProperty);
            set => SetValue(ColorProperty, value);
        }

        private static void OnColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var wheel = (ColorWheel)d;
            if (wheel._updatingFromSelf)
                return;

            wheel.ReadFromColor((Color)e.NewValue);
            wheel.InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsNaN(Width) ? 160 : Width;
            double height = double.IsNaN(Height) ? 160 : Height;
            return new Size(width, height);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double side = Math.Min(ActualWidth, ActualHeight);
            if (side < 24)
                return;

            double radius = side / 2.0 - Padding;
            if (radius <= 4)
                return;

            var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);

            EnsureBitmap(radius);
            if (_wheelBitmap != null)
            {
                dc.DrawImage(_wheelBitmap, new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2));
            }

            // 明度低于 100% 时用黑色半透明遮罩压暗色盘
            if (_val < 0.999)
            {
                byte alpha = (byte)Math.Round(Math.Clamp(1.0 - _val, 0.0, 1.0) * 255.0);
                var dark = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
                dark.Freeze();
                dc.DrawEllipse(dark, null, center, radius, radius);
            }

            var outline = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));
            outline.Freeze();
            var outlinePen = new Pen(outline, 1.2);
            outlinePen.Freeze();
            dc.DrawEllipse(null, outlinePen, center, radius, radius);

            // 当前颜色标记
            double angle = _hue * Math.PI / 180.0;
            double markerRadius = _sat * radius;
            var marker = new Point(center.X + Math.Cos(angle) * markerRadius, center.Y + Math.Sin(angle) * markerRadius);

            dc.DrawEllipse(Brushes.White, null, marker, 8.5, 8.5);

            var inner = new SolidColorBrush(HsvToColor(_hue, _sat, _val));
            inner.Freeze();
            var markerPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), 1.2);
            markerPen.Freeze();
            dc.DrawEllipse(inner, markerPen, marker, 6, 6);
        }

        private void EnsureBitmap(double radius)
        {
            int size = Math.Max(8, (int)Math.Ceiling(radius * 2));
            if (_wheelBitmap != null && _bitmapSize == size)
                return;

            _bitmapSize = size;
            var bitmap = new WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
            var pixels = new byte[size * size * 4];
            double half = size / 2.0;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    double dx = x + 0.5 - half;
                    double dy = y + 0.5 - half;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist > half + 1)
                        continue;

                    double sat = Math.Clamp(dist / half, 0.0, 1.0);
                    double hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                    if (hue < 0)
                        hue += 360;

                    var color = HsvToColor(hue, sat, 1.0);
                    byte alpha = (byte)Math.Round(Math.Clamp(half - dist + 0.5, 0.0, 1.0) * 255.0);

                    int idx = (y * size + x) * 4;
                    pixels[idx] = color.B;
                    pixels[idx + 1] = color.G;
                    pixels[idx + 2] = color.R;
                    pixels[idx + 3] = alpha;
                }
            }

            bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
            bitmap.Freeze();
            _wheelBitmap = bitmap;
        }

        private void ReadFromColor(Color color)
        {
            RgbToHsv(color.R, color.G, color.B, out double hue, out double sat, out double val);

            // 灰色没有色相、黑色没有色相和饱和度：保留上一次的取值，避免拖动时标记跳回原点
            if (sat > 0.001)
                _hue = hue;
            _sat = sat;
            if (val > 0.001)
                _val = val;
        }

        #region 交互

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            CaptureMouse();
            _dragging = true;
            UpdateFromPoint(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && e.LeftButton == MouseButtonState.Pressed)
                UpdateFromPoint(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_dragging)
            {
                _dragging = false;
                ReleaseMouseCapture();
                e.Handled = true;
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _dragging = false;
        }

        private void UpdateFromPoint(Point point)
        {
            double side = Math.Min(ActualWidth, ActualHeight);
            double radius = side / 2.0 - Padding;
            if (radius <= 0)
                return;

            double dx = point.X - ActualWidth / 2.0;
            double dy = point.Y - ActualHeight / 2.0;
            double dist = Math.Sqrt(dx * dx + dy * dy);

            _sat = Math.Clamp(dist / radius, 0.0, 1.0);

            if (dist > 0.001)
            {
                double hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                if (hue < 0)
                    hue += 360;
                _hue = hue;
            }

            var color = HsvToColor(_hue, _sat, _val);
            _updatingFromSelf = true;
            try
            {
                Color = color;
            }
            finally
            {
                _updatingFromSelf = false;
            }

            InvalidateVisual();
        }

        #endregion

        #region 颜色转换

        private static Color HsvToColor(double h, double s, double v)
        {
            h = ((h % 360.0) + 360.0) % 360.0;
            s = Math.Clamp(s, 0.0, 1.0);
            v = Math.Clamp(v, 0.0, 1.0);

            double c = v * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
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

            return Color.FromRgb(
                (byte)Math.Round((r + m) * 255.0),
                (byte)Math.Round((g + m) * 255.0),
                (byte)Math.Round((b + m) * 255.0));
        }

        private static void RgbToHsv(byte red, byte green, byte blue, out double h, out double s, out double v)
        {
            double r = red / 255.0;
            double g = green / 255.0;
            double b = blue / 255.0;

            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;

            v = max;
            s = max <= 0.00001 ? 0.0 : d / max;

            if (d <= 0.00001)
            {
                h = 0;
                return;
            }

            if (max == r)
                h = 60.0 * (((g - b) / d) % 6.0);
            else if (max == g)
                h = 60.0 * ((b - r) / d + 2.0);
            else
                h = 60.0 * ((r - g) / d + 4.0);

            if (h < 0)
                h += 360.0;
        }

        #endregion
    }
}
