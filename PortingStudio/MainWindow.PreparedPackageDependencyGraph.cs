using Microsoft.Win32;
using PortingStudio.Services;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _preparedPackageDependencyGraphCancellation;

    private async void BuildPreparedPackageDependencyGraph_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog folderDialog = new()
        {
            Title = "Select a prepared game-asset package for dependency graph generation",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true)
            return;

        string packageRoot = folderDialog.FolderName;
        if (_preparedPackageDependencyGraphCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _preparedPackageDependencyGraphCancellation = cancellation;
        BuildPreparedPackageDependencyGraphButton.IsEnabled = false;
        CancelPreparedPackageDependencyGraphButton.IsEnabled = true;
        StatusText.Text = "Building prepared-package dependency graph...";
        FooterText.Text = "Resolving OBJ/MTL/texture, GLB image, skeletal and TT Games crop dependencies. Reports are written inside the selected package; source assets are not modified.";

        try
        {
            PreparedPackageDependencyGraphResult result = await Task.Run(() =>
                new PreparedPackageDependencyGraphService().AnalyzeAndWrite(
                    packageRoot, cancellation.Token), cancellation.Token);

            string summary =
                "PREPARED PACKAGE DEPENDENCY GRAPH\n\n" +
                $"Files inventoried: {result.FilesInventoried:N0}\n" +
                $"OBJ models analyzed: {result.ModelsAnalyzed:N0}\n" +
                $"Material libraries analyzed: {result.MaterialLibrariesAnalyzed:N0}\n" +
                $"Dependency edges: {result.EdgesAnalyzed:N0}\n" +
                $"Unresolved references: {result.UnresolvedReferences:N0}\n" +
                $"Dependency closure: {(result.UnresolvedReferences == 0 ? "CLOSED FOR IMPLEMENTED ANALYZERS" : "INCOMPLETE — REVIEW UNRESOLVED REFERENCES")}\n\n" +
                "The graph covers implemented analyzers only; closure is not proof that undocumented game dependencies have been discovered. The shader translation plan is metadata, not native Xbox 360 shader bytecode.\n\n" +
                $"Graph report: {result.OutputPath}\n" +
                $"Warnings: {result.Warnings.Count:N0}\n" +
                string.Join("\n", result.Warnings.Take(32).Select(item => "• " + item));

            InspectionText.Text = summary;
            StatusText.Text = result.UnresolvedReferences == 0
                ? "Dependency graph generated — implemented references resolved"
                : $"Dependency graph generated — {result.UnresolvedReferences:N0} unresolved reference(s)";
            FooterText.Text = "Dependency graph and material shader planning metadata were generated. This does not certify native Xbox 360 compatibility.";
            MessageBox.Show(this, summary, "Prepared package dependency graph",
                MessageBoxButton.OK,
                result.UnresolvedReferences == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Dependency graph generation cancelled";
            FooterText.Text = "The current analysis was cancelled. Any already-published output is not overwritten; use a fresh package for a new graph.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Dependency graph generation failed";
            FooterText.Text = "Check the selected package and whether dependency graph output files already exist.";
            MessageBox.Show(this, ex.Message, "Dependency graph error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _preparedPackageDependencyGraphCancellation = null;
            BuildPreparedPackageDependencyGraphButton.IsEnabled = true;
            CancelPreparedPackageDependencyGraphButton.IsEnabled = false;
        }
    }

    private void CancelPreparedPackageDependencyGraph_Click(object sender, RoutedEventArgs e)
    {
        _preparedPackageDependencyGraphCancellation?.Cancel();
        CancelPreparedPackageDependencyGraphButton.IsEnabled = false;
        StatusText.Text = "Cancelling dependency graph generation...";
        FooterText.Text = "Waiting for the current bounded analysis step to stop.";
    }
}
