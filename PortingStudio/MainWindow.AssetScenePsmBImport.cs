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
    private Button? _assetScenePsmBImportButton;
    private Button? _cancelAssetScenePsmBImportButton;
    private CancellationTokenSource? _assetScenePsmBImportCancellation;

    private void AddAssetScenePsmBImportButton(WrapPanel toolbar)
    {
        if (_assetScenePsmBImportButton is not null) return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Import PSMB AssetScene", StringComparison.OrdinalIgnoreCase))
            {
                _assetScenePsmBImportButton = existing;
                _assetScenePsmBImportButton.Click -= ImportAssetScenePsmBButton_Click;
                _assetScenePsmBImportButton.Click += ImportAssetScenePsmBButton_Click;
                AddCancelAssetScenePsmBImportButton(toolbar);
                return;
            }
        }
        _assetScenePsmBImportButton = new Button
        {
            Content = "Import PSMB AssetScene",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Read a validated engine-neutral PSMB mesh into typed AssetScene v1 JSON. The source coordinate convention remains unknown."
        };
        _assetScenePsmBImportButton.Click += ImportAssetScenePsmBButton_Click;
        toolbar.Children.Add(_assetScenePsmBImportButton);
        AddCancelAssetScenePsmBImportButton(toolbar);
    }

    private void AddCancelAssetScenePsmBImportButton(WrapPanel toolbar)
    {
        if (_cancelAssetScenePsmBImportButton is not null) return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Cancel PSMB AssetScene", StringComparison.OrdinalIgnoreCase))
            {
                _cancelAssetScenePsmBImportButton = existing;
                _cancelAssetScenePsmBImportButton.Click -= CancelAssetScenePsmBImportButton_Click;
                _cancelAssetScenePsmBImportButton.Click += CancelAssetScenePsmBImportButton_Click;
                _cancelAssetScenePsmBImportButton.IsEnabled = false;
                return;
            }
        }
        _cancelAssetScenePsmBImportButton = new Button
        {
            Content = "Cancel PSMB AssetScene",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            IsEnabled = false,
            ToolTip = "Cancel PSMB import and discard the temporary AssetScene JSON."
        };
        _cancelAssetScenePsmBImportButton.Click += CancelAssetScenePsmBImportButton_Click;
        toolbar.Children.Add(_cancelAssetScenePsmBImportButton);
    }

    private async void ImportAssetScenePsmBButton_Click(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Title = "Select a validated PSMB intermediate",
            Filter = "Porting Studio mesh buffer (*.psmb)|*.psmb|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (open.ShowDialog(this) != true) return;

        var save = new SaveFileDialog
        {
            Title = "Save imported AssetScene v1",
            Filter = "AssetScene v1 (*.assetscene.v1.json)|*.assetscene.v1.json",
            DefaultExt = ".assetscene.v1.json",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = Path.GetFileNameWithoutExtension(open.FileName) + ".assetscene.v1.json"
        };
        if (save.ShowDialog(this) != true) return;

        string source = Path.GetFullPath(open.FileName);
        string destination = Path.GetFullPath(save.FileName);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(destination) || Directory.Exists(destination))
        {
            MessageBox.Show(this, "Choose a new output path. The importer never overwrites an existing file or its source.",
                "Invalid output path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _assetScenePsmBImportCancellation = cancellation;
        if (_assetScenePsmBImportButton is not null) _assetScenePsmBImportButton.IsEnabled = false;
        if (_cancelAssetScenePsmBImportButton is not null) _cancelAssetScenePsmBImportButton.IsEnabled = true;
        StatusText.Text = "Importing PSMB and validating AssetScene…";
        string? temporary = null;
        try
        {
            AssetScenePsmBImportResult result = await Task.Run(() =>
                new AssetScenePsmBImporter().ImportToAssetScene(source, cancellation.Token), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            byte[] json = AssetSceneJson.Serialize(result.Scene);
            string directory = Path.GetDirectoryName(destination)
                ?? throw new IOException("The output directory could not be determined.");
            Directory.CreateDirectory(directory);
            temporary = Path.Combine(directory, "." + Path.GetFileName(destination) + "." +
                Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(json);
                stream.Flush(true);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            AssetScene readBack = AssetSceneJson.Read(temporary);
            var validation = AssetSceneValidator.Validate(readBack, cancellation.Token);
            if (!validation.IsValid)
                throw new InvalidDataException("The AssetScene JSON read-back failed validation: " +
                    string.Join("; ", validation.Findings.Where(x => x.Severity == Severity.Error)
                        .Select(x => x.Message)));
            cancellation.Token.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            temporary = null;

            string summary =
                "PSMB → ASSETSCENE IMPORT COMPLETE\n\n" +
                $"Source: {Path.GetFileName(source)}\n" +
                $"Output: {destination}\n" +
                $"Submeshes: {result.SourceDocument.Submeshes.Count:N0}\n" +
                $"Vertices: {result.SourceDocument.VertexCount:N0}\n" +
                $"Triangles: {result.SourceDocument.TriangleCount:N0}\n" +
                $"Materials: {result.Scene.Materials.Count:N0}\n" +
                $"AssetScene JSON read-back: PASSED\n\n" +
                "Warnings:\n" + string.Join("\n", result.Warnings) +
                "\n\nThe source PSMB contains no game-native shader, texture, skeleton, animation, or coordinate metadata.";
            InspectionText.Text = summary;
            StatusText.Text = "PSMB AssetScene import complete; JSON read-back passed";
            MessageBox.Show(this, summary, "PSMB AssetScene import", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "PSMB AssetScene import cancelled";
            FooterText.Text = "Temporary JSON was discarded; source PSMB was not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "PSMB AssetScene import failed";
            MessageBox.Show(this, "The PSMB file could not be imported:\n\n" + ex.Message,
                "PSMB AssetScene import error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            _assetScenePsmBImportCancellation = null;
            if (_assetScenePsmBImportButton is not null) _assetScenePsmBImportButton.IsEnabled = true;
            if (_cancelAssetScenePsmBImportButton is not null) _cancelAssetScenePsmBImportButton.IsEnabled = false;
        }
    }

    private void CancelAssetScenePsmBImportButton_Click(object sender, RoutedEventArgs e)
    {
        _assetScenePsmBImportCancellation?.Cancel();
        if (_cancelAssetScenePsmBImportButton is not null) _cancelAssetScenePsmBImportButton.IsEnabled = false;
        StatusText.Text = "Cancelling PSMB AssetScene import…";
    }
}
