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
    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        InitializeSceneInterchangeFeature();
    }

    private CancellationTokenSource? _sceneInterchangeCancellation;
    private bool _sceneInterchangeFeatureInitialized;

    /// <summary>
    /// Exposes the SceneConverter through the desktop application without changing the existing
    /// source-project selection or any of the established import/export workflows.
    /// </summary>
    private void InitializeSceneInterchangeFeature()
    {
        if (_sceneInterchangeFeatureInitialized || StatusText is null)
            return;

        _sceneInterchangeFeatureInitialized = true;
        var menu = new ContextMenu();

        var import = new MenuItem
        {
            Header = "Import PSMB → verified Scene Interchange package…",
            ToolTip = "Read a PSMB through the production validator, convert it to AssetScene and SceneModel, then write and read-back verify the hash-bound interchange package."
        };
        import.Click += ImportPsmbToScenePackage_Click;

        var importObj = new MenuItem
        {
            Header = "Import OBJ/MTL → verified Scene Interchange package…",
            ToolTip = "Import bounded OBJ geometry and supported MTL diffuse dependencies into AssetScene. Coordinates are recorded as unknown rather than guessed."
        };
        importObj.Click += ImportObjToScenePackage_Click;

        var export = new MenuItem
        {
            Header = "Export Scene Interchange package → PSMB…",
            ToolTip = "Verify an interchange package, reconstruct AssetScene from its scene/sidecar/buffers, and export static triangle geometry through the production PSMB writer and reader."
        };
        export.Click += ExportScenePackageToPsmb_Click;

        var cancel = new MenuItem { Header = "Cancel Scene Interchange operation", IsEnabled = false };
        cancel.Name = "CancelSceneInterchangeMenuItem";
        cancel.Click += (_, _) => _sceneInterchangeCancellation?.Cancel();

        menu.Items.Add(import);
        menu.Items.Add(importObj);
        menu.Items.Add(export);
        menu.Items.Add(new Separator());
        menu.Items.Add(cancel);
        StatusText.ContextMenu = menu;
        StatusText.ToolTip = "Scene Interchange commands are also available from the visible header button.";

        // Keep the workflow discoverable: add a visible command button beneath the window title.
        if (Content is Grid rootGrid)
        {
            DockPanel? header = rootGrid.Children.OfType<DockPanel>().FirstOrDefault();
            StackPanel? titleStack = header?.Children.OfType<StackPanel>().FirstOrDefault();
            if (titleStack is not null)
            {
                var button = new Button
                {
                    Content = "Scene Interchange",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 8, 0, 0),
                    Padding = new Thickness(12, 5, 12, 5),
                    ToolTip = "Import OBJ/MTL or PSMB into the verified scene package, or export a package to PSMB."
                };
                button.Click += (_, _) =>
                {
                    menu.PlacementTarget = button;
                    menu.IsOpen = true;
                };
                titleStack.Children.Add(button);
            }
        }
    }

    private async void ImportPsmbToScenePackage_Click(object sender, RoutedEventArgs e)
    {
        if (_sceneInterchangeCancellation is not null)
            return;

        var sourceDialog = new OpenFileDialog
        {
            Title = "Select a validated PSMB intermediate mesh",
            Filter = "Porting Studio mesh buffer (*.psmb)|*.psmb|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        var folderDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for the Scene Interchange package",
            Multiselect = false
        };
        if (folderDialog.ShowDialog() != true)
            return;

        string packagePath = Path.Combine(
            folderDialog.FolderName,
            Path.GetFileNameWithoutExtension(sourceDialog.FileName) + ".scene-interchange");

        if (Directory.Exists(packagePath) || File.Exists(packagePath))
        {
            MessageBox.Show(this,
                "The destination already exists. Choose another parent folder or move the existing package; source data will not be overwritten.",
                "Scene Interchange", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RunSceneInterchangeOperationAsync("Importing PSMB into Scene Interchange", async ct =>
        {
            var asset = await Task.Run(() => SceneAssetBridge.FromPsmbFile(sourceDialog.FileName, ct), ct);
            ct.ThrowIfCancellationRequested();

            var converted = await Task.Run(() => SceneConverter.ToScene(asset, cancellationToken: ct), ct);
            if (!converted.Success)
                throw new InvalidDataException(FormatDiagnostics(converted.Report));

            await Task.Run(() => SceneInterchangePackage.Write(packagePath, converted, ct), ct);

            // Independently reopen the published package and reconstruct the rich model.
            var readBack = await Task.Run(() => SceneInterchangePackage.Read(packagePath, ct), ct);
            var reconstructed = await Task.Run(() => SceneConverter.FromScene(readBack.Scene, readBack.Sidecar, readBack.Buffers, cancellationToken: ct), ct);
            if (!reconstructed.Complete)
                throw new InvalidDataException("Package read-back succeeded, but AssetScene reconstruction reported errors: " +
                    FormatDiagnostics(reconstructed.Report));

            return $"Scene Interchange package created and read-back verified.\n\n" +
                   $"Source: {sourceDialog.FileName}\nPackage: {packagePath}\n" +
                   $"Meshes: {reconstructed.Asset!.Meshes.Count}; materials: {reconstructed.Asset.Materials.Count}; " +
                   $"textures: {reconstructed.Asset.Textures.Count}; skeletons: {reconstructed.Asset.Skeletons.Count}; " +
                   $"clips: {reconstructed.Asset.Clips.Count}.\n\n" +
                   $"Conversion diagnostics: {converted.Report.Items.Count}. " +
                   "This is an engine-neutral interchange package, not Xbox 360-native output.";
        });
    }


    private async void ImportObjToScenePackage_Click(object sender, RoutedEventArgs e)
    {
        if (_sceneInterchangeCancellation is not null)
            return;

        var sourceDialog = new OpenFileDialog
        {
            Title = "Select a Wavefront OBJ source with its available MTL dependencies",
            Filter = "Wavefront OBJ (*.obj)|*.obj|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        var folderDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for the Scene Interchange package",
            Multiselect = false
        };
        if (folderDialog.ShowDialog() != true)
            return;

        string packagePath = Path.Combine(
            folderDialog.FolderName,
            Path.GetFileNameWithoutExtension(sourceDialog.FileName) + ".scene-interchange");

        if (Directory.Exists(packagePath) || File.Exists(packagePath))
        {
            MessageBox.Show(this,
                "The destination already exists. Choose another parent folder; source data will not be overwritten.",
                "Scene Interchange", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RunSceneInterchangeOperationAsync("Importing OBJ/MTL into Scene Interchange", async ct =>
        {
            // OBJ does not declare a universal coordinate convention. Preserve that uncertainty.
            var imported = await Task.Run(() =>
                new ObjAssetSceneAdapter().ImportToAssetScene(
                    sourceDialog.FileName, CoordinateSystem.Unknown, cancellationToken: ct), ct);
            ct.ThrowIfCancellationRequested();

            var converted = await Task.Run(() => SceneConverter.ToScene(imported.Scene, cancellationToken: ct), ct);
            if (!converted.Success)
                throw new InvalidDataException(FormatDiagnostics(converted.Report));

            await Task.Run(() => SceneInterchangePackage.Write(packagePath, converted, ct), ct);
            var readBack = await Task.Run(() => SceneInterchangePackage.Read(packagePath, ct), ct);
            var reconstructed = await Task.Run(() =>
                SceneConverter.FromScene(readBack.Scene, readBack.Sidecar, readBack.Buffers, cancellationToken: ct), ct);
            if (!reconstructed.Complete)
                throw new InvalidDataException("Package read-back succeeded, but AssetScene reconstruction reported errors: " +
                    FormatDiagnostics(reconstructed.Report));

            string warnings = imported.Warnings.Count == 0 ? "None." :
                string.Join(Environment.NewLine, imported.Warnings.Take(20).Select(x => "• " + x));
            return $"OBJ/MTL Scene Interchange package created and read-back verified.\n\n" +
                   $"Source: {sourceDialog.FileName}\nPackage: {packagePath}\n" +
                   $"Meshes: {reconstructed.Asset!.Meshes.Count}; materials: {reconstructed.Asset.Materials.Count}; " +
                   $"embedded textures: {reconstructed.Asset.Textures.Count}.\n" +
                   "Coordinate convention: Unknown (not guessed).\n\n" +
                   $"Import warnings ({imported.Warnings.Count}):\n{warnings}\n\n" +
                   "The package is an engine-neutral interchange representation, not Xbox 360-native output.";
        });
    }

    private async void ExportScenePackageToPsmb_Click(object sender, RoutedEventArgs e)
    {
        if (_sceneInterchangeCancellation is not null)
            return;

        var packageDialog = new OpenFolderDialog
        {
            Title = "Select a Scene Interchange package folder",
            Multiselect = false
        };
        if (packageDialog.ShowDialog() != true)
            return;

        var outputDialog = new SaveFileDialog
        {
            Title = "Choose a new PSMB output file",
            Filter = "Porting Studio mesh buffer (*.psmb)|*.psmb",
            DefaultExt = ".psmb",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = "scene-export.psmb"
        };
        if (outputDialog.ShowDialog(this) != true)
            return;

        string outputPath = outputDialog.FileName;
        if (File.Exists(outputPath) || Directory.Exists(outputPath))
        {
            MessageBox.Show(this, "The output already exists. Choose a new filename; existing files are never overwritten.",
                "Scene Interchange", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RunSceneInterchangeOperationAsync("Exporting Scene Interchange package to PSMB", async ct =>
        {
            var package = await Task.Run(() => SceneInterchangePackage.Read(packageDialog.FolderName, ct), ct);
            ct.ThrowIfCancellationRequested();

            var reconstructed = await Task.Run(() => SceneConverter.FromScene(package.Scene, package.Sidecar, package.Buffers, cancellationToken: ct), ct);
            if (!reconstructed.Complete)
                throw new InvalidDataException("Scene package cannot be reconstructed without loss of required data: " +
                    FormatDiagnostics(reconstructed.Report));

            var result = await Task.Run(() =>
                new AssetScenePsmBExporter().ExportWithReadBackValidation(reconstructed.Asset!, outputPath,
                    transform: null, options: null, cancellationToken: ct), ct);

            string losses = result.Losses.Count == 0 ? "None reported." :
                string.Join(Environment.NewLine, result.Losses.Take(20).Select(x => "• " + x));
            string warnings = result.Warnings.Count == 0 ? "None." :
                string.Join(Environment.NewLine, result.Warnings.Take(20).Select(x => "• " + x));

            return $"PSMB export completed and passed production-reader read-back validation.\n\n" +
                   $"Output: {outputPath}\nThe output was reopened and validated by the production PSMB reader.\n\n" +
                   $"Losses ({result.Losses.Count}):\n{losses}\n\n" +
                   $"Warnings ({result.Warnings.Count}):\n{warnings}\n\n" +
                   "PSMB is an engine-neutral intermediate, not a native Xbox 360 resource. " +
                   "Skinned meshes, skeletons, animation and non-triangle-list primitives remain unsupported by this static exporter.";
        });
    }

    private async Task RunSceneInterchangeOperationAsync(
        string operation,
        Func<CancellationToken, Task<string>> work)
    {
        _sceneInterchangeCancellation = new CancellationTokenSource();
        var token = _sceneInterchangeCancellation.Token;
        SetSceneInterchangeMenuEnabled(false);
        StatusText.Text = operation + "…";

        try
        {
            string result = await work(token);
            StatusText.Text = "Scene Interchange operation completed";
            MessageBox.Show(this, result, "Scene Interchange", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Scene Interchange operation cancelled";
            MessageBox.Show(this, "The operation was cancelled. The source package was not modified; incomplete staged output is discarded by the package/export services.",
                "Scene Interchange", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Scene Interchange operation failed";
            MessageBox.Show(this, ex.Message, "Scene Interchange", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _sceneInterchangeCancellation.Dispose();
            _sceneInterchangeCancellation = null;
            SetSceneInterchangeMenuEnabled(true);
        }
    }

    private void SetSceneInterchangeMenuEnabled(bool enabled)
    {
        if (StatusText.ContextMenu is not ContextMenu menu)
            return;

        foreach (object item in menu.Items)
        {
            if (item is MenuItem menuItem)
            {
                if (menuItem.Header?.ToString() == "Cancel Scene Interchange operation")
                    menuItem.IsEnabled = !enabled;
                else
                    menuItem.IsEnabled = enabled;
            }
        }
    }

    private static string FormatDiagnostics(ConversionReport report)
    {
        if (report.Items.Count == 0)
            return "No diagnostics were returned.";
        return string.Join(Environment.NewLine, report.Items
            .Where(x => x.Severity == Severity.Error)
            .Take(30)
            .Select(x => $"{x.Code} [{x.AssetId}]: {x.Message}"));
    }
}
