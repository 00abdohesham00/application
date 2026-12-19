using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _preparedGeometryPipelineCancellation;

    private async void BuildPreparedGeometryPipeline_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog packageDialog = new()
        {
            Title = "Select a prepared package containing supported OBJ models",
            Multiselect = false
        };
        if (packageDialog.ShowDialog(this) != true)
            return;

        Xbox360TextureEndianMode? tgaEndianMode = null;
        if (PreparedPackageTgaTextureBatchService.HasSources(packageDialog.FolderName))
        {
            var options = new TgaTextureBatchOptionsWindow { Owner = this };
            if (options.ShowDialog() != true)
                return;
            tgaEndianMode = options.SelectedEndianMode;
        }

        if (_preparedGeometryPipelineCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _preparedGeometryPipelineCancellation = cancellation;
        BuildPreparedGeometryPipelineButton.IsEnabled = false;
        CancelPreparedGeometryPipelineButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Building prepared-package geometry pipeline...";
            FooterText.Text =
                "Converting OBJ models to PSMB, generating matched material shader packages, tiling supported DDS mip chains, converting TGA images with the selected endian mode, verifying vertex/index streams, then running the aggregate readiness audit.";
            PreparedPackageGeometryPipelineResult result = await new PreparedPackageGeometryPipelineService()
                .ConvertAsync(packageDialog.FolderName, cancellation.Token, tgaEndianMode);

            string summary =
                "PREPARED-PACKAGE GEOMETRY PIPELINE COMPLETE\n\n" +
                $"Package: {result.PackageRoot}\n" +
                $"Models discovered / converted: {result.MeshConversion.ModelsDiscovered:N0} / {result.MeshConversion.ModelsConverted:N0}\n" +
                $"PSMB submeshes / vertices / triangles: {result.MeshConversion.TotalSubmeshes:N0} / {result.MeshConversion.TotalVertices:N0} / {result.MeshConversion.TotalTriangles:N0}\n" +
                $"Material shader packages: {result.MaterialShaders.PackagesGenerated:N0}\n" +
                $"Matched material submeshes: {result.MaterialShaders.Items.Sum(item => item.MatchedSubmeshes):N0}\n" +
                $"DDS texture packages: {result.Textures.PackagesGenerated:N0} / {result.Textures.SourcesDiscovered:N0} discovered\n" +
                $"Unsupported DDS skipped: {result.Textures.UnsupportedSourcesSkipped:N0}\n" +
                $"TGA texture packages: {result.TgaTextures.PackagesGenerated:N0} / {result.TgaTextures.SourcesDiscovered:N0} discovered\n" +
                $"Unsupported TGA skipped: {result.TgaTextures.UnsupportedSourcesSkipped:N0}\n" +
                $"Verified TGA tiled payload: {result.TgaTextures.Items.Sum(item => item.TiledPayloadBytes):N0} bytes\n" +
                $"TGA endian mode: {(result.TgaTextures.SourcesDiscovered > 0 ? result.TgaTextures.EndianMode.ToString() : "not applicable")}\n" +
                $"Verified tiled mip payload: {result.Textures.Items.Sum(item => item.TiledPayloadBytes):N0} bytes\n" +
                $"Vertex-stream packages: {result.VertexStreams.ModelsConverted:N0}\n" +
                $"Vertex-stream verified submeshes / vertices / triangles: {result.VertexStreams.TotalSubmeshes:N0} / {result.VertexStreams.TotalVertices:N0} / {result.VertexStreams.TotalTriangles:N0}\n" +
                $"Readiness checks: {result.Readiness.ChecksPassed:N0} passed, {result.Readiness.ChecksFailed:N0} failed, {result.Readiness.ChecksInformational:N0} informational\n" +
                $"Internally consistent: {(result.Readiness.IsInternallyConsistent ? "Yes" : "No")}\n\n" +
                "Stages: OBJ -> PSMB -> matched MTL shader-source packages -> supported DDS mip-chain Xenos tiling -> explicitly configured TGA RGBA8 Xenos tiling -> vertex/index stream packages -> independent package audit.\n" +
                "HLSL is source only, not XDK-compiled microcode. DDS and TGA packages are Xenos-tiled intermediates, not native XPR/XG resources. TGA pitch is padded to 32 pixels and endian mode is selected explicitly. No game-specific format selection, native resource serialization or runtime compatibility is claimed. Skinning, native fetch declarations, proprietary TT Games decoding and runtime integration remain separate work.";

            InspectionText.Text = summary;
            StatusText.Text = "Prepared-package geometry pipeline complete";
            FooterText.Text = "Geometry, material/shader, supported DDS and explicitly configured TGA packages, and vertex streams passed independent package verification.";
            MessageBox.Show(this, summary, "Geometry pipeline complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "Geometry pipeline cancelled";
            FooterText.Text = "Newly published geometry outputs were rolled back where safe; original package files were left untouched.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Geometry pipeline failed";
            FooterText.Text = "The pipeline attempted to remove only outputs published by this run. Original package files were not modified.";
            MessageBox.Show(this, ex.Message, "Geometry pipeline error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _preparedGeometryPipelineCancellation = null;
            BuildPreparedGeometryPipelineButton.IsEnabled = true;
            CancelPreparedGeometryPipelineButton.IsEnabled = false;
        }
    }

    private void CancelPreparedGeometryPipeline_Click(object sender, RoutedEventArgs e)
    {
        _preparedGeometryPipelineCancellation?.Cancel();
        CancelPreparedGeometryPipelineButton.IsEnabled = false;
        StatusText.Text = "Cancelling geometry pipeline...";
        FooterText.Text = "Waiting for the current bounded conversion or verification stage to stop and roll back newly published outputs.";
    }
}
