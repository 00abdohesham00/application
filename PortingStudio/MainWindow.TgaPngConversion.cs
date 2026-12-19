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
    private CancellationTokenSource? _tgaPngConversionCancellation;

    private void CancelTgaPngConversion_Click(object sender, RoutedEventArgs e)
    {
        _tgaPngConversionCancellation?.Cancel();
    }

    private async void ConvertSelectedTgaToPng_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show(this, "Choose and analyze a game folder first.",
                "No project selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile ||
            !string.Equals(selectedFile.Extension, ".tga", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Select a TGA texture from the asset table first.",
                "No TGA texture selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string projectRoot = Path.GetFullPath(_selectedPath);
        string sourcePath = Path.GetFullPath(Path.Combine(projectRoot, selectedFile.RelativePath));
        string relativeSource = Path.GetRelativePath(projectRoot, sourcePath);
        if (Path.IsPathRooted(relativeSource) || relativeSource == ".." ||
            relativeSource.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relativeSource.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            MessageBox.Show(this, "The selected TGA path resolves outside the analyzed project folder.",
                "Unsafe source path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!File.Exists(sourcePath))
        {
            MessageBox.Show(this, "The selected TGA file no longer exists. Analyze the project again.",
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

        string outputDirectory = Path.Combine(outputParent, "TgaPngConverted");
        try
        {
            Directory.CreateDirectory(outputDirectory);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Cannot create PNG output folder",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        string outputPath = Path.Combine(outputDirectory,
            Path.GetFileNameWithoutExtension(sourcePath) + ".png");
        Button? actionButton = sender as Button;
        if (actionButton is not null) actionButton.IsEnabled = false;
        CancelTgaPngConversionButton.IsEnabled = true;
        using var cancellation = new CancellationTokenSource();
        _tgaPngConversionCancellation = cancellation;
        CancellationToken token = cancellation.Token;

        try
        {
            StatusText.Text = "Decoding selected TGA texture...";
            FooterText.Text = "Validating the complete TGA pixel stream, decoding BGRA pixels, and writing a staged PNG.";
            TgaPngConversionReport report = await Task.Run(
                () => new TgaPngConversionService().Convert(sourcePath, outputPath, token), token);

            StatusText.Text = "TGA converted to PNG and verified";
            FooterText.Text =
                $"{report.Width}x{report.Height}; {report.OutputBytes:N0} PNG bytes; " +
                $"SHA-256 {report.OutputSha256}; {report.SourceFormat}.";

            MessageBox.Show(this,
                "TGA TO PNG CONVERSION COMPLETE\n\n" +
                $"Source: {report.SourceFile}\n" +
                $"Output: {report.OutputFile}\n" +
                $"Dimensions: {report.Width} x {report.Height}\n" +
                $"Bytes: {report.OutputBytes:N0}\n" +
                $"SHA-256: {report.OutputSha256}\n\n" +
                "The output PNG passed structural read-back verification. The source TGA was not modified.",
                "TGA conversion complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText.Text = "TGA conversion cancelled";
            FooterText.Text = "The staged PNG was discarded; no incomplete output was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "TGA conversion failed";
            FooterText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "TGA conversion error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(_tgaPngConversionCancellation, cancellation))
                _tgaPngConversionCancellation = null;
            CancelTgaPngConversionButton.IsEnabled = false;
            if (actionButton is not null) actionButton.IsEnabled = true;
        }
    }
}
