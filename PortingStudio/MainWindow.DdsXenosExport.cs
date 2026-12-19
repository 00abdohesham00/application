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
    private CancellationTokenSource? _ddsXenosExportCancellation;

    private void CancelDdsXenosExport_Click(object sender, RoutedEventArgs e)
    {
        _ddsXenosExportCancellation?.Cancel();
    }

    private async void ExportSelectedDdsToXenos_Click(object sender, RoutedEventArgs e)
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
            MessageBox.Show(this, "The selected texture path resolves outside the analyzed project folder.",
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
                "Choose an output parent outside the source game project so generated files cannot be mistaken for original game assets.",
                "Output location not allowed", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Button? actionButton = sender as Button;
        if (actionButton is not null)
            actionButton.IsEnabled = false;
        ExportSelectedDdsMipChainButton.IsEnabled = false;
        CancelDdsXenosExportButton.IsEnabled = true;
        using var cancellation = new CancellationTokenSource();
        _ddsXenosExportCancellation = cancellation;
        CancellationToken token = cancellation.Token;

        try
        {
            StatusText.Text = "Preparing DDS BC2/BC3 Xenos surface package...";
            FooterText.Text =
                "Inspecting DDS metadata, extracting the top mip's compressed blocks, and preparing an auditable tiled package.";

            DdsTextureInspectionReport inspection = await Task.Run(
                () => new DdsTextureInspector().Inspect(sourcePath, token));
            if (!inspection.IsBlockCompressed ||
                !(inspection.PixelFormat.Contains("BC2", StringComparison.OrdinalIgnoreCase) ||
                  inspection.PixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase)) ||
                !string.Equals(inspection.ResourceDimension, "Texture2D", StringComparison.Ordinal) ||
                inspection.Depth != 1 || inspection.ArraySize != 1 || inspection.IsCubeMap)
                throw new NotSupportedException(
                    "The selected DDS is not a supported single, non-cubemap 2D BC2/BC3 texture.");

            int widthInBlocks = checked((inspection.Width + 3) / 4);
            int pitchInBlocks = checked(((widthInBlocks + 31) / 32) * 32);
            string packageName = Path.GetFileNameWithoutExtension(sourcePath) + "_XenosBC";
            string outputDirectory = Path.Combine(outputParent, packageName);

            DdsXbox360TextureConversionResult result = await Task.Run(
                () => new DdsToXbox360TextureConversionService().ConvertTopMip(
                    sourcePath, outputDirectory, pitchInBlocks, Xbox360TextureEndianMode.None, token));
            string? layoutPath = null;
            Xbox360TextureResourcePackageVerificationReport? resourceVerification = null;
            if (result.Manifest.Width <= 8192 && result.Manifest.Height <= 8192)
            {
                layoutPath = await Task.Run(
                    () => new Xbox360TextureResourceLayoutDescriptorWriter()
                        .WriteDdsBc23TopMipSurface(result.OutputDirectory, result.Manifest, token), token);
                resourceVerification = await Task.Run(
                    () => new Xbox360TextureResourcePackageVerifier().Verify(
                        layoutPath, result.TextureDataPath, token), token);
                if (!resourceVerification.IsValid)
                    throw new InvalidDataException(
                        "The generated DDS Xenos resource descriptor/package did not pass verification: " +
                        string.Join("; ", resourceVerification.Errors));
            }

            DdsXbox360TextureVerificationReport verification = await Task.Run(
                () => new DdsXbox360TextureConversionVerifier().Verify(
                    result.ManifestPath, sourcePath, token), token);
            if (!verification.IsValid || !verification.SourceVerified ||
                !verification.ConversionReplayed)
                throw new InvalidDataException(
                    "The generated DDS Xenos package did not pass source replay and descriptor verification: " +
                    string.Join("; ", verification.Issues));

            StatusText.Text = layoutPath is null
                ? "DDS BC2/BC3 Xenos surface package verified (layout sidecar skipped)"
                : "DDS BC2/BC3 Xenos surface package and layout descriptor verified";
            FooterText.Text =
                $"{result.Manifest.SourcePixelFormat} {result.Manifest.Width}x{result.Manifest.Height}; " +
                $"top mip only; pitch {result.Manifest.PitchInBlocks} blocks; " +
                $"{verification.ActualOutputBytes:N0} bytes; source replay passed; " +
                (resourceVerification is null
                    ? "schema-v1 layout sidecar skipped because dimensions exceed its current limit."
                    : $"resource descriptor verified; package SHA-256 {resourceVerification.PackageSha256}.");

            MessageBox.Show(this,
                "DDS XENOS TOP-MIP PACKAGE CREATED\n\n" +
                $"Source: {Path.GetFileName(sourcePath)}\n" +
                $"Output: {result.OutputDirectory}\n" +
                $"Format: {result.Manifest.SourcePixelFormat}\n" +
                $"Dimensions: {result.Manifest.Width} x {result.Manifest.Height}\n" +
                $"Compressed blocks: {result.Manifest.WidthInBlocks} x {result.Manifest.HeightInBlocks}\n" +
                $"Pitch: {result.Manifest.PitchInBlocks} blocks\n" +
                $"Endian mode: {result.Manifest.EndianMode}\n" +
                $"Output bytes: {verification.ActualOutputBytes:N0}\n" +
                (layoutPath is null
                    ? "Resource descriptor: not emitted (dimensions exceed schema-v1 limits).\n"
                    : $"Resource descriptor: {layoutPath}\nPackage SHA-256: {resourceVerification!.PackageSha256}\n") +
                "SHA-256 and source replay verification: PASSED\n\n" +
                "Only the top mip is converted. This is an intermediate Xenos tiled block surface, not a native XPR/XG resource; lower mips, native GPU metadata, game-specific format mapping, and runtime bindings are not generated.",
                "DDS Xenos export complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText.Text = "DDS Xenos export cancelled";
            FooterText.Text = "The conversion was cancelled. No incomplete package is published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "DDS Xenos export failed";
            FooterText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "DDS Xenos export error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(_ddsXenosExportCancellation, cancellation))
                _ddsXenosExportCancellation = null;
            CancelDdsXenosExportButton.IsEnabled = false;
            ExportSelectedDdsMipChainButton.IsEnabled = true;
            if (actionButton is not null)
                actionButton.IsEnabled = true;
        }
    }
}
