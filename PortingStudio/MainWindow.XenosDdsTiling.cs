using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private void OpenXenosDdsTiling_Click(object sender, RoutedEventArgs e)
    {
        var window = new Xbox360DdsTilingWindow { Owner = this };
        window.ShowDialog();
    }

    private void OpenExplicitXenosMipPackage_Click(object sender, RoutedEventArgs e)
    {
        var window = new Xbox360ExplicitMipPackageWindow { Owner = this };
        window.ShowDialog();
    }

    private void OpenXenosResourceAudit_Click(object sender, RoutedEventArgs e)
    {
        var window = new Xbox360ResourceLayoutAuditWindow { Owner = this };
        window.ShowDialog();
    }
}
