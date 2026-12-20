using Microsoft.Win32;
using PortingStudio.Services;
using System.Text.Json;
using System.Windows;

namespace PortingStudio;

public partial class TtGamesGhGInventoryWindow : Window
{
    private CancellationTokenSource? _cancellation;
    private TtGamesGhGChunkInventory? _lastInventory;
    private bool _busy;
    private bool _closeWhenDone;

    public TtGamesGhGInventoryWindow()
    {
        InitializeComponent();
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "TT Games model resources (*.ghg;*.gsc)|*.ghg;*.gsc|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
            SourceBox.Text = dialog.FileName;
    }

    private async void Inspect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        string source = SourceBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            StatusText.Text = "Choose an existing .GHG or .GSC file.";
            return;
        }

        _lastInventory = null;
        ExportRawPayloadsButton.IsEnabled = false;
        _busy = true;
        bool includeLegacyDx11MeshAf = LegacyMeshAfCheckBox.IsChecked == true;
        bool includeNxgMeshAf = NxgMeshAfCheckBox.IsChecked == true;
        bool includeNuRenderMeshAf = NuRenderMeshAfCheckBox.IsChecked == true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        ReportBox.Clear();
        StatusText.Text = "Reading bounded source bytes, inventorying markers and parsing safe metadata fields...";
        try
        {
            TtGamesGhGChunkInventory result = await Task.Run(
                () => new TtGamesGhGChunkInventoryReader().Read(
                source, cancellation.Token,
                includeLegacyDx11MeshAf: includeLegacyDx11MeshAf,
                includeNxgMeshAf: includeNxgMeshAf,
                includeNuRenderMeshAf: includeNuRenderMeshAf),
                cancellation.Token);
            _lastInventory = result;
            ReportBox.Text = JsonSerializer.Serialize(
                result, new JsonSerializerOptions { WriteIndented = true });
            StatusText.Text =
                $"Inspected {result.SourceBytes:N0} bytes. MESH: {result.MeshChunks.Count}; " +
                $"TXGH: {result.TxghChunks.Count}; IVL5: {result.Ivl5Chunks.Count}; " +
                $"parsed INFO: {result.InfoBlocks.Count}; parsed NTBL: {result.NameTables.Count}; " +
                $"NuRenderMesh layouts: {result.NuRenderMeshBlocks.Count}; " +
                $"legacy DX11 MESH 0xAF candidates parsed: {result.LegacyDx11MeshAfBlocks.Count}; " +
                $"NXG MESH 0xAF candidates parsed: {result.NxgMeshAfBlocks.Count}; " +
                $"other candidate markers: {result.CandidateChunks.Count}. " +
                $"SHA-256: {result.SourceSha256}.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Inspection cancelled. The source file was not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "GHG/GSC inventory failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private async void ExportRawPayloads_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastInventory is not { } inventory)
            return;

        string source = SourceBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Filter = "Raw TT Games payload archive (*.zip)|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(source) + "-raw-payloads.zip"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        StatusText.Text = "Verifying the source SHA-256 and exporting bounded raw buffer ranges...";
        try
        {
            TtGamesRawPayloadExportSummary result = await Task.Run(
                () => TtGamesMeshAfRawPayloadExporter.Export(
                    source, inventory, dialog.FileName, cancellation.Token),
                cancellation.Token);
            StatusText.Text =
                $"Exported {result.PayloadCount:N0} raw payload ranges ({result.PayloadBytes:N0} bytes) to {result.OutputPath}. " +
                $"Source SHA-256: {result.SourceSha256}. Vertex/index values were not decoded.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Raw-payload export cancelled. No partial archive was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Raw-payload export failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private async void ExportIndexDiagnosticReport_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastInventory is not { } inventory)
            return;

        string source = SourceBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Filter = "MESH index diagnostic report (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(source) + "-mesh-index-diagnostics.json"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        StatusText.Text = "Verifying the source SHA-256 and analyzing bounded raw 16-bit MESH part-index windows...";
        try
        {
            TtGamesMeshAfIndexDiagnosticReportSummary result = await Task.Run(
                () => TtGamesMeshAfIndexDiagnosticReportExporter.Export(
                    source, inventory, dialog.FileName, cancellation.Token),
                cancellation.Token);
            StatusText.Text =
                $"Exported {result.PartCount:N0} DX11/NXG part diagnostics / {result.IndexValuesAnalyzed:N0} raw values and " +
                $"{result.NuRenderMeshHypothesisCount:N0} NuRenderMesh index hypotheses to {result.OutputPath}. " +
                $"Warnings: {result.Warnings.Count:N0}. No faces, topology, restart semantics, or index-base adjustments were inferred.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Index diagnostic report export cancelled. No partial report was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Index diagnostic report export failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private async void ExportPointCloud_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastInventory is not { } inventory)
            return;

        string source = SourceBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Filter = "Position-only OBJ point cloud (*.obj)|*.obj",
            DefaultExt = ".obj",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(source) + "-position-point-cloud.obj"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        StatusText.Text = "Verifying the source SHA-256 and extracting position-only part candidates...";
        try
        {
            TtGamesMeshAfPointCloudExportSummary result = await Task.Run(
                () => TtGamesMeshAfPointCloudObjExporter.Export(
                    source, inventory, dialog.FileName, cancellation.Token),
                cancellation.Token);
            StatusText.Text =
                $"Exported {result.PartCount:N0} point-cloud parts / {result.VertexCount:N0} vertices to {result.OutputPath}. " +
                $"Skipped/unsupported parts: {result.Warnings.Count:N0}. No faces or coordinate conversion were applied.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Point-cloud export cancelled. No partial OBJ was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Point-cloud export failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private async void ExportNuRenderMeshBlockSamples_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastInventory is not { } inventory)
            return;

        string source = SourceBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Filter = "Candidate HSEM sample archive (*.zip)|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(source) + "-hsem-candidate-samples.zip"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        StatusText.Text =
            "Verifying the source SHA-256 and packaging bounded candidate HSEM ranges. The size-derived boundaries remain provisional...";
        try
        {
            TtGamesNuRenderMeshBlockSampleSummary result = await Task.Run(
                () => TtGamesNuRenderMeshBlockSampleExporter.Export(
                    source, inventory, dialog.FileName, cancellation.Token),
                cancellation.Token);
            string skippedSummary = result.Warnings.Count == 0
                ? string.Empty
                : $" {result.Warnings.Count:N0} candidate range(s) were skipped; see manifest.json for details.";
            StatusText.Text =
                $"Exported {result.SampleCount:N0} candidate HSEM range(s) ({result.SampleBytes:N0} bytes) to {result.OutputPath}. " +
                "The archive includes inventory.json and manifest.json; candidate boundaries are not certified chunk boundaries." +
                skippedSummary;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Candidate HSEM sample export cancelled. No partial archive was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Candidate HSEM sample export failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private async void ExportTriangleCandidates_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastInventory is not { } inventory)
            return;

        string source = SourceBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Filter = "Provisional triangle candidate OBJ (*.obj)|*.obj",
            DefaultExt = ".obj",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(source) + "-triangle-candidates-preview.obj"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        StatusText.Text =
            "Verifying the source and generating provisional triangle-list previews for each viable index-base hypothesis...";
        try
        {
            TtGamesMeshAfTriangleCandidateObjExportSummary result = await Task.Run(
                () => TtGamesMeshAfTriangleCandidateObjExporter.Export(
                    source, inventory, dialog.FileName, cancellation.Token),
                cancellation.Token);
            StatusText.Text =
                $"Exported {result.CandidatePartCount:N0} candidate part(s), {result.InterpretationCount:N0} index-base interpretation(s), " +
                $"{result.TriangleCount:N0} provisional triangles and {result.VertexCount:N0} vertices to {result.OutputPath}. " +
                $"Warnings: {result.Warnings.Count:N0}. Triangle-list topology and index-base rules remain unverified.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Triangle candidate export cancelled. No partial OBJ was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Triangle candidate export failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private async void ExportAssetScene_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastInventory is not { } inventory)
            return;

        string source = SourceBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Filter = "AssetScene JSON (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(source) + "-provisional-assetscene.json"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        StatusText.Text =
            "Verifying the source SHA-256, building separate provisional meshes for competing index-base hypotheses, and validating the AssetScene...";
        try
        {
            TtGamesMeshAfAssetSceneImportResult result = await Task.Run(
                () => TtGamesMeshAfAssetSceneAdapter.ExportFromInventory(
                    source, inventory, dialog.FileName, cancellationToken: cancellation.Token),
                cancellation.Token);
            StatusText.Text =
                $"Exported a structurally validated AssetScene with {result.Scene.Meshes.Count:N0} provisional mesh hypothesis(es) " +
                $"from {result.CandidatePartCount:N0} candidate part(s) to {dialog.FileName}. " +
                $"Warnings: {result.Warnings.Count:N0}. Provenance confidence remains Hypothesis; no retail geometry or Xbox 360 readiness is claimed.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Provisional AssetScene export cancelled. No partial JSON was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Provisional AssetScene export failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private async void ExportNuRenderMeshPointCloud_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastInventory is not { } inventory)
            return;

        string source = SourceBox.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Filter = "NuRenderMesh position-only OBJ point cloud (*.obj)|*.obj",
            DefaultExt = ".obj",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileNameWithoutExtension(source) + "-nure-render-mesh-position-cloud.obj"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        StatusText.Text = "Verifying the source SHA-256 and decoding supported NuRenderMesh Position/Float3/Float4 buffers...";
        try
        {
            TtGamesMeshAfPointCloudExportSummary result = await Task.Run(
                () => TtGamesNuRenderMeshPointCloudObjExporter.Export(
                    source, inventory, dialog.FileName, cancellation.Token),
                cancellation.Token);
            StatusText.Text =
                $"Exported {result.PartCount:N0} NuRenderMesh point-cloud buffers / {result.VertexCount:N0} vertices to {result.OutputPath}. " +
                $"Skipped/unsupported buffers: {result.Warnings.Count:N0}. No faces, index decoding, or coordinate conversion were applied.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "NuRenderMesh point-cloud export cancelled. No partial OBJ was published.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "NuRenderMesh point-cloud export failed: " + ex.Message;
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _busy = false;
            SetBusy(false);
            if (_closeWhenDone)
                Close();
        }
    }

    private void SourceBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        InvalidateInventory();

    private void InspectionOptions_Changed(object sender, RoutedEventArgs e) =>
        InvalidateInventory();

    private void InvalidateInventory()
    {
        if (_busy)
            return;
        bool hadInventory = _lastInventory is not null;
        _lastInventory = null;
        ExportRawPayloadsButton.IsEnabled = false;
        ExportIndexDiagnosticReportButton.IsEnabled = false;
        ExportNuRenderMeshBlockSamplesButton.IsEnabled = false;
        ExportPointCloudButton.IsEnabled = false;
        ExportNuRenderMeshPointCloudButton.IsEnabled = false;
        ExportTriangleCandidatesButton.IsEnabled = false;
        ExportAssetSceneButton.IsEnabled = false;
        if (hadInventory)
            StatusText.Text = "Source or parser options changed. Inspect again before exporting raw buffers or point clouds.";
    }

    private static bool HasRawPayloads(TtGamesGhGChunkInventory inventory) =>
        inventory.NuRenderMeshBlocks.Any(block =>
            block.VertexBuffers.Any(buffer => buffer.DataLength > 0) ||
            block.IndexBuffers.Any(buffer => buffer.DataLength > 0)) ||
        inventory.LegacyDx11MeshAfBlocks.Any(observation =>
            observation.Summary is { } summary &&
            (summary.VertexLists.Any(buffer => buffer.DataLength > 0) ||
             summary.IndexLists.Any(buffer => buffer.DataLength > 0) ||
             summary.Parts.Any(part => part.RelativePositionLength > 0))) ||
        inventory.NxgMeshAfBlocks.Any(observation =>
            observation.Summary is { } summary &&
            (summary.VertexLists.Any(buffer => buffer.DataLength > 0) ||
             summary.IndexLists.Any(buffer => buffer.DataLength > 0) ||
             summary.Parts.Any(part => part.RelativePositionLength > 0)));

    private static bool HasIndexDiagnosticCandidates(TtGamesGhGChunkInventory inventory) =>
        inventory.LegacyDx11MeshAfBlocks.Any(observation =>
            observation.Summary is { Parts.Count: > 0 }) ||
        inventory.NxgMeshAfBlocks.Any(observation =>
            observation.Summary is { Parts.Count: > 0 }) ||
        inventory.NuRenderMeshBlocks.Count > 0;

    private static bool HasPointCloudCandidates(TtGamesGhGChunkInventory inventory) =>
        inventory.LegacyDx11MeshAfBlocks.Any(observation =>
            observation.Summary is { } summary &&
            summary.Parts.Any(part =>
                part.VertexCount > 0 &&
                part.VertexListIds.Any(id => summary.VertexLists.Any(
                    list => list.Id == id && list.Attributes.Any(attribute => attribute.Semantic == 0 && attribute.Type == 3))) &&
                summary.IndexLists.Any(list => list.Id == part.IndexListId))) ||
        inventory.NxgMeshAfBlocks.Any(observation =>
            observation.Summary is { } summary &&
            summary.Parts.Any(part =>
                part.VertexCount > 0 &&
                part.VertexLists.Any(reference => summary.VertexLists.Any(
                    list => list.Id == reference.Id && list.Attributes.Any(attribute => attribute.Semantic == 0 && attribute.Type == 3))) &&
                summary.IndexLists.Any(list => list.Id == part.IndexListId)));

    private static bool HasTriangleCandidateParts(TtGamesGhGChunkInventory inventory) =>
        inventory.LegacyDx11MeshAfBlocks.Any(observation =>
            observation.Summary is { } summary &&
            summary.Parts.Any(part =>
                part.VertexCount > 0 && part.IndexCount >= 3 && part.IndexCount % 3 == 0 &&
                part.VertexListIds.Any(id => summary.VertexLists.Any(
                    list => list.Id == id && list.Attributes.Any(attribute =>
                        attribute.Semantic == 0 && attribute.Type == 3 && attribute.SizeBytes == 12))) &&
                summary.IndexLists.Any(list => list.Id == part.IndexListId))) ||
        inventory.NxgMeshAfBlocks.Any(observation =>
            observation.Summary is { } summary &&
            summary.Parts.Any(part =>
                part.VertexCount > 0 && part.IndexCount >= 3 && part.IndexCount % 3 == 0 &&
                part.VertexLists.Any(reference => summary.VertexLists.Any(
                    list => list.Id == reference.Id && list.Attributes.Any(attribute =>
                        attribute.Semantic == 0 && attribute.Type == 3 && attribute.SizeBytes == 12))) &&
                summary.IndexLists.Any(list => list.Id == part.IndexListId)));

    private static bool HasNuRenderMeshBlockSampleCandidates(TtGamesGhGChunkInventory inventory) =>
        inventory.NuRenderMeshBlocks.Any(block =>
            block.MarkerOffset >= 4 &&
            block.OuterBlockSize >= 12 &&
            (long)block.OuterBlockSize + 4 <= TtGamesNuRenderMeshBlockSampleExporter.MaximumSampleBlockBytes &&
            block.MarkerOffset <= inventory.SourceBytes &&
            (long)block.OuterBlockSize <= inventory.SourceBytes - block.MarkerOffset) ||
        inventory.MeshChunks.Any(chunk =>
            chunk.FourCc == "MESH" && chunk.Version >= 0xAD);

    private static bool HasNuRenderMeshPointCloudCandidates(TtGamesGhGChunkInventory inventory) =>
        inventory.NuRenderMeshBlocks.Any(block =>
            block.VertexBuffers.Any(buffer =>
                buffer.VertexCount > 0 &&
                buffer.Attributes.Count(attribute => attribute.Semantic == 0) == 1 &&
                buffer.Attributes.Any(attribute => attribute.Semantic == 0 &&
                    ((attribute.Type == 3 && attribute.SizeBytes == 12) ||
                     (attribute.Type == 4 && attribute.SizeBytes == 16)) &&
                    attribute.Offset <= buffer.Stride - attribute.SizeBytes)));

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cancellation?.Cancel();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_busy)
        {
            _closeWhenDone = true;
            _cancellation?.Cancel();
            e.Cancel = true;
            StatusText.Text = "Cancelling the active operation. The window will close when it stops.";
        }
    }

    private void SetBusy(bool busy)
    {
        SourceBox.IsEnabled = !busy;
        LegacyMeshAfCheckBox.IsEnabled = !busy;
        NxgMeshAfCheckBox.IsEnabled = !busy;
        NuRenderMeshAfCheckBox.IsEnabled = !busy;
        ExportRawPayloadsButton.IsEnabled =
            !busy && _lastInventory is not null && HasRawPayloads(_lastInventory);
        ExportIndexDiagnosticReportButton.IsEnabled =
            !busy && _lastInventory is not null && HasIndexDiagnosticCandidates(_lastInventory);
        ExportNuRenderMeshBlockSamplesButton.IsEnabled =
            !busy && _lastInventory is not null && HasNuRenderMeshBlockSampleCandidates(_lastInventory);
        ExportPointCloudButton.IsEnabled =
            !busy && _lastInventory is not null && HasPointCloudCandidates(_lastInventory);
        ExportNuRenderMeshPointCloudButton.IsEnabled =
            !busy && _lastInventory is not null && HasNuRenderMeshPointCloudCandidates(_lastInventory);
        ExportTriangleCandidatesButton.IsEnabled =
            !busy && _lastInventory is not null && HasTriangleCandidateParts(_lastInventory);
        ExportAssetSceneButton.IsEnabled =
            !busy && _lastInventory is not null && HasTriangleCandidateParts(_lastInventory);
        CancelButton.IsEnabled = busy;
    }
}
