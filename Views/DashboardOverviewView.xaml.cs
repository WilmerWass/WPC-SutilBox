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
        StatusCards.Columns = ActualWidth >= 560 ? 2 : 1;
        QuickLinksGrid.Columns = ActualWidth >= 1000 ? 4 : ActualWidth >= 560 ? 2 : 1;
    }
}