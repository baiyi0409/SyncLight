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

        public static void ApplyTheme(string theme, string? accentColor = null)
        {
            try
            {
                var appTheme = theme == "Dark" ? ApplicationTheme.Dark : ApplicationTheme.Light;
                if (TryParseAccentColor(accentColor, out var color))
                {
                    // 顺序很重要：先把自定义强调色交给 WPF-UI，再重新应用主题，
                    // 这样 ToggleSwitch、按钮等基于强调色派生出来的主题画刷才会一起刷新；
                    // 反过来先应用主题再改强调色会残留旧强调色，导致部分控件颜色异常
                    ApplicationAccentColorManager.Apply(color, appTheme, false);
                    ApplicationThemeManager.Apply(appTheme, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: false);
                }
                else
                {
                    // 跟随系统：直接使用 WPF-UI 默认主题与系统强调色
                    ApplicationThemeManager.Apply(appTheme, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: true);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ApplyTheme failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 仅应用强调色（主题不变）
        /// </summary>
        public static void ApplyAccentColor(string accentColor, string theme)
        {
            ApplyTheme(theme, accentColor);
        }

        public static System.Windows.Media.Color GetSystemAccentColor()
        {
            try
            {
                return ApplicationAccentColorManager.SystemAccent;
            }
            catch
            {
                return System.Windows.Media.Color.FromRgb(0x00, 0x6A, 0xBE);
            }
        }

        /// <summary>
        /// 获取当前实际生效的强调色（用于色盘与预览显示）
        /// </summary>
        public static System.Windows.Media.Color GetCurrentAccentColor()
        {
            try
            {
                if (System.Windows.Application.Current?.TryFindResource("AccentFillColorDefaultBrush")
                    is System.Windows.Media.SolidColorBrush brush)
                {
                    return System.Windows.Media.Color.FromRgb(brush.Color.R, brush.Color.G, brush.Color.B);
                }
            }
            catch
            {
                // 忽略资源读取失败，回退到系统强调色
            }

            return GetSystemAccentColor();
        }

        public static bool TryParseAccentColor(string? accentColor, out System.Windows.Media.Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(accentColor) ||
                accentColor.Trim().Equals("System", StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                var parsed = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(accentColor.Trim());
                if (parsed.A == 0)
                    parsed.A = 255;
                color = System.Windows.Media.Color.FromRgb(parsed.R, parsed.G, parsed.B);
                return true;
            }
            catch
            {
                return false;
            }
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
