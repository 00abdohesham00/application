using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private async void PackageZipTgaCandidates_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;

        var folderDialog = new OpenFolderDialog
        {
            Title = "Select a verified ZIP candidate export directory",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true) return;

        var archiveDialog = new OpenFileDialog
        {
            Title = "Select the original ZIP archive for provenance verification",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;

        var outputParentDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for TGA Xenos surface and AssetScene outputs",
            Multiselect = false
        };
        if (outputParentDialog.ShowDialog(this) != true) return;

        var options = new TgaTextureBatchOptionsWindow { Owner = this };
        if (options.ShowDialog() != true || options.SelectedEndianMode is not { } endianMode) return;

        string exportName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folderDialog.FolderName));
        string destination = Path.Combine(outputParentDialog.FolderName, exportName + ".tga-xenos-assets");
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            MessageBox.Show(this, $"The output directory already exists and will not be overwritten:\n{destination}",
                "ZIP TGA packaging", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Inspecting and packaging verified ZIP TGA candidates...";
            FooterText.Text = "Verifying export provenance, validating TGA streams, importing BGRA8 AssetScene textures, and replay-verifying Xenos surfaces.";
            ZipArchiveTgaCandidatePackageManifest report = await Task.Run(
                () => new ZipArchiveTgaCandidatePackageService().BuildVerifiedCandidates(
                    folderDialog.FolderName, archiveDialog.FileName, destination, endianMode, token), token);
            token.ThrowIfCancellationRequested();

            string[] rows = report.Items.Select(item =>
                item.PackageVerificationPassed
                    ? $"{item.ArchivePath} -> {item.OutputPackageDirectory} | {item.Width}x{item.Height} | pitch {item.PitchInBlocks} | {item.TiledPayloadBytes:N0} bytes | AssetScene: {(item.AssetSceneValidationPassed ? item.OutputAssetScenePath : item.Failure ?? "not imported")}"
                    : $"{item.ArchivePath} | NOT PACKAGED | {item.Failure ?? "TGA validation or Xenos replay failed"}").ToArray();
            string summary = string.Join(Environment.NewLine, new[]
            {
                "VERIFIED ZIP TGA ASSET OUTPUTS",
                "",
                $"Source archive: {archiveDialog.FileName}",
                $"Output directory: {destination}",
                $"TGA extension candidates inspected: {report.TgaCandidatesFound:N0}",
                $"AssetScene texture imports passed: {report.AssetSceneImportsPassed:N0}",
                $"Xenos surface packages replay-verified: {report.PackagesVerified:N0}",
                $"Total tiled payload bytes: {report.TotalTiledBytes:N0}",
                $"Explicit endian mode: {report.EndianMode}",
                "",
                "Per-file results:",
                rows.Length == 0 ? "No TGA candidates were processed." : string.Join(Environment.NewLine, rows),
                "",
                "TGA has no reliable fixed signature: candidates are accepted only after structural inspection and decoding. AssetScene retains BGRA8 pixels with unknown color-space and alpha semantics. Xenos outputs are intermediate RGBA8 surfaces, not native XPR/XG resources or proof of game-specific compatibility.",
                "",
                $"Evidence manifest: {Path.Combine(destination, ZipArchiveTgaCandidatePackageService.ManifestFileName)}"
            });
            InspectionText.Text = summary;
            StatusText.Text = "ZIP TGA packaging complete";
            FooterText.Text = $"Replay-verified {report.PackagesVerified:N0}/{report.TgaCandidatesFound:N0} TGA packages; AssetScene validated for {report.AssetSceneImportsPassed:N0}.";
            MessageBox.Show(this, summary, "ZIP TGA packaging", MessageBoxButton.OK,
                report.PackagesVerified == report.TgaCandidatesFound &&
                report.AssetSceneImportsPassed == report.TgaCandidatesFound
                    ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "ZIP TGA packaging cancelled";
            FooterText.Text = "Incomplete staged output was discarded; the source archive and candidate export were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP TGA packaging failed";
            FooterText.Text = "No incomplete output directory was published.";
            MessageBox.Show(this, ex.Message, "ZIP TGA packaging failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }
}
