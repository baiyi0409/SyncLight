using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SyncLight.Common;
using SyncLight.Enums;
using SyncLight.Models;
using DColor = System.Drawing.Color;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using WColor = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;
using FlowDirection = System.Windows.FlowDirection;

namespace SyncLight.Controls
{
    /// <summary>
    /// 灯带布局示意图：画出显示器边框、每条边上灯珠的序号分布、起点/终点与方向。
    /// </summary>
    public sealed class LayoutPreview : FrameworkElement
    {
        public static readonly DependencyProperty SettingsProperty = DependencyProperty.Register(
            nameof(Settings), typeof(SamplingSettings), typeof(LayoutPreview),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ScreenWidthProperty = DependencyProperty.Register(
            nameof(ScreenWidth), typeof(int), typeof(LayoutPreview),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ScreenHeightProperty = DependencyProperty.Register(
            nameof(ScreenHeight), typeof(int), typeof(LayoutPreview),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

        public SamplingSettings? Settings
        {
            get => (SamplingSettings?)GetValue(SettingsProperty);
            set => SetValue(SettingsProperty, value);
        }

        public int ScreenWidth
        {
            get => (int)GetValue(ScreenWidthProperty);
            set => SetValue(ScreenWidthProperty, value);
        }

        public int ScreenHeight
        {
            get => (int)GetValue(ScreenHeightProperty);
            set => SetValue(ScreenHeightProperty, value);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double width = ActualWidth;
            double height = ActualHeight;
            if (width < 40 || height < 40)
                return;

            var settings = Settings ?? new SamplingSettings();
            int screenWidth = ScreenWidth > 0 ? ScreenWidth : 1920;
            int screenHeight = ScreenHeight > 0 ? ScreenHeight : 1080;

            var fg = TryFindResource("CardForeground") as Brush ?? Brushes.Gray;
            var secondary = new SolidColorBrush(Color.FromArgb(150, 128, 128, 128));
            var monitorFill = new SolidColorBrush(WColor.FromArgb(28, 128, 128, 128));
            var monitorBorder = new SolidColorBrush(WColor.FromArgb(130, 128, 128, 128));
            secondary.Freeze();
            monitorFill.Freeze();
            monitorBorder.Freeze();

            // 留出上下文字空间
            double paddingX = 26;
            double paddingY = 26;
            double availableW = Math.Max(10, width - paddingX * 2);
            double availableH = Math.Max(10, height - paddingY * 2);

            double aspect = Math.Clamp((double)screenWidth / Math.Max(1, screenHeight), 0.4, 4.0);
            double monitorW = availableW;
            double monitorH = monitorW / aspect;
            if (monitorH > availableH)
            {
                monitorH = availableH;
                monitorW = monitorH * aspect;
            }

            var monitor = new Rect(
                (width - monitorW) / 2.0,
                (height - monitorH) / 2.0,
                monitorW,
                monitorH);

            dc.DrawRoundedRectangle(monitorFill, new Pen(monitorBorder, 1.5), monitor, 4, 4);

            var plan = LayoutCalculator.Build(settings, screenWidth, screenHeight);
            int total = Math.Max(1, settings.LedCount);
            int drawn = 0;

            Point? firstPoint = null;
            Point? lastPoint = null;

            foreach (var segment in plan)
            {
                for (int local = 0; local < segment.Count; local++)
                {
                    int index = segment.LedStart + local;
                    double ratio = LayoutCalculator.GetRatio(segment, local);
                    var point = EdgePoint(monitor, segment.Edge, ratio);

                    // 颜色从橙到蓝渐变表示序号递增，便于直观看出方向
                    double t = total > 1 ? (double)index / (total - 1) : 0.5;
                    var ledColor = Lerp(DColor.FromArgb(255, 255, 122, 24), DColor.FromArgb(255, 77, 141, 255), t);
                    var brush = new SolidColorBrush(WColor.FromRgb(ledColor.R, ledColor.G, ledColor.B));
                    brush.Freeze();

                    double radius = Math.Clamp(Math.Min(monitorW, monitorH) / total * 0.6, 1.8, 4.0);
                    dc.DrawEllipse(brush, null, point, radius, radius);

                    if (drawn == 0)
                        firstPoint = point;
                    lastPoint = point;
                    drawn++;

                    if (index >= settings.LedCount - 1)
                        break;
                }
            }

            var typeface = new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // 起点 / 终点标记（四边模式下首尾在同一角，上下错开显示避免文字重叠）
            bool pointsClose = false;
            if (firstPoint.HasValue && lastPoint.HasValue && settings.LedCount > 1)
            {
                var a = firstPoint.Value;
                var b = lastPoint.Value;
                pointsClose = Math.Abs(a.X - b.X) < 72 && Math.Abs(a.Y - b.Y) < 28;
            }

            if (firstPoint.HasValue)
            {
                var p = firstPoint.Value;
                dc.DrawEllipse(Brushes.Red, null, p, 4.5, 4.5);
                var origin = pointsClose
                    ? new Point(
                        Math.Clamp(p.X - 18, 2, Math.Max(2, width - 50)),
                        Math.Max(2, p.Y - 26))
                    : new Point(
                        Math.Clamp(p.X - 18, 2, Math.Max(2, width - 46)),
                        p.Y > height / 2 ? p.Y - 20 : p.Y + 8);
                DrawText(dc, "起点 0", origin, typeface, 11, Brushes.Red, pixelsPerDip);
            }
            if (lastPoint.HasValue && settings.LedCount > 1)
            {
                var p = lastPoint.Value;
                dc.DrawEllipse(Brushes.RoyalBlue, null, p, 4.5, 4.5);
                var origin = pointsClose
                    ? new Point(
                        Math.Clamp(p.X - 26, 2, Math.Max(2, width - 66)),
                        Math.Min(height - 16, p.Y + 6))
                    : new Point(
                        Math.Clamp(p.X - 26, 2, Math.Max(2, width - 66)),
                        p.Y > height / 2 ? p.Y - 20 : p.Y + 8);
                DrawText(dc, $"终点 {settings.LedCount - 1}", origin, typeface, 11, Brushes.RoyalBlue, pixelsPerDip);
            }

            // 中间说明文字
            string edgeText = settings.Edge == EdgeEnum.FourSides ? "四边" : "三边";
            string dirText = settings.Direction == DirectionEnum.LeftToRight ? "0 → N-1" : "N-1 → 0";
            var caption = new FormattedText(
                $"{edgeText} · {settings.LedCount} 颗 · {dirText}",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                12,
                fg,
                pixelsPerDip);
            dc.DrawText(caption, new Point((width - caption.Width) / 2.0, (height - caption.Height) / 2.0));
        }

        private static void DrawText(DrawingContext dc, string text, Point origin, Typeface typeface,
            double fontSize, Brush brush, double pixelsPerDip)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, fontSize, brush, pixelsPerDip);
            dc.DrawText(ft, origin);
        }

        private static Point EdgePoint(Rect monitor, ScreenEdge edge, double ratio)
        {
            ratio = Math.Clamp(ratio, 0.0, 1.0);
            return edge switch
            {
                ScreenEdge.Top => new Point(monitor.Left + ratio * monitor.Width, monitor.Top),
                ScreenEdge.Bottom => new Point(monitor.Left + ratio * monitor.Width, monitor.Bottom),
                ScreenEdge.Left => new Point(monitor.Left, monitor.Top + ratio * monitor.Height),
                _ => new Point(monitor.Right, monitor.Top + ratio * monitor.Height)
            };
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
