using SyncLight.ViewModels.Effects;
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
    }
}
