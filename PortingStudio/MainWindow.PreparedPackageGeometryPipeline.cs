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

        bool hasObjSources = PreparedPackageAssetSceneBatchService.HasSources(packageDialog.FolderName);
        bool hasTgaSources = PreparedPackageTgaTextureBatchService.HasSources(packageDialog.FolderName);
        Xbox360TextureEndianMode? selectedTextureEndianMode = null;
        if (hasObjSources || hasTgaSources)
        {
            var textureOptions = new TgaTextureBatchOptionsWindow { Owner = this };
            if (textureOptions.ShowDialog() != true)
                return;
            selectedTextureEndianMode = textureOptions.SelectedEndianMode;
        }
        Xbox360TextureEndianMode? tgaEndianMode = hasTgaSources ? selectedTextureEndianMode : null;

        string? skeletalInterchangePath = null;
        MeshCoordinateTransform? skeletalCoordinateTransform = null;
        MessageBoxResult skeletalChoice = MessageBox.Show(
            this,
            "Include a validated skeletal interchange in this pipeline run? Choosing Yes will also generate palette partitions, skinned vertex streams and (when present) animation streams.\n\nChoose No to build geometry and textures only.",
            "Optional skeletal integration",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (skeletalChoice == MessageBoxResult.Cancel)
            return;
        if (skeletalChoice == MessageBoxResult.Yes)
        {
            OpenFileDialog skeletalDialog = new()
            {
                Title = "Select a validated skeletal interchange file",
                Filter = "Skeletal interchange (*.psskel.json)|*.psskel.json|JSON (*.json)|*.json|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (skeletalDialog.ShowDialog(this) != true)
                return;
            skeletalInterchangePath = skeletalDialog.FileName;

            if (MessageBox.Show(
                    this,
                    "Apply an explicit scale/axis conversion to the skeletal mesh AND its local animation before generating package streams?\n\nChoose No to preserve the source coordinate values.",
                    "Skeletal coordinate conversion",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                var optionsDialog = new SkeletalCoordinateOptionsWindow { Owner = this };
                if (optionsDialog.ShowDialog() != true)
                    return;
                skeletalCoordinateTransform = optionsDialog.Transform;
            }
        }

        if (_preparedGeometryPipelineCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _preparedGeometryPipelineCancellation = cancellation;
        BuildPreparedGeometryPipelineButton.IsEnabled = false;
        CancelPreparedGeometryPipelineButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Building prepared-package asset pipeline...";
            FooterText.Text =
                "Converting geometry and textures, optionally integrating skeletal meshes, palettes, skinning and animation, then verifying all generated packages.";
            PreparedPackageGeometryPipelineResult result = await new PreparedPackageGeometryPipelineService()
                .ConvertAsync(
                    packageDialog.FolderName,
                    cancellation.Token,
                    tgaEndianMode,
                    skeletalInterchangePath: skeletalInterchangePath,
                    skeletalCoordinateTransform: skeletalCoordinateTransform,
                    assetSceneTextureEndianMode: hasObjSources ? selectedTextureEndianMode : null);

            PreparedPackageSkeletalIntegrationResult? skeletal = result.SkeletalAssets;
            string summary =
                "PREPARED-PACKAGE ASSET PIPELINE COMPLETE\n\n" +
                $"Package: {result.PackageRoot}\n" +
                $"Models discovered / converted: {result.MeshConversion.ModelsDiscovered:N0} / {result.MeshConversion.ModelsConverted:N0}\n" +
                $"AssetScene imports / meshes / materials / textures: {result.AssetScenes.ScenesWritten:N0} / {result.AssetScenes.MeshesWritten:N0} / {result.AssetScenes.MaterialsWritten:N0} / {result.AssetScenes.TexturesWritten:N0}\n" +
                $"AssetScene Xenos surfaces: {result.AssetSceneXenosTextures.TexturesConverted:N0} converted / {result.AssetSceneXenosTextures.UnsupportedTexturesSkipped:N0} skipped ({result.AssetSceneXenosTextures.OutputBytes:N0} bytes)\\n" +
                $"AssetScene Xenos endian mode: {(result.AssetSceneXenosTextures.TexturesConverted > 0 ? result.AssetSceneXenosTextures.Items[0].EndianMode.ToString() : "not applicable")}\\n" +
                $"AssetScene BC Xenos block textures: {result.AssetSceneXenosBlockTextures.TexturesConverted:N0} converted / {result.AssetSceneXenosBlockTextures.UnsupportedTexturesSkipped:N0} skipped ({result.AssetSceneXenosBlockTextures.OutputBytes:N0} bytes)\\n" +
                $"PSMB submeshes / vertices / triangles: {result.MeshConversion.TotalSubmeshes:N0} / {result.MeshConversion.TotalVertices:N0} / {result.MeshConversion.TotalTriangles:N0}\n" +
                $"Mesh quality: {result.MeshQuality.Report.TotalSubmeshes:N0} submeshes / {result.MeshQuality.Report.DegenerateTriangles:N0} degenerate / {result.MeshQuality.Report.RepeatedIndexTriangles:N0} repeated-index / {result.MeshQuality.Report.OppositeNormalTriangles:N0} opposite-winding triangles\n" +
                $"Mesh quality report: {result.MeshQuality.OutputPath}\n" +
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
                (skeletal is null ? "Skeletal integration: not selected\n" :
                    $"Skeletal vertices / triangles / joints: {skeletal.Vertices:N0} / {skeletal.Triangles:N0} / {skeletal.Joints:N0}\n" +
                    $"Skeletal palette / skinned-stream batches: {skeletal.PaletteBatches:N0} / {skeletal.SkinnedVertexStreamBatches:N0}\n" +
                    $"Skeletal animation clips / tracks / keyframes: {skeletal.AnimationClips:N0} / {skeletal.AnimationTracks:N0} / {skeletal.AnimationKeyframes:N0}\n" +
                    $"Skeletal supplemental manifest: {skeletal.PackageManifestPath}\n") +
                $"Readiness checks: {result.Readiness.ChecksPassed:N0} passed, {result.Readiness.ChecksFailed:N0} failed, {result.Readiness.ChecksInformational:N0} informational\n" +
                $"Internally consistent: {(result.Readiness.IsInternallyConsistent ? "Yes" : "No")}\n\n" +
                "Stages: OBJ -> AssetScene + typed dependency manifests -> embedded AssetScene RGBA8/BGRA8 and BC1/BC2/BC3/BC5 Xenos texture intermediates -> PSMB -> matched MTL shader-source packages -> supported DDS mip-chain Xenos tiling -> explicitly configured TGA RGBA8 Xenos tiling -> static vertex/index streams" +
                (skeletal is null ? " -> independent package audit.\n" :
                    " -> skeletal interchange -> palette partitions -> skinned vertex/index streams -> optional animation streams -> supplemental package manifest -> independent package audit.\n") +
                "HLSL is source only, not XDK-compiled microcode. AssetScene, DDS and TGA texture outputs are Xenos-tiled intermediates, not native XPR/XG resources. RGBA8 pitch is padded to 32 pixels, BC pitch to 32 blocks, and endian mode is selected explicitly. Skeletal and static stream formats are application-defined intermediates; native XPR/XG serialization, native shader microcode and runtime compatibility are not claimed. Proprietary TT Games decoding remains separate work.";

            InspectionText.Text = summary;
            StatusText.Text = "Prepared-package geometry pipeline complete";
            FooterText.Text = skeletal is null
                ? "Geometry, material/shader, texture and static vertex-stream packages passed independent verification."
                : "Geometry, texture, skeletal palette, skinned vertex-stream and animation packages passed independent verification.";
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
