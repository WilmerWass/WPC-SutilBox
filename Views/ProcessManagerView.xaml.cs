using System.Windows.Controls;
using Wpc_SutilBox.ViewModels;

namespace Wpc_SutilBox.Views
{
    public partial class ProcessManagerView : UserControl
    {
        public ProcessManagerView()
        {
            InitializeComponent();
        }

        private void ProcessManagerView_OnLoaded(object sender, System.Windows.RoutedEventArgs e)
        {
            if (DataContext is MainViewModel viewModel &&
                viewModel.RefreshProcessesCommand.CanExecute(null))
            {
                viewModel.RefreshProcessesCommand.Execute(null);
            }
        }
    }
}
