using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using SyncLight.Common;
using SyncLight.Models;
using SyncLight.Services.AppearanceService;
using SyncLight.Services.LightEngine;
using SyncLight.Services.SettingsService;
using SyncLight.ViewModels.Main;
using SyncLight.Views.Pages;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace SyncLight
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : FluentWindow
    {
        private const int HotkeyId = 0x5A11;
        private const int WmHotkey = 0x0312;
        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint ModNoRepeat = 0x4000;
        private const uint VkL = 0x4C;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly IMainViewModel _viewModel;
        private readonly Adalight _adalight;
        private readonly LightEngine _engine;
        private readonly ISnackbarService _snackbarService;
        private readonly ISettingsService _settingsService;

        private HwndSource? _hwndSource;
        private System.Windows.Forms.NotifyIcon? _trayIcon;
        private bool _hotkeyRegistered;

        public MainWindow(
            IMainViewModel viewModel,
            INavigationService navigationService,
            ISnackbarService snackbarService,
            IContentDialogService contentDialogService,
            Adalight adalight,
            LightEngine engine,
            ISettingsService settingsService)
        {
            AppearanceApplier.ApplyCardCornerRadius(settingsService.Current.Appearance.CardCornerRadius);
            InitializeComponent();

            _viewModel = viewModel;
            _adalight = adalight;
            _engine = engine;
            _snackbarService = snackbarService;
            _settingsService = settingsService;
            this.DataContext = _viewModel;

            navigationService.SetNavigationControl(MyNavigationView);
            snackbarService.SetSnackbarPresenter(SnackbarPresenter);
            contentDialogService.SetDialogHost(RootContentDialogHost);

            InitTrayIcon();
        }

        private void FluentWindow_Loaded(object sender, RoutedEventArgs e)
        {
            var appearance = _settingsService.Current.Appearance;
            AppearanceApplier.ApplyTheme(appearance.Theme);
            AppearanceApplier.ApplyBackdrop(appearance.Backdrop);

            _viewModel.Navigate((MenuBar)MenuBar.SelectedItem);

            var handle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            _hwndSource?.AddHook(WndProc);
            _hotkeyRegistered = RegisterHotKey(handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkL);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
            {
                ToggleBlackout();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void ToggleBlackout()
        {
            _engine.Blackout = !_engine.Blackout;
            try
            {
                _snackbarService.Show(
                    "快捷键",
                    _engine.Blackout ? "已临时黑屏，再按 Ctrl+Alt+L 恢复" : "已恢复灯光输出",
                    ControlAppearance.Secondary,
                    icon: null,
                    timeout: TimeSpan.FromSeconds(2));
            }
            catch
            {
                // 忽略提示失败
            }
        }

        private void InitTrayIcon()
        {
            try
            {
                var menu = new System.Windows.Forms.ContextMenuStrip();
                menu.Items.Add("显示主窗口", null, (_, _) => RestoreWindow());
                menu.Items.Add("黑屏 / 恢复 (Ctrl+Alt+L)", null, (_, _) => ToggleBlackout());
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add("退出", null, (_, _) => Close());

                _trayIcon = new System.Windows.Forms.NotifyIcon
                {
                    Icon = System.Drawing.SystemIcons.Application,
                    Text = "SyncLight",
                    Visible = true,
                    ContextMenuStrip = menu
                };
                _trayIcon.DoubleClick += (_, _) => RestoreWindow();
            }
            catch
            {
                // 托盘初始化失败不影响主功能
                _trayIcon = null;
            }
        }

        private void RestoreWindow()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }

        private void FluentWindow_Closed(object sender, EventArgs e)
        {
            if (_hotkeyRegistered)
            {
                try { UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId); } catch { /* ignored */ }
                _hotkeyRegistered = false;
            }
            _hwndSource?.RemoveHook(WndProc);

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            _engine.Stop();
            _adalight.Disconnect();
            _adalight.Dispose();
        }
    }
}
