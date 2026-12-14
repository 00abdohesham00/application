using System;
using System.Windows;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private void CancelPkgMetadata_Click(object sender, RoutedEventArgs e)
    {
        _pkgMetadataExtractionCancellation?.Cancel();
        CancelPkgMetadataButton.IsEnabled = false;
        StatusText.Text = "Cancelling PKG metadata extraction...";
        FooterText.Text = "Waiting for staged metadata extraction to stop and clean its temporary output.";
    }
}
