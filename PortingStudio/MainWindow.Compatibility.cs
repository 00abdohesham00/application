using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private readonly CompatibilityAnalyzer _compatibilityAnalyzer = new();

    private async void OpenCompatibilityDashboard_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_lastReport == null)
        {
            MessageBox.Show(
                "Please choose a project folder and click Analyze Files first.",
                "No scan available",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (sender is Button button)
            button.IsEnabled = false;

        try
        {
            StatusText.Text = "Running compatibility analysis...";
            FooterText.Text = "Checking models, textures, material libraries and dependencies...";

            ScanReport scan = _lastReport;

            CompatibilityReport report = await Task.Run(
                () => _compatibilityAnalyzer.Analyze(scan));

            CompatibilityDashboardWindow dashboard = new(report)
            {
                Owner = this
            };

            StatusText.Text = "Compatibility analysis complete";
            FooterText.Text =
                $"Readiness estimate: {report.ReadinessScore}/100 — {report.Rating}. " +
                "This is structural analysis, not console certification.";

            dashboard.ShowDialog();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Compatibility analysis failed";

            MessageBox.Show(
                ex.Message,
                "Compatibility analysis error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (sender is Button actionButton)
                actionButton.IsEnabled = true;
        }
    }
    private void OpenXbox360Engine_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReport == null)
        {
            MessageBox.Show(this, "Choose a project folder and click Analyze Files first.", "No scan available", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Xbox360CompatibilityEngineWindow window = new(_lastReport) { Owner = this };
        window.ShowDialog();
    }

}
