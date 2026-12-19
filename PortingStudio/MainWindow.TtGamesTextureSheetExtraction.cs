using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private void OpenTtGamesTextureSheetExtraction_Click(object sender, RoutedEventArgs e)
    {
        var window = new TtGamesTextureSheetExtractionWindow { Owner = this };
        window.ShowDialog();
    }
}
