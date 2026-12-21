using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Services;
using PortingStudio.Core;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _skeletalInterchangeButton;
    private Button? _normalizeSkeletalInterchangeButton;
    private Button? _importSkinnedGlbButton;
    private Button? _assetSceneExportButton;
    private Button? _cancelAssetSceneExportButton;
    private CancellationTokenSource? _assetSceneExportCancellation;
    private Button? _objAssetSceneExportButton;
    private Button? _cancelObjAssetSceneExportButton;
    private CancellationTokenSource? _objAssetSceneExportCancellation;
    private int _skeletalInterchangeInitializationAttempts;

    private void InitializeSkeletalInterchangeFeature()
    {
        if (_skeletalInterchangeButton is not null || !IsLoaded)
            return;

        WrapPanel? toolbar = FindVisualChild<WrapPanel>(ModelPreviewPanel);
        if (toolbar is null)
        {
            if (_skeletalInterchangeInitializationAttempts++ < 12)
            {
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(InitializeSkeletalInterchangeFeature));
            }
            return;
        }

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Validate Skeletal File", StringComparison.OrdinalIgnoreCase))
            {
                _skeletalInterchangeButton = existing;
                _skeletalInterchangeButton.Click -= SkeletalInterchangeButton_Click;
                _skeletalInterchangeButton.Click += SkeletalInterchangeButton_Click;
                AddNormalizeSkeletalInterchangeButton(toolbar);
                AddSkeletalCoordinateConversionButton(toolbar);
                AddSkeletalConversionPipelineButton(toolbar);
                AddSkinnedGlbImportButton(toolbar);
                AddAssetSceneExportButton(toolbar);
                AddCancelAssetSceneExportButton(toolbar);
                AddObjAssetSceneExportButton(toolbar);
                AddCancelObjAssetSceneExportButton(toolbar);
                AddAssetScenePsmBExportButton(toolbar);
                AddAssetScenePsmBImportButton(toolbar);
                AddAssetSceneDependencyAuditButton(toolbar);
                AddSkeletalPalettePartitionButton(toolbar);
                AddPreparedPackageSkeletalIntegrationButton(toolbar);
                return;
            }
        }

        _skeletalInterchangeButton = new Button
        {
            Content = "Validate Skeletal File",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Load and validate a bounded engine-neutral skeletal mesh and optional animation interchange file."
        };
        _skeletalInterchangeButton.Click += SkeletalInterchangeButton_Click;
        toolbar.Children.Add(_skeletalInterchangeButton);
        AddNormalizeSkeletalInterchangeButton(toolbar);
        AddSkeletalCoordinateConversionButton(toolbar);
                AddSkeletalConversionPipelineButton(toolbar);
        AddSkinnedGlbImportButton(toolbar);
        AddAssetSceneExportButton(toolbar);
        AddCancelAssetSceneExportButton(toolbar);
        AddObjAssetSceneExportButton(toolbar);
        AddCancelObjAssetSceneExportButton(toolbar);
                AddAssetScenePsmBExportButton(toolbar);
        AddAssetScenePsmBImportButton(toolbar);
        AddAssetSceneDependencyAuditButton(toolbar);
        AddSkeletalPalettePartitionButton(toolbar);
                AddPreparedPackageSkeletalIntegrationButton(toolbar);
    }

    private void AddSkinnedGlbImportButton(WrapPanel toolbar)
    {
        if (_importSkinnedGlbButton is not null)
            return;

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Import Skinned GLB", StringComparison.OrdinalIgnoreCase))
            {
                _importSkinnedGlbButton = existing;
                _importSkinnedGlbButton.Click -= ImportSkinnedGlbButton_Click;
                _importSkinnedGlbButton.Click += ImportSkinnedGlbButton_Click;
                return;
            }
        }

        _importSkinnedGlbButton = new Button
        {
            Content = "Import Skinned GLB",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Import one embedded skinned GLB mesh into the neutral skeletal interchange format."
        };
        _importSkinnedGlbButton.Click += ImportSkinnedGlbButton_Click;
        toolbar.Children.Add(_importSkinnedGlbButton);
    }

    private async void ImportSkinnedGlbButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog openDialog = new()
        {
            Title = "Select a skinned glTF binary file",
            Filter = "glTF binary (*.glb)|*.glb|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (openDialog.ShowDialog(this) != true)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Save neutral skeletal interchange",
            Filter = "Skeletal interchange (*.psskel.json)|*.psskel.json|JSON (*.json)|*.json",
            DefaultExt = ".psskel.json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(openDialog.FileName) + ".psskel.json"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        if (_importSkinnedGlbButton is not null)
            _importSkinnedGlbButton.IsEnabled = false;
        StatusText.Text = "Importing skinned GLB…";
        try
        {
            GlbSkeletalImportResult imported = await Task.Run(() =>
            {
                GlbSkeletalImportResult result =
                    new GlbSkeletalInterchangeImporter().Import(openDialog.FileName);
                new SkeletalInterchangeFileService().Save(
                    saveDialog.FileName, result.Mesh, result.Animation);
                return result;
            });

            StatusText.Text =
                $"Skinned GLB imported: {imported.Validation.VertexCount:N0} vertices, {imported.Validation.JointCount:N0} joints";
            string summary =
                "SKINNED GLB IMPORT COMPLETE\n\n" +
                $"Source: {imported.SourceFileName}\n" +
                $"Vertices: {imported.Validation.VertexCount:N0}\n" +
                $"Triangles: {imported.Validation.TriangleCount:N0}\n" +
                $"Joints: {imported.Validation.JointCount:N0}\n" +
                $"Weighted vertices: {imported.Validation.WeightedVertexCount:N0}\n" +
                $"Animation clips: {(imported.Animation is null ? 0 : 1):N0}\n" +
                $"Animation tracks: {imported.AnimationValidation?.TrackCount ?? 0:N0}\n" +
                $"Animation keyframes: {imported.AnimationValidation?.KeyframeCount ?? 0:N0}\n" +
                $"Output: {saveDialog.FileName}\n\n" +
                string.Join("\n\n", imported.Warnings);
            InspectionText.Text = summary;
            MessageBox.Show(this, summary, "Skinned GLB import", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or OverflowException or JsonException)
        {
            StatusText.Text = "Skinned GLB import failed";
            MessageBox.Show(
                this,
                "The skinned GLB could not be imported:\n\n" + ex.Message,
                "Skinned GLB import error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (_importSkinnedGlbButton is not null)
                _importSkinnedGlbButton.IsEnabled = true;
        }
    }

    private void AddAssetSceneExportButton(WrapPanel toolbar)
    {
        if (_assetSceneExportButton is not null)
            return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Export GLB AssetScene", StringComparison.OrdinalIgnoreCase))
            {
                _assetSceneExportButton = existing;
                _assetSceneExportButton.Click -= ExportGlbAssetSceneButton_Click;
                _assetSceneExportButton.Click += ExportGlbAssetSceneButton_Click;
                return;
            }
        }
        _assetSceneExportButton = new Button
        {
            Content = "Export GLB AssetScene",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Import a skinned GLB into the shared AssetScene model, preserving typed vertex streams, weights, inverse-bind matrices, animation and explicit conversion limitations."
        };
        _assetSceneExportButton.Click += ExportGlbAssetSceneButton_Click;
        toolbar.Children.Add(_assetSceneExportButton);
    }

    private void AddCancelAssetSceneExportButton(WrapPanel toolbar)
    {
        if (_cancelAssetSceneExportButton is not null)
            return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Cancel AssetScene Export", StringComparison.OrdinalIgnoreCase))
            {
                _cancelAssetSceneExportButton = existing;
                _cancelAssetSceneExportButton.Click -= CancelAssetSceneExportButton_Click;
                _cancelAssetSceneExportButton.Click += CancelAssetSceneExportButton_Click;
                _cancelAssetSceneExportButton.IsEnabled = false;
                return;
            }
        }
        _cancelAssetSceneExportButton = new Button
        {
            Content = "Cancel AssetScene Export",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            IsEnabled = false,
            ToolTip = "Cancel GLB skeletal import and discard the temporary AssetScene JSON."
        };
        _cancelAssetSceneExportButton.Click += CancelAssetSceneExportButton_Click;
        toolbar.Children.Add(_cancelAssetSceneExportButton);
    }

    private async void ExportGlbAssetSceneButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog openDialog = new()
        {
            Title = "Select a skinned GLB to import into AssetScene",
            Filter = "glTF binary (*.glb)|*.glb|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (openDialog.ShowDialog(this) != true)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Save validated AssetScene",
            Filter = "AssetScene v1 (*.assetscene.v1.json)|*.assetscene.v1.json|JSON (*.json)|*.json",
            DefaultExt = ".assetscene.v1.json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(openDialog.FileName) + ".assetscene.v1.json"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        string source = Path.GetFullPath(openDialog.FileName);
        string destination = Path.GetFullPath(saveDialog.FileName);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "The AssetScene output cannot overwrite the GLB source.",
                "Invalid output path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _assetSceneExportCancellation = cancellation;
        if (_assetSceneExportButton is not null) _assetSceneExportButton.IsEnabled = false;
        if (_cancelAssetSceneExportButton is not null) _cancelAssetSceneExportButton.IsEnabled = true;
        StatusText.Text = "Importing GLB into shared AssetScene…";
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            GlbSkeletalAssetSceneResult result = await Task.Run(() =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                FileSystemPathSafety.RejectReparsePoints(destination, "AssetScene output path");
                string parent = Path.GetDirectoryName(destination)
                    ?? throw new IOException("AssetScene output directory could not be determined.");
                FileSystemPathSafety.RejectReparsePoints(parent, "AssetScene output directory");
                GlbSkeletalAssetSceneResult converted =
                    new GlbSkeletalAssetSceneAdapter().ImportToAssetScene(source, cancellationToken: cancellation.Token);
                byte[] bytes = AssetSceneJson.Serialize(converted.Scene, indented: true);
                File.WriteAllBytes(temporary, bytes);
                AssetScene readBack = AssetSceneJson.Read(temporary);
                if (!AssetSceneJson.Serialize(readBack, indented: true).AsSpan().SequenceEqual(bytes) ||
                    !AssetSceneValidator.Validate(readBack, cancellation.Token).IsValid)
                    throw new InvalidDataException("AssetScene JSON read-back or validation failed.");
                cancellation.Token.ThrowIfCancellationRequested();
                FileSystemPathSafety.RejectReparsePoints(destination, "AssetScene output path");
                File.Move(temporary, destination, true);
                return converted;
            }, cancellation.Token);

            string summary =
                "GLB ASSETSCENE EXPORT COMPLETE\n\n" +
                $"Source: {result.Import.SourceFileName}\n" +
                $"AssetScene: {destination}\n" +
                $"Meshes / vertices / triangles: {result.Scene.Meshes.Count:N0} / {result.Import.Validation.VertexCount:N0} / {result.Import.Validation.TriangleCount:N0}\n" +
                $"Vertex streams: {result.Scene.Meshes.Sum(m => m.Streams.Count):N0}\n" +
                $"Materials (binding-only): {result.Scene.Materials.Count:N0}\n" +
                $"Skeleton joints: {result.Scene.Skeletons.Sum(s => s.Joints.Count):N0}\n" +
                $"Animation clips: {result.Scene.Clips.Count:N0}\n" +
                "Validation: passed (strict JSON read-back and AssetSceneValidator)\n\n" +
                string.Join("\n", result.Warnings);
            InspectionText.Text = summary;
            StatusText.Text = "GLB AssetScene export complete";
            MessageBox.Show(this, summary, "GLB AssetScene export", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "GLB AssetScene export cancelled";
            FooterText.Text = "Temporary output was discarded; the source GLB was not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "GLB AssetScene export failed";
            MessageBox.Show(this, "The GLB could not be converted to AssetScene:\n\n" + ex.Message,
                "AssetScene export error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try { File.Delete(temporary); } catch (IOException) { }
            }
            _assetSceneExportCancellation = null;
            if (_assetSceneExportButton is not null) _assetSceneExportButton.IsEnabled = true;
            if (_cancelAssetSceneExportButton is not null) _cancelAssetSceneExportButton.IsEnabled = false;
        }
    }

    private void CancelAssetSceneExportButton_Click(object sender, RoutedEventArgs e)
    {
        _assetSceneExportCancellation?.Cancel();
        if (_cancelAssetSceneExportButton is not null) _cancelAssetSceneExportButton.IsEnabled = false;
        StatusText.Text = "Cancelling GLB AssetScene export…";
    }

    private void AddObjAssetSceneExportButton(WrapPanel toolbar)
    {
        if (_objAssetSceneExportButton is not null)
            return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Export OBJ AssetScene", StringComparison.OrdinalIgnoreCase))
            {
                _objAssetSceneExportButton = existing;
                _objAssetSceneExportButton.Click -= ExportObjAssetSceneButton_Click;
                _objAssetSceneExportButton.Click += ExportObjAssetSceneButton_Click;
                return;
            }
        }
        _objAssetSceneExportButton = new Button
        {
            Content = "Export OBJ AssetScene",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Convert OBJ/MTL geometry and supported material values into AssetScene. The coordinate convention must be explicitly confirmed."
        };
        _objAssetSceneExportButton.Click += ExportObjAssetSceneButton_Click;
        toolbar.Children.Add(_objAssetSceneExportButton);
    }

    private void AddCancelObjAssetSceneExportButton(WrapPanel toolbar)
    {
        if (_cancelObjAssetSceneExportButton is not null)
            return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Cancel OBJ AssetScene", StringComparison.OrdinalIgnoreCase))
            {
                _cancelObjAssetSceneExportButton = existing;
                _cancelObjAssetSceneExportButton.Click -= CancelObjAssetSceneExportButton_Click;
                _cancelObjAssetSceneExportButton.Click += CancelObjAssetSceneExportButton_Click;
                _cancelObjAssetSceneExportButton.IsEnabled = false;
                return;
            }
        }
        _cancelObjAssetSceneExportButton = new Button
        {
            Content = "Cancel OBJ AssetScene",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            IsEnabled = false,
            ToolTip = "Cancel OBJ/MTL import and discard the temporary AssetScene JSON."
        };
        _cancelObjAssetSceneExportButton.Click += CancelObjAssetSceneExportButton_Click;
        toolbar.Children.Add(_cancelObjAssetSceneExportButton);
    }

    private async void ExportObjAssetSceneButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog openDialog = new()
        {
            Title = "Select a Wavefront OBJ file",
            Filter = "Wavefront OBJ (*.obj)|*.obj|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (openDialog.ShowDialog(this) != true)
            return;

        MessageBoxResult coordinateChoice = MessageBox.Show(this,
            "OBJ does not declare a reliable coordinate-system convention.\n\n" +
            "Continue by explicitly recording: right-handed, +Y up, +Z forward, 1 meter per unit?\n\n" +
            "Choose No to cancel and use a different coordinate convention in a future workflow.",
            "Confirm OBJ coordinate convention", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (coordinateChoice != MessageBoxResult.Yes)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Save validated OBJ AssetScene",
            Filter = "AssetScene v1 (*.assetscene.v1.json)|*.assetscene.v1.json|JSON (*.json)|*.json",
            DefaultExt = ".assetscene.v1.json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(openDialog.FileName) + ".assetscene.v1.json"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        string source = Path.GetFullPath(openDialog.FileName);
        string destination = Path.GetFullPath(saveDialog.FileName);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "The AssetScene output cannot overwrite the OBJ source.",
                "Invalid output path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _objAssetSceneExportCancellation = cancellation;
        if (_objAssetSceneExportButton is not null) _objAssetSceneExportButton.IsEnabled = false;
        if (_cancelObjAssetSceneExportButton is not null) _cancelObjAssetSceneExportButton.IsEnabled = true;
        StatusText.Text = "Importing OBJ/MTL into shared AssetScene…";
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ObjAssetSceneImportResult result = await Task.Run(() =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                FileSystemPathSafety.RejectReparsePoints(destination, "OBJ AssetScene output path");
                string parent = Path.GetDirectoryName(destination)
                    ?? throw new IOException("AssetScene output directory could not be determined.");
                FileSystemPathSafety.RejectReparsePoints(parent, "OBJ AssetScene output directory");
                ObjAssetSceneImportResult converted = new ObjAssetSceneAdapter().ImportToAssetScene(
                    source, CoordinateSystem.GltfLike, cancellationToken: cancellation.Token);
                byte[] bytes = AssetSceneJson.Serialize(converted.Scene, indented: true);
                File.WriteAllBytes(temporary, bytes);
                AssetScene readBack = AssetSceneJson.Read(temporary);
                if (!AssetSceneJson.Serialize(readBack, indented: true).AsSpan().SequenceEqual(bytes) ||
                    !AssetSceneValidator.Validate(readBack, cancellation.Token).IsValid)
                    throw new InvalidDataException("OBJ AssetScene JSON read-back or validation failed.");
                cancellation.Token.ThrowIfCancellationRequested();
                FileSystemPathSafety.RejectReparsePoints(destination, "OBJ AssetScene output path");
                File.Move(temporary, destination, true);
                return converted;
            }, cancellation.Token);

            string summary =
                "OBJ ASSETSCENE EXPORT COMPLETE\n\n" +
                $"Source: {Path.GetFileName(source)}\n" +
                $"AssetScene: {destination}\n" +
                $"Meshes / vertices / triangles: {result.Scene.Meshes.Count:N0} / {result.Scene.Meshes.Sum(m => m.Streams[0].VertexCount):N0} / {result.Scene.Meshes.Sum(m => m.Indices.Count / 3):N0}\n" +
                $"Typed vertex streams: {result.Scene.Meshes.Sum(m => m.Streams.Count):N0}\n" +
                $"Materials / textures embedded: {result.Scene.Materials.Count:N0} / {result.Scene.Textures.Count:N0}\n" +
                "Coordinate convention: right-handed, +Y up, +Z forward, 1 m/unit (confirmed)\n\n" +
                string.Join("\n", result.Warnings);
            InspectionText.Text = summary;
            StatusText.Text = "OBJ AssetScene export complete";
            MessageBox.Show(this, summary, "OBJ AssetScene export", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText.Text = "OBJ AssetScene export cancelled";
            FooterText.Text = "Temporary output was discarded; the source OBJ/MTL files were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "OBJ AssetScene export failed";
            MessageBox.Show(this, "The OBJ could not be converted to AssetScene:\n\n" + ex.Message,
                "OBJ AssetScene export error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try { File.Delete(temporary); } catch (IOException) { }
            }
            _objAssetSceneExportCancellation = null;
            if (_objAssetSceneExportButton is not null) _objAssetSceneExportButton.IsEnabled = true;
            if (_cancelObjAssetSceneExportButton is not null) _cancelObjAssetSceneExportButton.IsEnabled = false;
        }
    }

    private void CancelObjAssetSceneExportButton_Click(object sender, RoutedEventArgs e)
    {
        _objAssetSceneExportCancellation?.Cancel();
        if (_cancelObjAssetSceneExportButton is not null) _cancelObjAssetSceneExportButton.IsEnabled = false;
        StatusText.Text = "Cancelling OBJ AssetScene export…";
    }

    private void AddNormalizeSkeletalInterchangeButton(WrapPanel toolbar)
    {
        if (_normalizeSkeletalInterchangeButton is not null)
            return;

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Normalize Skeletal File", StringComparison.OrdinalIgnoreCase))
            {
                _normalizeSkeletalInterchangeButton = existing;
                _normalizeSkeletalInterchangeButton.Click -= NormalizeSkeletalInterchangeButton_Click;
                _normalizeSkeletalInterchangeButton.Click += NormalizeSkeletalInterchangeButton_Click;
                return;
            }
        }

        _normalizeSkeletalInterchangeButton = new Button
        {
            Content = "Normalize Skeletal File",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Reorder joints parent-first and remap skin weights and animation tracks into a new neutral interchange file."
        };
        _normalizeSkeletalInterchangeButton.Click += NormalizeSkeletalInterchangeButton_Click;
        toolbar.Children.Add(_normalizeSkeletalInterchangeButton);
    }

    private async void NormalizeSkeletalInterchangeButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog openDialog = new()
        {
            Title = "Select a skeletal interchange file to normalize",
            Filter = "Skeletal interchange (*.psskel.json;*.json)|*.psskel.json;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (openDialog.ShowDialog(this) != true)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Save normalized skeletal interchange",
            Filter = "Skeletal interchange (*.psskel.json)|*.psskel.json|JSON (*.json)|*.json",
            DefaultExt = ".psskel.json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(openDialog.FileName) + ".normalized.psskel.json"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        if (_normalizeSkeletalInterchangeButton is not null)
            _normalizeSkeletalInterchangeButton.IsEnabled = false;
        if (_skeletalInterchangeButton is not null)
            _skeletalInterchangeButton.IsEnabled = false;
        StatusText.Text = "Normalizing skeletal hierarchy…";

        try
        {
            SkeletonHierarchyConversionResult converted = await Task.Run(() =>
            {
                SkeletalInterchangeFileService fileService = new();
                SkeletalInterchangeLoadResult loaded = fileService.Load(openDialog.FileName);
                SkeletonHierarchyConversionResult result =
                    new SkeletonHierarchyConversionService().Convert(
                        loaded.Document.Mesh, loaded.Document.Animation);
                fileService.Save(saveDialog.FileName, result.Mesh, result.Animation);
                return result;
            });

            int reorderedJointCount = Enumerable.Range(
                0, converted.HierarchyPlan.SourceToTargetJointMap.Count)
                .Count(index => converted.HierarchyPlan.SourceToTargetJointMap[index] != index);
            StatusText.Text =
                $"Skeletal hierarchy normalized: {converted.Mesh.Joints.Count:N0} joints";
            MessageBox.Show(
                this,
                $"NORMALIZATION COMPLETE\n\n" +
                $"Joints: {converted.Mesh.Joints.Count:N0}\n" +
                $"Reordered joints: {reorderedJointCount:N0}\n" +
                $"Weighted vertices: {converted.Mesh.VertexWeights.Count(v => v.Count > 0):N0}\n" +
                $"Animation tracks remapped: {converted.Animation?.Tracks.Count ?? 0:N0}\n\n" +
                string.Join("\n\n", converted.Warnings) +
                "\n\nThe original file was not modified.",
                "Skeletal hierarchy normalization",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            StatusText.Text = "Skeletal hierarchy normalization failed";
            MessageBox.Show(
                this,
                "The skeletal interchange file could not be normalized:\n\n" + ex.Message,
                "Skeletal normalization error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (_normalizeSkeletalInterchangeButton is not null)
                _normalizeSkeletalInterchangeButton.IsEnabled = true;
            if (_skeletalInterchangeButton is not null)
                _skeletalInterchangeButton.IsEnabled = true;
        }
    }

    private async void SkeletalInterchangeButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "Select an engine-neutral skeletal interchange file",
            Filter = "Skeletal interchange (*.psskel.json;*.json)|*.psskel.json;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
            return;

        if (_skeletalInterchangeButton is not null)
            _skeletalInterchangeButton.IsEnabled = false;
        if (_normalizeSkeletalInterchangeButton is not null)
            _normalizeSkeletalInterchangeButton.IsEnabled = false;
        StatusText.Text = "Validating skeletal interchange…";

        try
        {
            SkeletalInterchangeLoadResult result = await Task.Run(
                () => new SkeletalInterchangeFileService().Load(dialog.FileName));
            SkeletalMeshValidationReport mesh = result.MeshReport;
            string animationSummary = result.AnimationReport is null
                ? "Animation: not included"
                : $"Animation: {result.AnimationReport.ClipName}, {result.AnimationReport.TrackCount:N0} tracks, {result.AnimationReport.KeyframeCount:N0} keyframes";

            StatusText.Text =
                $"Skeletal interchange validated: {mesh.VertexCount:N0} vertices, {mesh.JointCount:N0} joints";
            MessageBox.Show(
                this,
                $"SKELETAL INTERCHANGE VALIDATED\n\n" +
                $"Vertices: {mesh.VertexCount:N0}\n" +
                $"Joints: {mesh.JointCount:N0}\n" +
                $"Triangles: {mesh.TriangleCount:N0}\n" +
                $"Weighted vertices: {mesh.WeightedVertexCount:N0}\n" +
                $"Maximum influences per vertex: {mesh.MaximumInfluencesPerVertex:N0}\n" +
                $"{animationSummary}\n\n" +
                "This validates the neutral interchange data only. It does not decode proprietary PS4 assets or produce Xbox 360-native skinning resources.",
                "Skeletal interchange validation",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            StatusText.Text = "Skeletal interchange validation failed";
            MessageBox.Show(
                this,
                "The skeletal interchange file could not be validated:\n\n" + ex.Message,
                "Skeletal interchange error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (_skeletalInterchangeButton is not null)
                _skeletalInterchangeButton.IsEnabled = true;
            if (_normalizeSkeletalInterchangeButton is not null)
                _normalizeSkeletalInterchangeButton.IsEnabled = true;
        }
    }
}

