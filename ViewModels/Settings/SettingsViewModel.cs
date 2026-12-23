using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncLight.Services.AppearanceService;
using SyncLight.Services.SettingsService;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;

namespace SyncLight.ViewModels.Settings
{
    public partial class SettingsViewModel : ObservableObject, ISettingsViewModel
    {
        private readonly ISettingsService _settingsService;
        private bool _initializing = true;
        private bool _updatingAccent;

        public SettingsViewModel(ISettingsService settingsService)
        {
            _settingsService = settingsService;

            var appearance = settingsService.Current.Appearance;

            _themeIndex = appearance.Theme == "Dark" ? 1 : 0;
            _startWithWindows = AppearanceApplier.IsAutoStartEnabled();
            _cardCornerRadius = Math.Clamp(appearance.CardCornerRadius, 0, 32);

            if (AppearanceApplier.TryParseAccentColor(appearance.AccentColor, out var accent))
            {
                _accentColorValue = accent;
                _accentColorText = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
            }
            else
            {
                _accentColorValue = AppearanceApplier.GetCurrentAccentColor();
                _accentColorText = "跟随系统";
            }
            _accentPreviewBrush = CreateFrozenBrush(_accentColorValue);

            _initializing = false;
        }

        public IReadOnlyList<string> ThemeOptions { get; } = new[] { "浅色", "深色" };

        [ObservableProperty]
        private int _themeIndex;

        [ObservableProperty]
        private bool _startWithWindows;

        [ObservableProperty]
        private double _cardCornerRadius = 16;

        [ObservableProperty]
        private MediaColor _accentColorValue;

        [ObservableProperty]
        private string _accentColorText = "跟随系统";

        [ObservableProperty]
        private MediaBrush _accentPreviewBrush = MediaBrushes.Transparent;

        partial void OnCardCornerRadiusChanged(double value)
        {
            if (_initializing)
                return;

            double radius = Math.Clamp(Math.Round(value), 0, 32);
            _settingsService.Current.Appearance.CardCornerRadius = radius;
            _settingsService.Save();
            AppearanceApplier.ApplyCardCornerRadius(radius);
        }

        partial void OnThemeIndexChanged(int value)
        {
            if (_initializing)
                return;

            string theme = value == 1 ? "Dark" : "Light";
            _settingsService.Current.Appearance.Theme = theme;
            _settingsService.Save();
            var accentColor = _settingsService.Current.Appearance.AccentColor;
            AppearanceApplier.ApplyTheme(theme, accentColor);

            if (!AppearanceApplier.TryParseAccentColor(accentColor, out _))
                RefreshSystemAccentPreview();
        }

        partial void OnAccentColorValueChanged(MediaColor value)
        {
            if (_initializing || _updatingAccent)
                return;

            string hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
            AccentColorText = hex;
            AccentPreviewBrush = CreateFrozenBrush(value);
            _settingsService.Current.Appearance.AccentColor = hex;
            _settingsService.Save();
            AppearanceApplier.ApplyAccentColor(hex, _settingsService.Current.Appearance.Theme);
        }

        [RelayCommand]
        private void UseSystemAccent()
        {
            _settingsService.Current.Appearance.AccentColor = "System";
            _settingsService.Save();

            // 先恢复系统强调色，再读取当前实际生效的颜色刷新色盘与预览
            AppearanceApplier.ApplyTheme(_settingsService.Current.Appearance.Theme, "System");
            RefreshSystemAccentPreview();
        }

        private void RefreshSystemAccentPreview()
        {
            _updatingAccent = true;
            try
            {
                var systemAccent = AppearanceApplier.GetCurrentAccentColor();
                AccentColorValue = systemAccent;
                AccentPreviewBrush = CreateFrozenBrush(systemAccent);
                AccentColorText = "跟随系统";
            }
            finally
            {
                _updatingAccent = false;
            }
        }

        private static MediaBrush CreateFrozenBrush(MediaColor color)
        {
            var brush = new SolidColorBrush(MediaColor.FromRgb(color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }

        partial void OnStartWithWindowsChanged(bool value)
        {
            if (_initializing)
                return;

            bool ok = AppearanceApplier.SetAutoStart(value);
            if (!ok)
            {
                _initializing = true;
                try { StartWithWindows = AppearanceApplier.IsAutoStartEnabled(); }
                finally { _initializing = false; }
                return;
            }

            _settingsService.Current.Appearance.StartWithWindows = value;
            _settingsService.Save();
        }
    }
}
