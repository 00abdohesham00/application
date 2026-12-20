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
    private CancellationTokenSource? _assetSceneBlockTextureCancellation;

    private async void ConvertAssetSceneBlockTextures_Click(object sender, RoutedEventArgs e)
    {
        if (_assetSceneBlockTextureCancellation is not null)
            return;

        OpenFolderDialog folderDialog = new()
        {
            Title = "Select a prepared package containing AssetScene documents",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true)
            return;

        bool hasAssetScenes;
        try
        {
            hasAssetScenes = PreparedPackageAssetSceneXenosBlockTextureBatchService.HasSources(
                folderDialog.FolderName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, "AssetScene source scan error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!hasAssetScenes)
        {
            MessageBox.Show(this, "No AssetScene v1 documents were found in the selected package.",
                "AssetScene BC texture batch", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var options = new TgaTextureBatchOptionsWindow { Owner = this };
        if (options.ShowDialog() != true || options.SelectedEndianMode is not { } endianMode)
            return;

        using var cancellation = new CancellationTokenSource();
        _assetSceneBlockTextureCancellation = cancellation;
        ConvertAssetSceneBlockTexturesButton.IsEnabled = false;
        CancelAssetSceneBlockTexturesButton.IsEnabled = true;
        StatusText.Text = "Converting AssetScene BC block textures...";
        FooterText.Text = "Validating source scenes, tiling BC1/BC2/BC3/BC5 mip chains, writing resource descriptors and verifying the complete batch.";

        try
        {
            string packageRoot = folderDialog.FolderName;
            var result = await Task.Run(() =>
            {
                var service = new PreparedPackageAssetSceneXenosBlockTextureBatchService();
                PreparedPackageAssetSceneXenosBlockTextureResult converted =
                    service.Convert(packageRoot, endianMode, cancellation.Token);
                string reportPath = Path.Combine(
                    converted.OutputDirectory,
                    PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName);
                PreparedPackageAssetSceneXenosBlockTextureReport verified =
                    service.Verify(packageRoot, reportPath, cancellation.Token);
                return (Converted: converted, Verified: verified, ReportPath: reportPath);
            }, cancellation.Token);

            string summary =
                "ASSETSCENE BC BLOCK-TEXTURE BATCH COMPLETE\n\n" +
                $"Package: {packageRoot}\n" +
                $"Scenes discovered: {result.Verified.ScenesDiscovered:N0}\n" +
                $"Textures discovered: {result.Verified.TexturesDiscovered:N0}\n" +
                $"BC textures converted: {result.Verified.TexturesConverted:N0}\n" +
                $"Unsupported textures skipped: {result.Verified.UnsupportedTexturesSkipped:N0}\n" +
                $"Verified output bytes: {result.Verified.OutputBytes:N0}\n" +
                $"Explicit endian mode: {endianMode}\n" +
                $"Output directory: {result.Converted.OutputDirectory}\n" +
                $"Verification report: {result.ReportPath}\n" +
                (result.Verified.Skipped.Count == 0 ? "Skipped sources: none\n\n" :
                    "Skipped sources (first 20):\n" + string.Join("\n", result.Verified.Skipped.Take(20)) + "\n\n") +
                "Outputs are verified Xenos-tiled BC intermediates, not native XPR/XG resources or a runnable Xbox 360 game package.";
            InspectionText.Text = summary;
            StatusText.Text = "AssetScene BC texture batch completed and verified";
            FooterText.Text = "The source AssetScene documents were not modified. Existing output directories are never overwritten.";
            MessageBox.Show(this, summary, "AssetScene BC texture batch",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "AssetScene BC texture batch cancelled";
            FooterText.Text = "The batch did not publish partial output; source AssetScene files remain unchanged.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "AssetScene BC texture batch failed";
            FooterText.Text = "The batch uses staged publication and leaves source AssetScene files unchanged.";
            MessageBox.Show(this, ex.Message, "AssetScene BC texture batch error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _assetSceneBlockTextureCancellation = null;
            ConvertAssetSceneBlockTexturesButton.IsEnabled = true;
            CancelAssetSceneBlockTexturesButton.IsEnabled = false;
        }
    }

    private void CancelAssetSceneBlockTextures_Click(object sender, RoutedEventArgs e)
    {
        _assetSceneBlockTextureCancellation?.Cancel();
        CancelAssetSceneBlockTexturesButton.IsEnabled = false;
        StatusText.Text = "Cancelling AssetScene BC texture batch...";
        FooterText.Text = "Waiting for the current safe conversion or verification step to stop.";
    }
}
