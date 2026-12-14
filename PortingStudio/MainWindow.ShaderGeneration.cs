using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _shaderGenerationCancellation;

    private async void GenerateXbox360Shaders_Click(object sender, RoutedEventArgs e)
    {
        if (_shaderGenerationCancellation is not null)
            return;

        OpenFileDialog materialDialog = new()
        {
            Title = "Select the OBJ material library",
            Filter = "Wavefront Material Library (*.mtl)|*.mtl",
            CheckFileExists = true,
            Multiselect = false
        };
        if (materialDialog.ShowDialog(this) != true) return;

        OpenFileDialog meshDialog = new()
        {
            Title = "Select the matching PSMB v2 mesh export",
            Filter = "Porting Studio Mesh Buffer (*.psmb)|*.psmb",
            CheckFileExists = true,
            Multiselect = false
        };
        if (meshDialog.ShowDialog(this) != true) return;

        OpenFolderDialog outputDialog = new()
        {
            Title = "Choose the parent folder for the generated shader package",
            Multiselect = false
        };
        if (outputDialog.ShowDialog(this) != true) return;

        string packageName = Path.GetFileNameWithoutExtension(materialDialog.FileName) +
            "_Xbox360ShaderPackage-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string outputDirectory = Path.Combine(outputDialog.FolderName, packageName);
        string? assetRoot = Path.GetDirectoryName(materialDialog.FileName);
        if (!string.IsNullOrWhiteSpace(_selectedPath) && Directory.Exists(_selectedPath))
        {
            string relative = Path.GetRelativePath(_selectedPath, materialDialog.FileName);
            if (relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !Path.IsPathRooted(relative))
                assetRoot = _selectedPath;
        }

        using var cancellation = new CancellationTokenSource();
        _shaderGenerationCancellation = cancellation;
        CancelShaderGenerationButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Validating material and PSMB tangent bindings...";
            FooterText.Text =
                "Generating Shader Model 3 HLSL source, per-material binding metadata and unchanged source texture copies. Cancellation removes staged output.";
            var pipeline = new Xbox360MaterialAssetPipeline();
            Xbox360MaterialAssetPipelineResult result = await Task.Run(() =>
                pipeline.GenerateAndWrite(
                    materialDialog.FileName,
                    meshDialog.FileName,
                    outputDirectory,
                    assetRoot,
                    new Xbox360ShaderGenerationOptions(),
                    cancellation.Token),
                cancellation.Token);

            string summary =
                "XBOX 360 SHADER SOURCE PACKAGE CREATED\n" +
                $"Materials: {result.Materials:N0}\n" +
                $"PSMB submeshes: {result.Submeshes:N0}\n" +
                $"Matched submeshes: {result.MatchedSubmeshes:N0}\n" +
                $"Normal-mapped submeshes: {result.NormalMappedSubmeshes:N0}\n" +
                $"Shader source files: {result.ShaderFiles:N0}\n" +
                $"Bundled source textures: {result.BundledTextures:N0} ({result.BundledTextureBytes / (1024d * 1024d):N2} MiB)\n" +
                $"PSMB version: {result.PsmbVersion}\n" +
                $"Output: {result.OutputDirectory}\n" +
                $"Integration manifest: {result.ManifestPath}\n\n" +
                "This package contains HLSL source, binding metadata and unchanged source texture files. It does not contain Xbox 360-compiled shader bytecode, Xenos-native tiled/endian-converted texture resources, or an executable.";
            if (result.Warnings.Count > 0)
                summary += "\n\nWARNINGS:\n" + string.Join("\n", result.Warnings.Take(12));
            if (result.Limitations.Count > 0)
                summary += "\n\nLIMITATIONS:\n" + string.Join("\n", result.Limitations.Take(8));

            InspectionText.Text = summary;
            StatusText.Text = "Shader source package generated";
            FooterText.Text = "Review generated material-bindings.json and asset-pipeline-manifest.json before target integration.";
            MessageBox.Show(summary, "Shader source generation complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Shader source generation cancelled";
            FooterText.Text = "The pipeline stopped and removed its staged output. No partial shader package was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Shader source generation failed";
            FooterText.Text = "No native Xbox 360 resources or executable were produced.";
            MessageBox.Show(ex.Message, "Shader source generation error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _shaderGenerationCancellation = null;
            CancelShaderGenerationButton.IsEnabled = false;
        }
    }

    private void CancelShaderGeneration_Click(object sender, RoutedEventArgs e)
    {
        _shaderGenerationCancellation?.Cancel();
        CancelShaderGenerationButton.IsEnabled = false;
        StatusText.Text = "Cancelling shader generation...";
        FooterText.Text = "Waiting for the bounded package operation to stop and clean its staging directory.";
    }
}
