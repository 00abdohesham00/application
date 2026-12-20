using Microsoft.Win32;
using PortingStudio.Services;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _cc4DecodedExtractionCancellation;

    private async void ExtractCc4DecodedRecords_Click(object sender, RoutedEventArgs e)
    {
        if (_cc4DecodedExtractionCancellation is not null)
            return;

        var datDialog = new OpenFileDialog
        {
            Title = "Select an authorized TT Games DAT file",
            Filter = "DAT archives (*.dat)|*.dat|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (datDialog.ShowDialog(this) != true)
            return;

        var parentDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for a new decoded-record output directory",
            FolderName = Path.GetDirectoryName(datDialog.FileName) ?? string.Empty,
            Multiselect = false
        };
        if (parentDialog.ShowDialog() != true)
            return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _cc4DecodedExtractionCancellation = cancellation;
        CancelCc4DecodedExtractionButton.IsEnabled = true;
        System.Windows.Controls.Button? extractionButton = sender as System.Windows.Controls.Button;
        if (extractionButton is not null)
            extractionButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Inspecting CC4 physical record table...";
            FooterText.Text = "Only bounded metadata is read before decompression. Encrypted package content is not decrypted.";
            TtGamesDatHeaderReport metadata = await Task.Run(
                () => new TtGamesDatHeaderInspector().Inspect(
                    datDialog.FileName, cancellationToken: token), token);
            token.ThrowIfCancellationRequested();

            TtGamesDatPhysicalRecord[] records =
                metadata.PhysicalRecords?.ToArray() ?? Array.Empty<TtGamesDatPhysicalRecord>();
            if (metadata.Format != "CC4/0TAD" || records.Length == 0)
            {
                MessageBox.Show(this,
                    "No supported CC4 physical record inventory was available for this DAT/HDR pair. No output was created.\n\n" +
                    metadata.Assessment,
                    "CC4 decoded extraction unavailable",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            long storedBytes = records.Sum(record => (long)record.StoredSize);
            long unpackedBytes = records.Sum(record => (long)record.UnpackedSize);
            string omittedNote = metadata.PhysicalRecordsOmitted == 0
                ? string.Empty
                : $"\n\nThe inspector retained {records.Length:N0} records and omitted {metadata.PhysicalRecordsOmitted:N0} due to its reporting cap.";
            MessageBoxResult approval = MessageBox.Show(this,
                $"The metadata inspector found {records.Length:N0} physical record candidate(s).\n" +
                $"Stored bytes: {storedBytes:N0}\nDeclared unpacked bytes: {unpackedBytes:N0}\n\n" +
                "This operation decompresses supported LZ2K, DFLT and ZLIB chunks and copies equal-size raw chunks. " +
                "An unsupported codec or invalid record stops the entire staged extraction.\n\n" +
                "Research-derived logical filename hints may be attached from the CC4 name table, but original filesystem paths are not verified. PS4 package encryption is not decrypted and output assets are not yet identified." +
                omittedNote + "\n\nContinue?",
                "Confirm CC4 record decompression",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (approval != MessageBoxResult.Yes)
                return;

            string baseName = Path.GetFileNameWithoutExtension(datDialog.FileName);
            if (string.IsNullOrWhiteSpace(baseName))
                baseName = "DAT";
            string outputDirectory = Path.Combine(
                parentDialog.FolderName, baseName + ".cc4-decoded-records");

            StatusText.Text = "Decompressing supported TT Games DAT record chunks...";
            FooterText.Text = "Checking chunk signatures, Huffman tables, output sizes, source bounds and per-record SHA-256.";
            TtGamesDatDecodedExtractionReport result = await Task.Run(
                () => new TtGamesDatDecodedRecordExtractor().Extract(
                    datDialog.FileName, records, outputDirectory, token, metadata.LogicalFiles), token);

            int logicalNameHints = result.Records.Sum(record => record.LogicalFiles?.Count ?? 0);
            StatusText.Text = "TT Games DAT decoded-record extraction completed.";
            FooterText.Text = $"Decoded {result.RecordsWritten:N0} records; attached {logicalNameHints:N0} logical-name hint(s); wrote {result.UnpackedBytesWritten:N0} bytes.";
            string codecs = string.Join(", ", result.Records
                .Select(record => record.Compression)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal));
            MessageBox.Show(this,
                $"Decoded records: {result.RecordsWritten:N0}\n" +
                $"Stored bytes read: {result.StoredBytesRead:N0}\n" +
                $"Unpacked bytes written: {result.UnpackedBytesWritten:N0}\n" +
                $"Logical filename mapping hints: {logicalNameHints:N0}\n" +
                $"Codecs: {codecs}\n\n" +
                $"Output: {result.OutputDirectory}\n\n" +
                string.Join("\n", result.Warnings),
                "CC4 decoded extraction complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText.Text = "CC4 decoded extraction cancelled. Staged output was discarded.";
            FooterText.Text = "No partial decoded-record folder was published.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or
                                   NotSupportedException)
        {
            StatusText.Text = "CC4 decoded extraction failed: " + ex.Message;
            FooterText.Text = "Staged decoded output was discarded; the source DAT was not modified.";
            MessageBox.Show(this, ex.Message, "CC4 decoded extraction error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cc4DecodedExtractionCancellation = null;
            CancelCc4DecodedExtractionButton.IsEnabled = false;
            if (extractionButton is not null)
                extractionButton.IsEnabled = true;
        }
    }

    private void CancelCc4DecodedExtraction_Click(object sender, RoutedEventArgs e)
    {
        _cc4DecodedExtractionCancellation?.Cancel();
        CancelCc4DecodedExtractionButton.IsEnabled = false;
        StatusText.Text = "Cancelling CC4 decoded-record extraction...";
    }
}
