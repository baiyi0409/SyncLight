using Microsoft.Win32;
using System.Diagnostics;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SyncLight.Services.AppearanceService
{
    /// <summary>
    /// 应用主题与开机自启
    /// </summary>
    public static class AppearanceApplier
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "SyncLight";

        public static void ApplyTheme(string theme)
        {
            try
            {
                ApplicationThemeManager.Apply(theme == "Dark" ? ApplicationTheme.Dark : ApplicationTheme.Light);
                ApplyPalette(theme);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ApplyTheme failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 应用自定义配色，提升浅色/深色主题下卡片、描边与次要文字的可读性
        /// </summary>
        public static void ApplyPalette(string theme)
        {
            try
            {
                var resources = System.Windows.Application.Current?.Resources;
                if (resources == null)
                    return;

                bool dark = theme == "Dark";

                resources["ApplicationBackgroundBrush"] = CreateBrush(dark ? "#1B1C20" : "#ECEFF3");
                resources["CardBackground"] = CreateBrush(dark ? "#2A2C31" : "#FFFFFF");
                resources["CardForeground"] = CreateBrush(dark ? "#F3F4F6" : "#1B1D22");
                // Fluent 卡片描边：上浅下深的细微渐变，比纯色线更有层次
                resources["CardBorderBrush"] = CreateVerticalGradient(
                    dark ? "#4A4D57" : "#E7EAEF",
                    dark ? "#34363C" : "#D2D9E3");
                resources["SecondaryTextBrush"] = CreateBrush(dark ? "#B8BEC9" : "#5B6472");
                resources["InnerPanelBrush"] = CreateBrush(dark ? "#34373D" : "#F2F5F9");
                resources["TileHoverBrush"] = CreateBrush(dark ? "#14FFFFFF" : "#0F000000");
                resources["TileSelectedBrush"] = CreateBrush(dark ? "#33F4A31E" : "#26F4A31E");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ApplyPalette failed: " + ex.Message);
            }
        }

        private static System.Windows.Media.LinearGradientBrush CreateVerticalGradient(string topHex, string bottomHex)
        {
            var brush = new System.Windows.Media.LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0.5, 0),
                EndPoint = new System.Windows.Point(0.5, 1)
            };
            brush.GradientStops.Add(new System.Windows.Media.GradientStop(ParseColor(topHex), 0));
            brush.GradientStops.Add(new System.Windows.Media.GradientStop(ParseColor(bottomHex), 1));
            brush.Freeze();
            return brush;
        }

        private static System.Windows.Media.Color ParseColor(string hex)
        {
            return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        }

        private static System.Windows.Media.SolidColorBrush CreateBrush(string hex)
        {
            var color = ParseColor(hex);
            var brush = new System.Windows.Media.SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public const string CardCornerRadiusKey = "CardCornerRadius";
        public const string InnerCornerRadiusKey = "InnerCornerRadius";

        /// <summary>
        /// 更新全局卡片圆角资源（界面通过 DynamicResource 实时刷新）
        /// </summary>
        public static void ApplyCardCornerRadius(double radius)
        {
            try
            {
                if (!double.IsFinite(radius))
                    radius = 16;
                radius = Math.Clamp(radius, 0, 32);

                var resources = System.Windows.Application.Current?.Resources;
                if (resources == null)
                    return;

                resources[CardCornerRadiusKey] = new System.Windows.CornerRadius(radius);
                resources[InnerCornerRadiusKey] = new System.Windows.CornerRadius(Math.Round(radius * 0.75));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ApplyCardCornerRadius failed: " + ex.Message);
            }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                return key?.GetValue(RunValueName) is string value && !string.IsNullOrWhiteSpace(value);
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAutoStart(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                if (key == null)
                    return false;

                if (enable)
                {
                    var exePath = Environment.ProcessPath;
                    if (string.IsNullOrWhiteSpace(exePath))
                        return false;
                    key.SetValue(RunValueName, $"\"{exePath}\"");
                }
                else
                {
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SetAutoStart failed: " + ex.Message);
                return false;
            }
        }
    }
}
