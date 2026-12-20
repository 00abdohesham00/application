using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _glbPackageCancellation;

    private async void BuildGlbPackage_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog sourceDialog = new()
        {
            Title = "Select a binary glTF 2.0 source",
            Filter = "Binary glTF (*.glb)|*.glb",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        OpenFolderDialog parentDialog = new()
        {
            Title = "Select the parent folder for the combined GLB asset package",
            Multiselect = false
        };
        if (parentDialog.ShowDialog(this) != true)
            return;

        string packageDirectory = Path.Combine(
            parentDialog.FolderName,
            Path.GetFileNameWithoutExtension(sourceDialog.FileName) + "_asset_package");
        if (Directory.Exists(packageDirectory) || File.Exists(packageDirectory))
        {
            MessageBox.Show(this,
                $"The package already exists:\n{packageDirectory}\n\nChoose another parent folder or rename the existing package.",
                "GLB package already exists", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _glbPackageCancellation = cancellation;
        BuildGlbPackageButton.IsEnabled = false;
        CancelGlbPackageButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Building combined GLB asset package...";
            FooterText.Text = "Extracting scene geometry and PBR images; skinned GLBs also preserve skeletons, weights and supported animation in neutral sidecars before package hashing.";
            GlbAssetPackageBuildResult result = await Task.Run(
                () => new GlbAssetPackageBuilder().Build(
                    sourceDialog.FileName, packageDirectory, cancellationToken: cancellation.Token),
                cancellation.Token);

            string summary =
                "GLB ASSET PACKAGE COMPLETE\n" +
                $"Package: {result.PackageDirectory}\n" +
                $"Mesh: {result.MeshPath}\n" +
                $"Materials: {result.MaterialsDirectory}\n" +
                $"MTL bridge: {result.MaterialsMtlPath}\n" +
                $"MTL report: {result.MaterialsMtlReportPath}\n" +
                $"Static vertex-stream directory: {result.StaticVertexStreamDirectory}\n" +
                $"Static vertex-stream files verified: {result.StaticVertexStreamPackagesValidated:N0}\n" +
                $"Static vertex-stream payload: {result.StaticVertexStreamPayloadBytes:N0} bytes\n" +
                $"Meshes / instances: {result.MeshInstances:N0}\n" +
                $"Primitives: {result.Primitives:N0}\n" +
                $"Vertices / triangles: {result.Vertices:N0} / {result.Triangles:N0}\n" +
                $"Materials / images: {result.Materials:N0} / {result.Images:N0}\n" +
                (result.SkeletalInterchangePath is null
                    ? "Skeletal assets: none detected\n"
                    : $"Skeletal joints: {result.SkeletalJoints:N0}\n" +
                      $"Skeletal animation clips / tracks / keyframes: {result.SkeletalAnimationClips:N0} / {result.SkeletalAnimationTracks:N0} / {result.SkeletalAnimationKeyframes:N0}\n" +
                      $"Skeletal interchange: {result.SkeletalInterchangePath}\n" +
                      $"Palette partition: {result.SkeletalPalettePartitionPath}\n" +
                      $"Skinned vertex-stream batches: {result.SkinnedVertexStreamBatches:N0}\n" +
                      $"Skinned vertex-stream payload: {result.SkinnedVertexStreamPayloadBytes:N0} bytes\n" +
                      $"Skinned vertex streams: {result.SkinnedVertexStreamDirectory}\n") +
                $"Inventoried files: {result.PackageFiles:N0}\n" +
                $"Package payload: {result.PackageBytes:N0} bytes\n" +
                $"Source SHA-256: {result.SourceSha256}\n" +
                $"Semantic validation report: {result.SemanticValidationReportPath}\n" +
                $"Skeletal sidecars validated: {result.SkeletalInterchangesValidated} interchange / {result.SkeletalPalettePartitionsValidated} palette\n" +
                $"Skinned stream packages validated: {result.SkinnedVertexStreamPackagesValidated:N0}\n" +
                $"Package manifest: {result.PackageManifestPath}\n\n" +
                "This is a verified Porting Studio interchange package. When one skinned mesh node is present, skeleton, skin weights, supported animation, a joint-palette sidecar and application-defined skinned vertex/index streams are included. PSMB and skeletal sidecars are not Xbox 360-native resources; shader generation, Xenos packing, PS4 encrypted extraction and executable conversion are not performed.";

            InspectionText.Text = summary;
            StatusText.Text = "GLB asset package complete";
            FooterText.Text = $"Published {result.PackageFiles:N0} hash-inventoried files into the package folder.";
            MessageBox.Show(this, summary, "GLB asset package complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "GLB asset package cancelled";
            FooterText.Text = "The staging folder was discarded; no partial package was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "GLB asset package failed";
            FooterText.Text = "The source GLB was not modified; incomplete staging output was discarded.";
            MessageBox.Show(this, ex.Message, "GLB asset package error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _glbPackageCancellation = null;
            CancelGlbPackageButton.IsEnabled = false;
            BuildGlbPackageButton.IsEnabled = true;
        }
    }

    private void CancelGlbPackage_Click(object sender, RoutedEventArgs e)
    {
        _glbPackageCancellation?.Cancel();
        CancelGlbPackageButton.IsEnabled = false;
        StatusText.Text = "Cancelling GLB asset package...";
        FooterText.Text = "Waiting for extraction, validation and staging cleanup.";
    }
}
