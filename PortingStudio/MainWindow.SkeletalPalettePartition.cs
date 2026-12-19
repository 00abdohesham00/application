using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow
{
    private Button? _skeletalPalettePartitionButton;

    private void AddSkeletalPalettePartitionButton(WrapPanel toolbar)
    {
        if (_skeletalPalettePartitionButton is not null)
            return;
        foreach (UIElement child in toolbar.Children)
        {
            if (child is Button existing &&
                string.Equals(existing.Content?.ToString(), "Partition Skeletal Palettes", StringComparison.OrdinalIgnoreCase))
            {
                _skeletalPalettePartitionButton = existing;
                _skeletalPalettePartitionButton.Click -= SkeletalPalettePartitionButton_Click;
                _skeletalPalettePartitionButton.Click += SkeletalPalettePartitionButton_Click;
                return;
            }
        }

        _skeletalPalettePartitionButton = new Button
        {
            Content = "Partition Skeletal Palettes",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Split a neutral skinned mesh into triangle batches with conservative 75-joint local palettes."
        };
        _skeletalPalettePartitionButton.Click += SkeletalPalettePartitionButton_Click;
        toolbar.Children.Add(_skeletalPalettePartitionButton);
    }

    private async void SkeletalPalettePartitionButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog openDialog = new()
        {
            Title = "Select a validated skeletal interchange file",
            Filter = "Skeletal interchange (*.psskel.json;*.json)|*.psskel.json;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (openDialog.ShowDialog(this) != true)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Save skeletal palette partition",
            Filter = "Skeletal palette partition (*.pspalette.json)|*.pspalette.json|JSON (*.json)|*.json",
            DefaultExt = ".pspalette.json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(openDialog.FileName) + ".pspalette.json"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        if (_skeletalPalettePartitionButton is not null)
            _skeletalPalettePartitionButton.IsEnabled = false;
        StatusText.Text = "Partitioning skeletal joint palettes…";
        try
        {
            SkeletalPalettePartitionResult partition = await Task.Run(() =>
            {
                SkeletalInterchangeLoadResult loaded =
                    new SkeletalInterchangeFileService().Load(openDialog.FileName);
                SkeletalPalettePartitionResult result =
                    new SkeletalPalettePartitionService().Partition(loaded.Document.Mesh, 75);
                new SkeletalPalettePartitionFileService().Save(
                    saveDialog.FileName, Path.GetFileName(openDialog.FileName), result);
                return result;
            });

            StatusText.Text =
                $"Skeletal palette partition complete: {partition.Batches.Count:N0} batches";
            string summary =
                "SKELETAL PALETTE PARTITION COMPLETE\n\n" +
                $"Source vertices: {partition.SourceVertexCount:N0}\n" +
                $"Output vertices: {partition.OutputVertexCount:N0}\n" +
                $"Duplicated boundary vertices: {partition.DuplicatedVertexCount:N0}\n" +
                $"Triangles preserved: {partition.OutputTriangleCount:N0}\n" +
                $"Palette limit: {partition.MaximumPaletteJoints:N0} joints\n" +
                $"Batches: {partition.Batches.Count:N0}\n" +
                $"Output: {saveDialog.FileName}\n\n" +
                string.Join("\n\n", partition.Warnings);
            InspectionText.Text = summary;
            MessageBox.Show(this, summary, "Skeletal palette partition", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or OverflowException or System.Text.Json.JsonException)
        {
            StatusText.Text = "Skeletal palette partition failed";
            MessageBox.Show(
                this,
                "The skeletal mesh could not be partitioned:\n\n" + ex.Message,
                "Skeletal palette partition error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (_skeletalPalettePartitionButton is not null)
                _skeletalPalettePartitionButton.IsEnabled = true;
        }
    }
}
