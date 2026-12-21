using Microsoft.Win32;
using PortingStudio.Services;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private async void VerifyPreparedPackageDependencyGraph_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog folderDialog = new()
        {
            Title = "Select a prepared package containing dependency-graph.json",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true)
            return;

        VerifyPreparedPackageDependencyGraphButton.IsEnabled = false;
        StatusText.Text = "Verifying prepared-package dependency graph...";
        FooterText.Text = "Checking the saved graph against current package files, edge targets and shader-plan metadata.";

        try
        {
            PreparedPackageDependencyGraphVerificationResult result = await Task.Run(() =>
                new PreparedPackageDependencyGraphVerifier().Verify(folderDialog.FolderName));
            string summary =
                "PREPARED PACKAGE DEPENDENCY GRAPH VERIFICATION\n\n" +
                $"Result: {(result.IsValid ? "VALID" : "INVALID")}\n" +
                $"Nodes checked: {result.NodesVerified:N0}\n" +
                $"Resolved edges checked: {result.ResolvedEdgesVerified:N0}\n" +
                $"Unresolved edges recorded: {result.UnresolvedEdgesVerified:N0}\n" +
                $"Issues: {result.Issues.Count:N0}\n" +
                string.Join("\n", result.Issues.Take(64).Select(issue => "• " + issue)) +
                "\n\nThis verifies report consistency against current files; it does not discover undocumented dependencies or certify native Xbox 360 compatibility.";
            InspectionText.Text = summary;
            StatusText.Text = result.IsValid
                ? "Dependency graph verification passed"
                : $"Dependency graph verification found {result.Issues.Count:N0} issue(s)";
            FooterText.Text = "Saved graph claims were checked against the current package. A valid result is not a native-console compatibility certificate.";
            MessageBox.Show(this, summary, "Dependency graph verification",
                MessageBoxButton.OK, result.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Dependency graph verification failed";
            FooterText.Text = "The graph may be missing, malformed, unsafe, or inconsistent with the selected package.";
            MessageBox.Show(this, ex.Message, "Dependency graph verification error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            VerifyPreparedPackageDependencyGraphButton.IsEnabled = true;
        }
    }
}
