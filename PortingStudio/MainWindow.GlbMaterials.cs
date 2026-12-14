using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private async void ExtractGlbMaterials_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog sourceDialog = new()
        {
            Title = "Select a GLB 2.0 file",
            Filter = "glTF Binary (*.glb)|*.glb",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        OpenFolderDialog parentDialog = new()
        {
            Title = "Select the parent folder for extracted GLB materials",
            Multiselect = false
        };
        if (parentDialog.ShowDialog(this) != true)
            return;

        string outputDirectory = Path.Combine(
            parentDialog.FolderName,
            Path.GetFileNameWithoutExtension(sourceDialog.FileName) + "_materials");
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory))
        {
            MessageBox.Show(this,
                $"The output already exists:\n{outputDirectory}\n\nChoose another parent folder or rename the existing output.",
                "GLB material output exists", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ExtractGlbMaterialsButton.IsEnabled = false;
        try
        {
            StatusText.Text = "Extracting GLB materials and embedded images...";
            FooterText.Text = "Copying embedded PNG/JPEG payloads and recording supported glTF PBR material properties.";
            GlbMaterialTextureExtractionResult result = await Task.Run(
                () => new GlbMaterialTextureExtractor().Extract(sourceDialog.FileName, outputDirectory));

            string summary =
                "GLB MATERIAL EXTRACTION COMPLETE\n" +
                $"Source: {Path.GetFileName(result.SourcePath)}\n" +
                $"Materials: {result.MaterialsWritten:N0}\n" +
                $"Embedded images: {result.Images.Count:N0}\n" +
                $"Output: {result.OutputDirectory}\n" +
                $"Manifest: {result.ManifestPath}\n\n" +
                "Image payloads are copied byte-for-byte. This does not decode/transcode textures, generate shaders, or create Xbox 360-native resources.";
            if (result.Warnings.Count > 0)
                summary += "\n\nNOTES:\n" + string.Join("\n", result.Warnings.Take(8));

            InspectionText.Text = summary;
            StatusText.Text = "GLB material extraction complete";
            FooterText.Text = $"Extracted {result.Images.Count:N0} embedded image(s) and {result.MaterialsWritten:N0} material definition(s).";
            MessageBox.Show(this, summary, "GLB material extraction complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "GLB material extraction failed";
            FooterText.Text = "The selected GLB source was not modified; incomplete staging output was discarded.";
            MessageBox.Show(this, ex.Message, "GLB material extraction error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ExtractGlbMaterialsButton.IsEnabled = true;
        }
    }
}
