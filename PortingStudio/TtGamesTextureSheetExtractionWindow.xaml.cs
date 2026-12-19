using Microsoft.Win32;
using PortingStudio.Services;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;

namespace PortingStudio;

public partial class TtGamesTextureSheetExtractionWindow : Window
{
    private CancellationTokenSource? _cancellation;
    private TtGamesTextureSheetExtractionResult? _lastExtractionResult;

    public TtGamesTextureSheetExtractionWindow() => InitializeComponent();

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a TT Games TSH texture sheet",
            Filter = "TT Games texture sheet (*.tsh)|*.tsh|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        SourceBox.Text = dialog.FileName;
        _lastExtractionResult = null;
        ExtractCropsButton.IsEnabled = false;
        string name = Path.GetFileNameWithoutExtension(dialog.FileName);
        OutputBox.Text = Path.Combine(
            Path.GetDirectoryName(dialog.FileName)!, name + ".tsh-extracted");
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for a new TSH extraction directory",
            Multiselect = false
        };
        if (dialog.ShowDialog() != true)
            return;

        string name = File.Exists(SourceBox.Text.Trim())
            ? Path.GetFileNameWithoutExtension(SourceBox.Text.Trim())
            : "TSH";
        OutputBox.Text = Path.Combine(dialog.FolderName, name + ".tsh-extracted");
    }

    private async void Extract_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null)
            return;

        string source = SourceBox.Text.Trim();
        string destination = OutputBox.Text.Trim();
        if (!File.Exists(source) || string.IsNullOrWhiteSpace(destination))
        {
            MessageBox.Show(this, "Select an existing TSH file and a new output directory.",
                "Inputs required", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        ExtractButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ReportBox.Clear();

        try
        {
            StatusText.Text = "Reading the TSH table, validating crop metadata and extracting the DDS atlas...";
            TtGamesTextureSheetExtractionResult result = await Task.Run(
                () => new TtGamesTextureSheetExtractionService().Extract(
                    source, destination, cancellation.Token),
                cancellation.Token);

            var report = new StringBuilder();
            report.AppendLine($"Source: {result.SourceFile}");
            report.AppendLine($"TSH version: {result.Version}");
            report.AppendLine($"Entries: {result.EntriesExtracted:N0}");
            report.AppendLine($"Atlas: {result.AtlasWidth} x {result.AtlasHeight}");
            report.AppendLine($"Atlas bytes: {result.AtlasBytes:N0}");
            report.AppendLine($"Atlas SHA-256: {result.AtlasSha256}");
            report.AppendLine();
            report.AppendLine($"Output directory: {result.OutputDirectory}");
            report.AppendLine($"DDS atlas: {result.AtlasPath}");
            report.AppendLine($"Crop metadata: {result.MetadataPath}");
            if (result.Warnings.Count > 0)
            {
                report.AppendLine();
                report.AppendLine("LIMITATIONS:");
                foreach (string warning in result.Warnings)
                    report.AppendLine("- " + warning);
            }

            _lastExtractionResult = result;
            ExtractCropsButton.IsEnabled = true;
            ReportBox.Text = report.ToString();
            StatusText.Text = "TSH atlas and metadata extracted and read-back verified.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "TSH extraction cancelled. Partial staged output was discarded.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or
                                   NotSupportedException)
        {
            StatusText.Text = "TSH extraction failed: " + ex.Message;
            ReportBox.Text = ex.ToString();
        }
        finally
        {
            _cancellation = null;
            ExtractButton.IsEnabled = true;
            ExtractCropsButton.IsEnabled = _lastExtractionResult is not null;
            CancelButton.IsEnabled = false;
        }
    }

    private async void ExtractCrops_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null || _lastExtractionResult is null)
            return;

        TtGamesTextureSheetExtractionResult source = _lastExtractionResult;
        string cropDirectory = Path.Combine(source.OutputDirectory, "Crops");
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        ExtractButton.IsEnabled = false;
        ExtractCropsButton.IsEnabled = false;
        CancelButton.IsEnabled = true;

        try
        {
            StatusText.Text = "Decoding the conventional DDS atlas and extracting individual crop rectangles...";
            TtGamesTextureSheetCropExtractionReport result = await Task.Run(
                () => new TtGamesTextureSheetCropExtractionService().Extract(
                    source.AtlasPath, source.Entries, cropDirectory, cancellation.Token),
                cancellation.Token);

            var report = new StringBuilder();
            report.AppendLine($"Atlas: {result.AtlasFile}");
            report.AppendLine($"Decoded format: {result.SourceFormat}");
            report.AppendLine($"Crops written: {result.CropsWritten:N0}");
            report.AppendLine($"Total crop pixels: {result.TotalPixelsWritten:N0}");
            report.AppendLine($"Total PNG bytes: {result.TotalBytesWritten:N0}");
            report.AppendLine($"Output directory: {result.OutputDirectory}");
            report.AppendLine();
            foreach (TtGamesTextureSheetExtractedCrop crop in result.Crops)
                report.AppendLine($"{crop.FileName}  {crop.Width}x{crop.Height}  SHA-256 {crop.Sha256}");
            report.AppendLine();
            report.AppendLine("LIMITATIONS:");
            foreach (string warning in result.Warnings)
                report.AppendLine("- " + warning);

            ReportBox.Text = report.ToString();
            StatusText.Text = "Individual TSH crops extracted as PNG files and structurally verified.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "TSH crop extraction cancelled. Partial staged output was discarded.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or InvalidOperationException or
                                   NotSupportedException)
        {
            StatusText.Text = "TSH crop extraction failed: " + ex.Message;
            ReportBox.Text = ex.ToString();
        }
        finally
        {
            _cancellation = null;
            ExtractButton.IsEnabled = true;
            ExtractCropsButton.IsEnabled = _lastExtractionResult is not null;
            CancelButton.IsEnabled = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling TSH extraction...";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_cancellation is null)
            return;
        e.Cancel = true;
        _cancellation.Cancel();
        MessageBox.Show(this,
            "The active TSH extraction has been asked to cancel. Wait for cleanup before closing this window.",
            "Extraction is running", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null)
        {
            MessageBox.Show(this, "Cancel the active extraction and wait for it to stop before closing.",
                "Extraction is running", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Close();
    }
}
