using System;
using System.Threading;
using System.Windows;

namespace PortingStudio;

public partial class Xbox360CompatibilityEngineWindow
{
    private CancellationTokenSource? _preparedPackageCancellation;

    private void CancelPreparedPackage_Click(object sender, RoutedEventArgs e)
    {
        _preparedPackageCancellation?.Cancel();
        CancelPreparedPackageButton.IsEnabled = false;
        OperationStatusText.Text = "Cancelling prepared-package workflow and discarding staged package output...";
    }
}
