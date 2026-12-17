using System.Windows;
using System.Windows.Controls;

namespace Wpc_SutilBox.Views;

public partial class DashboardOverviewView : UserControl
{
    public DashboardOverviewView()
    {
        InitializeComponent();
    }

    private void DashboardRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        StatusCards.Columns = ActualWidth >= 1024 ? 4 : ActualWidth >= 460 ? 2 : 1;
        QuickLinksGrid.Columns = ActualWidth >= 760 ? 4 : ActualWidth >= 460 ? 2 : 1;
    }
}