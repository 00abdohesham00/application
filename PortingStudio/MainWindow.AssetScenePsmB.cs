using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Core;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _assetScenePsmBExportButton;
    private Button? _cancelAssetScenePsmBExportButton;
    private CancellationTokenSource? _assetScenePsmBExportCancellation;

    private void AddAssetScenePsmBExportButton(WrapPanel toolbar)
    {
        if (_assetScenePsmBExportButton is not null) return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Export AssetScene PSMB", StringComparison.OrdinalIgnoreCase))
            {
                _assetScenePsmBExportButton = existing;
                _assetScenePsmBExportButton.Click -= ExportAssetScenePsmBButton_Click;
                _assetScenePsmBExportButton.Click += ExportAssetScenePsmBButton_Click;
                AddCancelAssetScenePsmBExportButton(toolbar);
                return;
            }
        }
        _assetScenePsmBExportButton = new Button
        {
            Content = "Export AssetScene PSMB",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Convert a static AssetScene into the engine-neutral PSMB intermediate and validate it with the production reader. Skinned and animated assets are rejected."
        };
        _assetScenePsmBExportButton.Click += ExportAssetScenePsmBButton_Click;
        toolbar.Children.Add(_assetScenePsmBExportButton);
        AddCancelAssetScenePsmBExportButton(toolbar);
    }

    private void AddCancelAssetScenePsmBExportButton(WrapPanel toolbar)
    {
        if (_cancelAssetScenePsmBExportButton is not null) return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Cancel AssetScene PSMB", StringComparison.OrdinalIgnoreCase))
            {
                _cancelAssetScenePsmBExportButton = existing;
                _cancelAssetScenePsmBExportButton.Click -= CancelAssetScenePsmBExportButton_Click;
                _cancelAssetScenePsmBExportButton.Click += CancelAssetScenePsmBExportButton_Click;
                _cancelAssetScenePsmBExportButton.IsEnabled = false;
                return;
            }
        }
        _cancelAssetScenePsmBExportButton = new Button
        {
            Content = "Cancel AssetScene PSMB",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            IsEnabled = false,
            ToolTip = "Cancel the AssetScene-to-PSMB conversion and discard temporary files."
        };
        _cancelAssetScenePsmBExportButton.Click += CancelAssetScenePsmBExportButton_Click;
        toolbar.Children.Add(_cancelAssetScenePsmBExportButton);
    }

    private async void ExportAssetScenePsmBButton_Click(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Title = "Select a validated AssetScene v1 file",
            Filter = "AssetScene v1 (*.assetscene.v1.json)|*.assetscene.v1.json|JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (open.ShowDialog(this) != true) return;

        var save = new SaveFileDialog
        {
            Title = "Save validated engine-neutral PSMB mesh",
            Filter = "Porting Studio mesh buffer (*.psmb)|*.psmb",
            DefaultExt = ".psmb",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = Path.GetFileNameWithoutExtension(open.FileName) + ".psmb"
        };
        if (save.ShowDialog(this) != true) return;

        string source = Path.GetFullPath(open.FileName);
        string destination = Path.GetFullPath(save.FileName);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "The PSMB output cannot overwrite the AssetScene source.",
                "Invalid output path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            MessageBox.Show(this, "The PSMB exporter will not overwrite an existing destination. Choose a new filename.",
                "Output already exists", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _assetScenePsmBExportCancellation = cancellation;
        if (_assetScenePsmBExportButton is not null) _assetScenePsmBExportButton.IsEnabled = false;
        if (_cancelAssetScenePsmBExportButton is not null) _cancelAssetScenePsmBExportButton.IsEnabled = true;
        StatusText.Text = "Converting AssetScene to PSMB and validating read-back…";
        try
        {
            AssetScenePsmBExportResult result = await Task.Run(() =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                AssetScene scene = AssetSceneJson.Read(source);
                return new AssetScenePsmBExporter().ExportWithReadBackValidation(
                    scene, destination, cancellationToken: cancellation.Token);
            }, cancellation.Token);

            var export = result.VerifiedExport.Export;
            string summary =
                "ASSETSCENE → PSMB EXPORT COMPLETE\n\n" +
                $"Source: {Path.GetFileName(source)}\n" +
                $"Output: {destination}\n" +
                $"Submeshes: {export.PartsWritten:N0}\n" +
                $"Vertices: {export.VertexCount:N0}\n" +
                $"Triangles: {export.TriangleCount:N0}\n" +
                $"Production reader validation: {(result.VerifiedExport.IsValid ? "PASSED" : "FAILED")}\n\n" +
                "Known losses:\n" + (result.Losses.Count == 0 ? "None reported." : string.Join("\n", result.Losses)) +
                "\n\nWarnings:\n" + (result.Warnings.Count == 0 ? "None." : string.Join("\n", result.Warnings)) +
                "\n\nPSMB is an engine-neutral intermediate, not an Xbox 360-native asset.";
            InspectionText.Text = summary;
            StatusText.Text = "AssetScene PSMB export complete; production read-back passed";
            MessageBox.Show(this, summary, "AssetScene PSMB export", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "AssetScene PSMB export cancelled";
            FooterText.Text = "Temporary conversion data was discarded; source AssetScene was not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "AssetScene PSMB export failed";
            MessageBox.Show(this, "The AssetScene could not be exported to PSMB:\n\n" + ex.Message,
                "AssetScene PSMB export error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _assetScenePsmBExportCancellation = null;
            if (_assetScenePsmBExportButton is not null) _assetScenePsmBExportButton.IsEnabled = true;
            if (_cancelAssetScenePsmBExportButton is not null) _cancelAssetScenePsmBExportButton.IsEnabled = false;
        }
    }

    private void CancelAssetScenePsmBExportButton_Click(object sender, RoutedEventArgs e)
    {
        _assetScenePsmBExportCancellation?.Cancel();
        if (_cancelAssetScenePsmBExportButton is not null) _cancelAssetScenePsmBExportButton.IsEnabled = false;
        StatusText.Text = "Cancelling AssetScene PSMB export…";
    }
}
