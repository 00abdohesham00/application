using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using PortingStudio.Services;
using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _zipInventoryCancellation;

    private async void InspectZipArchive_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select an authorized ZIP archive to inventory", Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != true || _zipInventoryCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Inspecting ZIP archive directory...";
            FooterText.Text = "Reading ZIP central-directory metadata only. No entry is extracted or decompressed.";
            ZipArchiveInventoryReport report = await Task.Run(() => new ZipArchiveInventoryService().Inspect(dialog.FileName, token), token);
            token.ThrowIfCancellationRequested();
            string[] issues = report.Entries.Where(item => !item.IsPathSafe || item.IsSymbolicLink || item.IsDuplicatePath ||
                item.UncompressedBytes > ZipArchiveInventoryService.MaximumEntryUncompressedBytes)
                .Take(20).Select(item => $"{item.OriginalPath}: {item.Assessment}").ToArray();
            string[] candidates = report.AssetCandidates.Take(30).Select(item => $"{item.AssetFamily}: {item.ArchivePath} ({item.Extension}, {item.DeclaredBytes:N0} bytes; extension candidate only)").ToArray();
            string details = string.Join(Environment.NewLine, new[]
            {
                $"Archive: {report.ArchivePath}",
                $"Entries: {report.EntryCount:N0} ({report.FileCount:N0} files, {report.DirectoryCount:N0} directories)",
                $"Declared uncompressed bytes: {report.DeclaredUncompressedBytes:N0}",
                $"Unsafe paths: {report.UnsafePathCount:N0}; symlinks: {report.SymbolicLinkCount:N0}; duplicates: {report.DuplicatePathCount:N0}; file/directory conflicts: {report.PathConflictCount:N0}",
                $"High expansion ratios: {report.HighExpansionRatioCount:N0}",
                $"Potential asset files by extension: {report.AssetCandidates.Count:N0}",
                "", "Asset candidates (not signature-verified):",
                candidates.Length == 0 ? "No recognized asset filename extensions were found." : string.Join(Environment.NewLine, candidates), "",
                report.IsSafeToExtractAsListed ? "Path/metadata checks passed. This does not guarantee every payload is valid or safe to decode." : "CAUTION: archive failed conservative inventory checks. Do not extract it using an unrestricted workflow.",
                "", "Findings:", issues.Length == 0 ? "No path or link issues were found." : string.Join(Environment.NewLine, issues),
                "", "No archive entry payload was read, verified, or extracted."
            });
            InspectionText.Text = details;
            StatusText.Text = report.IsSafeToExtractAsListed ? "ZIP inventory complete — metadata checks passed" : "ZIP inventory complete — review safety findings";
            FooterText.Text = $"Inspected {report.EntryCount:N0} central-directory entries without modifying the archive.";
            MessageBox.Show(this, details, "ZIP archive inventory", MessageBoxButton.OK,
                report.IsSafeToExtractAsListed ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) { StatusText.Text = "ZIP inventory cancelled"; FooterText.Text = "The archive was not modified; no entries were extracted."; }
        catch (Exception ex) { StatusText.Text = "ZIP inventory failed"; MessageBox.Show(this, ex.Message, "ZIP inventory error", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private void CancelZipInventory_Click(object sender, RoutedEventArgs e)
    {
        _zipInventoryCancellation?.Cancel();
        StatusText.Text = "ZIP inventory cancellation requested...";
    }
}
