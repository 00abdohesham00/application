
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class Xbox360CompatibilityEngineWindow : Window
{
    private readonly ScanReport _scan;
    private readonly CompatibilityAnalyzer _analyzer = new();
    private readonly TextureConversionService _textureConverter = new();
    private readonly ObjPreparationService _objPreparer = new();
    private readonly PreparedAssetPackageBuilder _packageBuilder = new();
    private CompatibilityReport? _report;
    private CancellationTokenSource? _packageManifestCancellation;

    public Xbox360CompatibilityEngineWindow(ScanReport scan)
    {
        InitializeComponent();

        _scan = scan ?? throw new ArgumentNullException(nameof(scan));

        ProjectPathText.Text = scan.RootPath;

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
                $"\nAlternative compressed mip-chain planning totals — BC1: {FormatBytes(_report.EstimatedTextureBc1MipChainBytes)} | BC2/DXT3: {FormatBytes(_report.EstimatedTextureBc2MipChainBytes)} | BC3: {FormatBytes(_report.EstimatedTextureBc3MipChainBytes)} | BC4: {FormatBytes(_report.EstimatedTextureBc4MipChainBytes)} | BC5: {FormatBytes(_report.EstimatedTextureBc5MipChainBytes)} (logical estimates only; not Xenos layouts)" +
                $"\nMTL libraries: {_report.MaterialLibraryCount:N0} | missing libraries: {_report.MissingMaterialLibraries:N0} | missing definitions: {_report.MissingMaterialDefinitions:N0} | missing textures: {_report.MissingMaterialTextures:N0}" +
                $"\nGeometry buffer planning: {BuildGeometryBufferSummary(_report)}";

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

    private static string BuildGeometryBufferSummary(CompatibilityReport report)
    {
        var meshAssets = report.Assets
            .Where(asset => asset.VertexCount.HasValue && asset.TriangleCount.HasValue)
            .ToList();
        long vertices = meshAssets.Sum(asset => (long)asset.VertexCount!.Value);
        long triangles = meshAssets.Sum(asset => (long)asset.TriangleCount!.Value);
        long indices = checked(triangles * 3);

        long geometryBytes = 0;
        string geometrySummary;

        if (vertices == 0)
        {
            geometrySummary = "no mesh geometry was available";
        }
        else if (vertices > 20_000_000 || indices < 1 || indices > 120_000_000)
        {
            geometrySummary = "not estimated (aggregate exceeds planner limits)";
        }
        else
        {
            int indexBits = Xbox360ResourcePlanner.RecommendIndexElementBits((int)vertices, (int)vertices - 1);
            Xbox360ResourcePlanner.GeometryBufferEstimate estimate =
                Xbox360ResourcePlanner.EstimateGeometryBuffers(
                    (int)vertices, vertexStrideBytes: 32, indexCount: (int)indices,
                    indexElementBits: indexBits);
            geometryBytes = estimate.AlignedAllocationBytes;
            geometrySummary =
                $"{vertices:N0} vertices / {indices:N0} indices at an assumed 32-byte vertex stride, {indexBits}-bit indices: {FormatBytes(geometryBytes)} aligned logical buffer allocation";
        }

        // DDS assets carry format-aware BC1/BC2/BC3/BC4/BC5 alternatives from
        // structural inspection. Keep each as a separate scenario instead of adding
        // compressed estimates to RGBA (which would double-count the same DDS assets).
        long ddsRgbaMipBytes = report.Assets
            .Where(asset => asset.AssetType.Equals(
                "DDS block-compressed texture", StringComparison.OrdinalIgnoreCase))
            .Sum(asset => asset.EstimatedMipChainBytes ?? 0);
        long ddsBc1MipBytes = report.Assets
            .Where(asset => asset.AssetType.Equals(
                "DDS block-compressed texture", StringComparison.OrdinalIgnoreCase))
            .Sum(asset => asset.EstimatedBc1MipChainBytes ?? 0);
        long ddsBc2MipBytes = report.Assets
            .Where(asset => asset.AssetType.Equals(
                "DDS block-compressed texture", StringComparison.OrdinalIgnoreCase))
            .Sum(asset => asset.EstimatedBc2MipChainBytes ?? 0);
        long ddsBc3MipBytes = report.Assets
            .Where(asset => asset.AssetType.Equals(
                "DDS block-compressed texture", StringComparison.OrdinalIgnoreCase))
            .Sum(asset => asset.EstimatedBc3MipChainBytes ?? 0);
        long ddsBc4MipBytes = report.Assets
            .Where(asset => asset.AssetType.Equals(
                "DDS block-compressed texture", StringComparison.OrdinalIgnoreCase))
            .Sum(asset => asset.EstimatedBc4MipChainBytes ?? 0);
        long ddsBc5MipBytes = report.Assets
            .Where(asset => asset.AssetType.Equals(
                "DDS block-compressed texture", StringComparison.OrdinalIgnoreCase))
            .Sum(asset => asset.EstimatedBc5MipChainBytes ?? 0);
        long nonDdsTextureMipBytes = Math.Max(
            0, report.EstimatedTextureMipChainBytes - ddsRgbaMipBytes);

        Xbox360ResourcePlanner.UnifiedMemoryEstimate combined =
            Xbox360ResourcePlanner.EstimateUnifiedMemory(
                report.EstimatedTextureMipChainBytes, geometryBytes);
        Xbox360ResourcePlanner.UnifiedMemoryEstimate bc1Scenario =
            Xbox360ResourcePlanner.EstimateUnifiedMemory(
                checked(nonDdsTextureMipBytes + ddsBc1MipBytes), geometryBytes);
        Xbox360ResourcePlanner.UnifiedMemoryEstimate bc2Scenario =
            Xbox360ResourcePlanner.EstimateUnifiedMemory(
                checked(nonDdsTextureMipBytes + ddsBc2MipBytes), geometryBytes);
        Xbox360ResourcePlanner.UnifiedMemoryEstimate bc3Scenario =
            Xbox360ResourcePlanner.EstimateUnifiedMemory(
                checked(nonDdsTextureMipBytes + ddsBc3MipBytes), geometryBytes);
        Xbox360ResourcePlanner.UnifiedMemoryEstimate bc4Scenario =
            Xbox360ResourcePlanner.EstimateUnifiedMemory(
                checked(nonDdsTextureMipBytes + ddsBc4MipBytes), geometryBytes);
        Xbox360ResourcePlanner.UnifiedMemoryEstimate bc5Scenario =
            Xbox360ResourcePlanner.EstimateUnifiedMemory(
                checked(nonDdsTextureMipBytes + ddsBc5MipBytes), geometryBytes);

        return $"{geometrySummary}. Combined RGBA texture mip payload + geometry allocation: {FormatBytes(combined.TotalPlannedBytes)} / {FormatBytes(combined.BudgetBytes)} nominal planning budget ({combined.BudgetUtilizationPercent:0.##}%). " +
            (combined.ExceedsBudget ? "The RGBA estimate exceeds the nominal budget. " : "") +
            $"DDS-only alternative scenarios (not combined with the RGBA DDS payload): BC1 {FormatBytes(bc1Scenario.TotalPlannedBytes)} ({bc1Scenario.BudgetUtilizationPercent:0.##}%), BC2/DXT3 {FormatBytes(bc2Scenario.TotalPlannedBytes)} ({bc2Scenario.BudgetUtilizationPercent:0.##}%), BC3 {FormatBytes(bc3Scenario.TotalPlannedBytes)} ({bc3Scenario.BudgetUtilizationPercent:0.##}%), BC4 {FormatBytes(bc4Scenario.TotalPlannedBytes)} ({bc4Scenario.BudgetUtilizationPercent:0.##}%), BC5 {FormatBytes(bc5Scenario.TotalPlannedBytes)} ({bc5Scenario.BudgetUtilizationPercent:0.##}%). " +
            "Planning only: compressed DDS figures are logical block-payload alternatives, vertex stride is assumed, and code/audio/animation/render-target/runtime reservations are not inferred. Not a Xenos layout, untile result or residency measurement.";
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

    private async void CreatePackageManifest_Click(object sender, RoutedEventArgs e)
    {
        string? folder = ChooseOutputFolder("Select the prepared asset package folder");
        if (folder == null) return;
        if (ProfileCombo.SelectedItem is not CompatibilityProfile profile) return;

        var cancellation = new CancellationTokenSource();
        _packageManifestCancellation = cancellation;
        SetBusy(true, "Creating and verifying the prepared-package manifest...");
        try
        {
            string manifestPath = Path.Combine(folder, "portingstudio-package-manifest.json");
            if (File.Exists(manifestPath) || Directory.Exists(manifestPath))
                throw new IOException("The package manifest already exists. Existing package files will not be overwritten.");
            var result = await Task.Run(() =>
            {
                PreparedPackageSemanticValidationResult semantic =
                    new PreparedPackageSemanticValidator().Validate(folder, cancellation.Token);
                string semanticReportPath =
                    new PreparedPackageSemanticValidationReportExporter().Write(
                        folder, semantic, cancellation.Token);
                var manifestService = new PreparedPackageManifestService();
                PreparedPackageManifest manifest = manifestService.Create(
                    folder, manifestPath, _scan.RootPath, profile.Name, cancellation.Token);
                PreparedPackageVerificationResult verification =
                    manifestService.Verify(folder, manifestPath, cancellation.Token);
                return (Manifest: manifest, Verification: verification, Semantic: semantic,
                    SemanticReportPath: semanticReportPath);
            }, cancellation.Token);

            PreparedPackageManifest manifest = result.Manifest;
            PreparedPackageVerificationResult verification = result.Verification;
            PreparedPackageSemanticValidationResult semantic = result.Semantic;
            OperationStatusText.Text =
                $"Prepared package manifest created: {manifest.FileCount} files, {FormatBytes(manifest.TotalBytes)}. Integrity verification: {(verification.IsValid ? "PASS" : "FAIL")} ({verification.VerifiedFiles} verified, {verification.Issues.Count} issue(s)). Semantic dependency validation: {(semantic.IsValid ? "PASS" : "REVIEW")} ({semantic.ObjFilesChecked} OBJ, {semantic.MaterialLibrariesChecked} MTL, {semantic.ReferencesChecked} references, {semantic.Issues.Count} issue(s)). Machine-readable validation report: {Path.GetFileName(result.SemanticReportPath)}. This is an inventory/checksum manifest, not an Xbox 360 executable." +
                (verification.Issues.Count > 0
                    ? Environment.NewLine + string.Join(Environment.NewLine, verification.Issues)
                    : string.Empty) +
                (semantic.Issues.Count > 0
                    ? Environment.NewLine + string.Join(Environment.NewLine, semantic.Issues)
                    : string.Empty);
            MessageBox.Show(this, OperationStatusText.Text + Environment.NewLine + manifestPath,
                "Package manifest created", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            OperationStatusText.Text = "Prepared-package manifest creation/verification was cancelled. Existing package files were not modified.";
        }
        catch (Exception ex)
        {
            ShowError("Package manifest creation failed", ex);
        }
        finally
        {
            _packageManifestCancellation = null;
            cancellation.Dispose();
            SetBusy(false);
        }
    }

    private void CancelPackageManifest_Click(object sender, RoutedEventArgs e)
    {
        _packageManifestCancellation?.Cancel();
        OperationStatusText.Text = "Cancelling the active package build or manifest operation...";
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

        string? output = ChooseOutputFolder("Choose a new or empty folder for the prepared asset package");
        if (output == null) return;

        var cancellation = new CancellationTokenSource();
        _packageManifestCancellation = cancellation;
        SetBusy(true, $"Preparing {selectedModels.Count} selected model(s) and resolving all referenced dependencies...");
        bool packagePrepared = false;
        try
        {
            string[] sources = selectedModels
                .Select(model => Path.GetFullPath(Path.Combine(_scan.RootPath, model.RelativePath)))
                .ToArray();
            PreparedAssetPackageResult result = await _packageBuilder.BuildAsync(
                sources, _scan.RootPath, output, cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            string manifestPath = Path.Combine(output, "portingstudio-package-manifest.json");
            var manifestService = new PreparedPackageManifestService();
            PreparedPackageSemanticValidationResult semantic = await Task.Run(
                () => new PreparedPackageSemanticValidator().Validate(output, cancellation.Token),
                cancellation.Token);
            string semanticReportPath =
                new PreparedPackageSemanticValidationReportExporter().Write(
                    output, semantic, cancellation.Token);
            PreparedPackageManifest manifest = manifestService.Create(
                output, manifestPath, _scan.RootPath, profile.Name, cancellation.Token);
            PreparedPackageVerificationResult verification = manifestService.Verify(
                output, manifestPath, cancellation.Token);

            string summary =
                $"Prepared package created. Models: {result.ModelsPrepared}; files: {result.FilesWritten}; shared dependencies deduplicated: {result.SharedDependenciesDeduplicated}; triangles: {result.TrianglesWritten}; invalid faces: {result.InvalidFaces}; manifest inventory: {manifest.FileCount} files; integrity verification: {(verification.IsValid ? "PASS" : "FAIL")} ({verification.VerifiedFiles} verified, {verification.Issues.Count} issue(s)); semantic dependency validation: {(semantic.IsValid ? "PASS" : "REVIEW")} ({semantic.ObjFilesChecked} OBJ, {semantic.MaterialLibrariesChecked} MTL, {semantic.ReferencesChecked} references, {semantic.Issues.Count} issue(s)); saved report: {Path.GetFileName(semanticReportPath)}." +
                (verification.Issues.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, verification.Issues) : string.Empty) +
                (semantic.Issues.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, semantic.Issues) : string.Empty) +
                (result.Warnings.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, result.Warnings) : string.Empty) +
                Environment.NewLine + "This is a dependency-prepared asset folder, not an Xbox 360 executable or certified console package.";
            OperationStatusText.Text = summary + Environment.NewLine + "Output: " + output;
            packagePrepared = true;
            await RevalidateOutputFolderAsync(
                output, "Prepared asset package", summary, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            OperationStatusText.Text = packagePrepared
                ? "Prepared package and manifest were created, but final output revalidation was cancelled. The prepared folder remains available; its structural revalidation is incomplete."
                : "Prepared-package build was cancelled. Any files committed by an interrupted package-copy phase were rolled back; if preparation had already completed, the prepared folder may remain without its manifest.";
        }
        catch (Exception ex)
        {
            ShowError("Prepared package creation failed", ex);
        }
        finally
        {
            _packageManifestCancellation = null;
            cancellation.Dispose();
            SetBusy(false);
        }
    }

    private async Task RevalidateOutputFolderAsync(
        string outputFolder,
        string operationName,
        string? operationDetails = null,
        CancellationToken cancellationToken = default)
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
            cancellationToken.ThrowIfCancellationRequested();
            ScanReport outputScan =
                await new DirectoryAnalyzer().AnalyzeAsync(outputFolder, cancellationToken);

            CompatibilityReport outputReport = await Task.Run(
                () => _analyzer.Analyze(outputScan, profile, cancellationToken),
                cancellationToken);

            string summary =
                $"{operationName} revalidation complete." +
                (string.IsNullOrWhiteSpace(operationDetails)
                    ? string.Empty
                    : $"\n\n{operationDetails}") +
                $"\nFiles scanned: {outputReport.Assets.Count:N0}" +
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
        catch (OperationCanceledException)
        {
            throw;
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
        CreateManifestButton.IsEnabled = !busy;
        CancelManifestButton.IsEnabled = busy && _packageManifestCancellation != null;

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