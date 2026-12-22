using System.Windows;
using System.Windows.Media;
using DColor = System.Drawing.Color;
using WColor = System.Windows.Media.Color;

namespace SyncLight.Controls
{
    /// <summary>
    /// 取色预览条：把每一颗灯珠当前输出颜色画成一排色块。
    /// </summary>
    public sealed class ColorStripPreview : FrameworkElement
    {
        public static readonly DependencyProperty ColorsProperty = DependencyProperty.Register(
            nameof(Colors), typeof(IReadOnlyList<DColor>), typeof(ColorStripPreview),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public IReadOnlyList<DColor>? Colors
        {
            get => (IReadOnlyList<DColor>?)GetValue(ColorsProperty);
            set => SetValue(ColorsProperty, value);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double width = ActualWidth;
            double height = ActualHeight;
            if (width <= 0 || height <= 0)
                return;

            var background = new SolidColorBrush(WColor.FromArgb(36, 128, 128, 128));
            background.Freeze();
            var corner = new RectangleGeometry(new Rect(0, 0, width, height), 6, 6);
            dc.DrawRoundedRectangle(background, null, new Rect(0, 0, width, height), 6, 6);

            var colors = Colors;
            if (colors == null || colors.Count == 0)
                return;

            dc.PushClip(corner);
            try
            {
                double slot = width / colors.Count;
                for (int i = 0; i < colors.Count; i++)
                {
                    var c = colors[i];
                    var brush = new SolidColorBrush(WColor.FromRgb(c.R, c.G, c.B));
                    brush.Freeze();
                    // 每颗灯珠之间留一点缝隙（灯珠较多时缝隙自动消失）
                    double gap = slot >= 4 ? 1.0 : 0.0;
                    dc.DrawRectangle(brush, null, new Rect(i * slot + gap / 2, 0, Math.Max(0.5, slot - gap), height));
                }
            }
            finally
            {
                dc.Pop();
            }
        }
    }
}
