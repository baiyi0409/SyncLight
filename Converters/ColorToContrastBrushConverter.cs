using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace SyncLight.Converters
{
    /// <summary>
    /// 根据背景色亮度返回高对比度前景画刷（浅色背景用深色，深色背景用白色），
    /// 用于色块上的选中勾选标记，避免白色等浅色块上看不清。
    /// </summary>
    public class ColorToContrastBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush Dark = CreateFrozen(System.Windows.Media.Color.FromArgb(0xE6, 0x00, 0x00, 0x00));
        private static readonly SolidColorBrush Light = CreateFrozen(System.Windows.Media.Colors.White);

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is System.Windows.Media.Color color)
            {
                // 感知亮度（ITU-R BT.601），超过阈值视为浅色背景
                double luminance = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
                return luminance > 150 ? Dark : Light;
            }

            if (value is System.Drawing.Color drawingColor)
            {
                double luminance = 0.299 * drawingColor.R + 0.587 * drawingColor.G + 0.114 * drawingColor.B;
                return luminance > 150 ? Dark : Light;
            }

            return Light;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();

        private static SolidColorBrush CreateFrozen(System.Windows.Media.Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
