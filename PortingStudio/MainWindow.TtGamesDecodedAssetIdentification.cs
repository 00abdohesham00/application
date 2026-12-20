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
    private CancellationTokenSource? _decodedAssetIdentificationCancellation;

    private async void IdentifyDecodedAssets_Click(object sender, RoutedEventArgs e)
    {
        if (_decodedAssetIdentificationCancellation is not null)
            return;

        var folderDialog = new OpenFolderDialog
        {
            Title = "Select a folder created by Extract & Decompress CC4",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true)
            return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _decodedAssetIdentificationCancellation = cancellation;
        CancelDecodedAssetIdentificationButton.IsEnabled = true;
        System.Windows.Controls.Button? scanButton = sender as System.Windows.Controls.Button;
        if (scanButton is not null)
            scanButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Identifying decoded TT Games asset signatures...";
            FooterText.Text = "Reading bounded file prefixes and streaming SHA-256; source records are not modified.";
            TtGamesDecodedAssetInventoryReport result = await Task.Run(
                () => new TtGamesDecodedAssetIdentifier().Identify(folderDialog.FolderName, token), token);
            token.ThrowIfCancellationRequested();

            string recognized = string.Join("\n", result.Categories
                .Select(category =>
                    $"{category.DetectedFormat}: {category.Files:N0} file(s), {category.Bytes:N0} bytes " +
                    $"({category.Confidence} confidence; {category.SuggestedExtension})"));
            if (string.IsNullOrWhiteSpace(recognized))
                recognized = "No decoded records were available for classification.";

            int provenanceVerified = result.Findings.Count(item => item.SourceManifestVerified);
            int logicalNameHints = result.Findings.Sum(item => item.SourceLogicalFiles?.Count ?? 0);
            StatusText.Text = "Decoded TT Games asset identification completed.";
            FooterText.Text = $"Inspected {result.FilesInspected:N0} records ({result.BytesInspected:N0} bytes); " +
                $"recognized {result.RecognizedFiles:N0}, unknown {result.UnknownFiles:N0}; " +
                $"manifest matches {provenanceVerified:N0}, logical-name hints {logicalNameHints:N0}.";
            MessageBox.Show(this,
                $"Records inspected: {result.FilesInspected:N0}\n" +
                $"Bytes inspected: {result.BytesInspected:N0}\n" +
                $"Recognized: {result.RecognizedFiles:N0}\n" +
                $"Unknown: {result.UnknownFiles:N0}\n" +
                $"Decoded manifest matches: {provenanceVerified:N0}\n" +
                $"Logical filename mapping hints: {logicalNameHints:N0}\n\n" +
                "Format breakdown:\n" + recognized + "\n\n" +
                $"Inventory: {result.ReportPath}\n\n" +
                string.Join("\n", result.Warnings),
                "Decoded asset identification complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText.Text = "Decoded TT Games asset identification cancelled.";
            FooterText.Text = "No source record was modified.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or
                                   NotSupportedException or OverflowException)
        {
            StatusText.Text = "Decoded asset identification failed: " + ex.Message;
            FooterText.Text = "Decoded source records were not modified.";
            MessageBox.Show(this, ex.Message, "Decoded asset identification error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _decodedAssetIdentificationCancellation = null;
            CancelDecodedAssetIdentificationButton.IsEnabled = false;
            if (scanButton is not null)
                scanButton.IsEnabled = true;
        }
    }

    private void CancelDecodedAssetIdentification_Click(object sender, RoutedEventArgs e)
    {
        _decodedAssetIdentificationCancellation?.Cancel();
        CancelDecodedAssetIdentificationButton.IsEnabled = false;
        StatusText.Text = "Cancelling decoded asset identification...";
    }
}
