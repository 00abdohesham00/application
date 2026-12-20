
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Microsoft.Win32;
using PortingStudio.Models;
using PortingStudio.Services;

namespace PortingStudio;

public partial class MainWindow : Window
{
    private readonly DirectoryAnalyzer _analyzer = new();
    private readonly ObjModelInspector _objInspector = new();
    private readonly ObjMeshLoader _objMeshLoader = new();
    private readonly PpmTextureInspector _ppmInspector = new();

    private string? _selectedPath;
    private ScanReport? _lastReport;
    private TtGamesGameAnalysisReport? _lastTtGamesReport;
    private ICollectionView? _filesView;
    private ObjMeshData? _currentObjMesh;
    private CancellationTokenSource? _preparedPackageCancellation;
    private CancellationTokenSource? _pkgMetadataExtractionCancellation;
    private CancellationTokenSource? _pkgFingerprintCancellation;
    private CancellationTokenSource? _pkgFingerprintComparisonCancellation;
    private CancellationTokenSource? _analysisCancellation;
    private CancellationTokenSource? _cc4OpaqueExtractionCancellation;

    private readonly List<GeometryModel3D> _currentGeometryModels = new();
    private readonly Dictionary<GeometryModel3D, Material> _originalMaterials = new();

    private Point _lastMousePosition;
    private bool _isRotatingModel;
    private bool _isPanningModel;
    private bool _panMode;

    private double _cameraYaw = 35.0;
    private double _cameraPitch = 25.0;
    private double _cameraDistance = 5.0;

    private Point3D _modelCenter = new(0.0, 0.0, 0.0);
    private Point3D _initialModelCenter = new(0.0, 0.0, 0.0);
    private double _modelRadius = 1.0;
    private double _initialCameraDistance = 5.0;

    private Model3DGroup? _currentSceneGroup;
    private ModelVisual3D? _wireframeVisual;
    private bool _wireframeVisible;
    private bool _wireframeCreated;

    private AmbientLight? _ambientLight;
    private DirectionalLight? _keyLight;
    private DirectionalLight? _fillLight;

    private Button? _meshStatisticsButton;

    private const int MaximumWireframeEdges = 20000;
    private const int WireframeSegments = 6;

    public MainWindow()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            ApplyAssetFilters();
            InitializeMeshStatisticsFeature();
            InitializeMeshDiagnosticsFeature();
            InitializeMeshPartsFeature();
            InitializeMeshTopologyFeature();
            InitializeSkeletalInterchangeFeature();
        };
    }

    // ============================================================
    // PROJECT FOLDER
    // ============================================================

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog openFolderDialog = new()
        {
            Title = "Select an unpacked, legally accessible game project",
            Multiselect = false
        };

        if (openFolderDialog.ShowDialog() == true)
        {
            _selectedPath = openFolderDialog.FolderName;
            _lastReport = null;
            _filesView = null;
            _currentObjMesh = null;

            _currentGeometryModels.Clear();
            _originalMaterials.Clear();
            _currentSceneGroup = null;
            _wireframeVisual = null;
            _wireframeCreated = false;
            _wireframeVisible = false;
            RemoveMeshDefectOverlay();

            _isRotatingModel = false;
            _isPanningModel = false;
            _panMode = false;

            FilesGrid.ItemsSource = null;
            SelectedPathText.Text = _selectedPath;

            AssetSearchBox.Clear();
            CategoryFilterComboBox.SelectedIndex = 0;

            FileCountText.Text = "â€”";
            TotalSizeText.Text = "â€”";
            DirectoryCountText.Text = "â€”";
            WarningCountText.Text = "â€”";

            MaterialListBox.ItemsSource = null;
            MaterialTexturePreviewImage.Source = null;
            TexturePreviewImage.Source = null;

            MaterialNameText.Text = "Select a material";
            MaterialColorText.Text = "Diffuse colour: â€”";
            MaterialDetailsText.Text = "Load an OBJ model to inspect its materials.";
            MaterialTextureStatusText.Text = "No material selected.";
            MaterialCompatibilityText.Text = "Material compatibility findings will appear here.";

            TextureDetailsText.Text = "Select a .ppm file and click Inspect Selected PPM.";
            ModelDetailsText.Text = "Select an OBJ file and click Inspect Selected OBJ.";

            TexturePreviewPanel.Visibility = Visibility.Visible;
            ModelPreviewPanel.Visibility = Visibility.Collapsed;
            MaterialInspectorPanel.Visibility = Visibility.Collapsed;

            PanModeButton.Content = "Pan: Off";
            WireframeButton.Content = "Wireframe: Off";

            AssetFilterSummaryText.Text = "Ready to scan";
            StatusText.Text = "Folder selected - ready to analyze";
            InspectionText.Text = "Click Analyze Files to build the asset inventory.";

            FooterText.Text =
                "The selected project will be inspected without modifying its source files.";
        }
    }

    // ============================================================
    // ASSET SEARCH AND FILTERING
    // ============================================================

    private void AssetSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        ApplyAssetFilters();
    }

    private void AssetCategory_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        ApplyAssetFilters();
    }

    private void ApplyAssetFilters()
    {
        if (!IsLoaded ||
            AssetFilterSummaryText == null ||
            CategoryFilterComboBox == null ||
            AssetSearchBox == null)
        {
            return;
        }

        if (_filesView == null)
        {
            int total = _lastReport?.Files.Count ?? 0;
            AssetFilterSummaryText.Text = $"Showing 0 of {total:N0} assets";
            return;
        }

        _filesView.Refresh();

        int shown = ((IEnumerable)_filesView).Cast<FileRecord>().Count();
        int totalFiles = _lastReport?.Files.Count ?? 0;

        AssetFilterSummaryText.Text =
            $"Showing {shown:N0} of {totalFiles:N0} assets";
    }

    private bool IsAssetVisible(object item)
    {
        if (item is not FileRecord fileRecord)
            return false;

        string category =
            CategoryFilterComboBox.SelectedValue?.ToString() ?? "All categories";

        if (!string.Equals(
                category,
                "All categories",
                StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(
                fileRecord.Category,
                category,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string search = AssetSearchBox.Text.Trim();

        if (search.Length == 0)
            return true;

        return fileRecord.RelativePath.Contains(
                   search,
                   StringComparison.OrdinalIgnoreCase) ||
               fileRecord.Extension.Contains(
                   search,
                   StringComparison.OrdinalIgnoreCase) ||
               fileRecord.Category.Contains(
                   search,
                   StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================
    // ASSET ANALYSIS
    // ============================================================

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show(
                "Choose a game folder first.",
                "No project selected",
                MessageBoxButton.OK,
                MessageBoxImage.Asterisk);
            return;
        }

        string analysisRoot = _selectedPath;

        if (_analysisCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = cancellation.Token;
        _analysisCancellation = cancellation;
        CancelAnalysisButton.IsEnabled = true;
        System.Windows.Controls.Button? analyzeButton = sender as System.Windows.Controls.Button;
        if (analyzeButton is not null)
            analyzeButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Analyzing assets...";
            FooterText.Text =
                "Scanning directory tree and classifying assets. Use Cancel Analysis to stop safely.";

            ScanReport report = _lastReport =
                await _analyzer.AnalyzeAsync(analysisRoot, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            TtGamesGameAnalysisReport ttGamesReport = _lastTtGamesReport =
                await new TtGamesGameAnalyzer().AnalyzeAsync(analysisRoot, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            _filesView = CollectionViewSource.GetDefaultView(report.Files);
            _filesView.Filter = IsAssetVisible;

            FilesGrid.ItemsSource = (IEnumerable)_filesView;

            FileCountText.Text = report.FileCount.ToString("N0");
            TotalSizeText.Text = FormatBytes(report.TotalBytes);
            DirectoryCountText.Text = report.DirectoryCount.ToString("N0");
            WarningCountText.Text = report.Warnings.Count.ToString("N0");

            ApplyAssetFilters();

            StatusText.Text = "Asset analysis complete";

            FooterText.Text = report.Warnings.Count == 0
                ? "Analysis completed without access warnings. Source files were not modified."
                : $"Analysis completed with {report.Warnings.Count} access warning(s). See the exported inventory and TT Games JSON reports.";

            InspectionText.Text =
                BuildAssetInventorySummary(report) +
                Environment.NewLine + Environment.NewLine +
                TtGamesGameAnalyzer.BuildSummary(ttGamesReport);

            ExportReport(report);
            ExportTtGamesReport(ttGamesReport);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Asset analysis cancelled";
            FooterText.Text = "Directory scanning and metadata inspection were cancelled. Source files were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Analysis failed";

            MessageBox.Show(
                ex.Message,
                "Analysis error",
                MessageBoxButton.OK,
                MessageBoxImage.Hand);
        }
        finally
        {
            _analysisCancellation = null;
            CancelAnalysisButton.IsEnabled = false;
            if (analyzeButton is not null)
                analyzeButton.IsEnabled = true;
        }
    }

    private void CancelAnalysis_Click(object sender, RoutedEventArgs e)
    {
        _analysisCancellation?.Cancel();
        StatusText.Text = "Analysis cancellation requested...";
        FooterText.Text = "Finishing the current safe inspection step. No source files will be changed.";
    }

    private async void VerifyCc4OpaqueExtraction_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog folderDialog = new()
        {
            Title = "Select an opaque CC4 extraction folder containing manifest.json",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true)
            return;

        System.Windows.Controls.Button? verifyButton = sender as System.Windows.Controls.Button;
        if (verifyButton is not null)
            verifyButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Verifying opaque CC4 extraction...";
            FooterText.Text = "Checking manifest paths, record file sizes, and SHA-256 hashes. No record contents are decoded.";
            TtGamesDatOpaqueVerificationReport report = await Task.Run(
                () => new TtGamesDatOpaqueExtractionVerifier().Verify(folderDialog.FolderName));

            if (report.IsValid)
            {
                StatusText.Text = $"CC4 extraction verified: {report.RecordsVerified:N0} record(s)";
                FooterText.Text = $"Verified {report.BytesVerified:N0} bytes against manifest SHA-256 hashes.";
                MessageBox.Show(this,
                    $"INTEGRITY VERIFICATION PASSED\n\n" +
                    $"Records verified: {report.RecordsVerified:N0}\n" +
                    $"Bytes verified: {report.BytesVerified:N0}\n" +
                    $"Folder: {report.OutputDirectory}\n\n" +
                    "Every listed record exists, has the expected stored size, and matches its SHA-256 hash. " +
                    "This verifies file integrity only; it does not decode or identify game assets.",
                    "CC4 extraction integrity verified",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                StatusText.Text = $"CC4 extraction verification found {report.Issues.Count:N0} issue(s)";
                FooterText.Text = $"Verified {report.RecordsVerified:N0} of {report.RecordsDeclared:N0} records; inspect the report for missing or changed files.";
                string details = string.Join("\n", report.Issues.Take(12).Select(issue => "• " + issue.Message));
                if (report.Issues.Count > 12)
                    details += $"\n...and {report.Issues.Count - 12:N0} more issue(s).";
                MessageBox.Show(this,
                    $"INTEGRITY VERIFICATION FAILED\n\n" +
                    $"Records declared: {report.RecordsDeclared:N0}\n" +
                    $"Records verified: {report.RecordsVerified:N0}\n" +
                    $"Issues: {report.Issues.Count:N0}\n\n{details}",
                    "CC4 extraction integrity issues",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "CC4 extraction verification failed";
            MessageBox.Show(this, ex.Message, "CC4 verification error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (verifyButton is not null)
                verifyButton.IsEnabled = true;
        }
    }

    private async void ExtractCc4OpaqueRecords_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog datDialog = new()
        {
            Title = "Select an authorized TT Games DAT file",
            Filter = "DAT archives (*.dat)|*.dat|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (datDialog.ShowDialog(this) != true)
            return;

        OpenFolderDialog parentDialog = new()
        {
            Title = "Choose the parent folder for a new opaque-record output directory",
            FolderName = Path.GetDirectoryName(datDialog.FileName) ?? string.Empty,
            Multiselect = false
        };
        if (parentDialog.ShowDialog(this) != true)
            return;

        if (_cc4OpaqueExtractionCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _cc4OpaqueExtractionCancellation = cancellation;
        CancelCc4OpaqueExtractionButton.IsEnabled = true;
        System.Windows.Controls.Button? extractionButton = sender as System.Windows.Controls.Button;
        if (extractionButton is not null)
            extractionButton.IsEnabled = false;

        try
        {
            StatusText.Text = "Inspecting CC4 physical record table...";
            FooterText.Text = "Only bounded metadata is read before extraction. Stored record bytes remain opaque.";
            TtGamesDatHeaderReport metadata = await Task.Run(
                () => new TtGamesDatHeaderInspector().Inspect(datDialog.FileName, cancellationToken: token),
                token);
            token.ThrowIfCancellationRequested();

            TtGamesDatPhysicalRecord[] records = metadata.PhysicalRecords?.ToArray() ?? Array.Empty<TtGamesDatPhysicalRecord>();
            if (metadata.Format != "CC4/0TAD" || records.Length == 0)
            {
                MessageBox.Show(this,
                    "No supported CC4 physical record inventory was available for this DAT/HDR pair. No output was created.\n\n" +
                    metadata.Assessment,
                    "CC4 record extraction unavailable",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string omissionNote = metadata.PhysicalRecordsOmitted == 0
                ? string.Empty
                : $"\n\nThe inspector retained the first {records.Length:N0} records and omitted {metadata.PhysicalRecordsOmitted:N0} additional records due to its reporting cap.";
            MessageBoxResult approval = MessageBox.Show(this,
                $"The metadata inspector found {records.Length:N0} physical record candidate(s).\n" +
                $"If any selected record is outside DAT bounds, extraction stops and staged output is discarded.\n\n" +
                "This operation copies stored byte ranges only. It does not decompress, decrypt, recover filenames, or identify game assets." +
                omissionNote + "\n\nContinue?",
                "Confirm opaque CC4 record copy",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (approval != MessageBoxResult.Yes)
                return;

            string baseName = Path.GetFileNameWithoutExtension(datDialog.FileName);
            if (string.IsNullOrWhiteSpace(baseName))
                baseName = "DAT";
            string outputDirectory = Path.Combine(
                parentDialog.FolderName, baseName + ".cc4-opaque-records");

            StatusText.Text = "Copying opaque CC4 record bytes...";
            FooterText.Text = "Revalidating DAT bounds, enforcing extraction limits, and calculating per-record SHA-256 hashes.";
            TtGamesDatOpaqueExtractionReport result = await Task.Run(
                () => new TtGamesDatOpaqueRecordExtractor().Extract(
                    datDialog.FileName, records, outputDirectory, token),
                token);

            StatusText.Text = $"Opaque CC4 extraction complete: {result.RecordsWritten:N0} record(s)";
            FooterText.Text = $"Copied {result.BytesWritten:N0} stored bytes. No decompression or asset identification was performed.";
            MessageBox.Show(this,
                $"OPAQUE CC4 RECORD COPY COMPLETE\n\n" +
                $"Records copied: {result.RecordsWritten:N0}\n" +
                $"Stored bytes copied: {result.BytesWritten:N0}\n" +
                $"Output: {result.OutputDirectory}\n\n" +
                "A manifest.json file contains record offsets, stored/unpacked size metadata, compression indicators, and SHA-256 hashes. " +
                "The .bin files are raw stored bytes, not confirmed decoded game assets.",
                "CC4 record copy complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "CC4 opaque extraction cancelled";
            FooterText.Text = "The staged output was discarded. The source DAT/HDR files were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "CC4 opaque extraction failed";
            MessageBox.Show(this, ex.Message, "CC4 extraction error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cc4OpaqueExtractionCancellation = null;
            CancelCc4OpaqueExtractionButton.IsEnabled = false;
            if (extractionButton is not null)
                extractionButton.IsEnabled = true;
        }
    }

    private void CancelCc4OpaqueExtraction_Click(object sender, RoutedEventArgs e)
    {
        _cc4OpaqueExtractionCancellation?.Cancel();
        StatusText.Text = "CC4 extraction cancellation requested...";
        FooterText.Text = "The current copy step will stop and staged output will be discarded.";
    }

    private async void CompareSfoMetadataReports_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog beforeDialog = new()
        {
            Title = "Select the earlier PARAM.SFO metadata report",
            Filter = "SFO metadata reports (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (beforeDialog.ShowDialog(this) != true)
            return;

        OpenFileDialog afterDialog = new()
        {
            Title = "Select the later PARAM.SFO metadata report",
            Filter = "SFO metadata reports (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (afterDialog.ShowDialog(this) != true)
            return;

        System.Windows.Controls.Button? compareButton = sender as System.Windows.Controls.Button;
        if (compareButton is not null)
            compareButton.IsEnabled = false;
        StatusText.Text = "Comparing saved PARAM.SFO metadata reports...";
        FooterText.Text = "Comparing interpreted fields and raw entry values. Source verification is a separate action.";

        try
        {
            Ps4SfoMetadataComparisonReport comparison = await Task.Run(() =>
                new Ps4SfoMetadataComparisonService().CompareSavedReports(
                    beforeDialog.FileName, afterDialog.FileName));

            SaveFileDialog exportDialog = new()
            {
                Title = "Save PARAM.SFO comparison report (optional)",
                Filter = "JSON comparison report (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = "param-sfo-comparison.json",
                OverwritePrompt = true
            };
            if (exportDialog.ShowDialog(this) == true)
            {
                await Task.Run(() => new Ps4SfoMetadataComparisonReportFileService().Write(
                    exportDialog.FileName, comparison, overwriteExisting: true));
                FooterText.Text = $"Comparison report saved: {exportDialog.FileName}";
            }

            string fields = comparison.FieldChanges.Count == 0
                ? "No interpreted metadata fields changed."
                : string.Join(Environment.NewLine, comparison.FieldChanges.Take(15).Select(change =>
                    $"{change.Field}: {change.Before} → {change.After}")) +
                  (comparison.FieldChanges.Count > 15
                    ? Environment.NewLine + $"Additional field changes omitted: {comparison.FieldChanges.Count - 15:N0}."
                    : string.Empty);
            string entrySummary =
                $"Unchanged: {comparison.EntriesUnchanged:N0} | Changed: {comparison.EntriesChanged:N0} | " +
                $"Added: {comparison.EntriesAdded:N0} | Removed: {comparison.EntriesRemoved:N0} | " +
                $"Ambiguous duplicate keys: {comparison.EntriesAmbiguous:N0}";
            StatusText.Text = $"SFO comparison complete: {comparison.FieldChanges.Count:N0} field change(s)";
            FooterText.Text = entrySummary;
            MessageBox.Show(
                this,
                $"PARAM.SFO REPORT COMPARISON\n\n" +
                $"Earlier: {comparison.BeforeSourceFileName}\n" +
                $"Later: {comparison.AfterSourceFileName}\n\n" +
                $"METADATA CHANGES\n{fields}\n\n" +
                $"RAW ENTRY SUMMARY\n{entrySummary}\n\n" +
                "Duplicate keys are marked ambiguous rather than guessed. Compare saved reports only; use Verify SFO Report to validate each report against its original file.",
                "PARAM.SFO metadata comparison",
                MessageBoxButton.OK,
                comparison.EntriesAmbiguous == 0
                    ? MessageBoxImage.Information
                    : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            StatusText.Text = "PARAM.SFO comparison failed";
            MessageBox.Show(this, ex.Message, "PARAM.SFO comparison error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (compareButton is not null)
                compareButton.IsEnabled = true;
        }
    }

    private async void VerifySfoMetadataReport_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog reportDialog = new()
        {
            Title = "Select a saved PARAM.SFO metadata JSON report",
            Filter = "SFO metadata reports (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (reportDialog.ShowDialog(this) != true)
            return;

        OpenFileDialog sourceDialog = new()
        {
            Title = "Select the original PARAM.SFO file",
            Filter = "PARAM.SFO files (param.sfo;*.sfo)|param.sfo;*.sfo|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        System.Windows.Controls.Button? verifyButton = sender as System.Windows.Controls.Button;
        if (verifyButton is not null)
            verifyButton.IsEnabled = false;
        StatusText.Text = "Verifying PARAM.SFO report against its original source...";
        FooterText.Text = "Checking the source SHA-256, parsed entries and interpreted metadata.";

        try
        {
            Ps4SfoMetadataExportReport report = await Task.Run(() =>
                new Ps4SfoMetadataReportFileService().VerifyAgainstSource(
                    reportDialog.FileName, sourceDialog.FileName, CancellationToken.None));
            StatusText.Text = $"PARAM.SFO report verified: {report.EntryCount:N0} entries";
            FooterText.Text = $"Verified source SHA-256: {report.SourceSha256}";
            MessageBox.Show(
                this,
                $"PARAM.SFO REPORT VERIFIED\n\n" +
                $"Title: {report.Metadata.Title ?? "(not declared)"}\n" +
                $"Title ID: {report.Metadata.TitleId ?? "(not declared)"}\n" +
                $"Entries verified: {report.EntryCount:N0}\n" +
                $"Source SHA-256: {report.SourceSha256}\n\n" +
                "The saved report matches the selected PARAM.SFO source.",
                "PARAM.SFO report verification",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "PARAM.SFO report verification failed";
            MessageBox.Show(this, ex.Message, "PARAM.SFO report verification error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (verifyButton is not null)
                verifyButton.IsEnabled = true;
        }
    }

    private async void ExportSfoMetadataReport_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog sourceDialog = new()
        {
            Title = "Select a standalone PS4 PARAM.SFO file",
            Filter = "PARAM.SFO files (param.sfo;*.sfo)|param.sfo;*.sfo|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (sourceDialog.ShowDialog(this) != true)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Export interpreted PARAM.SFO metadata",
            Filter = "JSON report (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = Path.GetFileName(sourceDialog.FileName) + ".metadata.json",
            OverwritePrompt = true
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        if (string.Equals(
                Path.GetFullPath(sourceDialog.FileName),
                Path.GetFullPath(saveDialog.FileName),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            MessageBox.Show(this, "The JSON report must not overwrite the source PARAM.SFO file.",
                "Invalid SFO report path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        System.Windows.Controls.Button? exportButton = sender as System.Windows.Controls.Button;
        if (exportButton is not null)
            exportButton.IsEnabled = false;
        StatusText.Text = "Inspecting PARAM.SFO and exporting metadata report...";
        FooterText.Text = "The source is opened read-only. The report includes raw entries, interpreted fields and a SHA-256 source fingerprint.";

        try
        {
            Ps4SfoMetadataExportReport report = await Task.Run(() =>
                new Ps4SfoMetadataReportFileService().Export(
                    sourceDialog.FileName, saveDialog.FileName, CancellationToken.None));
            StatusText.Text = $"PARAM.SFO report exported: {report.EntryCount:N0} entries";
            FooterText.Text = $"Source SHA-256: {report.SourceSha256}";
            MessageBox.Show(
                this,
                $"PARAM.SFO METADATA REPORT EXPORTED\n\n" +
                $"Title: {report.Metadata.Title ?? "(not declared)"}\n" +
                $"Title ID: {report.Metadata.TitleId ?? "(not declared)"}\n" +
                $"Entries: {report.EntryCount:N0}\n" +
                $"Source SHA-256: {report.SourceSha256}\n\n" +
                $"Report: {saveDialog.FileName}\n\n" +
                "This is a read-only metadata report. It does not decrypt a PKG or extract game content.",
                "PARAM.SFO metadata export",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "PARAM.SFO report export failed";
            MessageBox.Show(this, ex.Message, "PARAM.SFO report error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (exportButton is not null)
                exportButton.IsEnabled = true;
        }
    }

    private async void ExtractPkgMetadata_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog pkgDialog = new()
        {
            Title = "Select an authorized PS4 PKG file",
            Filter = "PlayStation 4 packages (*.pkg)|*.pkg|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (pkgDialog.ShowDialog(this) != true)
            return;

        OpenFolderDialog outputDialog = new()
        {
            Title = "Choose a new or empty folder for plaintext PKG metadata",
            FolderName = Path.GetDirectoryName(pkgDialog.FileName) ?? string.Empty,
            Multiselect = false
        };
        if (outputDialog.ShowDialog(this) != true)
            return;

        if (_pkgMetadataExtractionCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _pkgMetadataExtractionCancellation = cancellation;
        CancelPkgMetadataButton.IsEnabled = true;
        System.Windows.Controls.Button? extractionButton = sender as System.Windows.Controls.Button;
        if (extractionButton is not null)
            extractionButton.IsEnabled = false;
        StatusText.Text = "Reading PKG entry table and extracting allowlisted plaintext metadata...";
        FooterText.Text = "Encrypted entries and the PFS image are skipped. No decryption is attempted.";

        try
        {
            Ps4PkgMetadataExtractionResult result = await Task.Run(() =>
                new Ps4PkgUnencryptedMetadataExtractor().Extract(
                    pkgDialog.FileName, outputDialog.FolderName, cancellation.Token),
                cancellation.Token);

            // Extraction has committed its output. Do not let the cancellation
            // button turn a later optional SFO read into a false "cancelled" result.
            CancelPkgMetadataButton.IsEnabled = false;

            string extractedSummary = result.Report.ExtractedEntries.Count == 0
                ? "No allowlisted plaintext entries were found."
                : string.Join(Environment.NewLine, result.Report.ExtractedEntries.Take(20).Select(entry =>
                    $"{entry.RelativePath} — {entry.SizeBytes:N0} bytes — SHA-256 {entry.Sha256}")) +
                  (result.Report.ExtractedEntries.Count > 20 ? Environment.NewLine + "Additional extracted entries omitted from this dialog." : string.Empty);
            string skippedSummary = result.Report.SkippedEntries.Count == 0
                ? "No entries were skipped."
                : string.Join(Environment.NewLine, result.Report.SkippedEntries.Take(20).Select(entry =>
                    $"{entry.EntryName}: {entry.Reason}")) +
                  (result.Report.SkippedEntries.Count > 20 ? Environment.NewLine + "Additional skipped entries omitted from this dialog." : string.Empty);

            string sfoSummary = "PARAM.SFO was not present in the extracted plaintext metadata.";
            string sfoPath = Path.Combine(result.OutputRoot, "param.sfo");
            if (File.Exists(sfoPath))
            {
                try
                {
                    Ps4SfoReport sfoReport = await Task.Run(
                        () => new Ps4SfoInspector().Inspect(sfoPath, CancellationToken.None));
                    Ps4TitleMetadata title = sfoReport.Metadata;
                    var sfoLines = new List<string>
                    {
                        $"SFO version: 0x{sfoReport.Version:X}",
                        $"SFO entries: {sfoReport.EntryCount:N0}",
                        $"Title: {title.Title ?? "(not declared)"}",
                        $"Title ID: {title.TitleId ?? "(not declared)"}",
                        $"SFO Content ID: {title.ContentId ?? "(not declared)"}",
                        $"Application version: {title.ApplicationVersion ?? "(not declared)"}",
                        $"Package version: {title.PackageVersion ?? "(not declared)"}",
                        $"Content version: {title.ContentVersion ?? "(not declared)"}",
                        $"Category: {title.Category ?? "(not declared)"}",
                        $"Required system version: {(title.SystemVersionDisplay is not null ? $"{title.SystemVersionDisplay} (raw 0x{title.SystemVersionRaw:X8})" : title.SystemVersion ?? "(not declared)")}",
                        $"Required root system version: {(title.SystemRootVersionDisplay is not null ? $"{title.SystemRootVersionDisplay} (raw 0x{title.SystemRootVersionRaw:X8})" : "(not declared)")}",
                        $"Application type code: {title.ApplicationType?.ToString(CultureInfo.InvariantCulture) ?? "(not declared or invalid)" }",
                        $"Application type: {title.ApplicationTypeName ?? "(unknown)"}"
                    };
                    foreach (KeyValuePair<string, string> localizedTitle in title.LocalizedTitles.Take(8))
                        sfoLines.Add($"{localizedTitle.Key}: {localizedTitle.Value}");
                    if (title.LocalizedTitles.Count > 8)
                        sfoLines.Add($"Additional localized titles omitted: {title.LocalizedTitles.Count - 8:N0}.");
                    if (title.ContentId is not null &&
                        !string.Equals(title.ContentId, result.Report.ContentId, StringComparison.Ordinal))
                        sfoLines.Add("WARNING: SFO CONTENT_ID differs from the PKG header content ID.");
                    foreach (string note in title.Notes.Take(8))
                        sfoLines.Add("Note: " + note);
                    foreach (string warning in sfoReport.Warnings.Take(8))
                        sfoLines.Add("SFO warning: " + warning);
                    sfoSummary = string.Join(Environment.NewLine, sfoLines);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    sfoSummary = "PARAM.SFO was extracted but could not be interpreted: " + ex.Message;
                }
            }

            StatusText.Text =
                $"PKG metadata extraction complete: {result.Report.ExtractedEntries.Count:N0} file(s)";
            FooterText.Text =
                $"Copied {result.Report.BytesWritten:N0} plaintext metadata bytes. PFS/game payload extraction was not performed.";

            MessageBox.Show(
                this,
                $"PLAINTEXT PKG METADATA EXTRACTION COMPLETE\n\n" +
                $"Content ID: {result.Report.ContentId}\n" +
                $"Entries examined: {result.Report.EntriesExamined:N0}\n" +
                $"Files copied: {result.Report.ExtractedEntries.Count:N0}\n" +
                $"Bytes copied: {result.Report.BytesWritten:N0}\n\n" +
                $"PARAM.SFO TITLE METADATA\n{sfoSummary}\n\n" +
                $"EXTRACTED FILES\n{extractedSummary}\n\n" +
                $"SKIPPED ENTRIES\n{skippedSummary}\n\n" +
                $"Report: {Path.GetRelativePath(outputDialog.FolderName, result.ReportPath)}\n\n" +
                "Encrypted entries and the signed/encrypted PFS image were not opened. This is metadata extraction, not game-content extraction.",
                "PS4 PKG metadata extraction",
                MessageBoxButton.OK,
                result.Report.SkippedEntries.Count == 0
                    ? MessageBoxImage.Information
                    : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "PKG metadata extraction cancelled";
            FooterText.Text = "Extraction cancelled and staged output was cleaned. No partial metadata package was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "PKG metadata extraction failed";
            MessageBox.Show(
                this,
                "No encrypted content was decrypted. The metadata extraction could not complete:\n\n" + ex.Message,
                "PKG metadata extraction error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _pkgMetadataExtractionCancellation = null;
            CancelPkgMetadataButton.IsEnabled = false;
            if (extractionButton is not null)
                extractionButton.IsEnabled = true;
        }
    }

    private async void VerifyPkgMetadataExtraction_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog outputDialog = new()
        {
            Title = "Select the folder containing the extracted PKG metadata and JSON report",
            Multiselect = false
        };
        if (outputDialog.ShowDialog(this) != true)
            return;

        OpenFileDialog pkgDialog = new()
        {
            Title = "Select the original PS4 PKG used for this extraction",
            Filter = "PlayStation 4 packages (*.pkg)|*.pkg|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (pkgDialog.ShowDialog(this) != true)
            return;

        if (_pkgMetadataExtractionCancellation is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        _pkgMetadataExtractionCancellation = cancellation;
        CancelPkgMetadataButton.IsEnabled = true;
        System.Windows.Controls.Button? actionButton = sender as System.Windows.Controls.Button;
        if (actionButton is not null)
            actionButton.IsEnabled = false;
        StatusText.Text = "Verifying PKG extraction against original source payloads...";
        FooterText.Text = "The output manifest and files are checked, then every extracted plaintext entry is re-hashed from the selected original PKG.";

        try
        {
            Ps4PkgMetadataSourceVerificationReport result = await Task.Run(() =>
                new Ps4PkgMetadataExtractionVerifier().VerifyAgainstPackage(
                    outputDialog.FolderName, pkgDialog.FileName, cancellation.Token),
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            StatusText.Text = result.IsValid
                ? "PKG extraction and source provenance verified"
                : "PKG extraction source verification found mismatches";
            FooterText.Text =
                $"Matched {result.SourceEntriesMatched:N0} source records; re-hashed {result.SourceBytesHashed:N0} plaintext bytes; output files verified {result.OutputVerification.EntriesVerified:N0}/{result.OutputVerification.EntriesDeclared:N0}.";
            string details = result.Issues.Count == 0
                ? "All extracted files match their report, every report entry maps to the selected source PKG, and all extracted plaintext payload hashes match the original package."
                : string.Join(Environment.NewLine, result.Issues.Take(20));
            MessageBox.Show(
                this,
                $"PS4 PKG EXTRACTION SOURCE VERIFICATION\n\n" +
                $"Result: {(result.IsValid ? "PASS" : "MISMATCHES FOUND")}\n" +
                $"Source records matched: {result.SourceEntriesMatched:N0}\n" +
                $"Source bytes re-hashed: {result.SourceBytesHashed:N0}\n" +
                $"Output files verified: {result.OutputVerification.EntriesVerified:N0}/{result.OutputVerification.EntriesDeclared:N0}\n\n" +
                details + "\n\nNo decryption or PFS extraction was performed.",
                "PS4 PKG extraction verification",
                MessageBoxButton.OK,
                result.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "PKG extraction source verification cancelled";
            FooterText.Text = "Verification stopped. Neither the source PKG nor extracted output was modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "PKG extraction source verification failed";
            MessageBox.Show(this, ex.Message, "PKG extraction verification error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _pkgMetadataExtractionCancellation = null;
            CancelPkgMetadataButton.IsEnabled = false;
            if (actionButton is not null)
                actionButton.IsEnabled = true;
        }
    }

    private async void FingerprintPkgEntries_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog pkgDialog = new()
        {
            Title = "Select an authorized PS4 PKG file to fingerprint",
            Filter = "PlayStation 4 packages (*.pkg)|*.pkg|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (pkgDialog.ShowDialog(this) != true)
            return;

        SaveFileDialog saveDialog = new()
        {
            Title = "Save raw PKG entry fingerprint inventory",
            Filter = "JSON report (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(pkgDialog.FileName) + ".pkg-fingerprints.json",
            OverwritePrompt = true
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        if (string.Equals(
                Path.GetFullPath(pkgDialog.FileName),
                Path.GetFullPath(saveDialog.FileName),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            MessageBox.Show(
                this,
                "The fingerprint report must not overwrite the source PKG file.",
                "Invalid fingerprint output path",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (_pkgFingerprintCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _pkgFingerprintCancellation = cancellation;
        CancelPkgFingerprintButton.IsEnabled = true;
        System.Windows.Controls.Button? fingerprintButton = sender as System.Windows.Controls.Button;
        if (fingerprintButton is not null)
            fingerprintButton.IsEnabled = false;
        StatusText.Text = "Fingerprinting validated raw PS4 PKG entry payloads...";
        FooterText.Text = "Encrypted payloads are hashed as stored bytes. No decryption or extraction is performed.";

        try
        {
            Ps4PkgFingerprintReport report = await Task.Run(() =>
                new Ps4PkgEntryFingerprintService().Fingerprint(
                    pkgDialog.FileName, cancellation.Token),
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            var reportFiles = new Ps4PkgFingerprintReportFileService();
            await reportFiles.WriteAtomicAsync(saveDialog.FileName, report, cancellation.Token);
            Ps4PkgFingerprintReport savedReport = reportFiles.Read(saveDialog.FileName, cancellation.Token);
            if (savedReport.EntryCount != report.EntryCount ||
                savedReport.BytesHashed != report.BytesHashed ||
                savedReport.Entries.Count != report.Entries.Count)
                throw new InvalidDataException("Saved PKG fingerprint report did not round-trip to the original inventory.");

            StatusText.Text = $"PKG fingerprinting complete: {report.EntryCount:N0} entry payload(s)";
            FooterText.Text =
                $"Hashed {report.BytesHashed:N0} raw bytes; {report.EncryptedEntryCount:N0} encrypted entry/entries included as stored bytes.";
            MessageBox.Show(
                this,
                $"RAW PKG ENTRY FINGERPRINTING COMPLETE\n\n" +
                $"Content ID: {report.ContentId}\n" +
                $"Entries fingerprinted: {report.EntryCount:N0}\n" +
                $"Encrypted entries fingerprinted as stored bytes: {report.EncryptedEntryCount:N0}\n" +
                $"Bytes hashed: {report.BytesHashed:N0}\n\n" +
                $"Report: {saveDialog.FileName}\n\n" +
                "SHA-256 identifies the stored payload bytes only. It does not validate signatures, decrypt content, or prove runtime compatibility.",
                "PS4 PKG entry fingerprints",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "PKG fingerprinting cancelled";
            FooterText.Text = "Hashing stopped. The source package was not modified and no report was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "PKG fingerprinting failed";
            MessageBox.Show(
                this,
                "The PKG source was not modified. Fingerprinting could not complete:\n\n" + ex.Message,
                "PS4 PKG fingerprint error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _pkgFingerprintCancellation = null;
            CancelPkgFingerprintButton.IsEnabled = false;
            if (fingerprintButton is not null)
                fingerprintButton.IsEnabled = true;
        }
    }


    private async void VerifyPkgFingerprintReport_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog reportDialog = new()
        {
            Title = "Select a saved PS4 PKG fingerprint report",
            Filter = "PKG fingerprint reports (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (reportDialog.ShowDialog(this) != true)
            return;

        OpenFileDialog packageDialog = new()
        {
            Title = "Select the original PS4 PKG to verify against the saved report",
            Filter = "PlayStation 4 packages (*.pkg)|*.pkg|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (packageDialog.ShowDialog(this) != true)
            return;

        if (_pkgFingerprintCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _pkgFingerprintCancellation = cancellation;
        CancelPkgFingerprintButton.IsEnabled = true;
        System.Windows.Controls.Button? actionButton = sender as System.Windows.Controls.Button;
        if (actionButton is not null)
            actionButton.IsEnabled = false;
        StatusText.Text = "Verifying saved PKG fingerprints against source payloads...";
        FooterText.Text = "The selected PKG is re-read and every entry SHA-256 is recomputed; source files remain unchanged.";

        try
        {
            Ps4PkgFingerprintReport report = await Task.Run(() =>
                new Ps4PkgFingerprintReportFileService().VerifyAgainstPackage(
                    reportDialog.FileName, packageDialog.FileName, cancellation.Token),
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            StatusText.Text = "Saved PKG fingerprint report verified";
            FooterText.Text =
                $"Verified {report.EntryCount:N0} entries and {report.BytesHashed:N0} raw bytes against {Path.GetFileName(packageDialog.FileName)}.";
            MessageBox.Show(
                this,
                $"SAVED PKG FINGERPRINT REPORT VERIFIED\n\n" +
                $"Source: {Path.GetFileName(packageDialog.FileName)}\n" +
                $"Content ID: {report.ContentId}\n" +
                $"Entries re-fingerprinted: {report.EntryCount:N0}\n" +
                $"Raw bytes hashed: {report.BytesHashed:N0}\n\n" +
                "Every saved entry ID, label, offset, size, encryption flag and SHA-256 matched the selected package.",
                "PKG fingerprint verification",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "PKG fingerprint report verification cancelled";
            FooterText.Text = "Verification stopped. Neither the saved report nor the source package was modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "PKG fingerprint report verification failed";
            MessageBox.Show(
                this,
                "The selected source package was not modified. The saved fingerprint report could not be verified:\n\n" + ex.Message,
                "PKG fingerprint verification error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _pkgFingerprintCancellation = null;
            CancelPkgFingerprintButton.IsEnabled = false;
            if (actionButton is not null)
                actionButton.IsEnabled = true;
        }
    }

    private async void ComparePkgFingerprints_Click(object sender, RoutedEventArgs e)
    {
        const string packageFilter = "PlayStation 4 packages (*.pkg)|*.pkg|All files (*.*)|*.*";
        OpenFileDialog beforeDialog = new()
        {
            Title = "Select the older/baseline PS4 PKG",
            Filter = packageFilter,
            CheckFileExists = true,
            Multiselect = false
        };
        if (beforeDialog.ShowDialog(this) != true) return;

        OpenFileDialog afterDialog = new()
        {
            Title = "Select the newer PS4 PKG to compare against the baseline",
            Filter = packageFilter,
            CheckFileExists = true,
            Multiselect = false
        };
        if (afterDialog.ShowDialog(this) != true) return;

        string beforePath = Path.GetFullPath(beforeDialog.FileName);
        string afterPath = Path.GetFullPath(afterDialog.FileName);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(beforePath, afterPath, pathComparison))
        {
            MessageBox.Show(this, "Choose two different PKG files.", "Duplicate package selection",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveFileDialog saveDialog = new()
        {
            Title = "Save PS4 PKG fingerprint comparison report",
            Filter = "JSON report (*.json)|*.json", DefaultExt = ".json",
            AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(afterPath) + ".pkg-comparison.json",
            OverwritePrompt = true
        };
        if (saveDialog.ShowDialog(this) != true) return;
        string reportPath = Path.GetFullPath(saveDialog.FileName);
        if (string.Equals(reportPath, beforePath, pathComparison) ||
            string.Equals(reportPath, afterPath, pathComparison))
        {
            MessageBox.Show(this, "The comparison report must not overwrite either source PKG.",
                "Invalid report path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_pkgFingerprintComparisonCancellation is not null) return;

        using var cancellation = new CancellationTokenSource();
        _pkgFingerprintComparisonCancellation = cancellation;
        CancelPkgFingerprintComparisonButton.IsEnabled = true;
        System.Windows.Controls.Button? actionButton = sender as System.Windows.Controls.Button;
        if (actionButton is not null) actionButton.IsEnabled = false;
        StatusText.Text = "Fingerprinting and comparing both PS4 packages...";
        FooterText.Text = "Matching is by entry ID and raw SHA-256. Encrypted bytes are hashed as stored; no decryption is attempted.";

        try
        {
            Ps4PkgFingerprintComparisonReport report = await Task.Run(() =>
            {
                var fingerprinter = new Ps4PkgEntryFingerprintService();
                Ps4PkgFingerprintReport before = fingerprinter.Fingerprint(beforePath, cancellation.Token);
                Ps4PkgFingerprintReport after = fingerprinter.Fingerprint(afterPath, cancellation.Token);
                return new Ps4PkgFingerprintComparisonService().Compare(before, after, cancellation.Token);
            }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true
            });
            string temporary = reportPath + "." + Guid.NewGuid().ToString("N") + ".partial";
            try
            {
                await File.WriteAllTextAsync(temporary, json, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                File.Move(temporary, reportPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            }

            StatusText.Text = "PS4 PKG comparison complete";
            FooterText.Text = $"Unchanged {report.UnchangedEntries:N0}; changed {report.ChangedEntries:N0}; added {report.AddedEntries:N0}; removed {report.RemovedEntries:N0}; ambiguous {report.AmbiguousEntries:N0}.";
            MessageBox.Show(this,
                $"PS4 PKG RAW ENTRY COMPARISON COMPLETE\n\n" +
                $"Before: {report.BeforePackage} ({report.BeforeContentId})\n" +
                $"After: {report.AfterPackage} ({report.AfterContentId})\n\n" +
                $"Entry IDs compared: {report.EntryIdsCompared:N0}\nUnchanged: {report.UnchangedEntries:N0}\n" +
                $"Changed: {report.ChangedEntries:N0}\nAdded: {report.AddedEntries:N0}\nRemoved: {report.RemovedEntries:N0}\n" +
                $"Ambiguous duplicate IDs: {report.AmbiguousEntries:N0}\n\nReport: {reportPath}\n\n" +
                "Raw stored-byte comparison only. It does not decrypt, decode, or explain semantic changes.",
                "PS4 PKG comparison", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "PS4 PKG comparison cancelled";
            FooterText.Text = "No source PKG was modified and no partial comparison report was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "PS4 PKG comparison failed";
            MessageBox.Show(this, ex.Message, "PS4 PKG comparison error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _pkgFingerprintComparisonCancellation = null;
            CancelPkgFingerprintComparisonButton.IsEnabled = false;
            if (actionButton is not null) actionButton.IsEnabled = true;
        }
    }

    private async void CompareSavedPkgReports_Click(object sender, RoutedEventArgs e)
    {
        const string reportFilter = "PKG fingerprint reports (*.json)|*.json|All files (*.*)|*.*";
        OpenFileDialog beforeDialog = new()
        {
            Title = "Select the older/baseline saved PKG fingerprint report",
            Filter = reportFilter,
            CheckFileExists = true,
            Multiselect = false
        };
        if (beforeDialog.ShowDialog(this) != true) return;

        OpenFileDialog afterDialog = new()
        {
            Title = "Select the newer saved PKG fingerprint report",
            Filter = reportFilter,
            CheckFileExists = true,
            Multiselect = false
        };
        if (afterDialog.ShowDialog(this) != true) return;

        string beforePath = Path.GetFullPath(beforeDialog.FileName);
        string afterPath = Path.GetFullPath(afterDialog.FileName);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(beforePath, afterPath, pathComparison))
        {
            MessageBox.Show(this, "Choose two different saved fingerprint reports.",
                "Duplicate report selection", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveFileDialog saveDialog = new()
        {
            Title = "Save saved-report comparison",
            Filter = "JSON report (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(afterPath) + ".pkg-comparison.json",
            OverwritePrompt = true
        };
        if (saveDialog.ShowDialog(this) != true) return;
        string outputPath = Path.GetFullPath(saveDialog.FileName);
        string? outputParent = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(outputParent) || !Directory.Exists(outputParent))
            throw new DirectoryNotFoundException("Comparison report destination folder does not exist.");
        FileSystemPathSafety.RejectReparsePoints(outputParent, "Saved PKG comparison report destination");
        if (File.Exists(outputPath) &&
            (File.GetAttributes(outputPath) & FileAttributes.ReparsePoint) != 0)
        {
            MessageBox.Show(this, "The comparison output cannot replace a symbolic link or reparse point.",
                "Unsafe report destination", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.Equals(outputPath, beforePath, pathComparison) ||
            string.Equals(outputPath, afterPath, pathComparison))
        {
            MessageBox.Show(this, "The comparison output must not overwrite either input report.",
                "Invalid report path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_pkgFingerprintComparisonCancellation is not null) return;

        using var cancellation = new CancellationTokenSource();
        _pkgFingerprintComparisonCancellation = cancellation;
        CancelPkgFingerprintComparisonButton.IsEnabled = true;
        System.Windows.Controls.Button? actionButton = sender as System.Windows.Controls.Button;
        if (actionButton is not null) actionButton.IsEnabled = false;
        StatusText.Text = "Comparing saved PS4 PKG fingerprint reports...";
        FooterText.Text = "Both reports are structurally validated before entry IDs and raw SHA-256 values are compared. Original PKGs are not needed.";

        try
        {
            Ps4PkgFingerprintComparisonReport report = await Task.Run(() =>
                new Ps4PkgFingerprintReportFileService().CompareSavedReports(
                    beforePath, afterPath, cancellation.Token),
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            if (json.Length is <= 0 or > Ps4PkgFingerprintReportFileService.MaximumReportBytes)
                throw new InvalidDataException("Saved-report comparison exceeds the 64 MiB output limit.");
            string temporary = Path.Combine(Path.GetDirectoryName(outputPath)!,
                "." + Path.GetFileName(outputPath) + "." + Guid.NewGuid().ToString("N") + ".partial");
            try
            {
                await using (var stream = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(json, cancellation.Token);
                    await stream.FlushAsync(cancellation.Token);
                    stream.Flush(flushToDisk: true);
                }
                cancellation.Token.ThrowIfCancellationRequested();
                File.Move(temporary, outputPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            }

            StatusText.Text = "Saved PKG fingerprint reports compared";
            FooterText.Text =
                $"Unchanged {report.UnchangedEntries:N0}; changed {report.ChangedEntries:N0}; added {report.AddedEntries:N0}; removed {report.RemovedEntries:N0}; ambiguous {report.AmbiguousEntries:N0}.";
            MessageBox.Show(this,
                $"SAVED PKG FINGERPRINT REPORTS COMPARED\n\n" +
                $"Before: {report.BeforePackage} ({report.BeforeContentId})\n" +
                $"After: {report.AfterPackage} ({report.AfterContentId})\n\n" +
                $"Entry IDs compared: {report.EntryIdsCompared:N0}\n" +
                $"Unchanged: {report.UnchangedEntries:N0}\nChanged: {report.ChangedEntries:N0}\n" +
                $"Added: {report.AddedEntries:N0}\nRemoved: {report.RemovedEntries:N0}\n" +
                $"Ambiguous: {report.AmbiguousEntries:N0}\n\nReport: {outputPath}\n\n" +
                "Comparison uses saved raw stored-byte fingerprints; it does not decrypt or explain semantic changes.",
                "Saved PKG report comparison", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Saved PKG report comparison cancelled";
            FooterText.Text = "No input report was modified and no partial comparison report was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Saved PKG report comparison failed";
            MessageBox.Show(this, ex.Message, "Saved PKG report comparison error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _pkgFingerprintComparisonCancellation = null;
            CancelPkgFingerprintComparisonButton.IsEnabled = false;
            if (actionButton is not null) actionButton.IsEnabled = true;
        }
    }

    private void CancelPkgFingerprintComparison_Click(object sender, RoutedEventArgs e)
    {
        _pkgFingerprintComparisonCancellation?.Cancel();
        StatusText.Text = "PS4 PKG comparison cancellation requested...";
        FooterText.Text = "The current bounded fingerprint operation will stop before the report is published.";
    }

    private void CancelPkgFingerprint_Click(object sender, RoutedEventArgs e)
    {
        _pkgFingerprintCancellation?.Cancel();
        StatusText.Text = "PKG fingerprint cancellation requested...";
        FooterText.Text = "The current payload hash will stop at its next cancellation check.";
    }

    private static string BuildAssetInventorySummary(ScanReport report)
    {
        List<string> lines = new()
        {
            "ASSET INVENTORY",
            $"Total files: {report.FileCount:N0}",
            $"Total directories: {report.DirectoryCount:N0}",
            "Total size: " + FormatBytes(report.TotalBytes),
            "",
            "CATEGORY BREAKDOWN:"
        };

        var orderedGroups =
            from file in report.Files
            group file by file.Category into groupItems
            orderby groupItems.Key
            select groupItems;

        foreach (IGrouping<string, FileRecord> group in orderedGroups)
            lines.Add($"{group.Key}: {group.Count():N0} file(s)");

        lines.Add("");
        lines.Add("Use the search box and category filter to explore the scanned assets.");

        return string.Join(Environment.NewLine, lines);
    }

    // ============================================================
    // OBJ MODEL INSPECTION
    // ============================================================

    private async void InspectObj_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show("Choose and analyze a game folder first.");
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile)
        {
            MessageBox.Show("Select a file from the asset table first.");
            return;
        }

        if (!string.Equals(
                selectedFile.Extension,
                ".obj",
                StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Please select a .obj model file.");
            return;
        }

        string fullPath = Path.Combine(_selectedPath, selectedFile.RelativePath);

        try
        {
            StatusText.Text = "Loading 3D model...";
            InspectionText.Text =
                "Reading model geometry, materials, and texture relationships...";
            ModelDetailsText.Text = "Loading model...";

            ObjInspectionReport report =
                await Task.Run(() => _objInspector.Inspect(fullPath));

            ObjMeshData meshData =
                await Task.Run(() => _objMeshLoader.Load(fullPath));

            _currentObjMesh = meshData;
            SetCurrentTopologyObjPath(fullPath);

            DisplayModel(meshData);
            PopulateMaterialInspector(meshData);

            TexturePreviewPanel.Visibility = Visibility.Collapsed;
            MaterialInspectorPanel.Visibility = Visibility.Collapsed;
            ModelPreviewPanel.Visibility = Visibility.Visible;

            string relationshipDetails =
                BuildAssetRelationshipText(fullPath, meshData);

            string result =
                $"MODEL: {Path.GetFileName(fullPath)}\n" +
                $"Vertices: {report.VertexCount:N0}\n" +
                $"Faces: {report.FaceCount:N0}\n" +
                $"Triangles: {report.TriangleCount:N0}\n" +
                $"Dimensions: {report.Width:0.###} Ã— {report.Height:0.###} Ã— {report.Depth:0.###}\n" +
                $"Invalid faces: {report.InvalidFaceCount}\n" +
                $"UV coordinates: {(meshData.HasTextureCoordinates ? "Available" : "Missing")}\n" +
                $"Materials loaded: {meshData.Materials.Count}\n" +
                $"Mesh sections: {meshData.Parts.Count}\n" +
                $"Material warnings: {meshData.Warnings.Count}\n" +
                $"Geometry validation: {(report.IsValid ? "PASSED" : "ISSUES FOUND")}";

            if (report.Warnings.Count > 0)
            {
                result += "\n\nGEOMETRY WARNINGS:\n" +
                          string.Join("\n", report.Warnings.Take(10));
            }

            if (meshData.Warnings.Count > 0)
            {
                result += "\n\nMATERIAL WARNINGS:\n" +
                          string.Join("\n", meshData.Warnings);
            }

            InspectionText.Text = result + "\n\n" + relationshipDetails;

            ModelDetailsText.Text =
                $"{Path.GetFileName(fullPath)}\n" +
                $"Vertices: {report.VertexCount:N0} | Faces: {report.FaceCount:N0}\n" +
                $"Triangles: {report.TriangleCount:N0}\n" +
                $"Size: {report.Width:0.###} Ã— {report.Height:0.###} Ã— {report.Depth:0.###}\n" +
                $"UV coordinates: {(meshData.HasTextureCoordinates ? "Available" : "Missing")}\n" +
                $"Materials loaded: {meshData.Materials.Count}\n" +
                $"Mesh sections: {meshData.Parts.Count}\n" +
                $"Material warnings: {meshData.Warnings.Count}\n\n" +
                relationshipDetails;

            StatusText.Text = "3D model and material analysis loaded";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Model inspection failed";
            InspectionText.Text = "Could not inspect this model: " + ex.Message;
            ModelDetailsText.Text = "Model loading failed.";

            MessageBox.Show(
                ex.Message,
                "OBJ inspection error",
                MessageBoxButton.OK,
                MessageBoxImage.Hand);
        }
    }

    // ============================================================
    // MATERIAL INSPECTOR
    // ============================================================

    private void PopulateMaterialInspector(ObjMeshData meshData)
    {
        List<string> materialNames = meshData.Parts
            .Select(part => part.MaterialName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        MaterialListBox.ItemsSource = materialNames;

        MaterialTexturePreviewImage.Source = null;
        MaterialNameText.Text = "Select a material";
        MaterialColorText.Text = "Diffuse colour: â€”";

        MaterialDetailsText.Text = materialNames.Count == 0
            ? "No named material sections were detected in this OBJ model."
            : "Select a material above to inspect its properties.";

        MaterialTextureStatusText.Text = "No material selected.";

        MaterialCompatibilityText.Text =
            "Select a material to see its compatibility findings.";

        MaterialColorSwatch.Background =
            new SolidColorBrush(Color.FromRgb(128, 128, 128));

        if (materialNames.Count > 0)
            MaterialListBox.SelectedIndex = 0;
    }

    private void ShowMaterialInspector_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
        {
            MessageBox.Show("Load an OBJ model first.");
            return;
        }

        ModelPreviewPanel.Visibility = Visibility.Collapsed;
        TexturePreviewPanel.Visibility = Visibility.Collapsed;
        MaterialInspectorPanel.Visibility = Visibility.Visible;

        if (MaterialListBox.SelectedItem == null &&
            MaterialListBox.Items.Count > 0)
        {
            MaterialListBox.SelectedIndex = 0;
        }

        StatusText.Text = "Material Inspector";
    }

    private void ShowModelPreview_Click(
        object sender,
        RoutedEventArgs e)
    {
        MaterialInspectorPanel.Visibility = Visibility.Collapsed;

        if (_currentObjMesh != null)
        {
            ModelPreviewPanel.Visibility = Visibility.Visible;
            TexturePreviewPanel.Visibility = Visibility.Collapsed;
            StatusText.Text = "3D model viewer";
        }
        else
        {
            TexturePreviewPanel.Visibility = Visibility.Visible;
        }
    }

    private void MaterialListBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _currentObjMesh == null)
            return;

        if (MaterialListBox.SelectedItem is not string materialName)
            return;

        DisplaySelectedMaterial(materialName);
    }

    private void DisplaySelectedMaterial(string materialName)
    {
        if (_currentObjMesh == null)
            return;

        if (!_currentObjMesh.Materials.TryGetValue(
                materialName,
                out ObjMaterialDefinition? material) ||
            material == null)
        {
            MaterialNameText.Text = materialName;
            MaterialColorText.Text = "Material definition not found";

            MaterialColorSwatch.Background =
                new SolidColorBrush(Color.FromRgb(100, 100, 100));

            MaterialDetailsText.Text =
                "This mesh section references a material that could not be loaded.\n\n" +
                "Check the OBJ material library reference and the corresponding MTL file.";

            MaterialTexturePreviewImage.Source = null;
            MaterialTextureStatusText.Text =
                "No texture information is available.";

            MaterialCompatibilityText.Text =
                "WARNING: The material definition is missing. The viewer uses a fallback appearance.";

            return;
        }

        Color diffuse = material.DiffuseColor;
        Color ambient = material.AmbientColor;
        Color specular = material.SpecularColor;

        MaterialNameText.Text = material.Name;
        MaterialColorText.Text = FormatColor(diffuse);

        MaterialColorSwatch.Background = new SolidColorBrush(diffuse);

        MaterialDetailsText.Text =
            $"MATERIAL: {material.Name}\n\n" +
            $"Ambient colour: {FormatColor(ambient)}\n" +
            $"Diffuse colour: {FormatColor(diffuse)}\n" +
            $"Specular colour: {FormatColor(specular)}\n" +
            $"Shininess (Ns): {material.Shininess:0.##} / 1000\n" +
            $"Opacity: {material.Opacity:P1}\n" +
            $"Illumination model: {material.IlluminationModel}\n" +
            $"Description: {DescribeIllumination(material.IlluminationModel)}";

        DisplayMaterialTexture(material);
        DisplayMaterialCompatibility(material);
    }

    private void DisplayMaterialTexture(ObjMaterialDefinition material)
    {
        MaterialTexturePreviewImage.Source = null;

        if (string.IsNullOrWhiteSpace(material.DiffuseTexturePath))
        {
            MaterialTextureStatusText.Text =
                "No diffuse texture is assigned to this material.";
            return;
        }

        string texturePath = material.DiffuseTexturePath;

        if (!File.Exists(texturePath))
        {
            MaterialTextureStatusText.Text =
                "MISSING TEXTURE\n" + texturePath;
            return;
        }

        try
        {
            BitmapSource bitmap = LoadTextureBitmap(texturePath);
            MaterialTexturePreviewImage.Source = bitmap;

            string relativePath;

            try
            {
                relativePath = _selectedPath != null
                    ? Path.GetRelativePath(_selectedPath, texturePath)
                    : texturePath;
            }
            catch
            {
                relativePath = texturePath;
            }

            MaterialTextureStatusText.Text =
                "FOUND: " + relativePath + "\n" +
                $"Dimensions: {bitmap.PixelWidth} Ã— {bitmap.PixelHeight}";
        }
        catch (Exception ex)
        {
            MaterialTextureStatusText.Text =
                "TEXTURE FOUND, BUT PREVIEW FAILED\n" +
                ex.Message;
        }
    }

    private static bool IsSupportedTextureExtension(string? extension)
    {
        return extension?.ToLowerInvariant() is
            ".ppm" or ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".tga";
    }

    private BitmapSource LoadTextureBitmap(string texturePath)
    {
        string extension = Path.GetExtension(texturePath).ToLowerInvariant();

        if (extension == ".ppm")
        {
            PpmInspectionReport report = _ppmInspector.Inspect(texturePath);

            BitmapSource ppmBitmap = BitmapSource.Create(
                report.Width,
                report.Height,
                96.0,
                96.0,
                PixelFormats.Rgb24,
                null,
                report.RgbPixels,
                report.Width * 3);

            ppmBitmap.Freeze();
            return ppmBitmap;
        }

        if (extension == ".tga")
        {
            TgaDecodedTexture tga = new TgaTextureDecoder().Decode(texturePath);
            BitmapSource tgaBitmap = BitmapSource.Create(
                tga.Width, tga.Height, 96.0, 96.0, PixelFormats.Bgra32, null,
                tga.BgraPixels, checked(tga.Width * 4));
            tgaBitmap.Freeze();
            return tgaBitmap;
        }

        var sourceInfo = new FileInfo(texturePath);
        if (sourceInfo.Length > 512L * 1024 * 1024)
            throw new InvalidDataException("Texture exceeds the 512 MiB preview safety limit.");

        using var metadataStream = new FileStream(texturePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        BitmapDecoder metadataDecoder = BitmapDecoder.Create(
            metadataStream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.None);
        if (metadataDecoder.Frames.Count == 0)
            throw new InvalidDataException("Texture contains no decodable image frames.");

        BitmapFrame metadataFrame = metadataDecoder.Frames[0];
        int width = metadataFrame.PixelWidth;
        int height = metadataFrame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 64L * 1024 * 1024)
            throw new InvalidDataException("Texture exceeds the 64-million-pixel preview safety limit.");

        metadataStream.Position = 0;
        BitmapDecoder decoder = BitmapDecoder.Create(
            metadataStream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0)
            throw new InvalidDataException("Texture contains no decodable image frames.");

        BitmapSource bitmap = decoder.Frames[0];
        if (bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            throw new InvalidDataException("Texture dimensions changed during preview decoding.");
        bitmap.Freeze();
        return bitmap;
    }

    private void DisplayMaterialCompatibility(
        ObjMaterialDefinition material)
    {
        List<string> notes = new()
        {
            "MATERIAL COMPATIBILITY REVIEW"
        };

        if (material.Opacity < 0.999)
        {
            notes.Add("WARNING: Transparency is present.");
            notes.Add("The destination engine may require a dedicated transparent shader and sorting configuration.");
        }
        else
        {
            notes.Add("Opacity: Fully opaque.");
        }

        if (material.SpecularColor != Colors.Black &&
            material.Shininess > 0)
        {
            notes.Add("Specular highlights are configured.");
            notes.Add("Shininess is remapped for the WPF preview; the target engine may use a different specular model.");
        }
        else
        {
            notes.Add("No active specular highlight configuration was detected.");
        }

        if (string.IsNullOrWhiteSpace(material.DiffuseTexturePath))
        {
            notes.Add("No diffuse texture assigned. The diffuse colour is used for the preview.");
        }
        else if (!File.Exists(material.DiffuseTexturePath))
        {
            notes.Add("ERROR: The referenced diffuse texture file is missing.");
        }
        else
        {
            notes.Add("Referenced diffuse texture exists.");
        }

        if (material.IlluminationModel == 0)
        {
            notes.Add("Illumination model 0: unlit/colour-only material.");
            notes.Add("The current 3D viewer still uses shared scene lighting.");
        }
        else if (material.IlluminationModel < 0 ||
                 material.IlluminationModel > 10)
        {
            notes.Add("WARNING: Unknown illumination model.");
            notes.Add("The preview uses a basic diffuse/specular interpretation.");
        }
        else
        {
            notes.Add(
                $"Illumination model: {DescribeIllumination(material.IlluminationModel)}.");
        }

        if (_currentObjMesh != null &&
            !_currentObjMesh.HasTextureCoordinates)
        {
            notes.Add("WARNING: The mesh reports missing or incomplete UV coordinates.");
            notes.Add("Texture mapping may not work correctly.");
        }
        else
        {
            notes.Add("The mesh reports UV coordinates as available.");
        }

        notes.Add("");
        notes.Add("This is an inspection estimate, not a verified Xbox 360 compatibility result.");
        notes.Add("Actual compatibility depends on the destination engine, shader, texture format, and render pipeline.");

        MaterialCompatibilityText.Text =
            string.Join(Environment.NewLine, notes);
    }

    // ============================================================
    // MATERIAL RELATIONSHIPS
    // ============================================================

    private string BuildAssetRelationshipText(
        string modelPath,
        ObjMeshData meshData)
    {
        List<string> lines = new()
        {
            "ADVANCED MATERIAL INSPECTION",
            "Model: " + Path.GetFileName(modelPath),
            ""
        };

        List<string> materialNames = meshData.Parts
            .Select(part => part.MaterialName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name)
            .ToList();

        if (materialNames.Count == 0)
            lines.Add("No material sections were detected.");

        foreach (string materialName in materialNames)
        {
            if (!meshData.Materials.TryGetValue(
                    materialName,
                    out ObjMaterialDefinition? material) ||
                material == null)
            {
                lines.Add($"Material: {materialName} â€” NOT FOUND");
                lines.Add("");
                continue;
            }

            lines.Add($"MATERIAL: {material.Name}");
            lines.Add($"  Ambient colour:  {FormatColor(material.AmbientColor)}");
            lines.Add($"  Diffuse colour:  {FormatColor(material.DiffuseColor)}");
            lines.Add($"  Specular colour: {FormatColor(material.SpecularColor)}");
            lines.Add($"  Shininess (Ns):  {material.Shininess:0.##} / 1000");
            lines.Add($"  Opacity:         {material.Opacity:P0}");
            lines.Add($"  Illumination:    {material.IlluminationModel} â€” {DescribeIllumination(material.IlluminationModel)}");

            if (!string.IsNullOrWhiteSpace(material.DiffuseTexturePath))
            {
                string texturePath = material.DiffuseTexturePath;
                string displayPath;

                try
                {
                    displayPath = _selectedPath != null
                        ? Path.GetRelativePath(_selectedPath, texturePath)
                        : texturePath;
                }
                catch
                {
                    displayPath = texturePath;
                }

                bool textureExists = File.Exists(texturePath);

                lines.Add($"  Diffuse texture: {displayPath}");
                lines.Add($"  Texture status:  {(textureExists ? "FOUND" : "MISSING")}");
            }
            else
            {
                lines.Add("  Diffuse texture: Not assigned");
            }

            if (material.Opacity < 0.999)
            {
                lines.Add("  Preview note: Transparency is applied to the viewer brush.");
                lines.Add("  Compatibility note: Target-engine transparency and sorting may differ.");
            }

            if (material.SpecularColor != Colors.Black &&
                material.Shininess > 0)
            {
                lines.Add("  Preview note: Specular highlights are enabled.");
                lines.Add("  Compatibility note: Shininess is remapped to WPF's preview range.");
            }

            if (material.IlluminationModel == 0)
            {
                lines.Add("  Compatibility note: Illumination model 0 indicates an unlit material.");
                lines.Add("  The current viewer uses its shared scene lighting.");
            }
            else if (material.IlluminationModel < 0 ||
                     material.IlluminationModel > 10)
            {
                lines.Add("  Compatibility warning: Unknown illumination model; preview uses basic diffuse/specular interpretation.");
            }

            lines.Add("");
        }

        lines.Add("COMPATIBILITY REVIEW");

        if (!meshData.HasTextureCoordinates)
        {
            lines.Add("- UV coordinates are missing or incomplete.");
            lines.Add("- Texture mapping may not work correctly.");
        }
        else
        {
            lines.Add("- UV coordinates are available for the loaded mesh.");
        }

        lines.Add("- MTL values are parsed for inspection; this is not a guarantee of target-console rendering.");
        lines.Add("- Actual compatibility depends on the destination engine, shader, texture formats, and render pipeline.");

        if (meshData.Warnings.Count > 0)
        {
            lines.Add("");
            lines.Add("RELATIONSHIP WARNINGS:");

            foreach (string warning in meshData.Warnings)
                lines.Add("- " + warning);
        }

        return string.Join(Environment.NewLine, lines);
    }

    // ============================================================
    // MATERIAL COLOUR AND LIGHTING
    // ============================================================

    private static string FormatColor(Color color)
    {
        return $"RGB({color.R}, {color.G}, {color.B})";
    }

    private static string DescribeIllumination(int model)
    {
        return model switch
        {
            0 => "Colour only / unlit",
            1 => "Diffuse lighting",
            2 => "Diffuse and specular lighting",
            3 => "Ray-traced reflection",
            4 => "Transparency and reflection",
            5 => "Reflection and Fresnel",
            6 => "Refraction and Fresnel",
            7 => "Refraction and reflection",
            8 => "Reflection",
            9 => "Glass-like reflection and refraction",
            10 => "Cast shadows onto invisible surfaces",
            _ => "Unknown or extended model"
        };
    }

    // ============================================================
    // 3D MODEL VIEWER
    // ============================================================

    private void DisplayModel(ObjMeshData meshData)
    {
        if (meshData.Parts.Count == 0)
            throw new InvalidDataException(
                "The model contains no usable geometry.");

        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;

        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;

        foreach (ObjMeshPart part in meshData.Parts)
        {
            foreach (Point3D position in part.Mesh.Positions)
            {
                minX = Math.Min(minX, position.X);
                minY = Math.Min(minY, position.Y);
                minZ = Math.Min(minZ, position.Z);

                maxX = Math.Max(maxX, position.X);
                maxY = Math.Max(maxY, position.Y);
                maxZ = Math.Max(maxZ, position.Z);
            }
        }

        _modelCenter = new Point3D(
            (minX + maxX) / 2.0,
            (minY + maxY) / 2.0,
            (minZ + maxZ) / 2.0);

        _initialModelCenter = _modelCenter;

        _modelRadius = Math.Sqrt(
            Math.Pow(maxX - minX, 2.0) +
            Math.Pow(maxY - minY, 2.0) +
            Math.Pow(maxZ - minZ, 2.0)) / 2.0;

        if (_modelRadius < 0.001)
            _modelRadius = 1.0;

        _cameraYaw = 35.0;
        _cameraPitch = 25.0;

        double fieldOfView = Math.PI / 4.0;

        _cameraDistance =
            _modelRadius / Math.Sin(fieldOfView / 2.0) * 1.15;

        _initialCameraDistance = _cameraDistance;

        RemoveMeshDefectOverlay();
        _currentGeometryModels.Clear();
        _originalMaterials.Clear();

        _currentSceneGroup = new Model3DGroup();

        _ambientLight = new AmbientLight();
        _keyLight = new DirectionalLight(
            Colors.White,
            new Vector3D(-1.0, -2.0, -3.0));
        _fillLight = new DirectionalLight(
            Color.FromRgb(110, 130, 160),
            new Vector3D(2.0, 1.0, 2.0));

        _currentSceneGroup.Children.Add(_ambientLight);
        _currentSceneGroup.Children.Add(_keyLight);
        _currentSceneGroup.Children.Add(_fillLight);

        foreach (ObjMeshPart part in meshData.Parts)
        {
            meshData.Materials.TryGetValue(
                part.MaterialName,
                out ObjMaterialDefinition? definition);

            Material material = CreateMaterial(definition);

            GeometryModel3D geometryModel = new()
            {
                Geometry = part.Mesh,
                Material = material,
                BackMaterial = material
            };

            _currentGeometryModels.Add(geometryModel);
            _originalMaterials[geometryModel] = material;

            _currentSceneGroup.Children.Add(geometryModel);
        }

        ModelVisual3D visual = new()
        {
            Content = _currentSceneGroup
        };

        ModelViewport.Children.Clear();
        ModelViewport.Children.Add(visual);

        _wireframeVisual = null;
        _wireframeCreated = false;
        _wireframeVisible = false;

        WireframeButton.Content = "Wireframe: Off";

        _panMode = false;
        PanModeButton.Content = "Pan: Off";

        if (LightingSlider != null)
            LightingSlider.Value = 100;

        UpdateLighting();
        ResetCamera();
    }

    private Material CreateMaterial(
        ObjMaterialDefinition? definition)
    {
        string? texturePath = definition?.DiffuseTexturePath;

        double opacity = Math.Clamp(
            definition?.Opacity ?? 1.0,
            0.0,
            1.0);

        Brush diffuseBrush;

        if (!string.IsNullOrWhiteSpace(texturePath) &&
            File.Exists(texturePath))
        {
            BitmapSource bitmapSource =
                LoadTextureBitmap(texturePath);

            ImageBrush imageBrush = new(bitmapSource)
            {
                Stretch = Stretch.Fill,
                Opacity = opacity
            };

            imageBrush.Freeze();
            diffuseBrush = imageBrush;
        }
        else
        {
            Color color = definition?.DiffuseColor ?? Colors.LightGray;

            SolidColorBrush solidBrush = new(color)
            {
                Opacity = opacity
            };

            solidBrush.Freeze();
            diffuseBrush = solidBrush;
        }

        MaterialGroup materialGroup = new();

        DiffuseMaterial diffuseMaterial = new(diffuseBrush);
        materialGroup.Children.Add(diffuseMaterial);

        if (definition != null &&
            definition.SpecularColor != Colors.Black &&
            definition.Shininess > 0)
        {
            SolidColorBrush specularBrush =
                new(definition.SpecularColor);

            specularBrush.Opacity = opacity;
            specularBrush.Freeze();

            double previewPower =
                1.0 +
                (Math.Clamp(definition.Shininess, 0.0, 1000.0) /
                 1000.0) * 127.0;

            SpecularMaterial specularMaterial =
                new(specularBrush, previewPower);

            materialGroup.Children.Add(specularMaterial);
        }

        materialGroup.Freeze();

        return materialGroup;
    }

    // ============================================================
    // CAMERA CONTROLS
    // ============================================================

    private void ResetCamera_Click(object sender, RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
            return;

        ResetCamera();
        StatusText.Text = "Camera view reset";
    }

    private void ResetCamera()
    {
        _cameraYaw = 35.0;
        _cameraPitch = 25.0;
        _cameraDistance = _initialCameraDistance;
        _modelCenter = _initialModelCenter;

        UpdateModelCamera();
    }

    private void UpdateModelCamera()
    {
        double yaw = _cameraYaw * Math.PI / 180.0;
        double pitch = _cameraPitch * Math.PI / 180.0;

        Vector3D direction = new(
            Math.Cos(pitch) * Math.Sin(yaw),
            Math.Sin(pitch),
            Math.Cos(pitch) * Math.Cos(yaw));

        direction *= _cameraDistance;

        Point3D cameraPosition = _modelCenter + direction;
        Vector3D lookDirection = _modelCenter - cameraPosition;

        ModelViewport.Camera = new PerspectiveCamera(
            cameraPosition,
            lookDirection,
            new Vector3D(0.0, 1.0, 0.0),
            45.0);
    }

    // ============================================================
    // PAN MODE
    // ============================================================

    private void TogglePan_Click(object sender, RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
        {
            MessageBox.Show("Load an OBJ model first.");
            return;
        }

        _panMode = !_panMode;

        PanModeButton.Content = _panMode ? "Pan: On" : "Pan: Off";

        StatusText.Text = _panMode
            ? "Pan mode enabled - drag with the left mouse button"
            : "Pan mode disabled - left drag rotates the model";
    }

    private void PanCamera(double deltaX, double deltaY)
    {
        if (ModelViewport.ActualHeight <= 0)
            return;

        double radians = 45.0 * Math.PI / 180.0;

        double worldUnitsPerPixel =
            (2.0 * _cameraDistance * Math.Tan(radians / 2.0)) /
            ModelViewport.ActualHeight;

        double yaw = _cameraYaw * Math.PI / 180.0;
        double pitch = _cameraPitch * Math.PI / 180.0;

        Vector3D cameraDirection = new(
            Math.Cos(pitch) * Math.Sin(yaw),
            Math.Sin(pitch),
            Math.Cos(pitch) * Math.Cos(yaw));

        cameraDirection.Normalize();

        Vector3D worldUp = new(0.0, 1.0, 0.0);

        Vector3D right = Vector3D.CrossProduct(
            -cameraDirection,
            worldUp);

        if (right.Length < 0.0001)
            return;

        right.Normalize();

        Vector3D up = Vector3D.CrossProduct(
            right,
            -cameraDirection);

        up.Normalize();

        Vector3D movement =
            right * (-deltaX * worldUnitsPerPixel) +
            up * (deltaY * worldUnitsPerPixel);

        _modelCenter += movement;

        UpdateModelCamera();
    }

    // ============================================================
    // MOUSE ROTATION AND PAN
    // ============================================================

    private void ModelViewport_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_currentObjMesh == null)
            return;

        _lastMousePosition = e.GetPosition(ModelViewport);

        if (_panMode)
        {
            _isPanningModel = true;
        }
        else
        {
            _isRotatingModel = true;
        }

        ModelViewport.CaptureMouse();
        e.Handled = true;
    }

    private void ModelViewport_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        _isRotatingModel = false;
        _isPanningModel = false;

        if (ModelViewport.IsMouseCaptured)
            ModelViewport.ReleaseMouseCapture();

        e.Handled = true;
    }

    private void ModelViewport_MouseRightButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_currentObjMesh == null)
            return;

        _isPanningModel = true;
        _lastMousePosition = e.GetPosition(ModelViewport);

        ModelViewport.CaptureMouse();
        e.Handled = true;
    }

    private void ModelViewport_MouseRightButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        _isPanningModel = false;

        if (ModelViewport.IsMouseCaptured)
            ModelViewport.ReleaseMouseCapture();

        e.Handled = true;
    }

    private void ModelViewport_MouseMove(
        object sender,
        MouseEventArgs e)
    {
        if (!_isRotatingModel && !_isPanningModel)
            return;

        Point position = e.GetPosition(ModelViewport);

        double deltaX = position.X - _lastMousePosition.X;
        double deltaY = position.Y - _lastMousePosition.Y;

        if (_isRotatingModel &&
            e.LeftButton == MouseButtonState.Pressed)
        {
            _cameraYaw += deltaX * 0.7;
            _cameraPitch -= deltaY * 0.7;

            _cameraPitch = Math.Clamp(
                _cameraPitch,
                -85.0,
                85.0);

            UpdateModelCamera();
        }
        else if (_isPanningModel &&
                 (e.LeftButton == MouseButtonState.Pressed ||
                  e.RightButton == MouseButtonState.Pressed))
        {
            PanCamera(deltaX, deltaY);
        }

        _lastMousePosition = position;
    }

    private void ModelViewport_MouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        if (_currentObjMesh == null)
            return;

        _cameraDistance *= e.Delta > 0 ? 0.85 : 1.15;

        double min = Math.Max(0.1, _modelRadius * 0.2);
        double max = Math.Max(100.0, _modelRadius * 100.0);

        _cameraDistance = Math.Clamp(
            _cameraDistance,
            min,
            max);

        UpdateModelCamera();

        e.Handled = true;
    }

    // ============================================================
    // WIREFRAME MODE
    // ============================================================

    private void ToggleWireframe_Click(object sender, RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
        {
            MessageBox.Show("Load an OBJ model first.");
            return;
        }

        try
        {
            if (!_wireframeCreated)
            {
                CreateWireframeVisual(_currentObjMesh);
            }

            _wireframeVisible = !_wireframeVisible;

            if (_wireframeVisible)
            {
                if (_wireframeVisual != null &&
                    !ModelViewport.Children.Contains(_wireframeVisual))
                {
                    ModelViewport.Children.Add(_wireframeVisual);
                }

                WireframeButton.Content = "Wireframe: On";
                StatusText.Text = "Wireframe overlay enabled";
            }
            else
            {
                if (_wireframeVisual != null &&
                    ModelViewport.Children.Contains(_wireframeVisual))
                {
                    ModelViewport.Children.Remove(_wireframeVisual);
                }

                WireframeButton.Content = "Wireframe: Off";
                StatusText.Text = "Wireframe overlay disabled";
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Could not generate the wireframe:\n\n" + ex.Message,
                "Wireframe error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void CreateWireframeVisual(ObjMeshData meshData)
    {
        MeshGeometry3D wireMesh = new();

        HashSet<string> uniqueEdges = new(
            StringComparer.Ordinal);

        int edgeCount = 0;
        double wireRadius = Math.Max(
            _modelRadius * 0.0015,
            0.00001);

        foreach (ObjMeshPart part in meshData.Parts)
        {
            MeshGeometry3D sourceMesh = part.Mesh;

            for (int i = 0;
                 i + 2 < sourceMesh.TriangleIndices.Count;
                 i += 3)
            {
                int indexA = sourceMesh.TriangleIndices[i];
                int indexB = sourceMesh.TriangleIndices[i + 1];
                int indexC = sourceMesh.TriangleIndices[i + 2];

                AddUniqueWireEdge(
                    wireMesh,
                    sourceMesh.Positions[indexA],
                    sourceMesh.Positions[indexB],
                    uniqueEdges,
                    wireRadius,
                    ref edgeCount);

                AddUniqueWireEdge(
                    wireMesh,
                    sourceMesh.Positions[indexB],
                    sourceMesh.Positions[indexC],
                    uniqueEdges,
                    wireRadius,
                    ref edgeCount);

                AddUniqueWireEdge(
                    wireMesh,
                    sourceMesh.Positions[indexC],
                    sourceMesh.Positions[indexA],
                    uniqueEdges,
                    wireRadius,
                    ref edgeCount);

                if (edgeCount >= MaximumWireframeEdges)
                    break;
            }

            if (edgeCount >= MaximumWireframeEdges)
                break;
        }

        if (edgeCount == 0)
            throw new InvalidDataException(
                "No usable triangle edges were found.");

        wireMesh.Freeze();

        SolidColorBrush wireBrush =
            new(Color.FromRgb(45, 225, 180));

        wireBrush.Freeze();

        EmissiveMaterial emissiveMaterial =
            new(wireBrush);

        emissiveMaterial.Freeze();

        GeometryModel3D wireGeometry = new()
        {
            Geometry = wireMesh,
            Material = emissiveMaterial,
            BackMaterial = emissiveMaterial
        };

        wireGeometry.Freeze();

        _wireframeVisual = new ModelVisual3D
        {
            Content = wireGeometry
        };

        _wireframeCreated = true;

        if (edgeCount >= MaximumWireframeEdges)
        {
            ModelDetailsText.Text +=
                "\n\nWireframe note: The display was limited to " +
                $"{MaximumWireframeEdges:N0} edges to protect performance.";
        }
    }

    private static void AddUniqueWireEdge(
        MeshGeometry3D target,
        Point3D start,
        Point3D end,
        HashSet<string> uniqueEdges,
        double radius,
        ref int edgeCount)
    {
        if (edgeCount >= MaximumWireframeEdges)
            return;

        string startKey = GetPointKey(start);
        string endKey = GetPointKey(end);

        if (string.Equals(
                startKey,
                endKey,
                StringComparison.Ordinal))
        {
            return;
        }

        string edgeKey = string.CompareOrdinal(
            startKey,
            endKey) < 0
            ? startKey + "|" + endKey
            : endKey + "|" + startKey;

        if (!uniqueEdges.Add(edgeKey))
            return;

        AddCylinder(target, start, end, radius);
        edgeCount++;
    }

    private static string GetPointKey(Point3D point)
    {
        return string.Join(
            ",",
            point.X.ToString("F6", CultureInfo.InvariantCulture),
            point.Y.ToString("F6", CultureInfo.InvariantCulture),
            point.Z.ToString("F6", CultureInfo.InvariantCulture));
    }

    private static void AddCylinder(
        MeshGeometry3D mesh,
        Point3D start,
        Point3D end,
        double radius)
    {
        Vector3D direction = end - start;

        if (direction.Length < 0.000001)
            return;

        direction.Normalize();

        Vector3D helper = Math.Abs(direction.Y) < 0.9
            ? new Vector3D(0.0, 1.0, 0.0)
            : new Vector3D(1.0, 0.0, 0.0);

        Vector3D axisA =
            Vector3D.CrossProduct(direction, helper);

        axisA.Normalize();

        Vector3D axisB =
            Vector3D.CrossProduct(direction, axisA);

        axisB.Normalize();

        int firstIndex = mesh.Positions.Count;

        for (int i = 0; i < WireframeSegments; i++)
        {
            double angle =
                2.0 * Math.PI * i / WireframeSegments;

            Vector3D offset =
                (axisA * Math.Cos(angle) +
                 axisB * Math.Sin(angle)) * radius;

            mesh.Positions.Add(start + offset);
            mesh.Positions.Add(end + offset);
        }

        for (int i = 0; i < WireframeSegments; i++)
        {
            int next = (i + 1) % WireframeSegments;

            int startA = firstIndex + i * 2;
            int endA = startA + 1;

            int startB = firstIndex + next * 2;
            int endB = startB + 1;

            mesh.TriangleIndices.Add(startA);
            mesh.TriangleIndices.Add(startB);
            mesh.TriangleIndices.Add(endB);

            mesh.TriangleIndices.Add(startA);
            mesh.TriangleIndices.Add(endB);
            mesh.TriangleIndices.Add(endA);
        }
    }

    // ============================================================
    // LIGHTING CONTROL
    // ============================================================

    private void LightingSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded)
            return;

        UpdateLighting();
    }

    private void UpdateLighting()
    {
        if (_ambientLight == null ||
            _keyLight == null ||
            _fillLight == null)
        {
            return;
        }

        double intensity = LightingSlider.Value / 100.0;

        _ambientLight.Color = ScaleColor(
            Color.FromRgb(105, 105, 105),
            intensity);

        _keyLight.Color = ScaleColor(
            Colors.White,
            intensity);

        _fillLight.Color = ScaleColor(
            Color.FromRgb(110, 130, 160),
            intensity);
    }

    private static Color ScaleColor(Color source, double intensity)
    {
        intensity = Math.Clamp(intensity, 0.0, 2.0);

        byte red = (byte)Math.Clamp(
            source.R * intensity, 0.0, 255.0);

        byte green = (byte)Math.Clamp(
            source.G * intensity, 0.0, 255.0);

        byte blue = (byte)Math.Clamp(
            source.B * intensity, 0.0, 255.0);

        return Color.FromRgb(red, green, blue);
    }

    // ============================================================
    // APPLY PPM TEXTURE
    // ============================================================

    private async void ApplyTexture_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentObjMesh == null ||
            _currentGeometryModels.Count == 0)
        {
            MessageBox.Show("Load an OBJ model first.");
            return;
        }

        if (!_currentObjMesh.HasTextureCoordinates)
        {
            MessageBox.Show(
                "This model does not have complete UV texture coordinates.",
                "Missing UV coordinates",
                MessageBoxButton.OK,
                MessageBoxImage.Exclamation);

            return;
        }

        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show("Choose a game folder first.");
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile ||
            !IsSupportedTextureExtension(selectedFile.Extension))
        {
            MessageBox.Show(
                "Select a PPM, PNG, BMP, JPEG or TIFF texture from the asset table first.");

            return;
        }

        string fullPath =
            Path.Combine(_selectedPath, selectedFile.RelativePath);

        try
        {
            StatusText.Text = "Applying texture to 3D model...";

            BitmapSource bitmap =
                await Task.Run(() => LoadTextureBitmap(fullPath));

            ImageBrush imageBrush = new(bitmap)
            {
                Stretch = Stretch.Fill
            };

            imageBrush.Freeze();

            DiffuseMaterial texturedMaterial =
                new(imageBrush);

            texturedMaterial.Freeze();

            foreach (GeometryModel3D geometryModel
                     in _currentGeometryModels)
            {
                geometryModel.Material = texturedMaterial;
                geometryModel.BackMaterial = texturedMaterial;
            }

            ModelDetailsText.Text =
                $"TEXTURED MODEL\n" +
                $"Texture: {Path.GetFileName(fullPath)}\n" +
                $"Texture size: {bitmap.PixelWidth} × {bitmap.PixelHeight}\n" +
                "UV mapping: Applied successfully";

            InspectionText.Text =
                "Applied " + Path.GetFileName(fullPath) +
                " to the loaded 3D model. The original files were not modified.";

            StatusText.Text = "3D texture applied successfully";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Texture application failed";

            MessageBox.Show(
                ex.Message,
                "Texture mapping error",
                MessageBoxButton.OK,
                MessageBoxImage.Hand);
        }
    }

    // ============================================================
    // CLEAR APPLIED TEXTURE / RESTORE ORIGINAL MATERIALS
    // ============================================================

    private void ClearAppliedTexture_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentGeometryModels.Count == 0)
        {
            MessageBox.Show("Load an OBJ model first.");
            return;
        }

        foreach (GeometryModel3D model in _currentGeometryModels)
        {
            if (_originalMaterials.TryGetValue(
                    model,
                    out Material? original))
            {
                model.Material = original;
                model.BackMaterial = original;
            }
        }

        ModelDetailsText.Text =
            "ORIGINAL MATERIALS RESTORED\n\n" +
            "The original OBJ material appearance and texture assignments have been restored.\n" +
            "No source files were modified.";

        InspectionText.Text =
            "Original model materials and textures restored successfully.";

        StatusText.Text = "Original materials restored";
    }

    // ============================================================
    // SHOW MATERIAL COLOURS
    // ============================================================

    private void ShowMaterialColors_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentObjMesh == null ||
            _currentGeometryModels.Count == 0)
        {
            MessageBox.Show("Load an OBJ model first.");
            return;
        }

        for (int i = 0;
             i < _currentGeometryModels.Count &&
             i < _currentObjMesh.Parts.Count;
             i++)
        {
            ObjMeshPart part = _currentObjMesh.Parts[i];

            _currentObjMesh.Materials.TryGetValue(
                part.MaterialName,
                out ObjMaterialDefinition? definition);

            Color color =
                definition?.DiffuseColor ?? Colors.LightGray;

            double opacity = Math.Clamp(
                definition?.Opacity ?? 1.0,
                0.0,
                1.0);

            SolidColorBrush brush = new(color)
            {
                Opacity = opacity
            };

            brush.Freeze();

            DiffuseMaterial material = new(brush);
            material.Freeze();

            _currentGeometryModels[i].Material = material;
            _currentGeometryModels[i].BackMaterial = material;
        }

        ModelDetailsText.Text =
            "MATERIAL COLOUR PREVIEW\n\n" +
            "Textures are temporarily hidden.\n" +
            "The original material colours are displayed.\n" +
            "Use Restore Materials to restore the original materials.";

        InspectionText.Text =
            "Material colour preview enabled. Original material definitions remain unchanged.";

        StatusText.Text = "Material colour preview";
    }

    // ============================================================
    // ============================================================
    // TEXTURE CONVERSION
    // ============================================================

    private async void ConvertTextures_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath) || !Directory.Exists(_selectedPath))
        {
            MessageBox.Show("Choose a game project folder first.", "Texture conversion",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var picker = new OpenFileDialog
        {
            Title = "Select texture files to convert",
            InitialDirectory = _selectedPath,
            Multiselect = true,
            Filter = "Supported textures|*.ppm;*.dds;*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.tga|All files|*.*"
        };

        if (picker.ShowDialog(this) != true || picker.FileNames.Length == 0)
            return;

        var folderPicker = new OpenFolderDialog
        {
            Title = "Choose a separate output folder outside the source project",
            FolderName = Path.GetDirectoryName(_selectedPath) ?? _selectedPath
        };

        if (folderPicker.ShowDialog(this) != true)
            return;

        try
        {
            StatusText.Text = "Converting textures to PNG...";
            var converter = new TextureConversionService();
            IReadOnlyList<TextureConversionResult> results =
                await converter.ConvertBatchAsync(
                    picker.FileNames,
                    folderPicker.FolderName,
                    _selectedPath,
                    "PNG");

            int successful = results.Count(result => result.Success);
            int failed = results.Count - successful;
            string details = string.Join(Environment.NewLine,
                results.Select(result =>
                    $"{(result.Success ? "SUCCESS" : "FAILED")}  {Path.GetFileName(result.Source)}  {result.Message}"));

            StatusText.Text = $"Texture conversion complete: {successful} succeeded, {failed} failed.";
            MessageBox.Show(
                $"Converted {successful} of {results.Count} texture(s) to PNG.\n\nOutput: {folderPicker.FolderName}\n\n{details}",
                "Texture conversion",
                MessageBoxButton.OK,
                failed == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Texture conversion cancelled.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Texture conversion failed.";
            MessageBox.Show(ex.Message, "Texture conversion error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ============================================================
    // DEPENDENCY-CLOSED PREPARED ASSET PACKAGE
    // ============================================================

    private void CancelPreparedPackage_Click(object sender, RoutedEventArgs e)
    {
        _preparedPackageCancellation?.Cancel();
        StatusText.Text = "Cancellation requested; finishing the current safe operation...";
    }

    private async void BuildPreparedPackage_Click(object sender, RoutedEventArgs e)
    {
        if (_preparedPackageCancellation is not null)
            return;
        if (string.IsNullOrWhiteSpace(_selectedPath) || !Directory.Exists(_selectedPath))
        {
            MessageBox.Show("Choose a game project folder first.", "Prepared package",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var modelPicker = new OpenFileDialog
        {
            Title = "Select OBJ models to prepare",
            InitialDirectory = _selectedPath,
            Multiselect = true,
            Filter = "Wavefront OBJ models (*.obj)|*.obj|All files (*.*)|*.*"
        };

        if (modelPicker.ShowDialog(this) != true || modelPicker.FileNames.Length == 0)
            return;

        var folderPicker = new OpenFolderDialog
        {
            Title = "Choose a new or empty output folder outside the source project",
            FolderName = Path.GetDirectoryName(_selectedPath) ?? _selectedPath
        };

        if (folderPicker.ShowDialog(this) != true)
            return;

        MeshRepairOptions? repairOptions = null;
        MessageBoxResult repairChoice = MessageBox.Show(
            this,
            "Apply conservative mesh repair before building the package?\n\n" +
            "This can merge duplicate positions, remove unused vertices and degenerate triangles, " +
            "and repair inconsistent face winding. It does not enable mesh simplification.\n\n" +
            "The original game files remain unchanged.",
            "Optional mesh repair",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (repairChoice == MessageBoxResult.Yes)
        {
            repairOptions = new MeshRepairOptions(
                RemoveUnusedVertices: true,
                RemoveDegenerateTriangles: true,
                RepairFaceWinding: true,
                TriangulatePolygons: true,
                QualityPercent: 100,
                PreserveBoundariesAndSharpEdges: true);
        }

        var cancellationSource = new CancellationTokenSource();
        CancellationToken cancellationToken = cancellationSource.Token;
        _preparedPackageCancellation = cancellationSource;
        CancelPreparedPackageButton.IsEnabled = true;
        StatusText.Text = "Starting prepared-package workflow...";

        try
        {
            StatusText.Text = repairOptions is null
                ? $"Preparing {modelPicker.FileNames.Length} model(s) and dependencies..."
                : $"Preparing and repairing {modelPicker.FileNames.Length} model(s) and dependencies...";
            var packageProgress = new Progress<PreparedAssetPackageProgress>(update =>
            {
                StatusText.Text = $"{update.Stage}: {update.CompletedModels}/{update.TotalModels} models";
                FooterText.Text = update.Message;
            });
            var builder = new PreparedAssetPackageBuilder();
            PreparedAssetPackageResult package = await builder.BuildAsync(
                modelPicker.FileNames,
                _selectedPath,
                folderPicker.FolderName,
                cancellationToken: cancellationToken,
                meshRepairOptions: repairOptions,
                progress: packageProgress);

            IReadOnlyList<MeshRepairResult> repairResults =
                package.Repairs ?? Array.Empty<MeshRepairResult>();
            PreparedPackageMeshRepairReportResult? meshRepairReport = null;
            if (repairResults.Count > 0 && repairOptions is not null)
            {
                StatusText.Text = "Writing portable mesh-repair audit report...";
                meshRepairReport = await Task.Run(() =>
                    new PreparedPackageMeshRepairReportService().CreateAndWrite(
                        folderPicker.FolderName, repairResults, repairOptions, cancellationToken),
                    cancellationToken);
            }

            StatusText.Text = "Converting prepared OBJ models to validated intermediate mesh buffers...";
            PreparedPackageMeshConversionResult meshConversion =
                await new PreparedPackageMeshConversionService().ConvertAsync(folderPicker.FolderName, cancellationToken);

            StatusText.Text = "Independently verifying mesh report hashes and PSMB geometry...";
            PreparedPackageMeshConversionVerificationResult meshVerification = await Task.Run(() =>
                new PreparedPackageMeshConversionReportVerifier().Verify(folderPicker.FolderName, cancellationToken),
                cancellationToken);
            if (!meshVerification.IsValid)
                throw new InvalidDataException(
                    "The prepared mesh conversion report failed verification: " +
                    string.Join("; ", meshVerification.Issues));

            StatusText.Text = "Converting every prepared PSMB mesh to verified Xbox 360-oriented vertex/index streams...";
            PreparedPackageVertexStreamBatchResult vertexStreamBatch =
                await new PreparedPackageVertexStreamBatchService().ConvertAsync(
                    folderPicker.FolderName, cancellationToken);

            StatusText.Text =
                $"Verified vertex-stream intermediates: {vertexStreamBatch.ModelsConverted:N0} models, " +
                $"{vertexStreamBatch.TotalVertices:N0} vertices, {vertexStreamBatch.TotalTriangles:N0} triangles.";

            StatusText.Text = "Analyzing mesh bounds, triangle quality, winding, and UV ranges...";
            PreparedPackageMeshQualityResult meshQuality = await Task.Run(() =>
                new PreparedPackageMeshQualityAnalyzer().AnalyzeAndWrite(
                    folderPicker.FolderName, meshConversion, cancellationToken),
                cancellationToken);

            StatusText.Text = "Building and validating the package dependency graph...";
            PreparedPackageDependencyGraphResult dependencyGraph = await Task.Run(() =>
                new PreparedPackageDependencyGraphService().AnalyzeAndWrite(
                    folderPicker.FolderName, cancellationToken),
                cancellationToken);

            StatusText.Text = "Converting package materials and analyzing shader feature requirements...";
            string materialOutputRoot = Path.Combine(
                folderPicker.FolderName, "Xbox360-Preparation", "Materials");
            string[] materialLibraries = await Task.Run(() =>
            {
                const int maximumMaterialLibraries = 256;
                const int maximumScannedEntries = 250_000;
                var pendingDirectories = new Stack<string>();
                var discoveredLibraries = new List<string>();
                pendingDirectories.Push(folderPicker.FolderName);
                int scannedEntries = 0;

                while (pendingDirectories.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string directory = pendingDirectories.Pop();
                    FileSystemPathSafety.RejectReparsePoints(directory, "Prepared package material directory");

                    foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        scannedEntries++;
                        if (scannedEntries > maximumScannedEntries)
                            throw new InvalidDataException(
                                $"Prepared package material scan exceeds the {maximumScannedEntries:N0}-entry safety limit.");

                        FileAttributes attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException(
                                $"Prepared package material scan refuses reparse points: {Path.GetRelativePath(folderPicker.FolderName, entry)}");

                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            string relativeDirectory = Path.GetRelativePath(folderPicker.FolderName, entry);
                            if (!string.Equals(relativeDirectory, "Xbox360-Preparation",
                                    StringComparison.OrdinalIgnoreCase))
                                pendingDirectories.Push(entry);
                            continue;
                        }

                        if (Path.GetExtension(entry).Equals(".mtl", StringComparison.OrdinalIgnoreCase))
                        {
                            discoveredLibraries.Add(entry);
                            if (discoveredLibraries.Count > maximumMaterialLibraries)
                                throw new InvalidDataException(
                                    $"Prepared package contains more than {maximumMaterialLibraries} MTL libraries; material analysis was stopped.");
                        }
                    }
                }

                return discoveredLibraries
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }, cancellationToken);
            var convertedMaterials = new List<ConvertedMaterialDescription>();
            var materialWarnings = new List<string>();
            var materialConverter = new MtlMaterialConversionService();
            foreach (string materialLibrary in materialLibraries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relativeMtl = Path.GetRelativePath(folderPicker.FolderName, materialLibrary);
                string materialManifestPath = Path.Combine(
                    materialOutputRoot, Path.ChangeExtension(relativeMtl, ".material.json"));
                MaterialConversionResult materialResult = await Task.Run(() =>
                    materialConverter.Convert(
                        materialLibrary, materialManifestPath, folderPicker.FolderName, cancellationToken),
                    cancellationToken);
                if (materialResult.MaterialDescriptions is not null)
                    convertedMaterials.AddRange(materialResult.MaterialDescriptions);
                foreach (string warning in materialResult.Warnings)
                {
                    if (materialWarnings.Count >= 10_000) break;
                    materialWarnings.Add(
                        Path.GetRelativePath(folderPicker.FolderName, materialLibrary) + ": " + warning);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            MaterialShaderAnalysisReport shaderAnalysis = await Task.Run(() =>
                new MaterialShaderFeatureAnalyzer().Analyze(convertedMaterials, cancellationToken),
                cancellationToken);
            Directory.CreateDirectory(materialOutputRoot);
            string shaderAnalysisPath = Path.Combine(materialOutputRoot, "shader-feature-analysis.json");
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(shaderAnalysisPath, System.Text.Json.JsonSerializer.Serialize(
                shaderAnalysis, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            string shaderPlanPath = Path.Combine(materialOutputRoot, "shader-translation-plan.json");
            MaterialShaderTranslationPlanResult shaderPlan = await Task.Run(() =>
                new MaterialShaderTranslationPlanner().CreateAndWrite(
                    convertedMaterials, shaderPlanPath, cancellationToken),
                cancellationToken);

            StatusText.Text = "Estimating prepared-package texture and mesh memory budgets...";
            PreparedPackageAssetBudgetResult assetBudget = await Task.Run(() =>
                new PreparedPackageAssetBudgetService().CreateAndWrite(
                    folderPicker.FolderName,
                    meshConversion,
                    CompatibilityProfile.BuiltIns[0],
                    cancellationToken),
                cancellationToken);

            StatusText.Text = "Running structural validation on the prepared package and mesh outputs...";
            ScanReport packageScan = await _analyzer.AnalyzeAsync(folderPicker.FolderName, cancellationToken);
            CompatibilityReport structuralValidation = await Task.Run(() =>
                new CompatibilityAnalyzer().Analyze(
                    packageScan,
                    CompatibilityProfile.BuiltIns[0]));

            string reportDirectory = Path.Combine(folderPicker.FolderName, "PortingStudio-Validation");
            for (int suffix = 2; Directory.Exists(reportDirectory) || File.Exists(reportDirectory); suffix++)
                reportDirectory = Path.Combine(folderPicker.FolderName, $"PortingStudio-Validation-{suffix}");
            string validationJsonPath = Path.Combine(reportDirectory, "validation-report.json");
            string validationHtmlPath = Path.Combine(reportDirectory, "validation-report.html");
            string preparationWarningsPath = Path.Combine(reportDirectory, "preparation-warnings.txt");

            StatusText.Text = "Writing structural validation reports and package manifest...";
            string manifestPath = Path.Combine(
                folderPicker.FolderName,
                "portingstudio-package-manifest.json");
            var packageMetadata = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(reportDirectory);
                CompatibilityReportExporter.ExportJson(structuralValidation, validationJsonPath);
                CompatibilityReportExporter.ExportHtml(structuralValidation, validationHtmlPath);
                PreparedPackageSemanticValidationGateResult semanticValidation =
                    new PreparedPackageSemanticValidationGate().ValidateAndWrite(
                        folderPicker.FolderName, cancellationToken);
                var detailedWarnings = new List<string>();
                detailedWarnings.AddRange(semanticValidation.Validation.Issues
                    .Select(issue => "SEMANTIC VALIDATION: " + issue));
                detailedWarnings.AddRange(package.Warnings.Select(warning => "PACKAGE: " + warning));
                detailedWarnings.AddRange(repairResults.SelectMany(repair =>
                    repair.Warnings.Select(warning =>
                        "MESH REPAIR " + Path.GetRelativePath(folderPicker.FolderName, repair.OutputPath) + ": " + warning)));
                detailedWarnings.AddRange(dependencyGraph.Warnings.Select(warning => "DEPENDENCY GRAPH: " + warning));
                detailedWarnings.AddRange(materialWarnings.Select(warning => "MATERIAL: " + warning));
                detailedWarnings.AddRange(shaderAnalysis.BlockingUnknowns.Select(warning => "SHADER ANALYSIS: " + warning));
                detailedWarnings.AddRange(shaderPlan.Plan.Materials
                    .SelectMany(material => material.ManualReviewItems.Select(warning =>
                        "SHADER PLAN " + material.MaterialName + ": " + warning)));
                detailedWarnings.AddRange(assetBudget.Report.Budget.Warnings.Select(warning => "ASSET BUDGET: " + warning));
                detailedWarnings.AddRange(assetBudget.Report.SkippedTextures.Select(warning => "ASSET BUDGET INVENTORY: " + warning));
                detailedWarnings.AddRange(meshQuality.Report.Files
                    .SelectMany(file => file.Warnings.Select(warning => "MESH QUALITY " + file.SourceRelativePath + ": " + warning)));
                if (materialWarnings.Count >= 10_000)
                    detailedWarnings.Add("MATERIAL: Warning log reached the 10,000-entry safety limit; additional material warnings were omitted.");
                if (detailedWarnings.Count == 0)
                    detailedWarnings.Add("No package or material preparation warnings were reported.");
                File.WriteAllLines(preparationWarningsPath, detailedWarnings);

                if (!semanticValidation.Validation.IsValid)
                {
                    string reportRelativePath = Path.GetRelativePath(
                        folderPicker.FolderName, semanticValidation.ReportPath);
                    throw new InvalidDataException(
                        $"Prepared-package semantic validation found {semanticValidation.Validation.Issues.Count:N0} issue(s). " +
                        $"Review {reportRelativePath}, fix the OBJ/MTL/texture references, and rebuild. " +
                        "No SHA-256 package manifest was created for an invalid package.");
                }

                var manifestService = new PreparedPackageManifestService();
                cancellationToken.ThrowIfCancellationRequested();
                PreparedPackageManifest createdManifest = manifestService.Create(
                    folderPicker.FolderName,
                    manifestPath,
                    _selectedPath,
                    CompatibilityProfile.BuiltIns[0].Name,
                    cancellationToken);
                PreparedPackageVerificationResult checkedPackage =
                    manifestService.Verify(folderPicker.FolderName, manifestPath, cancellationToken);
                return (Manifest: createdManifest, Verification: checkedPackage, SemanticValidation: semanticValidation);
            }, cancellationToken);
            PreparedPackageManifest manifest = packageMetadata.Manifest;
            PreparedPackageVerificationResult verification = packageMetadata.Verification;
            PreparedPackageSemanticValidationGateResult semanticValidation = packageMetadata.SemanticValidation;
            if (!verification.IsValid)
                throw new InvalidDataException(
                    "The prepared package failed its SHA-256 integrity check: " +
                    string.Join("; ", verification.Issues));

            StatusText.Text = $"Prepared and verified package: {package.ModelsPrepared} model(s), {package.FilesWritten} files.";
            InspectionText.Text =
                $"Prepared asset package created. Models: {package.ModelsPrepared}; files: {package.FilesWritten}; " +
                $"triangles: {package.TrianglesWritten:N0}; invalid faces: {package.InvalidFaces}; " +
                $"preparation warnings: {package.Warnings.Count}; shared dependencies deduplicated: {package.SharedDependenciesDeduplicated}. " +
                (repairResults.Count > 0
                    ? $"Conservative mesh repairs: {repairResults.Count} models; {repairResults.Sum(item => item.DuplicateVerticesMerged):N0} duplicate vertices merged; {repairResults.Sum(item => item.UnusedVerticesRemoved):N0} unused vertices removed; {repairResults.Sum(item => item.DegenerateTrianglesRemoved):N0} degenerate triangles removed; {repairResults.Sum(item => item.FacesReoriented):N0} faces reoriented; audit report: {(meshRepairReport is null ? "not written" : Path.GetRelativePath(folderPicker.FolderName, meshRepairReport.OutputPath))}. "
                    : "Mesh repair: not requested. ") +
                $"Validated intermediate meshes: {meshConversion.ModelsConverted}/{meshConversion.ModelsDiscovered}; " +
                $"{meshConversion.TotalSubmeshes:N0} submeshes, {meshConversion.TotalVertices:N0} vertices, {meshConversion.TotalTriangles:N0} triangles. " +
                $"Independent mesh report verification: {meshVerification.FilesVerified} PSMB files verified. " +
                $"Dependency graph: {dependencyGraph.EdgesAnalyzed} edges across {dependencyGraph.ModelsAnalyzed} models and {dependencyGraph.MaterialLibrariesAnalyzed} material libraries; " +
                $"{dependencyGraph.UnresolvedReferences} unresolved references. " +
                $"Semantic validation: {semanticValidation.Validation.ObjFilesChecked} OBJ, {semanticValidation.Validation.MaterialLibrariesChecked} MTL, " +
                $"{semanticValidation.Validation.ReferencesChecked} references, {semanticValidation.Validation.Issues.Count} issues; " +
                $"report: {Path.GetRelativePath(folderPicker.FolderName, semanticValidation.ReportPath)}. " +
                $"Material libraries analyzed: {materialLibraries.Length}; materials: {shaderAnalysis.MaterialsAnalyzed}; " +
                $"shader features identified: {shaderAnalysis.Features.Count}; unresolved material findings: {shaderAnalysis.BlockingUnknowns.Count}; " +
                $"material warnings: {materialWarnings.Count}. " +
                $"SHA-256 manifest: {manifest.FileCount} files, {manifest.TotalBytes:N0} bytes; verified {verification.VerifiedFileCount} files. " +
                $"Structural recheck: {structuralValidation.ValidObjModelCount}/{structuralValidation.ObjModelCount} OBJ models valid; " +
                $"{structuralValidation.MissingMaterialLibraries} missing MTL libraries; " +
                $"{structuralValidation.MissingMaterialTextures} missing texture references; " +
                $"{structuralValidation.WarningCount} warnings, {structuralValidation.CriticalCount} critical findings. " +
                $"Shader translation plan: {shaderPlan.Plan.MaterialsPlanned} materials; {shaderPlan.Plan.MaterialsRequiringManualReview} require manual review. " +
                $"Shader plan: {Path.GetRelativePath(folderPicker.FolderName, shaderPlan.OutputPath)}. " +
                $"Mesh quality: {meshQuality.Report.ModelsInspected} models; {meshQuality.Report.DegenerateTriangles} degenerate, {meshQuality.Report.RepeatedIndexTriangles} repeated-index, {meshQuality.Report.OppositeNormalTriangles} opposite-normal triangles. " +
                $"Mesh quality report: {Path.GetRelativePath(folderPicker.FolderName, meshQuality.OutputPath)}. " +
                $"Asset budget: {assetBudget.Report.TextureCount} supported textures; {assetBudget.Report.SkippedTextureCount} skipped; estimated total {assetBudget.Report.Budget.EstimatedTotalBytes:N0} bytes; projected RGBA8 payload after suggested downscales {assetBudget.Report.Budget.EstimatedTextureRgbaBytesAtRecommendedSizes:N0} bytes (potential savings {assetBudget.Report.Budget.EstimatedPotentialTextureSavingsBytes:N0} bytes; planning only). " +
                $"Budget report: {Path.GetRelativePath(folderPicker.FolderName, assetBudget.OutputPath)}. " +
                "PSMB intermediates passed read-back validation. They remain engine-neutral and are not Xbox 360-native resources.";

            MessageBox.Show(
                $"Prepared {package.ModelsPrepared} model(s) successfully.\n\n" +
                $"Files: {package.FilesWritten}\n" +
                $"Triangles: {package.TrianglesWritten:N0}\n" +
                $"Invalid faces preserved as comments: {package.InvalidFaces}\n" +
                $"Preparation warnings: {package.Warnings.Count}\n" +
                $"Shared dependencies deduplicated: {package.SharedDependenciesDeduplicated}\n" +
                $"Validated PSMB intermediates: {meshConversion.ModelsConverted}/{meshConversion.ModelsDiscovered} models; " +
                $"{meshConversion.TotalTriangles:N0} triangles; read-back validated\n" +
                $"Dependency graph: {dependencyGraph.EdgesAnalyzed} edges; unresolved references: {dependencyGraph.UnresolvedReferences}; " +
                $"graph file: {Path.GetRelativePath(folderPicker.FolderName, dependencyGraph.OutputPath)}\n" +                $"Semantic validation: {semanticValidation.Validation.ObjFilesChecked} OBJ, {semanticValidation.Validation.MaterialLibrariesChecked} MTL, " +
                $"{semanticValidation.Validation.ReferencesChecked} references; report: {Path.GetRelativePath(folderPicker.FolderName, semanticValidation.ReportPath)}\n" +

                $"Material libraries analyzed: {materialLibraries.Length}; materials: {shaderAnalysis.MaterialsAnalyzed}; " +
                $"features: {shaderAnalysis.Features.Count}; unresolved findings: {shaderAnalysis.BlockingUnknowns.Count}\n" +
                $"Material analysis: {Path.GetRelativePath(folderPicker.FolderName, shaderAnalysisPath)}\n" +
                $"Shader translation plan: {shaderPlan.Plan.MaterialsPlanned} materials; {shaderPlan.Plan.MaterialsRequiringManualReview} need review\n" +
                $"Mesh quality: {meshQuality.Report.DegenerateTriangles} degenerate; {meshQuality.Report.RepeatedIndexTriangles} repeated-index; {meshQuality.Report.OppositeNormalTriangles} opposite-normal triangles\n" +
                $"Texture budget: {assetBudget.Report.TextureCount} measured; {assetBudget.Report.SkippedTextureCount} skipped; projected savings {assetBudget.Report.Budget.EstimatedPotentialTextureSavingsBytes:N0} bytes (RGBA8 estimate)\n" +
                $"Manifest: {Path.GetFileName(manifestPath)} (all {verification.VerifiedFileCount} files verified)\n" +
                $"Validation reports: {Path.GetRelativePath(folderPicker.FolderName, validationJsonPath)} and " +
                $"{Path.GetRelativePath(folderPicker.FolderName, validationHtmlPath)}\n" +
                $"Preparation warning log: {Path.GetRelativePath(folderPicker.FolderName, preparationWarningsPath)}\n" +
                $"Structural recheck: {structuralValidation.ValidObjModelCount}/{structuralValidation.ObjModelCount} OBJ models valid; " +
                $"{structuralValidation.MissingMaterialLibraries} missing MTL libraries; " +
                $"{structuralValidation.MissingMaterialTextures} missing textures; " +
                $"{structuralValidation.WarningCount} warnings / {structuralValidation.CriticalCount} critical findings.\n\n" +
                $"Output: {folderPicker.FolderName}\n\n" +
                (package.Warnings.Count == 0 && structuralValidation.WarningCount == 0 && structuralValidation.CriticalCount == 0
                    ? "No preparation/structural warnings were reported. "
                    : "Review the preparation and validation warnings in the reports. ") +
                "The PSMB meshes are validated intermediates only, not native Xbox 360 resources, a game package, or an executable.",
                "Prepared package",
                MessageBoxButton.OK,
                package.Warnings.Count == 0 && structuralValidation.WarningCount == 0 && structuralValidation.CriticalCount == 0
                    ? MessageBoxImage.Information
                    : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Prepared package operation cancelled. Partial output may remain in the selected destination.";
            FooterText.Text = "Review or remove the incomplete output folder before starting another package build.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Prepared package creation failed.";
            MessageBox.Show(ex.Message, "Prepared package error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _preparedPackageCancellation = null;
            CancelPreparedPackageButton.IsEnabled = false;
            cancellationSource.Dispose();
        }
    }

    // PPM AND DDS TEXTURE INSPECTION
    // ============================================================

    private async void InspectPpm_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath))
        {
            MessageBox.Show("Choose and analyze a game folder first.");
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile)
        {
            MessageBox.Show("Select a file from the asset table first.");
            return;
        }

        string extension = selectedFile.Extension ?? string.Empty;
        if (!extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".dds", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".tga", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Select a .ppm, .dds, .png, or .tga texture file.");
            return;
        }

        string fullPath = Path.GetFullPath(Path.Combine(_selectedPath, selectedFile.RelativePath));
        string rootPath = Path.GetFullPath(_selectedPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Selected texture is outside the analyzed project folder.");
            return;
        }

        try
        {
            StatusText.Text = extension.Equals(".dds", StringComparison.OrdinalIgnoreCase)
                ? "Inspecting DDS texture..."
                : extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                    ? "Validating PNG chunks and CRCs..."
                    : extension.Equals(".tga", StringComparison.OrdinalIgnoreCase)
                        ? "Decoding TGA texture..."
                        : "Inspecting PPM texture...";
            TextureDetailsText.Text = "Reading texture data...";

            if (extension.Equals(".dds", StringComparison.OrdinalIgnoreCase))
            {
                DdsTextureInspectionReport dds =
                    await Task.Run(() => new DdsTextureInspector().Inspect(fullPath));

                TexturePreviewImage.Source = null;
                string previewStatus = "Preview unavailable for this DDS format.";
                if (dds.IsBlockCompressed && dds.ArraySize == 1 &&
                    !dds.IsCubeMap && dds.ResourceDimension != "Texture3D")
                {
                    int decodedWidth = dds.Width;
                    int decodedHeight = dds.Height;
                    byte[] rgbaPixels;
                    string decodedFormat;
                    if (dds.PixelFormat.Contains("BC1", StringComparison.OrdinalIgnoreCase))
                    {
                        DdsDecodedTexture decoded =
                            await Task.Run(() => new DdsBc1Decoder().DecodeTopMip(fullPath));
                        decodedWidth = decoded.Width;
                        decodedHeight = decoded.Height;
                        rgbaPixels = decoded.RgbaPixels;
                        decodedFormat = decoded.SourceFormat;
                    }
                    else if (dds.PixelFormat.Contains("BC2", StringComparison.OrdinalIgnoreCase) ||
                             dds.PixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase))
                    {
                        DdsBc23DecodedTexture decoded =
                            await Task.Run(() => new DdsBc23Decoder().DecodeTopMip(fullPath));
                        decodedWidth = decoded.Width;
                        decodedHeight = decoded.Height;
                        rgbaPixels = decoded.RgbaPixels;
                        decodedFormat = decoded.SourceFormat;
                    }
                    else if (dds.PixelFormat.Contains("BC4", StringComparison.OrdinalIgnoreCase) ||
                             dds.PixelFormat.Contains("BC5", StringComparison.OrdinalIgnoreCase))
                    {
                        DdsBc45DecodedTexture decoded =
                            await Task.Run(() => new DdsBc45Decoder().DecodeTopMip(fullPath));
                        decodedWidth = decoded.Width;
                        decodedHeight = decoded.Height;
                        rgbaPixels = decoded.RgbaPixels;
                        decodedFormat = decoded.SourceFormat;
                    }
                    else
                    {
                        rgbaPixels = Array.Empty<byte>();
                        decodedFormat = string.Empty;
                    }

                    if (rgbaPixels.Length > 0)
                    {
                        byte[] bgra = new byte[rgbaPixels.Length];
                        for (int i = 0; i < rgbaPixels.Length; i += 4)
                        {
                            bgra[i] = rgbaPixels[i + 2];
                            bgra[i + 1] = rgbaPixels[i + 1];
                            bgra[i + 2] = rgbaPixels[i];
                            bgra[i + 3] = rgbaPixels[i + 3];
                        }

                        BitmapSource bitmap = BitmapSource.Create(
                            decodedWidth, decodedHeight, 96, 96,
                            PixelFormats.Bgra32, null, bgra, checked(decodedWidth * 4));
                        bitmap.Freeze();
                        TexturePreviewImage.Source = bitmap;
                        previewStatus = $"Top-mip {decodedFormat} preview decoded and displayed. This is not an Xbox 360 Xenos texture conversion.";
                    }
                }

                TexturePreviewPanel.Visibility = Visibility.Visible;
                ModelPreviewPanel.Visibility = Visibility.Collapsed;
                MaterialInspectorPanel.Visibility = Visibility.Collapsed;
                TextureDetailsText.Text =
                    $"DDS TEXTURE: {Path.GetFileName(fullPath)}{Environment.NewLine}" +
                    $"Dimensions: {dds.Width} × {dds.Height}{Environment.NewLine}" +
                    $"Format: {dds.PixelFormat}{Environment.NewLine}" +
                    $"Mip levels: {dds.MipCount}{Environment.NewLine}" +
                    $"DX10 header: {(dds.HasDx10Header ? "yes" : "no")}{Environment.NewLine}" +
                    $"Array size: {dds.ArraySize}{Environment.NewLine}" +
                    $"Resource: {dds.ResourceDimension}{(dds.IsCubeMap ? " cube map" : string.Empty)}{Environment.NewLine}" +
                    $"Block compressed: {(dds.IsBlockCompressed ? "yes" : "no")}{Environment.NewLine}" +
                    $"Estimated payload: {(dds.EstimatedPayloadBytes >= 0 ? FormatBytes(dds.EstimatedPayloadBytes) : "unknown")}{Environment.NewLine}" +
                    $"Warnings: {dds.Warnings.Count}{Environment.NewLine}" +
                    string.Join(Environment.NewLine, dds.Warnings) + Environment.NewLine + Environment.NewLine +
                    previewStatus + Environment.NewLine + dds.CompatibilityAssessment;
                InspectionText.Text = previewStatus;
                StatusText.Text = "DDS inspection complete";
                return;
            }

            if (extension.Equals(".tga", StringComparison.OrdinalIgnoreCase))
            {
                TgaDecodedTexture tga = await Task.Run(() => new TgaTextureDecoder().Decode(fullPath));
                BitmapSource tgaBitmap = BitmapSource.Create(
                    tga.Width, tga.Height, 96, 96, PixelFormats.Bgra32, null,
                    tga.BgraPixels, checked(tga.Width * 4));
                tgaBitmap.Freeze();

                TexturePreviewImage.Source = tgaBitmap;
                TexturePreviewPanel.Visibility = Visibility.Visible;
                ModelPreviewPanel.Visibility = Visibility.Collapsed;
                MaterialInspectorPanel.Visibility = Visibility.Collapsed;
                TextureDetailsText.Text =
                    $"TGA TEXTURE: {Path.GetFileName(fullPath)}{Environment.NewLine}" +
                    $"Dimensions: {tga.Width} × {tga.Height}{Environment.NewLine}" +
                    "Decoded to BGRA32 for preview. The source file was not modified; target-platform texture layout is not implied.";
                InspectionText.Text =
                    $"TGA decoding complete: {tga.Width} × {tga.Height}. Original file was not modified.";
                StatusText.Text = "TGA texture decoded";
                return;
            }

            if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                PngStructuralInspectionReport png =
                    await Task.Run(() => new PngStructuralInspector().Inspect(fullPath));

                TexturePreviewImage.Source = null;
                TexturePreviewPanel.Visibility = Visibility.Visible;
                ModelPreviewPanel.Visibility = Visibility.Collapsed;
                MaterialInspectorPanel.Visibility = Visibility.Collapsed;

                TextureDetailsText.Text =
                    $"PNG TEXTURE: {Path.GetFileName(fullPath)}{Environment.NewLine}" +
                    $"Dimensions: {png.Width} × {png.Height}{Environment.NewLine}" +
                    $"Bit depth: {png.BitDepth}{Environment.NewLine}" +
                    $"Color type: {png.ColorType}{Environment.NewLine}" +
                    $"Interlace method: {png.InterlaceMethod}{Environment.NewLine}" +
                    $"Chunks: {string.Join(", ", png.ChunkTypes)}{Environment.NewLine}" +
                    $"IDAT payload: {FormatBytes(png.IdatPayloadBytes)}{Environment.NewLine}" +
                    $"Warnings: {png.Warnings.Count}{Environment.NewLine}" +
                    string.Join(Environment.NewLine, png.Warnings) + Environment.NewLine + Environment.NewLine +
                    "Chunk CRCs and container structure passed. Compressed image data was not inflated and pixels were not decoded.";

                InspectionText.Text =
                    $"PNG structural inspection complete: {png.Width} × {png.Height}, {png.ChunkCount} chunks, {png.Warnings.Count} warning(s).";
                StatusText.Text = "PNG structural inspection complete";
                return;
            }

            PpmInspectionReport report = await Task.Run(() => _ppmInspector.Inspect(fullPath));
            BitmapSource ppmBitmap = BitmapSource.Create(
                report.Width, report.Height, 96, 96,
                PixelFormats.Rgb24, null, report.RgbPixels, checked(report.Width * 3));
            ppmBitmap.Freeze();

            TexturePreviewImage.Source = ppmBitmap;
            TexturePreviewPanel.Visibility = Visibility.Visible;
            ModelPreviewPanel.Visibility = Visibility.Collapsed;
            MaterialInspectorPanel.Visibility = Visibility.Collapsed;
            TextureDetailsText.Text =
                $"TEXTURE: {Path.GetFileName(fullPath)}{Environment.NewLine}" +
                "Format: P3 ASCII PPM" + Environment.NewLine +
                $"Dimensions: {report.Width} × {report.Height}{Environment.NewLine}" +
                $"Pixels: {report.PixelCount:N0}{Environment.NewLine}" +
                $"Maximum color value: {report.MaxColorValue}{Environment.NewLine}" +
                $"Unique colors: {report.UniqueColors}{Environment.NewLine}" +
                $"Validation: {(report.IsValid ? "PASSED" : "ISSUES FOUND")}";
            InspectionText.Text =
                $"Texture inspection complete: {report.Width} × {report.Height}, {report.UniqueColors} unique colors. Original file was not modified.";
            StatusText.Text = "Texture inspection complete";
        }
        catch (Exception ex)
        {
            TexturePreviewImage.Source = null;
            TextureDetailsText.Text = "Texture inspection failed: " + ex.Message;
            InspectionText.Text = "Texture inspection failed.";
            StatusText.Text = "Texture inspection failed";
            MessageBox.Show(ex.Message, "Texture inspection error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ============================================================
    // TEXTURE STORAGE ESTIMATION
    // ============================================================

    private async void EstimateTextureStorage_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath) || !Directory.Exists(_selectedPath))
        {
            MessageBox.Show("Choose and analyze a game folder first.", "Texture storage estimate",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (FilesGrid.SelectedItem is not FileRecord selectedFile)
        {
            MessageBox.Show("Select a .dds or .ppm texture in the asset table first.",
                "Texture storage estimate", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string extension = selectedFile.Extension ?? string.Empty;
        if (!extension.Equals(".dds", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("The estimator currently accepts DDS and PPM textures.",
                "Texture storage estimate", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string root = Path.GetFullPath(_selectedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(Path.Combine(root, selectedFile.RelativePath));
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Selected texture is outside the analyzed project folder.",
                "Texture storage estimate", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            StatusText.Text = "Estimating texture storage...";
            TextureStorageFormat format;
            bool isVolume = false;
            int depth = 1;
            int width;
            int height;
            int mipCount;
            string textureName = Path.GetFileName(fullPath);

            if (extension.Equals(".dds", StringComparison.OrdinalIgnoreCase))
            {
                DdsTextureInspectionReport dds =
                    await Task.Run(() => new DdsTextureInspector().Inspect(fullPath));
                if (dds.ArraySize != 1 || dds.IsCubeMap)
                    throw new InvalidDataException(
                        "The estimator currently accepts single-surface 2D DDS textures and single-volume 3D DDS textures. Arrays and cube maps need separate accounting.");

                string pixelFormat = dds.PixelFormat ?? string.Empty;
                if (pixelFormat.Contains("BC1", StringComparison.OrdinalIgnoreCase))
                    format = TextureStorageFormat.Bc1;
                else if (pixelFormat.Contains("BC2", StringComparison.OrdinalIgnoreCase))
                    format = TextureStorageFormat.Bc2;
                else if (pixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase))
                    format = TextureStorageFormat.Bc3;
                else if (pixelFormat.Contains("BC4", StringComparison.OrdinalIgnoreCase))
                    format = TextureStorageFormat.Bc4;
                else if (pixelFormat.Contains("BC5", StringComparison.OrdinalIgnoreCase))
                    format = TextureStorageFormat.Bc5;
                else
                    throw new NotSupportedException(
                        $"The current estimator does not map DDS format '{pixelFormat}' to a supported storage format.");

                isVolume = string.Equals(dds.ResourceDimension, "Texture3D", StringComparison.OrdinalIgnoreCase);
                width = dds.Width;
                height = dds.Height;
                depth = dds.Depth;
                mipCount = dds.MipCount;
            }
            else
            {
                PpmInspectionReport ppm =
                    await Task.Run(() => _ppmInspector.Inspect(fullPath));
                width = ppm.Width;
                height = ppm.Height;
                mipCount = 1;
                format = TextureStorageFormat.Rgb8;
            }

            List<string> lines;
            long totalPayloadBytes;
            if (isVolume)
            {
                TextureVolumeStorageEstimate estimate = await Task.Run(
                    () => new TextureVolumeStorageEstimator().Estimate(
                        new TextureVolumeStorageEstimateInput(
                            textureName, width, height, depth, mipCount, format)));
                lines = new List<string>
                {
                    "LINEAR 3D VOLUME STORAGE ESTIMATE",
                    $"Texture: {estimate.Name}",
                    $"Format: {estimate.Format}",
                    $"Base dimensions: {width} × {height} × {depth}",
                    $"Mip levels: {estimate.Mips.Count}",
                    "",
                    "PER-MIP VOLUME PAYLOAD:"
                };
                foreach (TextureVolumeMipStorageEstimate mip in estimate.Mips)
                    lines.Add($"Mip {mip.Level}: {mip.Width} × {mip.Height} × {mip.Depth} — {FormatBytes(mip.LinearPayloadBytes)}");
                totalPayloadBytes = estimate.TotalLinearPayloadBytes;
                lines.Add("");
                lines.Add($"Total linear volume payload: {FormatBytes(totalPayloadBytes)}");
                lines.Add("");
                lines.Add("IMPORTANT LIMITATION:");
                lines.Add(estimate.Limitation);
            }
            else
            {
                TextureStorageEstimate estimate = await Task.Run(
                    () => new TextureStorageEstimator().Estimate(
                        new TextureStorageEstimateInput(textureName, width, height, mipCount, format)));
                lines = new List<string>
                {
                    "LINEAR TEXTURE STORAGE ESTIMATE",
                    $"Texture: {estimate.Name}",
                    $"Format: {estimate.Format}",
                    $"Mip levels: {estimate.Mips.Count}",
                    "",
                    "PER-MIP PAYLOAD:"
                };
                foreach (TextureMipStorageEstimate mip in estimate.Mips)
                    lines.Add($"Mip {mip.Level}: {mip.Width} × {mip.Height} — {FormatBytes(mip.LinearPayloadBytes)}");
                totalPayloadBytes = estimate.TotalLinearPayloadBytes;
                lines.Add("");
                lines.Add($"Total linear payload: {FormatBytes(totalPayloadBytes)}");
                lines.Add("");
                lines.Add("IMPORTANT LIMITATION:");
                lines.Add(estimate.Limitation);
            }

            lines.Add("");
            lines.Add("This is a format payload estimate, not an Xbox 360 allocation size or proof of target compatibility.");

            TextureDetailsText.Text = string.Join(Environment.NewLine, lines);
            TexturePreviewImage.Source = null;
            TexturePreviewPanel.Visibility = Visibility.Visible;
            ModelPreviewPanel.Visibility = Visibility.Collapsed;
            MaterialInspectorPanel.Visibility = Visibility.Collapsed;
            InspectionText.Text =
                $"Linear {(isVolume ? "volume " : string.Empty)}storage estimate complete: {FormatBytes(totalPayloadBytes)}. No source files were modified.";
            StatusText.Text = "Texture storage estimate complete";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Texture storage estimate failed";
            TextureDetailsText.Text = "Texture storage estimate failed: " + ex.Message;
            MessageBox.Show(ex.Message, "Texture storage estimate",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ============================================================
    // MESH STATISTICS FEATURE
    // ============================================================

    private void InitializeMeshStatisticsFeature()
    {
        if (_meshStatisticsButton != null)
            return;

        WrapPanel? toolbar = FindVisualChild<WrapPanel>(ModelPreviewPanel);

        if (toolbar == null)
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(InitializeMeshStatisticsFeature));

            return;
        }

        _meshStatisticsButton = new Button
        {
            Content = "Mesh Statistics",
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(3),
            ToolTip = "Inspect detailed geometry statistics for the loaded OBJ model."
        };

        _meshStatisticsButton.Click += MeshStatistics_Click;

        toolbar.Children.Add(_meshStatisticsButton);
    }


    private void MeshStatistics_Click(object sender, RoutedEventArgs e)
    {
        if (_currentObjMesh == null)
        {
            MessageBox.Show(
                "Load an OBJ model before opening Mesh Statistics.",
                "No model loaded",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        try
        {
            string statistics = BuildMeshStatisticsReport(_currentObjMesh);

            Window statisticsWindow = new()
            {
                Title = "Mesh Statistics - Porting Studio",
                Width = 850,
                Height = 750,
                MinWidth = 600,
                MinHeight = 450,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = new SolidColorBrush(Color.FromRgb(25, 30, 39))
            };

            Grid layout = new();
            layout.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });
            layout.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            layout.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });

            TextBlock heading = new()
            {
                Text = "MESH GEOMETRY STATISTICS",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Margin = new Thickness(18, 18, 18, 12)
            };

            Grid.SetRow(heading, 0);
            layout.Children.Add(heading);

            TextBox reportBox = new()
            {
                Text = statistics,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                Padding = new Thickness(14),
                Margin = new Thickness(18, 0, 18, 12),
                Background = new SolidColorBrush(Color.FromRgb(17, 21, 29)),
                Foreground = new SolidColorBrush(Color.FromRgb(220, 228, 238)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(65, 75, 90))
            };

            Grid.SetRow(reportBox, 1);
            layout.Children.Add(reportBox);

            StackPanel buttons = new()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(18, 0, 18, 18)
            };

            Button copyButton = new()
            {
                Content = "Copy Report",
                Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(4)
            };

            copyButton.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(statistics);
                    StatusText.Text = "Mesh statistics copied to clipboard";
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "Could not copy the report:\n" + ex.Message);
                }
            };

            Button closeButton = new()
            {
                Content = "Close",
                Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(4)
            };

            closeButton.Click += (_, _) => statisticsWindow.Close();

            buttons.Children.Add(copyButton);
            buttons.Children.Add(closeButton);

            Grid.SetRow(buttons, 2);
            layout.Children.Add(buttons);

            statisticsWindow.Content = layout;
            statisticsWindow.ShowDialog();

            StatusText.Text = "Mesh statistics inspected";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Mesh statistics error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static string BuildMeshStatisticsReport(ObjMeshData meshData)
    {
        long displayedVertices = 0;
        long triangleCount = 0;
        long triangleIndexCount = 0;
        long degenerateTriangles = 0;
        long inconsistentWindingEdges = 0;

        List<Point3D> allPositions = new();

        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;

        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;

        List<string> partLines = new();

        for (int partIndex = 0;
             partIndex < meshData.Parts.Count;
             partIndex++)
        {
            ObjMeshPart part = meshData.Parts[partIndex];
            MeshGeometry3D mesh = part.Mesh;

            long partTriangles = mesh.TriangleIndices.Count / 3;
            long partDegenerate = 0;
            int partInconsistentWindingEdges = CountInconsistentWindingEdges(mesh);
            inconsistentWindingEdges += partInconsistentWindingEdges;

            displayedVertices += mesh.Positions.Count;
            triangleIndexCount += mesh.TriangleIndices.Count;
            triangleCount += partTriangles;

            foreach (Point3D position in mesh.Positions)
            {
                allPositions.Add(position);

                minX = Math.Min(minX, position.X);
                minY = Math.Min(minY, position.Y);
                minZ = Math.Min(minZ, position.Z);

                maxX = Math.Max(maxX, position.X);
                maxY = Math.Max(maxY, position.Y);
                maxZ = Math.Max(maxZ, position.Z);
            }

            for (int i = 0;
                 i + 2 < mesh.TriangleIndices.Count;
                 i += 3)
            {
                int indexA = mesh.TriangleIndices[i];
                int indexB = mesh.TriangleIndices[i + 1];
                int indexC = mesh.TriangleIndices[i + 2];

                if (indexA < 0 || indexB < 0 || indexC < 0 ||
                    indexA >= mesh.Positions.Count ||
                    indexB >= mesh.Positions.Count ||
                    indexC >= mesh.Positions.Count)
                {
                    partDegenerate++;
                    continue;
                }

                Point3D a = mesh.Positions[indexA];
                Point3D b = mesh.Positions[indexB];
                Point3D c = mesh.Positions[indexC];

                Vector3D ab = b - a;
                Vector3D ac = c - a;

                Vector3D cross = Vector3D.CrossProduct(ab, ac);

                double areaTwice = cross.Length;

                if (double.IsNaN(areaTwice) ||
                    double.IsInfinity(areaTwice) ||
                    areaTwice <= 0.0000001)
                {
                    partDegenerate++;
                }
            }

            degenerateTriangles += partDegenerate;

            string materialName = string.IsNullOrWhiteSpace(part.MaterialName)
                ? "(unnamed)"
                : part.MaterialName;

            partLines.Add(
                $"  Part {partIndex + 1}: {materialName}\n" +
                $"      Vertices: {mesh.Positions.Count:N0}\n" +
                $"      Triangle indices: {mesh.TriangleIndices.Count:N0}\n" +
                $"      Triangles: {partTriangles:N0}\n" +
                $"      Degenerate triangles: {partDegenerate:N0}\n" +
                $"      Inconsistent winding edges: {partInconsistentWindingEdges:N0}");
        }

        bool hasGeometry = displayedVertices > 0;
        int uniquePositionCount = CountUniquePositionsEuclidean(allPositions, 0.000001);

        double width = hasGeometry ? maxX - minX : 0;
        double height = hasGeometry ? maxY - minY : 0;
        double depth = hasGeometry ? maxZ - minZ : 0;

        List<string> lines = new()
        {
            "MODEL OVERVIEW",
            "==============",
            $"Mesh sections:              {meshData.Parts.Count:N0}",
            $"Displayed vertices:         {displayedVertices:N0}",
            $"Unique vertex positions:    {uniquePositionCount:N0}",
            $"Duplicate positions:        {allPositions.Count - uniquePositionCount:N0}",
            $"Triangle indices:           {triangleIndexCount:N0}",
            $"Triangles:                  {triangleCount:N0}",
            $"Degenerate triangles:       {degenerateTriangles:N0}",
            $"Inconsistent winding edges: {inconsistentWindingEdges:N0}",
            $"Loaded materials:           {meshData.Materials.Count:N0}",
            $"UV coordinates available:   {(meshData.HasTextureCoordinates ? "YES" : "NO")}",
            "",
            "DIMENSIONS",
            "==========",
            $"Width (X):                   {width:0.######}",
            $"Height (Y):                  {height:0.######}",
            $"Depth (Z):                   {depth:0.######}",
            "",
            "BOUNDING BOX",
            "============"
        };

        if (hasGeometry)
        {
            lines.Add($"Minimum:                     ({minX:0.######}, {minY:0.######}, {minZ:0.######})");
            lines.Add($"Maximum:                     ({maxX:0.######}, {maxY:0.######}, {maxZ:0.######})");
            lines.Add($"Center:                      ({(minX + maxX) / 2.0:0.######}, {(minY + maxY) / 2.0:0.######}, {(minZ + maxZ) / 2.0:0.######})");
        }
        else
        {
            lines.Add("No vertex positions are available.");
        }

        lines.Add("");
        lines.Add("MESH PART BREAKDOWN");
        lines.Add("===================");

        lines.AddRange(partLines);

        lines.Add("");
        lines.Add("MATERIAL INVENTORY");
        lines.Add("==================");

        if (meshData.Materials.Count == 0)
        {
            lines.Add("No material definitions were loaded.");
        }
        else
        {
            foreach (KeyValuePair<string, ObjMaterialDefinition> entry
                     in meshData.Materials.OrderBy(
                         item => item.Key,
                         StringComparer.OrdinalIgnoreCase))
            {
                ObjMaterialDefinition material = entry.Value;

                lines.Add($"  {entry.Key}");
                lines.Add($"      Diffuse: {FormatColor(material.DiffuseColor)}");
                lines.Add($"      Opacity: {material.Opacity:P1}");
                lines.Add($"      Shininess: {material.Shininess:0.##}");

                lines.Add(
                    $"      Diffuse texture: " +
                    (string.IsNullOrWhiteSpace(material.DiffuseTexturePath)
                        ? "Not assigned"
                        : material.DiffuseTexturePath));
            }
        }

        lines.Add("");
        lines.Add("GEOMETRY HEALTH");
        lines.Add("===============");

        lines.Add(
            degenerateTriangles == 0
                ? "No degenerate triangles were detected by the geometry check."
                : $"WARNING: {degenerateTriangles:N0} degenerate or invalid triangles were detected.");

        lines.Add(
            triangleCount > 0
                ? "Triangle geometry is available for inspection."
                : "WARNING: No triangles were found.");
        lines.Add(
            inconsistentWindingEdges == 0
                ? "No inconsistent shared-edge winding was detected in the loaded triangle meshes."
                : $"WARNING: {inconsistentWindingEdges:N0} shared edge(s) have inconsistent adjacent triangle winding.");
        lines.Add("Unique-position tolerance: 0.000001 model units (Euclidean distance).");

        lines.Add(
            meshData.HasTextureCoordinates
                ? "The loader reports texture coordinates as available."
                : "WARNING: The loader reports missing or incomplete texture coordinates.");

        lines.Add("");
        lines.Add("LOADER WARNINGS");
        lines.Add("===============");

        if (meshData.Warnings.Count == 0)
        {
            lines.Add("No loader warnings were reported.");
        }
        else
        {
            foreach (string warning in meshData.Warnings)
                lines.Add("  - " + warning);
        }

        lines.Add("");
        lines.Add("NOTES");
        lines.Add("=====");
        lines.Add("- Vertex counts are based on the loaded WPF mesh sections.");
        lines.Add("- Unique positions use the same Euclidean-distance tolerance (0.000001 model units) as the mesh quality analyzer.");
        lines.Add("- Inconsistent winding counts shared edges used in the same direction by exactly two loaded triangles in one mesh part.");
        lines.Add("- Degenerate triangles are identified using triangle area and index validity.");
        lines.Add("- These statistics describe the loaded OBJ geometry, not the final Xbox 360 runtime representation.");
        lines.Add("- The original model and material files are not modified.");

        return string.Join(Environment.NewLine, lines);
    }

    private static int CountInconsistentWindingEdges(MeshGeometry3D mesh)
    {
        var edges = new Dictionary<(int A, int B), (int Count, int DirectionSum)>();

        for (int i = 0; i + 2 < mesh.TriangleIndices.Count; i += 3)
        {
            int a = mesh.TriangleIndices[i];
            int b = mesh.TriangleIndices[i + 1];
            int c = mesh.TriangleIndices[i + 2];

            if (a < 0 || b < 0 || c < 0 ||
                a >= mesh.Positions.Count || b >= mesh.Positions.Count || c >= mesh.Positions.Count)
                continue;

            AddWindingEdge(a, b, edges);
            AddWindingEdge(b, c, edges);
            AddWindingEdge(c, a, edges);
        }

        return edges.Values.Count(edge => edge.Count == 2 && Math.Abs(edge.DirectionSum) == 2);
    }

    private static void AddWindingEdge(
        int start,
        int end,
        Dictionary<(int A, int B), (int Count, int DirectionSum)> edges)
    {
        if (start == end)
            return;

        var key = start < end ? (start, end) : (end, start);
        int direction = start < end ? 1 : -1;

        if (edges.TryGetValue(key, out var current))
            edges[key] = (current.Count + 1, current.DirectionSum + direction);
        else
            edges.Add(key, (1, direction));
    }

    private static int CountUniquePositionsEuclidean(IReadOnlyList<Point3D> positions, double tolerance)
    {
        if (positions.Count == 0)
            return 0;

        if (!double.IsFinite(tolerance) || tolerance <= 0)
            throw new ArgumentOutOfRangeException(nameof(tolerance));

        var buckets = new Dictionary<(double X, double Y, double Z), List<Point3D>>();
        int duplicates = 0;
        int finitePositionCount = 0;
        double toleranceSquared = tolerance * tolerance;

        foreach (Point3D point in positions)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z))
                continue;

            finitePositionCount++;

            var bucket = (Math.Floor(point.X / tolerance), Math.Floor(point.Y / tolerance), Math.Floor(point.Z / tolerance));
            bool duplicate = false;

            for (int dx = -1; dx <= 1 && !duplicate; dx++)
            for (int dy = -1; dy <= 1 && !duplicate; dy++)
            for (int dz = -1; dz <= 1 && !duplicate; dz++)
            {
                var neighbour = (bucket.Item1 + dx, bucket.Item2 + dy, bucket.Item3 + dz);
                if (!buckets.TryGetValue(neighbour, out List<Point3D>? candidates))
                    continue;

                foreach (Point3D candidate in candidates)
                {
                    double x = point.X - candidate.X;
                    double y = point.Y - candidate.Y;
                    double z = point.Z - candidate.Z;
                    if (x * x + y * y + z * z <= toleranceSquared)
                    {
                        duplicate = true;
                        break;
                    }
                }
            }

            if (duplicate)
                duplicates++;

            if (!buckets.TryGetValue(bucket, out List<Point3D>? bucketPoints))
            {
                bucketPoints = new List<Point3D>();
                buckets.Add(bucket, bucketPoints);
            }
            bucketPoints.Add(point);
        }

        return finitePositionCount - duplicates;
    }

    // ============================================================
    // UTILITIES
    // ============================================================

    private static string FormatBytes(long bytes)
    {
        string[] units =
        {
            "B",
            "KB",
            "MB",
            "GB",
            "TB"
        };

        double size = bytes;
        int unitIndex = 0;

        while (size >= 1024.0 &&
               unitIndex < units.Length - 1)
        {
            size /= 1024.0;
            unitIndex++;
        }

        return $"{size:0.##} {units[unitIndex]}";
    }

    // ============================================================
    // JSON REPORT EXPORT
    // ============================================================

    private static void ExportTtGamesReport(TtGamesGameAnalysisReport report)
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PortingStudio",
            "Reports");

        Directory.CreateDirectory(directory);
        string fileName = $"ttgames-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json";
        string path = Path.Combine(directory, fileName);
        string contents = JsonSerializer.Serialize(
            report,
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, contents);
    }

    private static void ExportReport(ScanReport report)
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "PortingStudio",
            "Reports");

        Directory.CreateDirectory(directory);

        string fileName =
            $"scan-{DateTime.Now:yyyyMMdd-HHmmss}.json";

        string path = Path.Combine(directory, fileName);

        string contents = JsonSerializer.Serialize(
            report,
            new JsonSerializerOptions
            {
                WriteIndented = true
            });

        File.WriteAllText(path, contents);
    }
}


