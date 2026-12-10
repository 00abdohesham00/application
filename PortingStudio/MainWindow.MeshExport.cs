using System.IO;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private async void ExportSelectedObjToPsmb_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show(
                "Choose and analyze a game folder first.",
                "No project selected",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile)
        {
            MessageBox.Show(
                "Select an OBJ model from the asset table first.",
                "No model selected",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!string.Equals(
                selectedFile.Extension,
                ".obj",
                StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                "The selected asset is not an OBJ model.",
                "Unsupported asset",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string sourcePath = Path.GetFullPath(
            Path.Combine(_selectedPath, selectedFile.RelativePath));

        if (!File.Exists(sourcePath))
        {
            MessageBox.Show(
                "The selected OBJ file no longer exists at its scanned location. Analyze the project again.",
                "Source file not found",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        SaveFileDialog dialog = new()
        {
            Title = "Export engine-neutral indexed mesh",
            FileName = Path.GetFileNameWithoutExtension(sourcePath) + ".psmb",
            DefaultExt = ".psmb",
            AddExtension = true,
            Filter = "Porting Studio Mesh Buffer (*.psmb)|*.psmb",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        bool outputCreated = false;

        try
        {
            StatusText.Text = "Exporting indexed mesh buffer...";
            FooterText.Text =
                "Preparing material-separated submeshes and compact 16-bit index buffers. The source OBJ remains unchanged.";

            IndexedMeshExportResult result = await Task.Run(
                () => new IndexedMeshBufferExporter().Export(
                    sourcePath,
                    dialog.FileName));

            outputCreated = true;
            StatusText.Text = "Verifying exported mesh buffer...";

            IndexedMeshBufferDocument verified = await Task.Run(
                () => new IndexedMeshBufferReader().Read(result.OutputPath));

            if (verified.Submeshes.Count != result.PartsWritten ||
                verified.VertexCount != result.VertexCount ||
                verified.TriangleCount != result.TriangleCount)
            {
                throw new InvalidDataException(
                    "The exported PSMB file could be read, but its geometry counts do not match the export result.");
            }

            string summary =
                "PSMB EXPORT COMPLETE\n" +
                $"Source: {Path.GetFileName(sourcePath)}\n" +
                $"Output: {result.OutputPath}\n" +
                $"Submeshes: {result.PartsWritten:N0}\n" +
                $"Vertices: {result.VertexCount:N0}\n" +
                $"Triangles: {result.TriangleCount:N0}\n" +
                $"Indices: {result.IndexCount:N0}\n" +
                "Index format: unsigned 16-bit\n" +
                "Index format: unsigned 16-bit\n" +
                "Read-back validation: PASSED\n" +
                "Coordinate conversion: none (source coordinates preserved)\n\n" +
                "This is an engine-neutral intermediate mesh format, not a native Xbox 360/Xenos asset.";

            if (result.Warnings.Count > 0)
            {
                summary += "\n\nIMPORT WARNINGS:\n" +
                           string.Join("\n", result.Warnings.Take(10));
            }

            InspectionText.Text = summary;
            StatusText.Text = "Indexed mesh export complete";
            FooterText.Text =
                $"Created {Path.GetFileName(result.OutputPath)}. The original OBJ and its dependencies were not modified.";

            MessageBox.Show(
                summary,
                "PSMB export complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = outputCreated
                ? "PSMB export created; verification failed"
                : "Indexed mesh export failed";
            FooterText.Text = outputCreated
                ? "A PSMB file was created, but read-back validation failed. The file was kept for inspection. The source OBJ was not modified."
                : "The source OBJ was not modified.";

            string errorMessage = outputCreated
                ? $"The PSMB file was created at:\n{dialog.FileName}\n\nHowever, read-back validation failed:\n{ex.Message}\n\nThe file was kept for inspection."
                : ex.Message;

            MessageBox.Show(
                errorMessage,
                "PSMB export error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
