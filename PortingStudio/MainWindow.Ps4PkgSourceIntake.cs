using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _pkgSourceIntakeCancellation;

    private async void AnalyzePkgSource_Click(object sender, RoutedEventArgs e)
    {
        if (_pkgSourceIntakeCancellation is not null)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Select an authorized PS4 PKG for source intake",
            Filter = "PlayStation 4 packages (*.pkg)|*.pkg|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var cancellation = new CancellationTokenSource();
        _pkgSourceIntakeCancellation = cancellation;
        CancelPkgSourceIntakeButton.IsEnabled = true;
        AnalyzePkgSourceButton.IsEnabled = false;
        StatusText.Text = "Inspecting PS4 PKG header, entry inventory and plaintext title metadata...";
        FooterText.Text = "Read-only source intake. Encrypted content and the PFS image are not opened.";

        try
        {
            Ps4PkgSourceIntakeReport report = await Task.Run(
                () => new Ps4PkgSourceIntakeService().Inspect(dialog.FileName, cancellation.Token),
                cancellation.Token);

            Ps4TitleMetadata? title = report.TitleMetadata;
            var lines = new List<string>
            {
                "PS4 PACKAGE SOURCE INTAKE",
                "",
                $"File: {Path.GetFileName(report.Header.SourcePath)}",
                $"Size: {report.Header.ActualPackageSize:N0} bytes",
                $"Content ID: {Display(report.Header.ContentId)}",
                $"Content type: {report.Header.ContentTypeName}",
                $"Title: {Display(title?.Title)}",
                $"Title ID: {Display(title?.TitleId)}",
                $"Application version: {Display(title?.ApplicationVersion)}",
                $"SFO content ID: {Display(title?.ContentId)}",
                "",
                $"Entry records: {report.Entries.Count:N0}",
                $"Plaintext-marked entries: {report.PlaintextEntryCount:N0}",
                $"Encrypted-marked entries: {report.EncryptedEntryCount:N0}",
                $"Invalid entry ranges: {report.Header.InvalidEntryRangeCount:N0}",
                "",
                "ENTRY FAMILY COUNTS"
            };
            lines.AddRange(report.EntryFamilies.Select(pair => $"{pair.Key}: {pair.Value:N0}"));
            lines.Add("");
            lines.Add("ENTRY INVENTORY (first 80)");
            lines.AddRange(report.Entries.Take(80).Select(entry =>
                $"0x{entry.Id:X4} | {entry.KnownName} | {entry.Size:N0} bytes | offset 0x{entry.Offset:X8} | {(entry.IsEncrypted ? "encrypted flag" : "not marked encrypted")}"));
            if (report.Entries.Count > 80)
                lines.Add($"... {report.Entries.Count - 80:N0} additional entries omitted from this dialog.");
            lines.Add("");
            if (savedReportPath is not null)\n            {\n                lines.Add("");\n                lines.Add("Saved complete inventory: " + savedReportPath);\n            }\n            lines.Add("");\n            lines.Add("WARNINGS");
            lines.AddRange(report.Warnings.Count == 0 ? new[] { "None reported by the bounded metadata inspection." } : report.Warnings);
            lines.Add("");
            lines.Add("LIMITATIONS");
            lines.AddRange(report.Limitations.Select(item => "• " + item));

            string? savedReportPath = null;
            var saveDialog = new SaveFileDialog
            {
                Title = "Save complete PS4 PKG source intake inventory",
                Filter = "PKG source intake report (*.json)|*.json",
                FileName = Path.GetFileNameWithoutExtension(dialog.FileName) + ".pkg-intake.json",
                InitialDirectory = Path.GetDirectoryName(dialog.FileName),
                AddExtension = true,
                DefaultExt = ".json",
                OverwritePrompt = false
            };
            if (saveDialog.ShowDialog(this) == true)
            {
                new Ps4PkgSourceIntakeReportFileService().WriteAtomic(
                    saveDialog.FileName, report, cancellation.Token);
                savedReportPath = saveDialog.FileName;
            }

            StatusText.Text = $"PS4 PKG source intake complete: {report.Entries.Count:N0} entries";
            FooterText.Text = "Inventory is metadata evidence only; no game resources were decrypted or converted.";
            MessageBox.Show(this, string.Join(Environment.NewLine, lines),
                "PS4 PKG source intake", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "PS4 PKG source intake cancelled";
            FooterText.Text = "Temporary metadata was discarded. The source package was not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "PS4 PKG source intake failed";
            MessageBox.Show(this, ex.Message, "PS4 PKG intake error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _pkgSourceIntakeCancellation = null;
            cancellation.Dispose();
            CancelPkgSourceIntakeButton.IsEnabled = false;
            AnalyzePkgSourceButton.IsEnabled = true;
        }

        static string Display(string? value) =>
            string.IsNullOrWhiteSpace(value) ? "(not declared)" : value;
    }

    private void CancelPkgSourceIntake_Click(object sender, RoutedEventArgs e)
    {
        _pkgSourceIntakeCancellation?.Cancel();
        StatusText.Text = "Cancelling PS4 PKG source intake...";
    }
}
