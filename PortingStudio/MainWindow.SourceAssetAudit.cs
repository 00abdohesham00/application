using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _sourceAssetAuditCancellation;

    private async void AuditSourceAssets_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReport is null || _lastTtGamesReport?.SourceAssetInventory is null ||
            string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show(
                this,
                "Choose a game folder and run Analyze Files before auditing source assets.",
                "Source analysis required",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_sourceAssetAuditCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _sourceAssetAuditCancellation = cancellation;
        CancelSourceAuditButton.IsEnabled = true;
        if (sender is Button button)
            button.IsEnabled = false;

        try
        {
            StatusText.Text = "Auditing source assets...";
            FooterText.Text =
                "Computing bounded streaming SHA-256 hashes and building a conservative readiness report. Source files remain unchanged.";

            string root = _lastReport.RootPath;
            string[] paths = _lastReport.Files
                .Select(file => System.IO.Path.Combine(root, file.RelativePath))
                .ToArray();
            SourceAssetInventoryReport inventory = _lastTtGamesReport.SourceAssetInventory;

            SourceAssetReadinessReport report = await Task.Run(() =>
            {
                SourceAssetDuplicateAuditReport duplicates =
                    new SourceAssetDuplicateAnalyzer().Analyze(paths, cancellation.Token);
                return new SourceAssetReadinessReportBuilder().Build(
                    inventory, duplicates, cancellation.Token, inventoryRoot: root);
            }, cancellation.Token);

            string? exportedReportPath = null;
            SaveFileDialog exportDialog = new()
            {
                Title = "Export source asset readiness report",
                Filter = "JSON report (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = System.IO.Path.GetFileName(root.TrimEnd(
                    System.IO.Path.DirectorySeparatorChar,
                    System.IO.Path.AltDirectorySeparatorChar)) + ".source-readiness.json",
                OverwritePrompt = true
            };
            if (exportDialog.ShowDialog(this) == true)
            {
                SourceAssetReadinessReport portableReport = report with
                {
                    DuplicateGroups = report.DuplicateGroups.Select(group => group with
                    {
                        Files = group.Files.Select(file => file with
                        {
                            Path = System.IO.Path.GetRelativePath(root, file.Path)
                                .Replace(System.IO.Path.DirectorySeparatorChar, '/')
                                .Replace(System.IO.Path.AltDirectorySeparatorChar, '/')
                        }).ToArray()
                    }).ToArray()
                };
                string json = JsonSerializer.Serialize(portableReport, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = true
                });
                string temporaryPath = exportDialog.FileName + "." +
                    Guid.NewGuid().ToString("N") + ".partial";
                try
                {
                    await System.IO.File.WriteAllTextAsync(
                        temporaryPath, json, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    System.IO.File.Move(temporaryPath, exportDialog.FileName, overwrite: true);
                    exportedReportPath = exportDialog.FileName;
                }
                finally
                {
                    try
                    {
                        if (System.IO.File.Exists(temporaryPath))
                            System.IO.File.Delete(temporaryPath);
                    }
                    catch
                    {
                        // Preserve the original export, cancellation, or publication error.
                    }
                }
            }

            var summary = new StringBuilder();
            summary.AppendLine("SOURCE ASSET READINESS AUDIT");
            summary.AppendLine($"Files reviewed: {report.FilesReviewed:N0}");
            summary.AppendLine($"Inventory size: {FormatBytes(report.InventoryBytes)}");
            summary.AppendLine($"Files successfully hashed for duplicates: {report.FilesHashedForDuplicates:N0} of {report.FilesReviewed:N0}");
            summary.AppendLine($"Bytes hashed for duplicate detection: {FormatBytes(report.DuplicateAuditBytesHashed)}");
            if (report.FilesHashedForDuplicates < report.FilesReviewed || report.Warnings.Count > 0)
                summary.AppendLine("Duplicate detection coverage is partial; review the warnings before treating the absence of a duplicate match as meaningful.");
            summary.AppendLine($"Signature verified; needs structural inspector: {report.SignatureVerifiedCount:N0}");
            summary.AppendLine($"Extension-only candidates: {report.CandidateCount:N0}");
            summary.AppendLine($"Malformed or truncated: {report.MalformedCount:N0}");
            summary.AppendLine($"Unknown formats: {report.UnknownCount:N0}");
            summary.AppendLine($"Byte-identical duplicate groups: {report.DuplicateGroupCount:N0}");
            summary.AppendLine($"Files in duplicate groups: {report.FilesInDuplicateGroups:N0}");
            summary.AppendLine();

            foreach (SourceAssetDuplicateGroup group in report.DuplicateGroups.Take(20))
            {
                summary.AppendLine($"{group.Files.Count:N0} identical file(s), {FormatBytes(group.SizeBytes)}, SHA-256 {group.Sha256}");
                foreach (SourceAssetDuplicateFile file in group.Files.Take(8))
                    summary.AppendLine($"  {System.IO.Path.GetRelativePath(root, file.Path)}");
                if (group.Files.Count > 8)
                    summary.AppendLine($"  ... and {group.Files.Count - 8:N0} more");
            }

            if (report.DuplicateGroupCount > 20)
                summary.AppendLine($"Only the first 20 of {report.DuplicateGroupCount:N0} duplicate groups are shown.");

            summary.AppendLine();
            const int maximumDisplayedReadinessItems = 50;
            summary.AppendLine($"Per-file readiness (first {Math.Min(report.Items.Count, maximumDisplayedReadinessItems):N0} of {report.Items.Count:N0}):");
            foreach (SourceAssetReadinessItem item in report.Items.Take(maximumDisplayedReadinessItems))
            {
                string displayPath = string.IsNullOrWhiteSpace(item.RelativePath)
                    ? item.FileName
                    : item.RelativePath;
                summary.AppendLine($"{item.State} | {displayPath} | {FormatBytes(item.SizeBytes)}");
                summary.AppendLine($"  Next step: {item.NextStep}");
            }
            if (report.Items.Count > maximumDisplayedReadinessItems)
                summary.AppendLine($"  ... and {report.Items.Count - maximumDisplayedReadinessItems:N0} more files; the complete inventory remains available in the analysis report.");

            if (report.Warnings.Count > 0)
            {
                summary.AppendLine();
                summary.AppendLine($"Warnings: {report.Warnings.Count:N0}");
                foreach (string warning in report.Warnings.Take(20))
                    summary.AppendLine($"  WARNING: {warning}");
                if (report.Warnings.Count > 20)
                    summary.AppendLine($"  ... and {report.Warnings.Count - 20:N0} more");
            }

            summary.AppendLine();
            summary.AppendLine("Limitations:");
            foreach (string limitation in report.Limitations)
                summary.AppendLine($"  - {limitation}");

            InspectionText.Text = summary.ToString();
            StatusText.Text = "Source asset audit complete";
            FooterText.Text = exportedReportPath is null
                ? "Audit is read-only. Matching hashes mean byte-identical content, not semantic equivalence or Xbox 360 compatibility. JSON export was skipped."
                : $"Audit is read-only. JSON report exported to {exportedReportPath}. Duplicate-group paths are relative to the selected source root.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Source asset audit cancelled";
            FooterText.Text = "Hashing stopped. Source files were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Source asset audit failed";
            FooterText.Text = "Source files were not modified.";
            MessageBox.Show(this, ex.Message, "Source asset audit error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _sourceAssetAuditCancellation = null;
            CancelSourceAuditButton.IsEnabled = false;
            if (sender is Button actionButton)
                actionButton.IsEnabled = true;
        }
    }

    private void CancelSourceAudit_Click(object sender, RoutedEventArgs e)
    {
        _sourceAssetAuditCancellation?.Cancel();
        CancelSourceAuditButton.IsEnabled = false;
        StatusText.Text = "Cancelling source asset audit...";
        FooterText.Text = "Waiting for bounded hashing and readiness analysis to stop.";
    }
}
