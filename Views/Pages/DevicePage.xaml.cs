using SyncLight.ViewModels.Device;
using Wpf.Ui.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace SyncLight.Views.Pages
{
    public partial class DevicePage : UserControl
    {
        private readonly DeviceViewModel _viewModel;

        public DevicePage(DeviceViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;
        }

        private void LedCountNumberBox_ValueChanged(object sender, NumberBoxValueChangedEventArgs e)
        {
            if (!e.NewValue.HasValue)
                return;

            int value = (int)System.Math.Round(e.NewValue.Value);
            if (_viewModel.LightAmount != value)
                _viewModel.LightAmount = value;
        }
    }
}
