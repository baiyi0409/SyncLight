using SyncLight.ViewModels.Device;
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
    }
}
