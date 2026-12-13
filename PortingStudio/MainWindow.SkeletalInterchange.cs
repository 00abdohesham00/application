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
    }

    private void SkeletalInterchangeButton_Click(object sender, RoutedEventArgs e)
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

        try
        {
            SkeletalInterchangeLoadResult result =
                new SkeletalInterchangeFileService().Load(dialog.FileName);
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
    }
}
