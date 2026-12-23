using CommunityToolkit.Mvvm.ComponentModel;
using SyncLight.Services.AppearanceService;
using SyncLight.Services.SettingsService;

namespace SyncLight.ViewModels.Settings
{
    public partial class SettingsViewModel : ObservableObject, ISettingsViewModel
    {
        private readonly ISettingsService _settingsService;
        private bool _initializing = true;

        public SettingsViewModel(ISettingsService settingsService)
        {
            _settingsService = settingsService;

            var appearance = settingsService.Current.Appearance;

            _themeIndex = appearance.Theme == "Dark" ? 1 : 0;
            _startWithWindows = AppearanceApplier.IsAutoStartEnabled();
            _cardCornerRadius = Math.Clamp(appearance.CardCornerRadius, 0, 32);

            _initializing = false;
        }

        public IReadOnlyList<string> ThemeOptions { get; } = new[] { "浅色", "深色" };

        [ObservableProperty]
        private int _themeIndex;

        [ObservableProperty]
        private bool _startWithWindows;

        [ObservableProperty]
        private double _cardCornerRadius = 16;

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
            AppearanceApplier.ApplyTheme(theme);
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
