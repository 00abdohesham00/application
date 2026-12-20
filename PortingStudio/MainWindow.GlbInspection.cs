using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private async void InspectGlb_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "Select a binary glTF 2.0 file",
            Filter = "Binary glTF (*.glb)|*.glb|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
            return;

        if (sender is Button button)
            button.IsEnabled = false;

        try
        {
            StatusText.Text = "Inspecting GLB structure...";
            FooterText.Text = "Reading bounded container metadata and validating the embedded JSON chunk.";

            GlbStructuralInspectionReport report = await Task.Run(
                () => new GlbStructuralInspector().Inspect(dialog.FileName));

            string chunks = string.Join(", ", report.ChunkTypes);
            string summary =
                $"File: {report.SourcePath}{Environment.NewLine}" +
                $"Container size: {FormatBytes(report.FileLength)}{Environment.NewLine}" +
                $"Chunks: {chunks}{Environment.NewLine}" +
                $"JSON chunk: {FormatBytes(report.JsonChunkLength)}{Environment.NewLine}" +
                $"BIN chunk: {(report.BinaryChunkLength.HasValue ? FormatBytes(report.BinaryChunkLength.Value) : "Not present")}{Environment.NewLine}" +
                $"Meshes: {report.MeshCount:N0}{Environment.NewLine}" +
                $"Nodes: {report.NodeCount:N0}{Environment.NewLine}" +
                $"Materials: {report.MaterialCount:N0}{Environment.NewLine}" +
                $"Embedded buffers: {report.BufferCount:N0}{Environment.NewLine}" +
                $"Warnings: {report.Warnings.Count:N0}";

            if (report.Warnings.Count > 0)
                summary += Environment.NewLine + Environment.NewLine +
                    string.Join(Environment.NewLine, report.Warnings);

            InspectionText.Text = summary;
            StatusText.Text = "GLB structural inspection complete";
            FooterText.Text =
                "Container and JSON metadata passed structural checks. Geometry, images, animation and Xbox 360 compatibility were not validated.";

            MessageBox.Show(
                this,
                summary + Environment.NewLine + Environment.NewLine +
                "This is structural validation only, not a game-port compatibility certification.",
                "GLB structural inspection",
                MessageBoxButton.OK,
                report.Warnings.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            StatusText.Text = "GLB inspection failed";
            FooterText.Text = "The selected source file was not modified.";

            MessageBox.Show(
                this,
                ex.Message,
                "GLB inspection error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (sender is Button actionButton)
                actionButton.IsEnabled = true;
        }
    }

}
