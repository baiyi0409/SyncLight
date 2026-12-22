using SyncLight.ViewModels.Device;
using System.Windows;
using UserControl = System.Windows.Controls.UserControl;

namespace SyncLight.Views.Pages
{
    public partial class DevicePage : UserControl
    {
        public DevicePage(DeviceViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }

        private void EdgeButton_Click(object sender, RoutedEventArgs e) => EdgeFlyout.IsOpen = !EdgeFlyout.IsOpen;

        private void DirectionButton_Click(object sender, RoutedEventArgs e) => DirectionFlyout.IsOpen = !DirectionFlyout.IsOpen;

        private void AmountButton_Click(object sender, RoutedEventArgs e) => AmountFlyout.IsOpen = !AmountFlyout.IsOpen;

        private void ScreenButton_Click(object sender, RoutedEventArgs e) => ScreenFlyout.IsOpen = !ScreenFlyout.IsOpen;
    }
}
