using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class Xbox360DdsTilingWindow : Window
{
    private CancellationTokenSource? _operationCancellation;

    public Xbox360DdsTilingWindow()
    {
        InitializeComponent();
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "Select a standard BC-compressed DDS texture",
            Filter = "DDS textures (*.dds)|*.dds|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
            SourcePathBox.Text = dialog.FileName;
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog dialog = new()
        {
            Title = "Choose the parent folder for a new tiled-mip package",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
            OutputParentBox.Text = dialog.FolderName;
    }

    private async void ConvertAndPackage_Click(object sender, RoutedEventArgs e)
    {
        if (_operationCancellation is not null)
            return;

        string source = SourcePathBox.Text.Trim();
        string outputParent = OutputParentBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            MessageBox.Show("Select an existing DDS source file.", "DDS source required",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(outputParent) || !Directory.Exists(outputParent))
        {
            MessageBox.Show("Choose an existing output parent folder.", "Output folder required",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string fullSource = Path.GetFullPath(source);
        try
        {
            Xbox360TiledDdsMipPackageWriter.EnsureNoReparsePoints(fullSource, "DDS source");
        }
        catch (InvalidDataException ex)
        {
            MessageBox.Show(ex.Message, "Unsafe source path",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var sourceInfo = new FileInfo(fullSource);
        long maximumFileBytes = checked(
            Xbox360DdsBaseLevelTiler.MaximumMipChainSourceBytes + 148);
        if (sourceInfo.Length > maximumFileBytes)
        {
            MessageBox.Show(
                $"The DDS file exceeds the supported {maximumFileBytes / (1024 * 1024)} MiB source-file limit.",
                "DDS source too large", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string safeName = Path.GetFileNameWithoutExtension(fullSource);
        string output = Path.Combine(
            Path.GetFullPath(outputParent),
            $"{safeName}-XenosTiled-{DateTime.Now:yyyyMMdd-HHmmss-fff}");

        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        ExportButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        CloseButton.IsEnabled = false;

        bool packagePublished = false;
        try
        {
            StatusText.Text = "Reading DDS source...";
            byte[] dds = await File.ReadAllBytesAsync(fullSource, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (new FileInfo(fullSource).Length != dds.LongLength)
                throw new IOException("DDS source changed while it was being read.");

            StatusText.Text = "Validating and tiling the complete mip chain...";
            var mips = await Task.Run(
                () => Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(
                    dds, cancellationToken: cancellation.Token),
                cancellation.Token);

            StatusText.Text = $"Writing {mips.Count:N0} mip payloads and SHA-256 manifest...";
            Xbox360TiledDdsMipPackageManifest manifest = await Task.Run(
                () => Xbox360TiledDdsMipPackageWriter.WriteNew(
                    mips, output, cancellation.Token),
                cancellation.Token);
            packagePublished = true;

            // Publication is complete. Keep the window open and finish integrity
            // verification without presenting a cancellation that cannot roll back
            // the already-published package.
            CancelButton.IsEnabled = false;
            StatusText.Text = "Package published. Verifying every mip payload and SHA-256 digest...";
            Xbox360TiledDdsMipPackageManifest verified = await Task.Run(
                () => Xbox360TiledDdsMipPackageVerifier.Verify(output, cancellation.Token),
                cancellation.Token);
            if (verified.MipCount != manifest.MipCount ||
                verified.TotalBytes != manifest.TotalBytes ||
                !string.Equals(verified.Format, manifest.Format, StringComparison.Ordinal))
                throw new InvalidDataException("Published package verification returned metadata that differs from the generated package.");

            StatusText.Text =
                $"Complete and verified: {verified.MipCount:N0} mip(s), {verified.TotalBytes:N0} payload bytes. Output: {output}";
            MessageBox.Show(
                $"Created and verified the intermediate tiled-mip package.\n\n" +
                $"Mip levels: {verified.MipCount:N0}\n" +
                $"Payload bytes: {verified.TotalBytes:N0}\n\n" +
                $"Output folder:\n{output}\n\n" +
                "This is not an XPR/XG resource or executable.",
                "Xenos mip export complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Operation cancelled. No partial package was published.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   InvalidDataException or NotSupportedException or
                                   InvalidOperationException or ArgumentException or
                                   OverflowException)
        {
            string failure = packagePublished
                ? $"The package was published to:\n{output}\n\nPost-write verification failed: {ex.Message}"
                : "Export failed: " + ex.Message;
            StatusText.Text = failure;
            MessageBox.Show(failure, "Xenos DDS export failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _operationCancellation = null;
            ExportButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            CloseButton.IsEnabled = true;
        }
    }

    private void CancelOperation_Click(object sender, RoutedEventArgs e)
    {
        _operationCancellation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling. Waiting for the current bounded operation to stop...";
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        if (_operationCancellation is not null)
        {
            MessageBox.Show("Cancel the active export before closing this window.",
                "Export is running", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Close();
    }
}
