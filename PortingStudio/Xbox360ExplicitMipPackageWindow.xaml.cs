using Microsoft.Win32;
using System.ComponentModel;
using PortingStudio.Services;
using System.IO;
using System.Windows;

namespace PortingStudio;

public partial class Xbox360ExplicitMipPackageWindow : Window
{
    private CancellationTokenSource? _cancellation;

    public Xbox360ExplicitMipPackageWindow() => InitializeComponent();

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select raw tiled Xenos texture data", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) SourceBox.Text = dialog.FileName;
    }

    private void BrowsePlan_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select explicit Xenos mip layout",
            Filter = "JSON layout (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true) PlanBox.Text = dialog.FileName;
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose parent folder for a new package", Multiselect = false };
        if (dialog.ShowDialog(this) == true) OutputBox.Text = dialog.FolderName;
    }

    private async void Build_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null) return;
        string source = SourceBox.Text.Trim();
        string plan = PlanBox.Text.Trim();
        string outputParent = OutputBox.Text.Trim();
        if (!File.Exists(source) || !File.Exists(plan) || !Directory.Exists(outputParent))
        {
            MessageBox.Show("Select an existing raw source file, layout JSON and output parent folder.",
                "Inputs required", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        BuildButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        string output = Path.Combine(Path.GetFullPath(outputParent),
            Path.GetFileNameWithoutExtension(source) + "-Xenos-LinearMip-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        bool published = false;
        try
        {
            bool is3D = TextureDimensionBox.SelectedIndex == 1;
            string dimensionLabel = is3D ? "3D volume" : "2D texture";
            StatusText.Text = $"Reading and validating explicit {dimensionLabel} mip layout...";
            Xbox360TextureMipPackageResult result;
            int levelCount;
            if (is3D)
            {
                IReadOnlyList<Xbox360Texture3DMipLevelDescriptor> levels = await Task.Run(
                    () => new Xbox360Texture3DMipPackagePlanReader().Read(plan, cancellation.Token),
                    cancellation.Token);
                levelCount = levels.Count;
                cancellation.Token.ThrowIfCancellationRequested();
                StatusText.Text = $"Building {levelCount} explicitly described 3D volume mip level(s)...";
                result = await Task.Run(
                    () => new Xbox360Texture3DMipPackageBuilder().Build(source, output, levels, cancellation.Token),
                    cancellation.Token);
            }
            else
            {
                IReadOnlyList<Xbox360TextureMipLevelDescriptor> levels = await Task.Run(
                    () => new Xbox360TextureMipPackagePlanReader().Read(plan, cancellation.Token),
                    cancellation.Token);
                levelCount = levels.Count;
                cancellation.Token.ThrowIfCancellationRequested();
                StatusText.Text = $"Building {levelCount} explicitly described 2D mip level(s)...";
                result = await Task.Run(
                    () => new Xbox360TextureMipPackageBuilder().Build(source, output, levels, cancellation.Token),
                    cancellation.Token);
            }
            published = true;
            CancelButton.IsEnabled = false;
            StatusText.Text = "Package created. Rechecking source identity and regenerating every mip to verify the output...";
            var verification = await Task.Run(
                () => new Xbox360TextureMipPackageVerifier().Verify(result.ManifestPath, source, cancellation.Token),
                cancellation.Token);
            if (!verification.IsValid || !verification.SourceVerified || !verification.ConversionVerified)
                throw new InvalidDataException(string.Join(Environment.NewLine, verification.Errors));
            StatusText.Text = $"Verified source identity and regenerated conversion for {verification.ActualOutputBytes:N0} output bytes across {levelCount} {dimensionLabel} mip level(s).";
            MessageBox.Show($"Package built and verified.\n\nDimension: {dimensionLabel}\nMip levels: {levelCount}\nOutput bytes: {verification.ActualOutputBytes:N0}\n\n{output}\n\nThis is intermediate data, not a native XPR/XG resource.",
                "Xenos mip package complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = published ? "Verification was cancelled after package publication." : "Cancelled; no package was published.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                   System.Text.Json.JsonException or System.Security.SecurityException or
                                   ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            StatusText.Text = (published ? $"Package exists at {output}, but verification failed: " : "Build failed: ") + ex.Message;
            MessageBox.Show(StatusText.Text, "Xenos mip package error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _cancellation = null;
            BuildButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling. Waiting for the current bounded operation to stop...";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_cancellation is null) return;
        e.Cancel = true;
        MessageBox.Show(
            "The package operation is still active. Cancel it and wait for the operation to stop before closing this window.",
            "Operation is running", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_cancellation is not null)
        {
            MessageBox.Show("Cancel the active operation before closing this window.",
                "Operation is running", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Close();
    }
}
