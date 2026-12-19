using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _preparedPackageSkeletalIntegrationButton;

    private void AddPreparedPackageSkeletalIntegrationButton(WrapPanel toolbar)
    {
        if (_preparedPackageSkeletalIntegrationButton is not null)
            return;

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Add Skeletal Asset to Package", StringComparison.OrdinalIgnoreCase))
            {
                _preparedPackageSkeletalIntegrationButton = existing;
                _preparedPackageSkeletalIntegrationButton.Click -= PreparedPackageSkeletalIntegrationButton_Click;
                _preparedPackageSkeletalIntegrationButton.Click += PreparedPackageSkeletalIntegrationButton_Click;
                return;
            }
        }

        _preparedPackageSkeletalIntegrationButton = new Button
        {
            Content = "Add Skeletal Asset to Package",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Add skeletal mesh, animation and verified skinning intermediates to a prepared package, optionally applying an explicit coordinate conversion."
        };
        _preparedPackageSkeletalIntegrationButton.Click += PreparedPackageSkeletalIntegrationButton_Click;
        toolbar.Children.Add(_preparedPackageSkeletalIntegrationButton);
    }

    private async void PreparedPackageSkeletalIntegrationButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog sourceDialog = new()
        {
            Title = "Select a validated skeletal interchange file",
            Filter = "Skeletal interchange (*.psskel.json)|*.psskel.json|JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        OpenFolderDialog packageDialog = new()
        {
            Title = "Select the existing prepared asset package",
            Multiselect = false
        };
        if (packageDialog.ShowDialog(this) != true)
            return;

        MeshCoordinateTransform? coordinateTransform = null;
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
            coordinateTransform = optionsDialog.Transform;
        }

        if (_preparedPackageSkeletalIntegrationButton is not null)
            _preparedPackageSkeletalIntegrationButton.IsEnabled = false;
        StatusText.Text = "Integrating skeletal mesh and animation into prepared package...";
        FooterText.Text = coordinateTransform is null
            ? "Preserving source coordinates while validating mesh/animation and generating verified preparation streams."
            : "Converting mesh, inverse-bind matrices and local animation with the same explicit basis before generating package streams.";

        try
        {
            PreparedPackageSkeletalIntegrationResult result = await Task.Run(() =>
                new PreparedPackageSkeletalAssetService().Integrate(
                    packageDialog.FolderName, sourceDialog.FileName,
                    coordinateTransform: coordinateTransform));

            string summary =
                "PREPARED-PACKAGE SKELETAL INTEGRATION COMPLETE\n\n" +
                $"Vertices: {result.Vertices:N0}\n" +
                $"Triangles: {result.Triangles:N0}\n" +
                $"Joints: {result.Joints:N0}\n" +
                $"Weighted vertices: {result.WeightedVertices:N0}\n" +
                $"Maximum influences per vertex: {result.MaximumInfluencesPerVertex:N0}\n" +
                $"Animation clips preserved: {result.AnimationClips:N0}\n" +
                $"Animation tracks: {result.AnimationTracks:N0}\n" +
                $"Animation keyframes: {result.AnimationKeyframes:N0}\n" +
                $"Coordinate conversion applied: {(result.CoordinateConversionApplied ? "Yes" : "No")}\n" +
                (result.CoordinateConversionWarnings.Count == 0 ? string.Empty :
                    "Coordinate conversion notes:\n" + string.Join("\n", result.CoordinateConversionWarnings) + "\n") +
                $"Palette batches: {result.PaletteBatches:N0}\n" +
                $"Skinned vertex-stream batches: {result.SkinnedVertexStreamBatches:N0}\n" +
                $"Skinned vertex-stream payload: {result.SkinnedVertexStreamPayloadBytes:N0} bytes\n" +
                $"Skinned vertex streams: {result.SkinnedVertexStreamDirectory}\n" +
                $"Package files verified: {result.FilesVerified:N0}\n\n" +
                $"Skeletal interchange: {result.InterchangePath}\n" +
                $"Palette partition: {result.PalettePartitionPath}\n" +
                $"Supplemental manifest: {result.PackageManifestPath}\n\n" +
                "The original package-manifest.json was not overwritten. The supplemental package-manifest.skeletal.json verifies the package after skeletal integration. Skinned vertex streams are a documented intermediate layout, not native Xbox 360 resources.";

            InspectionText.Text = summary;
            StatusText.Text = "Skeletal assets integrated and package manifest verified";
            FooterText.Text = result.CoordinateConversionApplied
                ? "Mesh, inverse-bind matrices and local animation were converted consistently; native Xbox 360 skinning/animation serialization remains unsupported."
                : "Neutral skeleton, skin weights and optional animation were preserved; native Xbox 360 skinning/animation serialization remains unsupported.";
            MessageBox.Show(this, summary, "Prepared-package skeletal integration", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or OverflowException)
        {
            StatusText.Text = "Prepared-package skeletal integration failed";
            FooterText.Text = "Existing prepared-package assets were not intentionally overwritten.";
            MessageBox.Show(this,
                "The skeletal assets could not be integrated into the prepared package:\n\n" + ex.Message,
                "Prepared-package skeletal integration error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (_preparedPackageSkeletalIntegrationButton is not null)
                _preparedPackageSkeletalIntegrationButton.IsEnabled = true;
        }
    }
}
