using SyncLight.ViewModels.Tools;
using UserControl = System.Windows.Controls.UserControl;

namespace SyncLight.Views.Pages
{
    public partial class ToolsPage : UserControl
    {
        public ToolsPage(ToolsViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}
