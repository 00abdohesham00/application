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
    private CancellationTokenSource? _ttGamesPreparationPipelineCancellation;

    private async void PrepareTtGamesDatPipeline_Click(object sender, RoutedEventArgs e)
    {
        if (_ttGamesPreparationPipelineCancellation is not null)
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

        string? hdrPath = File.Exists(Path.ChangeExtension(datDialog.FileName, ".hdr"))
            ? Path.ChangeExtension(datDialog.FileName, ".hdr")
            : null;
        var parentDialog = new OpenFolderDialog
        {
            Title = "Choose a parent folder for a new combined CC4 preparation output",
            FolderName = Path.GetDirectoryName(datDialog.FileName) ?? string.Empty,
            Multiselect = false
        };
        if (parentDialog.ShowDialog() != true)
            return;

        TtGamesDatHeaderReport preview;
        try
        {
            StatusText.Text = "Inspecting CC4 metadata before pipeline confirmation...";
            preview = await Task.Run(() => new TtGamesDatHeaderInspector().Inspect(
                datDialog.FileName, hdrPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or
                                   NotSupportedException or OverflowException)
        {
            MessageBox.Show(this, ex.Message, "CC4 metadata inspection failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = "CC4 preparation was not started.";
            return;
        }

        if (preview.Format != "CC4/0TAD" || preview.PhysicalRecords is not { Count: > 0 })
        {
            MessageBox.Show(this,
                "The selected DAT/HDR pair did not produce a supported CC4 physical-record inventory.\n\n" +
                preview.Assessment,
                "CC4 preparation unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
            StatusText.Text = "No supported CC4 inventory was found.";
            return;
        }

        long storedBytes = preview.PhysicalRecords.Sum(record => (long)record.StoredSize);
        long unpackedBytes = preview.PhysicalRecords.Sum(record => (long)record.UnpackedSize);
        string capWarning = preview.PhysicalRecordsOmitted == 0 && preview.LogicalFilesOmitted == 0
            ? string.Empty
            : $"\n\nSafety-cap omissions: {preview.PhysicalRecordsOmitted:N0} physical records; " +
              $"{preview.LogicalFilesOmitted:N0} logical files. Full pipeline execution will refuse incomplete inventories.";
        MessageBoxResult approval = MessageBox.Show(this,
            $"CC4 format: {preview.Format}\n" +
            $"Physical records: {preview.PhysicalRecords.Count:N0}\n" +
            $"Physical table type: {preview.PhysicalRecordType?.ToString() ?? "unknown"}\n" +
            $"Record width: {(preview.PhysicalRecordSizeBytes?.ToString() ?? "unknown")} bytes\n" +
            $"Layout family: {preview.PhysicalRecordLayout ?? "unknown"}\n" +
            $"Logical filename entries: {preview.LogicalFiles?.Count ?? 0:N0}\n" +
            $"Stored bytes: {storedBytes:N0}\n" +
            $"Declared unpacked bytes: {unpackedBytes:N0}\n" +
            $"HDR companion: {(hdrPath is null ? "not found" : Path.GetFileName(hdrPath))}\n\n" +
            "The pipeline will inspect the archive, decompress supported LZ2K/DFLT/ZLIB records, " +
            "identify common decoded signatures, and extract only resolved logical paths with supported mappings. " +
            "Unsupported codecs or malformed records stop the staged operation.\n\n" +
            "This does not decrypt PS4 PKG/PFS content or decode proprietary mesh/animation formats." +
            capWarning + "\n\nContinue?",
            "Confirm combined CC4 preparation", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (approval != MessageBoxResult.Yes)
            return;

        string baseName = Path.GetFileNameWithoutExtension(datDialog.FileName);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = "DAT";
        string outputDirectory = Path.Combine(
            parentDialog.FolderName, baseName + ".cc4-prepared");

        using var cancellation = new CancellationTokenSource();
        _ttGamesPreparationPipelineCancellation = cancellation;
        CancelTtGamesPreparationPipelineButton.IsEnabled = true;
        System.Windows.Controls.Button? actionButton =
            sender as System.Windows.Controls.Button;
        if (actionButton is not null)
            actionButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Running the combined CC4 preparation pipeline...";
            FooterText.Text = "Inspecting, decompressing, identifying and reconstructing resolved paths into one staged output.";
            TtGamesDatPreparationPipelineResult result = await Task.Run(
                () => new TtGamesDatPreparationPipelineService().Prepare(
                    datDialog.FileName, outputDirectory, hdrPath, cancellation.Token),
                cancellation.Token);

            StatusText.Text = "Combined CC4 preparation pipeline completed.";
            FooterText.Text = $"Decoded and verified {result.DecodedRecordsVerified:N0} records and {result.StoredSourceRangesVerified:N0} source ranges; identified {result.RecognizedAssets:N0} assets; verified {result.LogicalFilesVerified:N0} logical files; extracted {result.LogicalFilesWritten:N0} resolved paths.";
            MessageBox.Show(this,
                $"CC4 preparation completed.\n\n" +
                $"Physical records: {result.PhysicalRecordsDiscovered:N0}\n" +
                $"Logical filename entries: {result.LogicalFilesDiscovered:N0}\n" +
                $"Decoded records: {result.DecodedRecordsWritten:N0}\n" +
                $"Decoded outputs verified: {result.DecodedRecordsVerified:N0}\n" +
                $"Original DAT ranges re-hashed: {result.StoredSourceRangesVerified:N0}\n" +
                $"Recognized assets: {result.RecognizedAssets:N0}\n" +
                $"Unknown assets: {result.UnknownAssets:N0}\n" +
                $"Resolved logical files written: {result.LogicalFilesWritten:N0}\n" +
                $"Resolved logical files verified: {result.LogicalFilesVerified:N0}\n\n" +
                $"Output: {result.OutputDirectory}\n" +
                $"Pipeline report: {result.PipelineReportPath}\n\n" +
                string.Join("\n", result.Warnings),
                "CC4 preparation complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "CC4 preparation cancelled. All staged pipeline output was discarded.";
            FooterText.Text = "No partial combined output directory was published.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or
                                   NotSupportedException or OverflowException)
        {
            StatusText.Text = "CC4 preparation failed: " + ex.Message;
            FooterText.Text = "The combined staging directory was discarded; source DAT/HDR files were not modified.";
            MessageBox.Show(this, ex.Message, "CC4 preparation pipeline error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _ttGamesPreparationPipelineCancellation = null;
            CancelTtGamesPreparationPipelineButton.IsEnabled = false;
            if (actionButton is not null)
                actionButton.IsEnabled = true;
        }
    }

    private void CancelTtGamesPreparationPipeline_Click(object sender, RoutedEventArgs e)
    {
        _ttGamesPreparationPipelineCancellation?.Cancel();
        CancelTtGamesPreparationPipelineButton.IsEnabled = false;
        StatusText.Text = "Cancelling the combined CC4 preparation pipeline...";
    }
}
