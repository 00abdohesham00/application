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
    private CancellationTokenSource? _preparedPackageAuditCancellation;

    private async void AuditPreparedPackage_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog folderDialog = new()
        {
            Title = "Select a prepared game-asset package to audit",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true)
            return;

        string packageRoot = folderDialog.FolderName;
        SaveFileDialog reportDialog = new()
        {
            Title = "Save the package-wide readiness report outside the package",
            InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(packageRoot)),
            FileName = Path.GetFileName(Path.TrimEndingDirectorySeparator(packageRoot)) +
                "-readiness-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".json",
            Filter = "JSON report (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (reportDialog.ShowDialog(this) != true)
            return;

        if (_preparedPackageAuditCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _preparedPackageAuditCancellation = cancellation;
        CancelPreparedPackageAuditButton.IsEnabled = true;
        System.Windows.Controls.Button? auditButton = sender as System.Windows.Controls.Button;
        if (auditButton is not null)
            auditButton.IsEnabled = false;

        StatusText.Text = "Auditing prepared package...";
        FooterText.Text = "Running read-only semantic, integrity, mesh, skeletal, material and texture checks. The report is saved outside the package.";

        try
        {
            var auditor = new Xbox360PreparedPackageReadinessAuditor();
            var result = await Task.Run(() =>
            {
                Xbox360PreparedPackageReadinessReport report =
                    auditor.Audit(packageRoot, cancellation.Token);
                string path = auditor.WriteReport(reportDialog.FileName, packageRoot, report, cancellation.Token);
                return (Report: report, Path: path);
            }, cancellation.Token);

            string summary =
                "PREPARED PACKAGE READINESS AUDIT\n\n" +
                $"Package: {result.Report.PackageDirectory}\n" +
                $"Files discovered: {result.Report.FilesDiscovered:N0}\n" +
                $"Checks passed: {result.Report.ChecksPassed:N0}\n" +
                $"Checks failed: {result.Report.ChecksFailed:N0}\n" +
                $"Informational checks: {result.Report.ChecksInformational:N0}\n" +
                $"Internal consistency: {(result.Report.IsInternallyConsistent ? "PASSED" : "FAILED")}\n" +
                $"Package-wide SHA-256 inventory: {(result.Report.PackageIntegrityVerified ? "VERIFIED" : "NOT VERIFIED — manifest missing or invalid")}\n" +
                "Native Xbox 360 build ready: NO — native resource/runtime stages remain incomplete.\n\n" +
                string.Join("\n", result.Report.Findings.Take(48).Select(item =>
                    $"[{item.Status}] {item.Category}: {item.RelativePath} — {item.Summary}")) +
                "\n\nNATIVE BUILD BLOCKERS\n" +
                string.Join("\n", result.Report.NativeBuildBlockers.Select(item => "• " + item)) +
                $"\n\nReport: {result.Path}";

            InspectionText.Text = summary;
            StatusText.Text = result.Report.ChecksFailed > 0
                ? $"Prepared package audit found {result.Report.ChecksFailed:N0} failing check(s)"
                : result.Report.PackageIntegrityVerified
                    ? "Prepared package audit completed — integrity manifest verified"
                    : "Audit completed — package-wide integrity remains unverified";
            FooterText.Text = "Audit is read-only. A clean result verifies discovered intermediate packages only; it does not certify an Xbox 360 game build.";
            MessageBox.Show(this, summary,
                "Prepared package readiness audit",
                MessageBoxButton.OK,
                result.Report.ChecksFailed == 0 && result.Report.PackageIntegrityVerified
                    ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Prepared package audit cancelled";
            FooterText.Text = "The selected package was not modified. No partial report was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Prepared package audit failed";
            FooterText.Text = "The selected package was not modified.";
            MessageBox.Show(this, ex.Message, "Package audit error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _preparedPackageAuditCancellation = null;
            CancelPreparedPackageAuditButton.IsEnabled = false;
            if (auditButton is not null)
                auditButton.IsEnabled = true;
        }
    }

    private void CancelPreparedPackageAudit_Click(object sender, RoutedEventArgs e)
    {
        _preparedPackageAuditCancellation?.Cancel();
        CancelPreparedPackageAuditButton.IsEnabled = false;
        StatusText.Text = "Cancelling prepared package audit...";
        FooterText.Text = "Waiting for the current safe validation step to stop. Source and package files remain unchanged.";
    }
}
