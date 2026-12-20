using System.Windows;
using Microsoft.Win32;

namespace PortingStudio;

public partial class MainWindow
{
    private void ValidatePreparedPackage_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog dialog = new()
        {
            Title = "Select an existing prepared asset package",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var window = new SemanticValidationWindow(dialog.FolderName)
        {
            Owner = this
        };
        window.ShowDialog();
    }
}
