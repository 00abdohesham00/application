using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private async void ExportSelectedDdsMipChainToXenos_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show(this, "Choose and analyze a game folder first.",
                "No project selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile ||
            !string.Equals(selectedFile.Extension, ".dds", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Select a DDS texture from the asset table first.",
                "No DDS texture selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string projectRoot = Path.GetFullPath(_selectedPath);
        string sourcePath = Path.GetFullPath(Path.Combine(projectRoot, selectedFile.RelativePath));
        string relativeSource = Path.GetRelativePath(projectRoot, sourcePath);
        if (Path.IsPathRooted(relativeSource) || relativeSource == ".." ||
            relativeSource.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relativeSource.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            MessageBox.Show(this, "The selected DDS path resolves outside the analyzed project folder.",
                "Unsafe source path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!File.Exists(sourcePath))
        {
            MessageBox.Show(this, "The selected DDS file no longer exists. Analyze the project again.",
                "Source file not found", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        OpenFolderDialog folderDialog = new()
        {
            Title = "Choose a destination parent folder outside the source game project",
            Multiselect = false
        };
        if (folderDialog.ShowDialog() != true)
            return;

        string outputParent = Path.GetFullPath(folderDialog.FolderName);
        string relativeOutputParent = Path.GetRelativePath(projectRoot, outputParent);
        bool outputInsideProject = !Path.IsPathRooted(relativeOutputParent) &&
            relativeOutputParent != ".." &&
            !relativeOutputParent.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relativeOutputParent.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
        if (outputInsideProject)
        {
            MessageBox.Show(this,
                "Choose an output parent outside the source game project.",
                "Output location not allowed", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Button? actionButton = sender as Button;
        if (actionButton is not null)
            actionButton.IsEnabled = false;
        ExportSelectedDdsToXenosButton.IsEnabled = false;
        CancelDdsXenosExportButton.IsEnabled = true;
        using var cancellation = new CancellationTokenSource();
        _ddsXenosExportCancellation = cancellation;
        CancellationToken token = cancellation.Token;

        try
        {
            StatusText.Text = "Preparing DDS BC1/BC2/BC3/BC5 mip-chain package...";
            FooterText.Text =
                "Reading and validating the DDS source, tiling each declared mip independently, and writing hash-verified payloads.";

            string packageName = Path.GetFileNameWithoutExtension(sourcePath) + "_XenosMipChain";
            string outputDirectory = Path.Combine(outputParent, packageName);
            DdsXbox360MipPackageBuildResult result =
                await new DdsXbox360MipPackageBuilder().BuildAsync(sourcePath, outputDirectory, token);
            Xbox360TiledDdsMipPackageManifest verified =
                Xbox360TiledDdsMipPackageVerifier.Verify(outputDirectory, token, sourcePath);
            if (verified.Format != result.Manifest.Format ||
                verified.MipCount != result.Manifest.MipCount ||
                verified.TotalBytes != result.Manifest.TotalBytes)
                throw new InvalidDataException(
                    "The generated DDS mip-chain package did not match its verified manifest.");

            Xbox360DdsMipResourcePackageAssemblyResult resourcePackage =
                await Task.Run(
                    () => new Xbox360DdsMipResourcePackageAssembler().Assemble(outputDirectory, token),
                    token);

            StatusText.Text = "DDS Xenos mip-chain and resource layout verified";
            FooterText.Text =
                $"{verified.Format} · {verified.MipCount} mip levels · " +
                $"{verified.TotalBytes:N0} tiled bytes · combined resource package and layout descriptor created.";

            MessageBox.Show(this,
                "DDS XENOS MIP-CHAIN PACKAGE CREATED\n\n" +
                $"Source: {Path.GetFileName(sourcePath)}\n" +
                $"Output: {result.OutputDirectory}\n" +
                $"Format: {verified.Format}\n" +
                $"Mip levels: {verified.MipCount}\n" +
                $"Package payload: {verified.TotalBytes:N0} bytes\n" +
                $"Combined resource: {resourcePackage.PackagePath}\n" +
                $"Layout descriptor: {resourcePackage.LayoutPath}\n" +
                $"Combined SHA-256: {resourcePackage.PackageSha256}\n" +
                $"Source SHA-256: {result.SourceSha256}\n" +
                "All mip payload SHA-256 checks: PASSED\n\n" +
                "Each mip is stored as an independent tiled intermediate allocation. Packed Xenos mip tails, native XPR/XG resources, GPU metadata, title-specific layout, and runtime bindings are not generated.",
                "DDS mip-chain export complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText.Text = "DDS Xenos mip-chain export cancelled";
            FooterText.Text = "The conversion was cancelled. Incomplete staging output is discarded.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "DDS Xenos mip-chain export failed";
            FooterText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "DDS mip-chain export error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(_ddsXenosExportCancellation, cancellation))
                _ddsXenosExportCancellation = null;
            CancelDdsXenosExportButton.IsEnabled = false;
            ExportSelectedDdsToXenosButton.IsEnabled = true;
            if (actionButton is not null)
                actionButton.IsEnabled = true;
        }
    }
}
