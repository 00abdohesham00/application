using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _skeletalCoordinateConversionButton;
    private Button? _cancelSkeletalCoordinateConversionButton;
    private CancellationTokenSource? _activeSkeletalCoordinateConversion;

    private void AddSkeletalCoordinateConversionButton(WrapPanel toolbar)
    {
        if (_skeletalCoordinateConversionButton is null)
        {
            foreach (UIElement child in toolbar.Children)
            {
                if (child is Button existing &&
                    string.Equals(existing.Content?.ToString(), "Convert Skeletal Coordinates", StringComparison.OrdinalIgnoreCase))
                {
                    _skeletalCoordinateConversionButton = existing;
                    break;
                }
            }

            if (_skeletalCoordinateConversionButton is null)
            {
                _skeletalCoordinateConversionButton = new Button
                {
                    Content = "Convert Skeletal Coordinates",
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(3),
                    ToolTip = "Convert neutral skeletal positions, inverse-bind matrices and local animation transforms with an explicit scale and axis convention."
                };
                toolbar.Children.Add(_skeletalCoordinateConversionButton);
            }

            _skeletalCoordinateConversionButton.Click -= SkeletalCoordinateConversionButton_Click;
            _skeletalCoordinateConversionButton.Click += SkeletalCoordinateConversionButton_Click;
        }

        if (_cancelSkeletalCoordinateConversionButton is not null)
            return;

        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Cancel Coordinate Conversion", StringComparison.OrdinalIgnoreCase))
            {
                _cancelSkeletalCoordinateConversionButton = existing;
                break;
            }
        }

        if (_cancelSkeletalCoordinateConversionButton is null)
        {
            _cancelSkeletalCoordinateConversionButton = new Button
            {
                Content = "Cancel Coordinate Conversion",
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(3),
                IsEnabled = false,
                ToolTip = "Request cancellation of the active skeletal coordinate conversion."
            };
            toolbar.Children.Add(_cancelSkeletalCoordinateConversionButton);
        }

        _cancelSkeletalCoordinateConversionButton.IsEnabled = false;
        _cancelSkeletalCoordinateConversionButton.Click += (_, _) =>
        {
            _cancelSkeletalCoordinateConversionButton.IsEnabled = false;
            StatusText.Text = "Cancelling skeletal coordinate conversion…";
            _activeSkeletalCoordinateConversion?.Cancel();
        };
    }

    private async void SkeletalCoordinateConversionButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog openDialog = new()
        {
            Title = "Select a neutral skeletal interchange file",
            Filter = "Skeletal interchange (*.psskel.json;*.json)|*.psskel.json;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (openDialog.ShowDialog(this) != true)
            return;

        var optionsDialog = new SkeletalCoordinateOptionsWindow { Owner = this };
        if (optionsDialog.ShowDialog() != true)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Save converted skeletal interchange",
            Filter = "Skeletal interchange (*.psskel.json)|*.psskel.json|JSON (*.json)|*.json",
            DefaultExt = ".psskel.json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(openDialog.FileName) + ".coordinates.psskel.json"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        if (string.Equals(
            Path.GetFullPath(openDialog.FileName),
            Path.GetFullPath(saveDialog.FileName),
            StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                this,
                "Choose a different output path. Coordinate conversion never overwrites the selected source file.",
                "Choose a new output file",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        using var cancellationSource = new CancellationTokenSource();
        _activeSkeletalCoordinateConversion = cancellationSource;
        if (_cancelSkeletalCoordinateConversionButton is not null)
            _cancelSkeletalCoordinateConversionButton.IsEnabled = true;
        if (_skeletalCoordinateConversionButton is not null)
            _skeletalCoordinateConversionButton.IsEnabled = false;
        if (_skeletalInterchangeButton is not null)
            _skeletalInterchangeButton.IsEnabled = false;
        if (_normalizeSkeletalInterchangeButton is not null)
            _normalizeSkeletalInterchangeButton.IsEnabled = false;
        StatusText.Text = "Converting skeletal coordinates…";

        try
        {
            SkeletalCoordinateConversionUiResult result = await Task.Run(() =>
            {
                var fileService = new SkeletalInterchangeFileService();
                CancellationToken token = cancellationSource.Token;
                SkeletalInterchangeLoadResult loaded = fileService.Load(openDialog.FileName, token);
                token.ThrowIfCancellationRequested();
                CoordinateSystemConversionResult converted =
                    new CoordinateSystemConversionService().Convert(
                        loaded.Document.Mesh,
                        optionsDialog.Transform,
                        loaded.Document.Animation,
                        token);
                fileService.Save(
                    saveDialog.FileName,
                    converted.Mesh,
                    converted.Animation,
                    token);
                return new SkeletalCoordinateConversionUiResult(
                    converted.Mesh.Positions.Count,
                    converted.Mesh.Joints.Count,
                    converted.Mesh.TriangleIndices.Count / 3,
                    converted.Animation?.Tracks.Count ?? 0,
                    converted.Warnings);
            });

            StatusText.Text = "Skeletal coordinate conversion complete";
            string summary =
                "SKELETAL COORDINATE CONVERSION COMPLETE\n\n" +
                $"Vertices: {result.VertexCount:N0}\n" +
                $"Joints: {result.JointCount:N0}\n" +
                $"Triangles: {result.TriangleCount:N0}\n" +
                $"Animation tracks: {result.AnimationTrackCount:N0}\n" +
                $"Output: {saveDialog.FileName}\n\n" +
                string.Join("\n\n", result.Warnings) +
                "\n\nThe source file was not modified. The output remains a neutral interchange file, not an Xbox 360-native asset.";

            InspectionText.Text = summary;
            MessageBox.Show(
                this,
                summary,
                "Skeletal coordinate conversion",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cancellationSource.IsCancellationRequested)
        {
            StatusText.Text = "Skeletal coordinate conversion cancelled";
            FooterText.Text = "The source file was not modified. Any incomplete temporary output was cleaned up.";
            MessageBox.Show(
                this,
                "Coordinate conversion was cancelled. The source file was not modified.",
                "Skeletal coordinate conversion cancelled",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or OverflowException)
        {
            StatusText.Text = "Skeletal coordinate conversion failed";
            MessageBox.Show(
                this,
                "The skeletal file could not be converted:\n\n" + ex.Message,
                "Skeletal coordinate conversion error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _activeSkeletalCoordinateConversion = null;
            if (_cancelSkeletalCoordinateConversionButton is not null)
                _cancelSkeletalCoordinateConversionButton.IsEnabled = false;
            if (_skeletalCoordinateConversionButton is not null)
                _skeletalCoordinateConversionButton.IsEnabled = true;
            if (_skeletalInterchangeButton is not null)
                _skeletalInterchangeButton.IsEnabled = true;
            if (_normalizeSkeletalInterchangeButton is not null)
                _normalizeSkeletalInterchangeButton.IsEnabled = true;
        }
    }

    private sealed record SkeletalCoordinateConversionUiResult(
        int VertexCount,
        int JointCount,
        int TriangleCount,
        int AnimationTrackCount,
        IReadOnlyList<string> Warnings);
}

internal sealed class SkeletalCoordinateOptionsWindow : Window
{
    private readonly TextBox _scaleInput = new() { Text = "1.0", MinWidth = 180 };
    private readonly CheckBox _flipX = new() { Content = "Reflect X axis" };
    private readonly CheckBox _flipY = new() { Content = "Reflect Y axis" };
    private readonly CheckBox _flipZ = new() { Content = "Reflect Z axis" };

    public MeshCoordinateTransform Transform { get; private set; } = new();

    public SkeletalCoordinateOptionsWindow()
    {
        Title = "Skeletal coordinate settings";
        Width = 390;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = "Uniform scale",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 5)
        });
        panel.Children.Add(_scaleInput);
        panel.Children.Add(new TextBlock
        {
            Text = "Axis reflections",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 15, 0, 6)
        });
        panel.Children.Add(_flipX);
        panel.Children.Add(_flipY);
        panel.Children.Add(_flipZ);
        panel.Children.Add(new TextBlock
        {
            Text = "Reflections also correct triangle winding. Texture UVs are not changed.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 12, 0, 14)
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancel = new Button
        {
            Content = "Cancel",
            IsCancel = true,
            MinWidth = 85,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(8, 5, 8, 5)
        };
        var convert = new Button
        {
            Content = "Convert",
            IsDefault = true,
            MinWidth = 85,
            Padding = new Thickness(8, 5, 8, 5)
        };
        convert.Click += (_, _) =>
        {
            if (!double.TryParse(
                    _scaleInput.Text,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double scale) ||
                !double.IsFinite(scale) ||
                scale <= 0 ||
                scale > float.MaxValue)
            {
                MessageBox.Show(
                    this,
                    "Enter a finite scale greater than zero and representable as a 32-bit float (for example, 1.0 or 0.01).",
                    "Invalid scale",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            Transform = new MeshCoordinateTransform(
                scale,
                _flipX.IsChecked == true,
                _flipY.IsChecked == true,
                _flipZ.IsChecked == true);
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(convert);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
