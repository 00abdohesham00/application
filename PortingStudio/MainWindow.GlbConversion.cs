using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _glbConversionCancellation;

    private async void ConvertGlbToPsmb_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog sourceDialog = new()
        {
            Title = "Select a binary glTF 2.0 source",
            Filter = "Binary glTF (*.glb)|*.glb|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        SaveFileDialog outputDialog = new()
        {
            Title = "Save the validated PSMB intermediate",
            Filter = "Porting Studio mesh intermediate (*.psmb)|*.psmb",
            DefaultExt = ".psmb",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = System.IO.Path.GetFileNameWithoutExtension(sourceDialog.FileName) + ".psmb"
        };
        if (outputDialog.ShowDialog(this) != true)
            return;

        ConvertGlbToPsmbButton.IsEnabled = false;
        CancelGlbToPsmbButton.IsEnabled = true;
        _glbConversionCancellation = new CancellationTokenSource();
        CancellationToken token = _glbConversionCancellation.Token;

        try
        {
            StatusText.Text = "Converting GLB geometry to PSMB...";
            FooterText.Text = "Extracting supported embedded triangle attributes, then validating the PSMB with the production reader.";
            GlbToPsmbConversionResult result = await Task.Run(
                () => new GlbToPsmbConversionService().Convert(
                    sourceDialog.FileName, outputDialog.FileName,
                    cancellationToken: token), token);

            string summary =
                $"Output: {result.OutputPsmbPath}{Environment.NewLine}" +
                $"Meshes: {result.GeometryImport.MeshesImported:N0}{Environment.NewLine}" +
                $"Primitives: {result.GeometryImport.PrimitivesImported:N0}{Environment.NewLine}" +
                $"Vertices: {result.MeshExport.Export.VertexCount:N0}{Environment.NewLine}" +
                $"Triangles: {result.MeshExport.Export.TriangleCount:N0}{Environment.NewLine}" +
                $"PSMB read-back: {(result.MeshExport.IsValid ? "Passed" : "Failed")}{Environment.NewLine}" +
                $"Audit manifest: {result.AuditManifestPath}{Environment.NewLine}" +
                $"Source SHA-256: {result.AuditManifest.SourceSha256}{Environment.NewLine}" +
                $"Output SHA-256: {result.AuditManifest.OutputSha256}{Environment.NewLine}" +
                $"Warnings: {result.Warnings.Count:N0}";
            if (result.Warnings.Count > 0)
                summary += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, result.Warnings);

            StatusText.Text = "GLB to PSMB conversion complete";
            FooterText.Text = "The output is a validated Porting Studio intermediate, not a native Xbox 360 mesh resource.";
            InspectionText.Text = summary;
            MessageBox.Show(this, summary, "GLB to PSMB conversion", MessageBoxButton.OK,
                result.MeshExport.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "GLB conversion cancelled";
            FooterText.Text = "Staged output was discarded; no partial PSMB was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "GLB conversion failed";
            FooterText.Text = "The source GLB was not modified; incomplete staged output was discarded.";
            MessageBox.Show(this, ex.Message, "GLB conversion error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _glbConversionCancellation?.Dispose();
            _glbConversionCancellation = null;
            ConvertGlbToPsmbButton.IsEnabled = true;
            CancelGlbToPsmbButton.IsEnabled = false;
        }
    }

    private void CancelGlbToPsmb_Click(object sender, RoutedEventArgs e)
    {
        _glbConversionCancellation?.Cancel();
        CancelGlbToPsmbButton.IsEnabled = false;
        StatusText.Text = "Cancelling GLB conversion...";
        FooterText.Text = "Waiting for geometry extraction and read-back validation to stop and clean staged files.";
    }
}
