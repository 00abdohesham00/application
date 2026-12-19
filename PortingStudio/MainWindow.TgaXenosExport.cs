using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private async void ExportSelectedTgaToXenos_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show(this,
                "Choose and analyze a game folder first.",
                "No project selected",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile ||
            !string.Equals(selectedFile.Extension, ".tga", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this,
                "Select a TGA texture from the asset table first.",
                "No TGA texture selected",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        string projectRoot = Path.GetFullPath(_selectedPath);
        string sourcePath = Path.GetFullPath(Path.Combine(projectRoot, selectedFile.RelativePath));
        string relativeSource = Path.GetRelativePath(projectRoot, sourcePath);
        if (Path.IsPathRooted(relativeSource) ||
            relativeSource == ".." ||
            relativeSource.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relativeSource.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            MessageBox.Show(this,
                "The selected texture path resolves outside the analyzed project folder.",
                "Unsafe source path",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!File.Exists(sourcePath))
        {
            MessageBox.Show(this,
                "The selected TGA file no longer exists. Analyze the project again.",
                "Source file not found",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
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
                "Output location not allowed",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        Button? actionButton = sender as Button;
        if (actionButton is not null)
            actionButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Preparing TGA Xenos surface package...";
            FooterText.Text =
                "Inspecting the TGA dimensions, choosing a 32-pixel-aligned RGBA8 pitch, and creating an auditable intermediate package.";

            RasterTextureHeader header = await Task.Run(
                () => new RasterTextureHeaderInspector().Inspect(sourcePath));
            if (!string.Equals(header.Format, "TGA", StringComparison.OrdinalIgnoreCase) ||
                header.Width <= 0 || header.Height <= 0)
                throw new InvalidDataException("The selected source is not a supported TGA image.");

            int pitchInBlocks = checked(((header.Width + 31) / 32) * 32);
            string packageName = Path.GetFileNameWithoutExtension(sourcePath) + "_XenosRGBA8";
            string outputDirectory = Path.Combine(outputParent, packageName);

            TgaXbox360TexturePackageResult result = await Task.Run(
                () => new TgaXbox360TexturePackageBuilder().Build(
                    sourcePath, outputDirectory, pitchInBlocks,
                    Xbox360TextureEndianMode.None));

            string layoutPath = await Task.Run(
                () => new Xbox360TextureResourceLayoutDescriptorWriter()
                    .WriteTgaRgba8Surface(result.OutputDirectory, result.Manifest));

            Xbox360TextureResourcePackageVerificationReport resourceVerification = await Task.Run(
                () => new Xbox360TextureResourcePackageVerifier().Verify(
                    layoutPath, result.TextureDataPath));
            if (!resourceVerification.IsValid)
                throw new InvalidDataException(
                    "The generated TGA Xenos resource descriptor/package did not pass verification: " +
                    string.Join("; ", resourceVerification.Errors));

            TgaXbox360TextureVerificationReport verification = await Task.Run(
                () => new TgaXbox360TexturePackageVerifier().Verify(
                    result.ManifestPath, sourcePath));
            if (!verification.IsValid || !verification.SourceVerified ||
                !verification.ConversionReplayed)
                throw new InvalidDataException(
                    "The generated TGA Xenos package did not pass source replay and descriptor verification: " +
                    string.Join("; ", verification.Issues));

            StatusText.Text = "TGA Xenos surface package and layout descriptor verified";
            FooterText.Text =
                $"RGBA8 {result.Manifest.Width}x{result.Manifest.Height}; " +
                $"pitch {result.Manifest.PitchInBlocks}; " +
                $"{verification.ActualOutputBytes:N0} output bytes; source replay and descriptor checks passed; package SHA-256 {resourceVerification.PackageSha256}.";

            MessageBox.Show(this,
                "TGA XENOS SURFACE PACKAGE CREATED\n\n" +
                $"Source: {Path.GetFileName(sourcePath)}\n" +
                $"Output: {result.OutputDirectory}\n" +
                $"Dimensions: {result.Manifest.Width} x {result.Manifest.Height}\n" +
                $"RGBA8 pitch: {result.Manifest.PitchInBlocks} pixels\n" +
                $"Endian mode: {result.Manifest.EndianMode}\n" +
                $"Output bytes: {verification.ActualOutputBytes:N0}\n" +
                $"Layout descriptor: {layoutPath}\n" +
                "SHA-256, source replay, descriptor binding, and package verification: PASSED\n" +
                $"Package SHA-256: {resourceVerification.PackageSha256}\n\n" +
                "This is an intermediate Xenos tiled surface only. It is not a native XPR/XG resource and does not include game-specific texture metadata, mip tails, or runtime bindings.",
                "TGA Xenos export complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "TGA Xenos export failed";
            FooterText.Text = ex.Message;
            MessageBox.Show(this, ex.Message,
                "TGA Xenos export error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (actionButton is not null)
                actionButton.IsEnabled = true;
        }
    }
}
