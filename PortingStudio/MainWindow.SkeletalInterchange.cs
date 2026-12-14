using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _skeletalInterchangeButton;
    private Button? _normalizeSkeletalInterchangeButton;
    private Button? _coordinateSkeletalInterchangeButton;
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
                AddCoordinateSkeletalInterchangeButton(toolbar);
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
        AddCoordinateSkeletalInterchangeButton(toolbar);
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

    private void AddCoordinateSkeletalInterchangeButton(WrapPanel toolbar)
    {
        if (_coordinateSkeletalInterchangeButton is not null)
            return;

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Convert Skeletal Coordinates", StringComparison.OrdinalIgnoreCase))
            {
                _coordinateSkeletalInterchangeButton = existing;
                _coordinateSkeletalInterchangeButton.Click -= CoordinateSkeletalInterchangeButton_Click;
                _coordinateSkeletalInterchangeButton.Click += CoordinateSkeletalInterchangeButton_Click;
                return;
            }
        }

        _coordinateSkeletalInterchangeButton = new Button
        {
            Content = "Convert Skeletal Coordinates",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Convert neutral skeletal positions, inverse-bind matrices and local animation using an explicit scale and axis basis."
        };
        _coordinateSkeletalInterchangeButton.Click += CoordinateSkeletalInterchangeButton_Click;
        toolbar.Children.Add(_coordinateSkeletalInterchangeButton);
    }

    private async void CoordinateSkeletalInterchangeButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog openDialog = new()
        {
            Title = "Select a skeletal interchange file to convert",
            Filter = "Skeletal interchange (*.psskel.json;*.json)|*.psskel.json;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (openDialog.ShowDialog(this) != true)
            return;

        var transformDialog = new SkeletalCoordinateConversionWindow { Owner = this };
        if (transformDialog.ShowDialog() != true ||
            transformDialog.SelectedTransform is not MeshCoordinateTransform transform)
            return;

        string sourceName = Path.GetFileName(openDialog.FileName);
        const string interchangeSuffix = ".psskel.json";
        if (sourceName.EndsWith(interchangeSuffix, StringComparison.OrdinalIgnoreCase))
            sourceName = sourceName[..^interchangeSuffix.Length];
        else
            sourceName = Path.GetFileNameWithoutExtension(sourceName);

        SaveFileDialog saveDialog = new()
        {
            Title = "Save converted skeletal interchange",
            Filter = "Skeletal interchange (*.psskel.json)|*.psskel.json|JSON (*.json)|*.json",
            DefaultExt = ".psskel.json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = sourceName + ".coordinates.psskel.json"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        if (_coordinateSkeletalInterchangeButton is not null)
            _coordinateSkeletalInterchangeButton.IsEnabled = false;
        if (_normalizeSkeletalInterchangeButton is not null)
            _normalizeSkeletalInterchangeButton.IsEnabled = false;
        if (_skeletalInterchangeButton is not null)
            _skeletalInterchangeButton.IsEnabled = false;
        StatusText.Text = "Converting skeletal coordinate basis…";

        try
        {
            CoordinateSystemConversionResult converted = await Task.Run(() =>
            {
                var fileService = new SkeletalInterchangeFileService();
                SkeletalInterchangeLoadResult loaded = fileService.Load(openDialog.FileName);
                CoordinateSystemConversionResult result =
                    new CoordinateSystemConversionService().Convert(
                        loaded.Document.Mesh, transform, loaded.Document.Animation);
                fileService.Save(saveDialog.FileName, result.Mesh, result.Animation);
                return result;
            });

            StatusText.Text =
                $"Skeletal coordinates converted: {converted.Mesh.Joints.Count:N0} joints";
            MessageBox.Show(
                this,
                $"COORDINATE CONVERSION COMPLETE\n\n" +
                $"Vertices: {converted.Mesh.Positions.Count:N0}\n" +
                $"Joints: {converted.Mesh.Joints.Count:N0}\n" +
                $"Triangles: {converted.Mesh.TriangleIndices.Count / 3:N0}\n" +
                $"Animation tracks: {converted.Animation?.Tracks.Count ?? 0:N0}\n" +
                $"Uniform scale: {transform.Scale.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n" +
                $"Axis reflections: X={transform.FlipX}, Y={transform.FlipY}, Z={transform.FlipZ}\n\n" +
                string.Join("\n\n", converted.Warnings) +
                "\n\nThe source file was not modified.",
                "Skeletal coordinate conversion",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = "Skeletal coordinate conversion failed";
            MessageBox.Show(
                this,
                "The skeletal interchange file could not be converted:\n\n" + ex.Message,
                "Skeletal coordinate conversion error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (_coordinateSkeletalInterchangeButton is not null)
                _coordinateSkeletalInterchangeButton.IsEnabled = true;
            if (_normalizeSkeletalInterchangeButton is not null)
                _normalizeSkeletalInterchangeButton.IsEnabled = true;
            if (_skeletalInterchangeButton is not null)
                _skeletalInterchangeButton.IsEnabled = true;
        }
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

