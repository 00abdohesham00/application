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
    private CancellationTokenSource? _cc4LogicalExtractionCancellation;

    private async void ExtractCc4LogicalFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_cc4LogicalExtractionCancellation is not null)
            return;

        var datDialog = new OpenFileDialog
        {
            Title = "Select an authorized TT Games CC4 DAT file",
            Filter = "DAT archives (*.dat)|*.dat|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (datDialog.ShowDialog(this) != true)
            return;

        var parentDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for a new logical-path extraction directory",
            FolderName = Path.GetDirectoryName(datDialog.FileName) ?? string.Empty,
            Multiselect = false
        };
        if (parentDialog.ShowDialog() != true)
            return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _cc4LogicalExtractionCancellation = cancellation;
        CancelCc4LogicalExtractionButton.IsEnabled = true;
        System.Windows.Controls.Button? extractButton = sender as System.Windows.Controls.Button;
        if (extractButton is not null)
            extractButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Resolving CC4 logical archive paths...";
            FooterText.Text = "Re-inspecting DAT/HDR name metadata and physical record bounds.";
            TtGamesDatHeaderReport metadata = await Task.Run(
                () => new TtGamesDatHeaderInspector().Inspect(datDialog.FileName, cancellationToken: token), token);
            token.ThrowIfCancellationRequested();

            TtGamesDatLogicalFile[] logicalFiles =
                metadata.LogicalFiles?.ToArray() ?? Array.Empty<TtGamesDatLogicalFile>();
            TtGamesDatPhysicalRecord[] physicalRecords =
                metadata.PhysicalRecords?.ToArray() ?? Array.Empty<TtGamesDatPhysicalRecord>();
            int resolvedCount = logicalFiles.Count(item => item.HasResolvedName);
            if (metadata.Format != "CC4/0TAD" || resolvedCount == 0 || physicalRecords.Length == 0)
            {
                MessageBox.Show(this,
                    "No resolved logical filenames and validated physical records were available. No output was created.\n\n" +
                    metadata.Assessment,
                    "CC4 logical extraction unavailable",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var mappingSummary = logicalFiles.Where(item => item.HasResolvedName)
                .GroupBy(item => item.MappingMethod)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key}: {group.Count():N0}");
            MessageBoxResult approval = MessageBox.Show(this,
                $"The CC4 inspector found {resolvedCount:N0} logical file(s) with resolved names and " +
                $"{physicalRecords.Length:N0} bounded physical record(s).\n\n" +
                string.Join("\n", mappingSummary) + "\n\n" +
                "Only entries with a resolved name AND a direct Chunk2 index hint or name-CRC mapping will be extracted. " +
                "Index/file-ID fallback mappings are skipped as uncertain. Unsafe paths, duplicate output paths, " +
                "out-of-bounds records and unsupported codecs abort the staged operation.\n\n" +
                "Important: CC4 logical-to-physical mapping is based on reverse-engineered metadata and has not been " +
                "validated against a real LEGO Batman 3 sample. Output files are decoded payloads, not certified assets.\n\nContinue?",
                "Confirm resolved CC4 logical extraction",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (approval != MessageBoxResult.Yes)
                return;

            string baseName = Path.GetFileNameWithoutExtension(datDialog.FileName);
            if (string.IsNullOrWhiteSpace(baseName))
                baseName = "DAT";
            string outputDirectory = Path.Combine(
                parentDialog.FolderName, baseName + ".cc4-logical-assets");

            StatusText.Text = "Decoding resolved CC4 logical files...";
            FooterText.Text = "Validating archive paths, source ranges, codecs and output hashes.";
            TtGamesDatLogicalExtractionReport result = await Task.Run(
                () => new TtGamesDatLogicalFileExtractor().Extract(
                    datDialog.FileName, logicalFiles, physicalRecords, outputDirectory, token), token);

            StatusText.Text = "CC4 logical-path extraction completed.";
            FooterText.Text = $"Wrote {result.FilesWritten:N0} logical files ({result.UnpackedBytesWritten:N0} bytes); " +
                $"skipped {result.UnresolvedNamesSkipped:N0} unresolved names and {result.UnresolvedMappingsSkipped:N0} uncertain mappings.";
            MessageBox.Show(this,
                $"Files written: {result.FilesWritten:N0}\n" +
                $"Unresolved names skipped: {result.UnresolvedNamesSkipped:N0}\n" +
                $"Stored bytes read: {result.StoredBytesRead:N0}\n" +
                $"Decoded bytes written: {result.UnpackedBytesWritten:N0}\n\n" +
                $"Output: {result.OutputDirectory}\n\n" +
                string.Join("\n", result.Warnings),
                "CC4 logical extraction complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText.Text = "CC4 logical extraction cancelled. Staged output was discarded.";
            FooterText.Text = "No partial logical-path directory was published.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or
                                   NotSupportedException or OverflowException)
        {
            StatusText.Text = "CC4 logical extraction failed: " + ex.Message;
            FooterText.Text = "Staged output was discarded; the source DAT was not modified.";
            MessageBox.Show(this, ex.Message, "CC4 logical extraction error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cc4LogicalExtractionCancellation = null;
            CancelCc4LogicalExtractionButton.IsEnabled = false;
            if (extractButton is not null)
                extractButton.IsEnabled = true;
        }
    }

    private void CancelCc4LogicalExtraction_Click(object sender, RoutedEventArgs e)
    {
        _cc4LogicalExtractionCancellation?.Cancel();
        CancelCc4LogicalExtractionButton.IsEnabled = false;
        StatusText.Text = "Cancelling CC4 logical extraction...";
    }
}
