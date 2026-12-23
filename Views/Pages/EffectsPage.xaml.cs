using SyncLight.ViewModels.Effects;
using System.Windows;
using UserControl = System.Windows.Controls.UserControl;

namespace SyncLight.Views.Pages
{
    public partial class EffectsPage : UserControl
    {
        public EffectsPage(EffectsViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }

        private void AudioColor1Button_Click(object sender, RoutedEventArgs e)
            => AudioColor1Flyout.IsOpen = !AudioColor1Flyout.IsOpen;

        private void AudioColor2Button_Click(object sender, RoutedEventArgs e)
            => AudioColor2Flyout.IsOpen = !AudioColor2Flyout.IsOpen;

        private void AudioColor3Button_Click(object sender, RoutedEventArgs e)
            => AudioColor3Flyout.IsOpen = !AudioColor3Flyout.IsOpen;
    }
}
