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
    private CancellationTokenSource? _vertexStreamPackageCancellation;

    private async void ExportXbox360VertexStreams_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog psmbDialog = new()
        {
            Title = "Select a validated Porting Studio Mesh Buffer",
            Filter = "Porting Studio Mesh Buffer (*.psmb)|*.psmb|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (psmbDialog.ShowDialog(this) != true)
            return;

        OpenFolderDialog parentDialog = new()
        {
            Title = "Choose the parent folder for a new vertex-stream package",
            FolderName = Path.GetDirectoryName(psmbDialog.FileName) ?? string.Empty,
            Multiselect = false
        };
        if (parentDialog.ShowDialog(this) != true)
            return;

        if (_vertexStreamPackageCancellation is not null)
            return;

        string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        string outputDirectory = Path.Combine(
            parentDialog.FolderName,
            Path.GetFileNameWithoutExtension(psmbDialog.FileName) + "-vertex-streams-" + timestamp);

        using var cancellation = new CancellationTokenSource();
        _vertexStreamPackageCancellation = cancellation;
        CancelVertexStreamPackageButton.IsEnabled = true;
        System.Windows.Controls.Button? exportButton = sender as System.Windows.Controls.Button;
        if (exportButton is not null)
            exportButton.IsEnabled = false;

        StatusText.Text = "Converting PSMB into vertex/index streams...";
        FooterText.Text =
            "Writing a staged, application-defined intermediate with normalized normals/tangents, half-float UVs and UInt16 indices.";

        try
        {
            Xbox360VertexStreamPackageResult result = await Task.Run(
                () => new Xbox360VertexStreamPackageWriter().Write(
                    psmbDialog.FileName, outputDirectory, cancellation.Token),
                cancellation.Token);

            string summary =
                "VERTEX-STREAM INTERMEDIATE CREATED\n\n" +
                $"Source PSMB: {Path.GetFileName(psmbDialog.FileName)}\n" +
                $"Submeshes: {result.Manifest.SubmeshCount:N0}\n" +
                $"Vertices: {result.Manifest.VertexCount:N0}\n" +
                $"Triangles: {result.Manifest.TriangleCount:N0}\n" +
                $"Verified payload files: {result.Verification.FilesVerified:N0}\n" +
                $"Output: {result.OutputDirectory}\n\n" +
                "Layout: FLOAT3 position, SHORT4N normal, optional SHORT4N tangent, FLOAT16_2 UV, UInt16 indices.\n" +
                "Read-back verification: PASSED.\n\n" +
                "This is an application-defined intermediate, not a native Xbox 360 XG/XPR resource, XDK vertex declaration or proof of hardware acceptance.";

            InspectionText.Text = summary;
            StatusText.Text = "Vertex-stream package created and verified";
            FooterText.Text = "The source PSMB was not modified. Native fetch constants and target hardware validation remain outstanding.";
            MessageBox.Show(
                this,
                summary,
                "Vertex-stream package complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Vertex-stream package cancelled";
            FooterText.Text = "Staged vertex/index payloads were discarded. No partial package was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Vertex-stream package failed";
            FooterText.Text = "The source PSMB was not modified.";
            MessageBox.Show(
                this,
                "The vertex-stream package could not be completed:\n\n" + ex.Message,
                "Vertex-stream package error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _vertexStreamPackageCancellation = null;
            CancelVertexStreamPackageButton.IsEnabled = false;
            if (exportButton is not null)
                exportButton.IsEnabled = true;
        }
    }

    private void CancelXbox360VertexStreams_Click(object sender, RoutedEventArgs e)
    {
        _vertexStreamPackageCancellation?.Cancel();
        CancelVertexStreamPackageButton.IsEnabled = false;
        StatusText.Text = "Cancelling vertex-stream package...";
        FooterText.Text = "Waiting for PSMB conversion to stop and remove staged output.";
    }
}
