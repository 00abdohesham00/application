
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Core;
using PortingStudio.Services;

namespace PortingStudio;

public partial class Xbox360CompatibilityEngineWindow : Window
{
    private readonly ScanReport _scan;
    private readonly GameProfileCatalog _gameProfileCatalog;
    private readonly CompatibilityAnalyzer _analyzer = new();
    private readonly TextureConversionService _textureConverter = new();
    private readonly ObjPreparationService _objPreparer = new();
    private readonly PreparedAssetPackageBuilder _packageBuilder = new();
    private CompatibilityReport? _report;

    public Xbox360CompatibilityEngineWindow(ScanReport scan)
    {
        InitializeComponent();

        _scan = scan ?? throw new ArgumentNullException(nameof(scan));

        ProjectPathText.Text = scan.RootPath;

        string userProfileDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PortingStudio", "GameProfiles");
        try
        {
            Directory.CreateDirectory(userProfileDirectory);
            _gameProfileCatalog = GameProfileCatalog.LoadDirectory(userProfileDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _gameProfileCatalog = GameProfileCatalog.CreateBuiltIn();
            MessageBox.Show(this,
                "A custom game profile could not be loaded. Built-in profiles remain available.\n\n" + ex.Message,
                "Game profile catalog warning", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        SourceGameProfileCombo.ItemsSource = _gameProfileCatalog.Profiles;
        TargetGameProfileCombo.ItemsSource = _gameProfileCatalog.Profiles;
        SourceGameProfileCombo.SelectedItem = _gameProfileCatalog.Find(Profiles.Lb3Ps4.Id);
        TargetGameProfileCombo.SelectedItem = _gameProfileCatalog.Find(Profiles.Lb3X360.Id);

        ProfileCombo.ItemsSource = CompatibilityProfile.BuiltIns;
        ProfileCombo.SelectedIndex = 0;

        List<FileRecord> objFiles = scan.Files
            .Where(f => f.Extension.Equals(".obj", StringComparison.OrdinalIgnoreCase))
            .ToList();
        ObjCombo.ItemsSource = objFiles;
        PackageObjList.ItemsSource = objFiles;
        if (objFiles.Count > 0) PackageObjList.SelectedIndex = 0;
        MaterialCombo.ItemsSource = scan.Files
            .Where(f => f.Extension.Equals(".mtl", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (MaterialCombo.Items.Count > 0) MaterialCombo.SelectedIndex = 0;

        if (ObjCombo.Items.Count > 0)
            ObjCombo.SelectedIndex = 0;

        AssetGrid.ItemsSource = null;

        OperationStatusText.Text =
            "Run validation to inspect the scanned project with the selected profile.";
    }

    private void CompareGameProfiles_Click(object sender, RoutedEventArgs e)
    {
        if (SourceGameProfileCombo.SelectedItem is not GameProfile source ||
            TargetGameProfileCombo.SelectedItem is not GameProfile target)
            return;

        IReadOnlyList<string> findings = Profiles.Compare(source, target);
        string confidence = $"Source confidence: {source.Confidence} | Target confidence: {target.Confidence}";
        string details = findings.Count == 0
            ? "No structural differences were declared by these profiles. This does not prove resource compatibility."
            : string.Join(Environment.NewLine + Environment.NewLine, findings.Select((finding, index) => $"{index + 1}. {finding}"));
        MessageBox.Show(this,
            $"{source.Title} ({source.Platform})  ->  {target.Title} ({target.Platform})\n{confidence}\n\n{details}\n\nProfile comparison is advisory. It does not decode assets, run a converter, or establish playable-game compatibility.",
            "Game profile comparison", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void RunValidation_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedItem is not CompatibilityProfile profile)
            return;

        SetBusy(true, "Validating assets...");

        try
        {
            _report = await Task.Run(() => _analyzer.Analyze(_scan, profile));

            ScoreText.Text = $"{_report.ReadinessScore}/100";
            VerifiedText.Text = _report.VerifiedCheckCount.ToString("N0");
            WarningText.Text = $"{_report.WarningCount} / {_report.CriticalCount}";
            UnknownText.Text = _report.UnknownCheckCount.ToString("N0");
            RatingText.Text = _report.Rating;

            ProfileAssumptionsText.Text =
                _report.ProfileAssumptions +
                $"\nProfile recommendations: max texture edge {_report.RecommendedMaxTextureDimension}px | memory budget {FormatBytes(_report.RecommendedTextureMemoryBudgetBytes)} | max triangles/model {_report.RecommendedMaxTrianglesPerModel:N0}" +
                $"\nPreparation outputs: {string.Join(", ", _report.SupportedPreparationOutputs)}" +
                $"\nModels: {_report.ObjModelCount:N0} | valid: {_report.ValidObjModelCount:N0} | triangles: {_report.TotalTriangles:N0}" +
                $"\nMesh quality: {_report.TotalDuplicatePositions:N0} duplicate positions | {_report.TotalDegenerateTriangles:N0} degenerate triangles | {_report.TotalInconsistentWindingEdges:N0} inconsistent winding edges" +
                $"\nPPM textures: {_report.PpmTextureCount:N0} | all decoded textures RGBA base: {FormatBytes(_report.EstimatedTextureRgbaBytes)} | mip chains: {FormatBytes(_report.EstimatedTextureMipChainBytes)}" +
                $"\nMTL libraries: {_report.MaterialLibraryCount:N0} | missing libraries: {_report.MissingMaterialLibraries:N0} | missing definitions: {_report.MissingMaterialDefinitions:N0} | missing textures: {_report.MissingMaterialTextures:N0}";

            AssetGrid.ItemsSource = _report.Assets;

            RefreshIssues();

            OperationStatusText.Text =
                $"Validation complete: {_report.Assets.Count:N0} assets, {_report.Issues.Count:N0} findings. Xbox 360 compatibility remains unverified.";
        }
        catch (Exception ex)
        {
            ShowError("Validation failed", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RefreshIssues()
    {
        if (_report == null)
        {
            IssueGrid.ItemsSource = null;
            ClearSelectedIssue();
            return;
        }

        string filter =
            (IssueFilterCombo.SelectedItem as ComboBoxItem)?.Content?.ToString()
            ?? "All issues";

        IEnumerable<CompatibilityIssue> items = _report.Issues;

        items = filter switch
        {
            "Critical" => items.Where(i => i.Severity == "Critical"),
            "Warning" => items.Where(i => i.Severity == "Warning"),
            "Information" => items.Where(i => i.Severity == "Info"),
            "Unknown / unverified" => items.Where(i => i.Severity == "Unknown"),
            _ => items
        };

        List<CompatibilityIssue> visibleItems = items
            .OrderByDescending(i => i.Severity switch
            {
                "Critical" => 4,
                "Warning" => 3,
                "Unknown" => 2,
                _ => 1
            })
            .ThenBy(i => i.Asset)
            .ToList();

        IssueGrid.ItemsSource = visibleItems;
        IssueGrid.SelectedIndex = visibleItems.Count > 0 ? 0 : -1;

        if (IssueGrid.SelectedItem is CompatibilityIssue selected)
            DisplaySelectedIssue(selected);
        else
            ClearSelectedIssue();
    }

    private void IssueFilter_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (IsInitialized)
            RefreshIssues();
    }

    private void IssueGrid_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (IssueGrid.SelectedItem is CompatibilityIssue issue)
            DisplaySelectedIssue(issue);
    }

    private void DisplaySelectedIssue(CompatibilityIssue issue)
    {
        SelectedIssueText.Text =
            $"{issue.Severity} | {issue.Category}\nAsset: {issue.Asset}\n\n{issue.Message}";

        RecommendationText.Text =
            "Recommended action: " + issue.Recommendation;

        AssetGrid.SelectedItem = _report?.Assets.FirstOrDefault(
            a => a.Asset.Equals(issue.Asset, StringComparison.OrdinalIgnoreCase));

        if (AssetGrid.SelectedItem != null)
            AssetGrid.ScrollIntoView(AssetGrid.SelectedItem);
    }

    private void ClearSelectedIssue()
    {
        SelectedIssueText.Text =
            "No finding selected. Run validation or choose a finding from the list.";

        RecommendationText.Text =
            "Recommendations will appear here when a finding is selected.";
    }

    private void AssetGrid_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (AssetGrid.SelectedItem is not AssetValidationResult asset)
            return;

        string bitsPerPixel = asset.BitsPerPixel?.ToString() ?? "unknown";

        AssetDetailText.Text =
            $"Asset: {asset.Asset}\nType: {asset.AssetType} | Size: {FormatBytes(asset.SizeBytes)} | Structural: {asset.StructuralStatus} | Platform: {asset.PlatformStatus}" +
            (asset.Width.HasValue
                ? $"\nDimensions: {asset.Width} x {asset.Height} | Bits per pixel: {bitsPerPixel}"
                : "") +
            (asset.VertexCount.HasValue
                ? $"\nVertices: {asset.VertexCount:N0} | Faces: {asset.FaceCount:N0} | Triangles: {asset.TriangleCount:N0} | missing/invalid UV: {asset.MissingUvReferences}/{asset.InvalidUvReferences} | missing/invalid normals: {asset.MissingNormalReferences}/{asset.InvalidNormalReferences} | fan triangulation structurally possible: {asset.FanTriangulationStructurallyPossible}"
                : "") +
            (asset.InconsistentWindingEdgeCount.HasValue
                ? $"\nMesh quality: {asset.DuplicatePositionCount:N0} duplicate positions | {asset.DegenerateTriangleCount:N0} degenerate triangles | {asset.InconsistentWindingEdgeCount:N0} inconsistent winding edges"
                : "") +
            (asset.EstimatedMipChainBytes.HasValue
                ? $"\nEstimated RGBA mip memory: {FormatBytes(asset.EstimatedMipChainBytes.Value)}"
                : "") +
            (asset.Notes.Count > 0
                ? "\n" + string.Join("; ", asset.Notes)
                : "");
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];

        double value = Math.Max(0, bytes);
        int i = 0;

        while (value >= 1024 && i < units.Length - 1)
        {
            value /= 1024;
            i++;
        }

        return $"{value:0.##} {units[i]}";
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
        => ExportReport("JSON");

    private void ExportHtml_Click(object sender, RoutedEventArgs e)
        => ExportReport("HTML");

    private void ExportReport(string format)
    {
        if (_report == null)
        {
            MessageBox.Show(this, "Run validation before exporting a report.");
            return;
        }

        SaveFileDialog dialog = new()
        {
            Title = "Export detailed validation report",
            Filter = format == "JSON"
                ? "JSON report (*.json)|*.json"
                : "HTML report (*.html)|*.html",
            FileName =
                $"PortingStudio-Xbox360-{DateTime.Now:yyyyMMdd-HHmmss}.{format.ToLowerInvariant()}",
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            if (format == "JSON")
                CompatibilityReportExporter.ExportJson(_report, dialog.FileName);
            else
                CompatibilityReportExporter.ExportHtml(_report, dialog.FileName);

            OperationStatusText.Text =
                $"{format} report exported: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            ShowError("Report export failed", ex);
        }
    }

    private async void ConvertTextures_Click(object sender, RoutedEventArgs e)
    {
        var textures = _scan.Files
            .Where(f => f.Extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (textures.Count == 0)
        {
            MessageBox.Show(
                this,
                "No PPM textures were found in the scanned project.",
                "Texture conversion",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        string resizeInput = ResizeDimensionBox.Text.Trim();
        int? maxEdge = null;

        if (!string.IsNullOrWhiteSpace(resizeInput))
        {
            if (!int.TryParse(
                    resizeInput,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int parsed) ||
                parsed < 1 ||
                parsed > 32768)
            {
                MessageBox.Show(
                    this,
                    "Enter a valid maximum texture dimension between 1 and 32768 pixels, or leave the field empty to keep the original dimensions.",
                    "Invalid resize dimension",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                ResizeDimensionBox.Focus();
                ResizeDimensionBox.SelectAll();

                return;
            }

            maxEdge = parsed;
        }

        string? output = ChooseOutputFolder(
            "Choose a separate output folder for converted textures");

        if (output == null)
            return;

        string format =
            (TextureFormatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString()
            ?? "PNG";

        var progress = new Progress<(int Completed, int Total, string Current)>(
            p =>
            {
                OperationProgress.Value =
                    p.Total == 0 ? 0 : p.Completed * 100.0 / p.Total;

                OperationStatusText.Text =
                    $"Converting {p.Completed}/{p.Total}: {p.Current}";
            });

        SetBusy(true, "Converting PPM textures...");

        try
        {
            var paths = textures
                .Select(f => Path.Combine(_scan.RootPath, f.RelativePath))
                .ToList();

            var results = await _textureConverter.ConvertBatchAsync(
                paths,
                output,
                _scan.RootPath,
                format,
                maxEdge,
                progress: progress);

            int success = results.Count(r => r.Success);
            int failed = results.Count - success;

            long rgbaBase = results.Where(r => r.Success).Sum(r => r.EstimatedRgbaBytes);
            long rgbaMip = results.Where(r => r.Success).Sum(r => r.EstimatedRgbaMipChainBytes);
            OperationStatusText.Text =
                $"Texture batch finished: {success} converted, {failed} failed. Read-back validated: {results.Count(r => r.Success && r.Validation.StartsWith("Read-back", StringComparison.Ordinal))}. Estimated RGBA base memory: {FormatBytes(rgbaBase)}; explicit mip-chain estimate: {FormatBytes(rgbaMip)}. These are estimates, not Xbox 360 encoded sizes. Log: {Path.Combine(output, "texture-conversion.log")}";

            await RevalidateOutputFolderAsync(
                output,
                "Converted texture output",
                $"Converted: {success}; failed: {failed}. Original PPM files were not modified.");
        }
        catch (Exception ex)
        {
            ShowError("Texture conversion failed", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void CreatePackageManifest_Click(object sender, RoutedEventArgs e)
    {
        string? folder = ChooseOutputFolder("Select the prepared asset package folder");
        if (folder == null) return;
        if (ProfileCombo.SelectedItem is not CompatibilityProfile profile) return;
        try
        {
            string manifestPath = Path.Combine(folder, "portingstudio-package-manifest.json");
            PreparedPackageManifest manifest = new PreparedPackageManifestService().Create(folder, manifestPath, _scan.RootPath, profile.Name);
            OperationStatusText.Text = $"Prepared package manifest created: {manifest.FileCount} files, {FormatBytes(manifest.TotalBytes)}. This is an inventory/checksum manifest, not an Xbox 360 executable.";
            MessageBox.Show(this, OperationStatusText.Text + Environment.NewLine + manifestPath, "Package manifest created", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError("Package manifest creation failed", ex); }
    }

    private void ConvertMaterial_Click(object sender, RoutedEventArgs e)
    {
        if (MaterialCombo.SelectedItem is not FileRecord selected)
        {
            MessageBox.Show(this, "Select an MTL material library first.");
            return;
        }
        string source = Path.Combine(_scan.RootPath, selected.RelativePath);
        var dialog = new SaveFileDialog { Filter = "Material manifest (*.json)|*.json", FileName = Path.GetFileNameWithoutExtension(source) + ".material.json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            MaterialConversionResult result = new MtlMaterialConversionService().Convert(source, dialog.FileName, _scan.RootPath);
            OperationStatusText.Text = $"Material manifest exported: {result.Materials} materials, {result.TextureReferences} texture references, {result.UnsupportedProperties} unrecognized properties. Xbox shader conversion is not performed." + (result.Warnings.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, result.Warnings) : string.Empty);
            MessageBox.Show(this, OperationStatusText.Text + Environment.NewLine + result.OutputPath, "Material export complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError("Material conversion failed", ex); }
    }

    private void RepairObj_Click(object sender, RoutedEventArgs e)
    {
        if (ObjCombo.SelectedItem is not FileRecord selected)
        {
            MessageBox.Show(this, "Select an OBJ model first.");
            return;
        }
        string source = Path.Combine(_scan.RootPath, selected.RelativePath);
        var window = new MeshRepairWindow(source) { Owner = this };
        window.ShowDialog();
    }

    private async void PrepareObj_Click(object sender, RoutedEventArgs e)
    {
        if (ObjCombo.SelectedItem is not FileRecord selected)
        {
            MessageBox.Show(this, "Select an OBJ model first.");
            return;
        }

        string? output = ChooseOutputFolder(
            "Choose a separate output folder for prepared OBJ assets");

        if (output == null)
            return;

        SetBusy(true, "Triangulating OBJ and copying dependencies...");

        try
        {
            string source = Path.Combine(_scan.RootPath, selected.RelativePath);

            ObjPreparationResult result = await _objPreparer.PrepareAsync(
                source,
                _scan.RootPath,
                output);

            string preparationWarnings = string.Join(
                Environment.NewLine,
                result.Warnings);

            OperationStatusText.Text =
                $"{result.Message} Triangles: {result.TrianglesWritten}; invalid faces: {result.InvalidFaces}; dependencies copied: {result.DependenciesCopied}.{Environment.NewLine}{preparationWarnings}{Environment.NewLine}Output: {result.Output}";

            await RevalidateOutputFolderAsync(
                output,
                "Prepared OBJ output",
                $"{result.Message}\nTriangles: {result.TrianglesWritten}; invalid faces: {result.InvalidFaces}; dependencies copied: {result.DependenciesCopied}.\n{preparationWarnings}");
        }
        catch (Exception ex)
        {
            ShowError("OBJ preparation failed", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void BuildPreparedPackage_Click(object sender, RoutedEventArgs e)
    {
        List<FileRecord> selectedModels = PackageObjList.SelectedItems.Cast<FileRecord>().ToList();
        if (selectedModels.Count == 0)
        {
            MessageBox.Show(this, "Select one or more OBJ models in the package list first.", "Prepared package", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (ProfileCombo.SelectedItem is not CompatibilityProfile profile) return;

        string? parent = ChooseOutputFolder("Choose a parent folder for a new prepared asset package");
        if (parent == null) return;

        string projectName = Path.GetFileName(Path.TrimEndingDirectorySeparator(_scan.RootPath));
        if (string.IsNullOrWhiteSpace(projectName))
            projectName = "PreparedAssetPackage";
        string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string output = Path.Combine(parent, projectName + "-Prepared-" + timestamp);
        if (Directory.Exists(output) || File.Exists(output))
        {
            MessageBox.Show(this, "The generated package destination already exists. Start the operation again to choose a fresh timestamp.", "Prepared package", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string stagingRoot = output + ".staging-" + Guid.NewGuid().ToString("N");
        using var cancellation = new CancellationTokenSource();
        _preparedPackageCancellation = cancellation;
        SetBusy(true, $"Preparing {selectedModels.Count} selected model(s), converting PSMB meshes and assembling the package...");
        CancelPreparedPackageButton.IsEnabled = true;
        int vertexStreamPackagesCreated = 0;

        try
        {
            FileSystemPathSafety.RejectReparsePoints(parent, "Prepared package output parent");
            string[] sources = selectedModels
                .Select(model => Path.GetFullPath(Path.Combine(_scan.RootPath, model.RelativePath)))
                .ToArray();

            PreparedAssetPackageResult result = await _packageBuilder.BuildAsync(
                sources, _scan.RootPath, stagingRoot, cancellation.Token);

            OperationStatusText.Text =
                $"Prepared {result.ModelsPrepared} model(s). Converting every prepared OBJ into validated PSMB v2 intermediates...";
            PreparedPackageMeshConversionResult meshResult =
                await new PreparedPackageMeshConversionService().ConvertAsync(stagingRoot, cancellation.Token);

            if (IncludeVertexStreamsCheckBox.IsChecked == true)
            {
                string[] psmbFiles = Directory
                    .EnumerateFiles(meshResult.OutputRoot, "*.psmb", SearchOption.AllDirectories)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (psmbFiles.Length == 0)
                    throw new InvalidDataException("The prepared package produced no PSMB files for vertex-stream generation.");

                for (int i = 0; i < psmbFiles.Length; i++)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    string psmbPath = psmbFiles[i];
                    string vertexPackagePath = Path.Combine(
                        Path.GetDirectoryName(psmbPath)!,
                        Path.GetFileNameWithoutExtension(psmbPath) + ".vertex-streams");

                    OperationStatusText.Text =
                        $"Generating verified vertex-stream package {i + 1}/{psmbFiles.Length}: {Path.GetFileName(psmbPath)}";
                    await Task.Run(
                        () => new Xbox360VertexStreamPackageWriter().Write(
                            psmbPath, vertexPackagePath, cancellation.Token),
                        cancellation.Token);
                    vertexStreamPackagesCreated++;
                }
            }

            cancellation.Token.ThrowIfCancellationRequested();
            string manifestPath = Path.Combine(stagingRoot, "portingstudio-package-manifest.json");
            PreparedPackageManifest manifest = new PreparedPackageManifestService().Create(
                stagingRoot, manifestPath, _scan.RootPath, profile.Name, cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("The prepared package destination appeared during generation; refusing to overwrite it.");

            // Publish the complete prepared package only after OBJ preparation,
            // PSMB conversion, optional vertex-stream generation and manifest
            // hashing have all completed successfully.
            Directory.Move(stagingRoot, output);

            string vertexSummary = IncludeVertexStreamsCheckBox.IsChecked == true
                ? $"Verified vertex-stream packages: {vertexStreamPackagesCreated}."
                : "Xbox 360-oriented vertex-stream generation: not selected.";
            string summary =
                $"Prepared package created. Models: {result.ModelsPrepared}; source files: {result.FilesWritten}; shared dependencies deduplicated: {result.SharedDependenciesDeduplicated}; source triangles: {result.TrianglesWritten}; invalid faces: {result.InvalidFaces}." +
                Environment.NewLine +
                $"Validated intermediate meshes: {meshResult.ModelsConverted}/{meshResult.ModelsDiscovered}; submeshes: {meshResult.TotalSubmeshes}; vertices: {meshResult.TotalVertices:N0}; triangles: {meshResult.TotalTriangles:N0}." +
                Environment.NewLine +
                vertexSummary +
                Environment.NewLine +
                $"Manifest inventory: {manifest.FileCount} files ({FormatBytes(manifest.TotalBytes)})." +
                (result.Warnings.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, result.Warnings) : string.Empty) +
                Environment.NewLine +
                "This is a dependency-prepared asset folder with engine-neutral PSMB and optional application-defined vertex-stream intermediates, not an Xbox 360 executable or certified console package.";
            OperationStatusText.Text = summary + Environment.NewLine + "Output: " + output;
            await RevalidateOutputFolderAsync(output, "Prepared asset package", summary);
        }
        catch (OperationCanceledException)
        {
            OperationStatusText.Text =
                "Prepared-package workflow cancelled. Its unique staging folder was discarded; no final package directory was published.";
            MessageBox.Show(
                this,
                OperationStatusText.Text,
                "Prepared package cancelled",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("Prepared package creation failed; the staged output was not published", ex);
        }
        finally
        {
            _preparedPackageCancellation = null;
            CancelPreparedPackageButton.IsEnabled = false;
            try
            {
                if (Directory.Exists(stagingRoot))
                    Directory.Delete(stagingRoot, recursive: true);
            }
            catch
            {
                // Preserve the original operation result; the unique staging path is never the final output.
            }
            SetBusy(false);
        }
    }

    private async Task RevalidateOutputFolderAsync(
        string outputFolder,
        string operationName,
        string? operationDetails = null)
    {
        if (ProfileCombo.SelectedItem is not CompatibilityProfile profile)
        {
            OperationStatusText.Text +=
                Environment.NewLine +
                "Output revalidation skipped: no compatibility profile is selected.";

            return;
        }

        OperationStatusText.Text +=
            Environment.NewLine +
            "Scanning output folder and running structural revalidation...";

        try
        {
            ScanReport outputScan =
                await new DirectoryAnalyzer().AnalyzeAsync(outputFolder);

            CompatibilityReport outputReport = await Task.Run(
                () => _analyzer.Analyze(outputScan, profile));

            string summary =
                $"{operationName} revalidation complete." +
                (string.IsNullOrWhiteSpace(operationDetails)
                    ? string.Empty
                    : $"\n\n{operationDetails}") +
                $"\nFiles scanned: {outputReport.Assets.Count:N0}" +
                $"\nValidated intermediate meshes: {outputReport.ValidIntermediateMeshCount}/{outputReport.IntermediateMeshCount}" +
                $"\nFindings: {outputReport.Issues.Count:N0}" +
                $"\nWarnings: {outputReport.WarningCount:N0}" +
                $"\nCritical findings: {outputReport.CriticalCount:N0}" +
                $"\nUnknown checks: {outputReport.UnknownCheckCount:N0}" +
                $"\nStructural readiness: {outputReport.ReadinessScore}/100" +
                "\n\nThis is structural validation only. Xbox 360 runtime and hardware compatibility remain unverified." +
                $"\n\nOutput: {outputFolder}";

            OperationStatusText.Text += Environment.NewLine + summary;

            MessageBox.Show(
                this,
                summary,
                "Prepared output revalidation",
                MessageBoxButton.OK,
                outputReport.CriticalCount > 0 || outputReport.WarningCount > 0
                    ? MessageBoxImage.Warning
                    : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            string message = $"Output revalidation failed: {ex.Message}";

            OperationStatusText.Text += Environment.NewLine + message;

            MessageBox.Show(
                this,
                message,
                "Output revalidation",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private string? ChooseOutputFolder(string title)
    {
        OpenFolderDialog dialog = new()
        {
            Title = title,
            InitialDirectory =
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Multiselect = false
        };

        return dialog.ShowDialog(this) == true
            ? dialog.FolderName
            : null;
    }

    private void SetBusy(bool busy, string? status = null)
    {
        RunValidationButton.IsEnabled = !busy;
        ExportJsonButton.IsEnabled = !busy;
        ExportHtmlButton.IsEnabled = !busy;
        ConvertTexturesButton.IsEnabled = !busy;
        PrepareObjButton.IsEnabled = !busy;
        BuildPackageButton.IsEnabled = !busy;
        IncludeVertexStreamsCheckBox.IsEnabled = !busy;
        CancelPreparedPackageButton.IsEnabled = busy && _preparedPackageCancellation is not null;

        ProfileCombo.IsEnabled = !busy;
        IssueFilterCombo.IsEnabled = !busy;
        TextureFormatCombo.IsEnabled = !busy;
        ResizeDimensionBox.IsEnabled = !busy;
        ObjCombo.IsEnabled = !busy;
        PackageObjList.IsEnabled = !busy;

        if (status != null)
            OperationStatusText.Text = status;

        if (busy)
            OperationProgress.Value = 0;
    }

    private void ShowError(string title, Exception ex)
    {
        OperationStatusText.Text = ex.Message;

        MessageBox.Show(
            this,
            ex.Message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}