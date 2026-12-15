using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpc_SutilBox.ViewModels;

namespace Wpc_SutilBox.Views
{
    public partial class DiskHealthView : UserControl
    {
        public DiskHealthView()
        {
            InitializeComponent();
        }

        private void TreemapBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement element || element.DataContext is not DiskTreemapBox box
                || DataContext is not StorageViewModel vm)
                return;

            if (e.ClickCount >= 2 && box.IsFolder)
                vm.EnterDirectoryCommand.Execute(box.Node);
            else
                vm.SelectBoxCommand.Execute(box);
        }

        private void DiskItemRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount >= 2 && sender is FrameworkElement element
                && element.DataContext is DiskItemRow row && row.IsFolder
                && DataContext is StorageViewModel vm)
                vm.EnterDirectoryCommand.Execute(row.Node);
        }

        private void ItemCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is DiskItemRow row
                && DataContext is StorageViewModel vm)
                vm.ToggleCheckCommand.Execute(row);
        }
    }
}
