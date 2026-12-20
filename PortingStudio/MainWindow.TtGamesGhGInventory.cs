using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private void OpenTtGamesGhGInventory_Click(object sender, RoutedEventArgs e)
    {
        var window = new TtGamesGhGInventoryWindow { Owner = this };
        window.ShowDialog();
    }
}
