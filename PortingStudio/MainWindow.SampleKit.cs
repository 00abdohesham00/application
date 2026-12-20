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
    private CancellationTokenSource? _sampleKitCancellation;

    private void CancelSampleKitExport_Click(object sender, RoutedEventArgs e)
    {
        _sampleKitCancellation?.Cancel();
    }

    private async void CreateSampleKit_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog filesDialog = new()
        {
            Title = "Select a small set of authorized game-format research samples",
            Filter = "All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
            CheckPathExists = true
        };
        if (filesDialog.ShowDialog(this) != true)
            return;
        if (filesDialog.FileNames.Length is < 1 or > PortingSampleKitService.MaximumFiles)
        {
            MessageBox.Show(this,
                $"Select between 1 and {PortingSampleKitService.MaximumFiles} files. The exporter also enforces per-file and total size limits.",
                "Sample selection limit", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        OpenFolderDialog folderDialog = new()
        {
            Title = "Choose a parent folder for the new sample kit",
            Multiselect = false
        };
        if (folderDialog.ShowDialog() != true)
            return;

        string parent = Path.GetFullPath(folderDialog.FolderName);
        if (!string.IsNullOrWhiteSpace(_selectedPath))
        {
            string project = Path.GetFullPath(_selectedPath);
            string relative = Path.GetRelativePath(project, parent);
            bool insideProject = !Path.IsPathRooted(relative) &&
                relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
            if (insideProject)
            {
                MessageBox.Show(this,
                    "Choose a destination outside the analyzed game folder. The source files will remain untouched.",
                    "Choose an external output folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        string output = Path.Combine(parent, "PortingStudio-SampleKit");
        string[] selectedPaths = filesDialog.FileNames;
        var inputs = selectedPaths.Select((path, index) =>
        {
            string name = Path.GetFileName(path);
            string outputName = $"{index + 1:D2}_{name}";
            return new PortingSampleKitInput(path, outputName,
                "User-selected research sample; classify its format after inspection.");
        }).ToArray();

        CreateSampleKitButton.IsEnabled = false;
        CancelSampleKitExportButton.IsEnabled = true;
        using var cancellation = new CancellationTokenSource();
        _sampleKitCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        try
        {
            StatusText.Text = "Creating authorized sample kit...";
            FooterText.Text = "Copying only explicitly selected files, calculating SHA-256 hashes, and staging the manifest.";
            PortingSampleKitResult result = await Task.Run(
                () => new PortingSampleKitService().Create(inputs, output, token), token);
            PortingSampleKitVerificationReport verification = await Task.Run(
                () => new PortingSampleKitVerifier().Verify(result.OutputDirectory, token), token);
            if (!verification.IsValid)
                throw new InvalidDataException("The newly created sample kit failed independent verification: " +
                    string.Join("; ", verification.Issues));
            StatusText.Text = "Sample kit created and verified";
            FooterText.Text = $"{verification.FilesVerified} files; {verification.BytesVerified:N0} bytes; SHA-256 verification passed.";
            MessageBox.Show(this,
                "AUTHORIZED SAMPLE KIT COMPLETE\n\n" +
                $"Output: {result.OutputDirectory}\n" +
                $"Files: {verification.FilesVerified}\n" +
                $"Bytes: {verification.BytesVerified:N0}\n" +
                $"Manifest: {result.ManifestPath}\n\n" +
                "Only the files you selected were copied. Original files were not modified. The manifest records SHA-256 hashes and limitations.",
                "Sample kit complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText.Text = "Sample-kit export cancelled";
            FooterText.Text = "The staged sample kit was discarded; no partial output was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Sample-kit export failed";
            FooterText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "Sample-kit export error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (ReferenceEquals(_sampleKitCancellation, cancellation))
                _sampleKitCancellation = null;
            CancelSampleKitExportButton.IsEnabled = false;
            CreateSampleKitButton.IsEnabled = true;
        }
    }
}
