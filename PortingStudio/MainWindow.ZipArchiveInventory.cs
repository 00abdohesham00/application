using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using PortingStudio.Services;
using System.Windows;

namespace PortingStudio;

public partial class MainWindow
{
    private CancellationTokenSource? _zipInventoryCancellation;

    private async void InspectZipArchive_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select an authorized ZIP archive to inventory", Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != true || _zipInventoryCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Inspecting ZIP archive directory...";
            FooterText.Text = "Reading ZIP central-directory metadata only. No entry is extracted or decompressed.";
            ZipArchiveInventoryReport report = await Task.Run(() => new ZipArchiveInventoryService().Inspect(dialog.FileName, token), token);
            token.ThrowIfCancellationRequested();
            ShowZipInventoryReport(report, "ZIP archive inventory");
        }
        catch (OperationCanceledException) { StatusText.Text = "ZIP inventory cancelled"; FooterText.Text = "The archive was not modified; no entries were extracted."; }
        catch (Exception ex) { StatusText.Text = "ZIP inventory failed"; MessageBox.Show(this, ex.Message, "ZIP inventory error", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private async void SaveZipInventoryReport_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select an authorized ZIP archive to inventory and save",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;

        var saveDialog = new SaveFileDialog
        {
            Title = "Save ZIP inventory report",
            Filter = "ZIP inventory JSON report (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = Path.GetFileNameWithoutExtension(archiveDialog.FileName) + ".zip-inventory.json"
        };
        if (saveDialog.ShowDialog(this) != true) return;
        if (File.Exists(saveDialog.FileName) || Directory.Exists(saveDialog.FileName))
        {
            MessageBox.Show(this, "The report destination already exists. Choose a new filename; existing reports are never overwritten.",
                "ZIP inventory report", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.Equals(Path.GetFullPath(saveDialog.FileName), Path.GetFullPath(archiveDialog.FileName), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "The report destination must not be the source archive.", "ZIP inventory report",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Creating ZIP inventory report...";
            FooterText.Text = "Inspecting central-directory metadata, fingerprinting the source archive, and atomically saving JSON.";
            ZipArchiveInventoryReport report = await Task.Run(() =>
            {
                var inventoryService = new ZipArchiveInventoryService();
                ZipArchiveInventoryReport inspected = inventoryService.Inspect(archiveDialog.FileName, token);
                token.ThrowIfCancellationRequested();
                new ZipArchiveInventoryReportFileService().WriteAtomic(saveDialog.FileName, archiveDialog.FileName, inspected, token);
                return inspected;
            }, token);
            token.ThrowIfCancellationRequested();
            ShowZipInventoryReport(report, "ZIP inventory report saved");
            FooterText.Text = $"Saved {saveDialog.FileName}. The source archive was not modified; no entries were extracted.";
            MessageBox.Show(this,
                $"Inventory report saved successfully.\n\nReport: {saveDialog.FileName}\nEntries: {report.EntryCount:N0}\nExtension-only asset candidates: {report.AssetCandidates.Count:N0}\n\nCandidate classification is based on filenames only; payload signatures were not checked.",
                "ZIP inventory report saved", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) { StatusText.Text = "ZIP report creation cancelled"; FooterText.Text = "The source archive was not modified; an incomplete report was not published."; }
        catch (Exception ex) { StatusText.Text = "ZIP report creation failed"; MessageBox.Show(this, ex.Message, "ZIP inventory report error", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private async void VerifySavedZipInventoryReport_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var reportDialog = new OpenFileDialog
        {
            Title = "Select a saved ZIP inventory JSON report",
            Filter = "ZIP inventory reports (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (reportDialog.ShowDialog(this) != true) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select the original ZIP archive to verify against the saved report",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Verifying saved ZIP inventory report...";
            FooterText.Text = "Checking report schema, source SHA-256, and a fresh central-directory inventory.";
            ZipArchiveInventoryReport verified = await Task.Run(
                () => new ZipArchiveInventoryReportFileService().VerifyAgainstArchive(reportDialog.FileName, archiveDialog.FileName, token), token);
            token.ThrowIfCancellationRequested();
            ShowZipInventoryReport(verified, "Saved ZIP inventory report verified");
            StatusText.Text = "ZIP inventory report verified against source archive";
            FooterText.Text = "The saved report matches the selected archive's SHA-256 fingerprint and freshly inspected central-directory metadata. No entries were extracted.";
            MessageBox.Show(this,
                $"Verification succeeded.\n\nReport: {reportDialog.FileName}\nArchive: {archiveDialog.FileName}\nEntries revalidated: {verified.EntryCount:N0}\nExtension-only asset candidates: {verified.AssetCandidates.Count:N0}\n\nThe archive was read-only; no payloads were extracted or signature-verified.",
                "ZIP inventory verification", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) { StatusText.Text = "ZIP report verification cancelled"; FooterText.Text = "No archive entries were extracted."; }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP report verification failed";
            FooterText.Text = "The saved report could not be confirmed against the selected source archive.";
            MessageBox.Show(this, ex.Message, "ZIP inventory verification failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private void ShowZipInventoryReport(ZipArchiveInventoryReport report, string heading)
    {
        string[] issues = report.Entries.Where(item => !item.IsPathSafe || item.IsSymbolicLink || item.IsDuplicatePath ||
            item.UncompressedBytes > ZipArchiveInventoryService.MaximumEntryUncompressedBytes)
            .Take(20).Select(item => $"{item.OriginalPath}: {item.Assessment}").ToArray();
        string[] candidates = report.AssetCandidates.Take(30).Select(item =>
            $"{item.AssetFamily}: {item.ArchivePath} ({item.Extension}, {item.DeclaredBytes:N0} bytes; extension candidate only)").ToArray();
        string details = string.Join(Environment.NewLine, new[]
        {
            $"Archive: {report.ArchivePath}",
            $"Entries: {report.EntryCount:N0} ({report.FileCount:N0} files, {report.DirectoryCount:N0} directories)",
            $"Declared uncompressed bytes: {report.DeclaredUncompressedBytes:N0}",
            $"Unsafe paths: {report.UnsafePathCount:N0}; symlinks: {report.SymbolicLinkCount:N0}; duplicates: {report.DuplicatePathCount:N0}; file/directory conflicts: {report.PathConflictCount:N0}",
            $"High expansion ratios: {report.HighExpansionRatioCount:N0}",
            $"Potential asset files by extension: {report.AssetCandidates.Count:N0}",
            "", "Asset candidates (not signature-verified):",
            candidates.Length == 0 ? "No recognized asset filename extensions were found." : string.Join(Environment.NewLine, candidates), "",
            report.IsSafeToExtractAsListed ? "Path/metadata checks passed. This does not guarantee every payload is valid or safe to decode." : "CAUTION: archive failed conservative inventory checks. Do not extract it using an unrestricted workflow.",
            "", "Findings:", issues.Length == 0 ? "No path or link issues were found." : string.Join(Environment.NewLine, issues),
            "", "No archive entry payload was read, verified, or extracted."
        });
        InspectionText.Text = details;
        StatusText.Text = report.IsSafeToExtractAsListed ? $"{heading} — metadata checks passed" : $"{heading} — review safety findings";
        FooterText.Text = $"Inspected {report.EntryCount:N0} central-directory entries without modifying the archive.";
        MessageBox.Show(this, details, heading, MessageBoxButton.OK,
            report.IsSafeToExtractAsListed ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void ExportZipAssetCandidates_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select an authorized ZIP archive for candidate export",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;

        var folderDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for a new ZIP candidate export directory",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true) return;
        string destination = Path.Combine(folderDialog.FolderName,
            Path.GetFileNameWithoutExtension(archiveDialog.FileName) + ".asset-candidates");
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            MessageBox.Show(this, $"The export directory already exists and will not be overwritten:\n{destination}",
                "ZIP candidate export", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Exporting ZIP asset candidates...";
            FooterText.Text = "Revalidating archive safety, copying bounded candidate bytes, hashing outputs, and staging a manifest.";
            ZipArchiveCandidateExportManifest manifest = await Task.Run(
                () => new ZipArchiveCandidateExportService().ExportCandidates(archiveDialog.FileName, destination, token), token);
            token.ThrowIfCancellationRequested();
            string summary =
                "ZIP CANDIDATE EXPORT COMPLETE\n\n" +
                $"Source: {archiveDialog.FileName}\n" +
                $"Output: {destination}\n" +
                $"Files copied: {manifest.ExportedFileCount:N0}\n" +
                $"Bytes copied: {manifest.ExportedBytes:N0}\n" +
                $"Source SHA-256: {manifest.SourceArchiveSha256}\n\n" +
                "Each exported file has a SHA-256 entry in candidate-export-manifest.json. " +
                "The files were copied from ZIP entries after path and size checks. Their extensions are only candidate classifications; file signatures, formats, and asset semantics were not verified. " +
                "No native Xbox 360 conversion was performed.";
            InspectionText.Text = summary;
            StatusText.Text = "ZIP candidate export complete; payload formats remain unverified";
            FooterText.Text = $"Published {manifest.ExportedFileCount:N0} files to {destination}; source archive unchanged.";
            MessageBox.Show(this, summary, "ZIP candidate export", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "ZIP candidate export cancelled";
            FooterText.Text = "Staged files were discarded; the source archive was not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP candidate export failed";
            FooterText.Text = "No incomplete export directory was published.";
            MessageBox.Show(this, ex.Message, "ZIP candidate export failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private async void PackageZipDdsCandidates_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var folderDialog = new OpenFolderDialog
        {
            Title = "Select a verified ZIP candidate export directory",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select the original ZIP archive for provenance verification",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;
        var outputParentDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for a new DDS Xenos mip-package output directory",
            Multiselect = false
        };
        if (outputParentDialog.ShowDialog(this) != true) return;

        string destination = Path.Combine(outputParentDialog.FolderName,
            Path.GetFileName(folderDialog.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) +
            ".dds-xenos-mip-output");
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            MessageBox.Show(this, $"The output directory already exists and will not be overwritten:\n{destination}",
                "ZIP DDS mip packaging", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Packaging verified ZIP DDS candidates...";
            FooterText.Text = "Verifying archive provenance and DDS signatures, building complete supported BC mip chains, and replay-verifying each Xenos-tiled package.";
            ZipArchiveDdsCandidateMipPackageManifest report = await Task.Run(
                () => new ZipArchiveDdsCandidateMipPackageService().BuildVerifiedCandidatesAsync(
                    folderDialog.FolderName, archiveDialog.FileName, destination, token), token);
            token.ThrowIfCancellationRequested();

            string[] outputs = report.Items.Select(item =>
                item.PackageVerificationPassed
                    ? $"{item.ArchivePath} -> {item.OutputPackageDirectory} | {item.PixelFormat} {item.Width}x{item.Height} | {item.MipCount:N0} mips | {item.TotalTiledBytes:N0} bytes | source replay passed | AssetScene: {(item.AssetSceneValidationPassed ? item.OutputAssetScenePath : item.AssetSceneFailure ?? "not imported")}"
                    : $"{item.ArchivePath} | PACKAGE NOT VERIFIED | {item.Failure ?? "DDS structural or package verification failed"} | AssetScene: {(item.AssetSceneValidationPassed ? item.OutputAssetScenePath : item.AssetSceneFailure ?? "not imported")}").ToArray();
            string summary = string.Join(Environment.NewLine, new[]
            {
                "VERIFIED ZIP DDS XENOS MIP PACKAGES",
                "",
                $"Source archive: {archiveDialog.FileName}",
                $"Output directory: {destination}",
                $"DDS content-signature candidates: {report.DdsCandidatesFound:N0}",
                $"Packages verified against exported DDS sources: {report.PackagesVerified:N0}",
                $"Typed AssetScene texture imports validated: {report.AssetSceneImportsPassed:N0}",
                $"Mip levels packaged: {report.MipsPackaged:N0}",
                $"Total tiled payload bytes: {report.TotalTiledBytes:N0}",
                "",
                "Per-file results:",
                outputs.Length == 0 ? "No DDS candidates were packaged." : string.Join(Environment.NewLine, outputs),
                "",
                "Each supported DDS candidate can produce both a typed AssetScene texture (linear compressed mip bytes with unknown color/alpha semantics preserved) and independently hashed BC1/BC2/BC3/BC5 Xenos-tiled mip payloads. These are intermediate assets, not native Xbox 360 XPR/XG resources. Unsupported formats, signed BC4/BC5, cubemaps, arrays and volume textures are rejected rather than guessed.",
                "",
                $"Conversion evidence: {Path.Combine(destination, ZipArchiveDdsCandidateMipPackageService.ManifestFileName)}"
            });
            InspectionText.Text = summary;
            StatusText.Text = "ZIP DDS Xenos mip packaging complete";
            FooterText.Text = $"Verified {report.PackagesVerified:N0}/{report.DdsCandidatesFound:N0} Xenos packages; AssetScene textures validated for {report.AssetSceneImportsPassed:N0}; {report.MipsPackaged:N0} mip levels packaged.";
            MessageBox.Show(this, summary, "ZIP DDS Xenos mip packaging", MessageBoxButton.OK,
                report.PackagesVerified == report.DdsCandidatesFound &&
                report.AssetSceneImportsPassed == report.DdsCandidatesFound
                    ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "ZIP DDS Xenos mip packaging cancelled";
            FooterText.Text = "Incomplete staging output was discarded; source archive and candidate export were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP DDS Xenos mip packaging failed";
            FooterText.Text = "No incomplete package directory was published.";
            MessageBox.Show(this, ex.Message, "ZIP DDS Xenos mip packaging failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private async void ConvertZipObjCandidates_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var folderDialog = new OpenFolderDialog
        {
            Title = "Select a verified ZIP candidate export directory",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select the original ZIP archive for provenance verification",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;
        var outputParentDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for a new OBJ-to-PSMB output directory",
            Multiselect = false
        };
        if (outputParentDialog.ShowDialog(this) != true) return;

        string destination = Path.Combine(outputParentDialog.FolderName,
            Path.GetFileName(folderDialog.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) +
            ".obj-psmb-output");
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            MessageBox.Show(this, $"The output directory already exists and will not be overwritten:\n{destination}",
                "ZIP OBJ conversion", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Converting verified ZIP OBJ candidates...";
            FooterText.Text = "Rechecking export provenance, importing bounded OBJ/MTL geometry and supported diffuse images, and validating PSMB intermediates with the production reader.";
            ZipArchiveObjCandidateConversionManifest report = await Task.Run(
                () => new ZipArchiveObjCandidateConversionService().ConvertVerifiedCandidates(
                    folderDialog.FolderName, archiveDialog.FileName, destination, cancellationToken: token), token);
            token.ThrowIfCancellationRequested();

            string[] outputs = report.Items.Select(item =>
                item.PsmbProductionReaderValidationPassed
                    ? $"{item.ArchivePath} -> {item.OutputPsmbPath} | {item.VerticesWritten:N0} vertices, {item.TrianglesWritten:N0} triangles | {item.MaterialsImported:N0} materials, {item.TexturesImported:N0} textures | AssetScene: {(item.AssetSceneValidationPassed ? item.OutputAssetScenePath : item.AssetSceneFailure ?? "not imported")}"
                    : $"{item.ArchivePath} | PSMB NOT VERIFIED | {item.PsmbFailure ?? "production-reader validation failed"} | AssetScene: {(item.AssetSceneValidationPassed ? item.OutputAssetScenePath : item.AssetSceneFailure ?? "not imported")}").ToArray();
            string summary = string.Join(Environment.NewLine, new[]
            {
                "VERIFIED ZIP OBJ CANDIDATE CONVERSION",
                "",
                $"Source archive: {archiveDialog.FileName}",
                $"Output directory: {destination}",
                $"Extension-only OBJ candidates: {report.ObjCandidatesFound:N0}",
                $"PSMB outputs passed production-reader and typed read-back validation: {report.PsmbConversionsPassed:N0}",
                $"Typed AssetScene imports passed validation: {report.AssetSceneImportsPassed:N0}",
                $"Meshes imported: {report.MeshesImported:N0}",
                $"Vertices: {report.VerticesWritten:N0}",
                $"Triangles: {report.TrianglesWritten:N0}",
                $"MTL materials imported: {report.MaterialsImported:N0}",
                $"Diffuse texture images imported: {report.TexturesImported:N0}",
                "",
                "Per-file results:",
                outputs.Length == 0 ? "No OBJ candidates were converted." : string.Join(Environment.NewLine, outputs),
                "",
                "OBJ and MTL have no identifying content signature in this workflow; the .obj extension only selects a candidate for bounded parsing. Coordinate convention remains unknown and is recorded as such. PSMB is an application-defined intermediate, not a native Xbox 360 mesh/material resource. The AssetScene retains supported MTL diffuse parameters and decoded diffuse images; unsupported MTL features and material-library file identity are reported as losses.",
                "",
                $"Conversion evidence: {Path.Combine(destination, ZipArchiveObjCandidateConversionService.ManifestFileName)}"
            });
            InspectionText.Text = summary;
            StatusText.Text = "ZIP OBJ candidate conversion complete";
            FooterText.Text = $"Converted {report.PsmbConversionsPassed:N0}/{report.ObjCandidatesFound:N0} OBJ candidates; AssetScene validated for {report.AssetSceneImportsPassed:N0}; imported {report.MaterialsImported:N0} materials and {report.TexturesImported:N0} textures.";
            MessageBox.Show(this, summary, "ZIP OBJ candidate conversion", MessageBoxButton.OK,
                report.PsmbConversionsPassed == report.ObjCandidatesFound &&
                report.AssetSceneImportsPassed == report.ObjCandidatesFound
                    ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "ZIP OBJ candidate conversion cancelled";
            FooterText.Text = "Incomplete staging output was discarded; source archive and candidate export were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP OBJ candidate conversion failed";
            FooterText.Text = "No incomplete conversion directory was published.";
            MessageBox.Show(this, ex.Message, "ZIP OBJ candidate conversion failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private async void ConvertZipGlbCandidates_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var folderDialog = new OpenFolderDialog
        {
            Title = "Select a verified ZIP candidate export directory",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select the original ZIP archive for provenance verification",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;
        var outputParentDialog = new OpenFolderDialog
        {
            Title = "Choose the parent folder for a new GLB-to-PSMB output directory",
            Multiselect = false
        };
        if (outputParentDialog.ShowDialog(this) != true) return;

        string destination = Path.Combine(outputParentDialog.FolderName,
            Path.GetFileName(folderDialog.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) +
            ".glb-psmb-output");
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            MessageBox.Show(this, $"The output directory already exists and will not be overwritten:\n{destination}",
                "ZIP GLB conversion", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Converting verified ZIP GLB candidates...";
            FooterText.Text = "Rechecking export provenance, validating GLB structure, producing read-back-verified PSMB, and importing typed AssetScene documents.";
            ZipArchiveGlbCandidateConversionManifest report = await Task.Run(
                () => new ZipArchiveGlbCandidateConversionService().ConvertVerifiedCandidates(
                    folderDialog.FolderName, archiveDialog.FileName, destination, token), token);
            token.ThrowIfCancellationRequested();

            string[] outputs = report.Items.Select(item =>
                item.PsmbProductionReaderValidationPassed
                    ? $"{item.ArchivePath} -> {item.OutputPsmbPath} | {item.VerticesWritten:N0} vertices, {item.TrianglesWritten:N0} triangles | materials {item.MaterialsImported:N0}, textures {item.TexturesImported:N0} | material extraction: {item.OutputMaterialExtractionDirectory ?? "none"} | AssetScene: {(item.AssetSceneValidationPassed ? "validated" : "not imported")}"
                    : $"{item.ArchivePath} | NOT CONVERTED | {item.ConversionFailure ?? "structural or conversion validation failed"}").ToArray();
            string summary = string.Join(Environment.NewLine, new[]
            {
                "VERIFIED ZIP GLB CANDIDATE CONVERSION",
                "",
                $"Source archive: {archiveDialog.FileName}",
                $"Output directory: {destination}",
                $"GLB content-signature candidates: {report.GlbCandidatesFound:N0}",
                $"PSMB conversions passed production-reader validation: {report.PsmbConversionsPassed:N0}",
                $"Typed AssetScene imports passed validation: {report.AssetSceneImportsPassed:N0}",
                $"PBR materials imported: {report.MaterialsImported:N0}",
                $"Decoded texture assets imported: {report.TexturesImported:N0}",
                "",
                "Per-file results:",
                outputs.Length == 0 ? "No GLB candidates were converted." : string.Join(Environment.NewLine, outputs),
                "",
                "PSMB is an application-defined intermediate, not a native Xbox 360 mesh resource. The separate AssetScene document now carries extracted glTF PBR factors, alpha/double-sided state and decoded BGRA8 texture assets. Sampler filtering, wrap modes, UV transforms, alternate UV sets, skins, morph targets and animations are not fully translated; see the materials.json extraction manifest and conversion audit for limitations. Unknown coordinate conventions remain unknown.",
                "",
                $"Conversion evidence: {Path.Combine(destination, ZipArchiveGlbCandidateConversionService.ManifestFileName)}"
            });
            InspectionText.Text = summary;
            StatusText.Text = "ZIP GLB candidate conversion complete";
            FooterText.Text = $"Converted {report.PsmbConversionsPassed:N0}/{report.GlbCandidatesFound:N0} GLBs; AssetScene validated for {report.AssetSceneImportsPassed:N0}; imported {report.MaterialsImported:N0} materials and {report.TexturesImported:N0} textures.";
            MessageBox.Show(this, summary, "ZIP GLB candidate conversion", MessageBoxButton.OK,
                report.PsmbConversionsPassed == report.GlbCandidatesFound && report.AssetSceneImportsPassed == report.GlbCandidatesFound
                    ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "ZIP GLB candidate conversion cancelled";
            FooterText.Text = "Incomplete staging output was discarded; source archive and candidate export were not modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP GLB candidate conversion failed";
            FooterText.Text = "No incomplete conversion directory was published.";
            MessageBox.Show(this, ex.Message, "ZIP GLB candidate conversion failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private async void InspectZipCandidateAssets_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var folderDialog = new OpenFolderDialog
        {
            Title = "Select a ZIP candidate export directory for signature inspection",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select the original ZIP archive to verify candidate provenance",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Verifying and classifying ZIP candidate assets...";
            FooterText.Text = "Verifying source provenance and exported hashes before bounded content-signature inspection.";
            ZipArchiveCandidateAssetInspectionReport report = await Task.Run(
                () => new ZipArchiveCandidateAssetInspectionService().Inspect(
                    folderDialog.FolderName, archiveDialog.FileName, token), token);
            token.ThrowIfCancellationRequested();

            string[] entries = report.AssetInventory.Files.Take(40).Select(item =>
                $"{item.Evidence} | {item.FormatId} | {item.RelativePath} | {item.SizeBytes:N0} bytes").ToArray();
            string summary = string.Join(Environment.NewLine, new[]
            {
                "ZIP CANDIDATE ASSET SIGNATURE INSPECTION",
                "",
                $"Source archive: {archiveDialog.FileName}",
                $"Verified export files: {report.ExportManifest.ExportedFileCount:N0}",
                $"Signature verified (extension agrees): {report.SignatureVerifiedCount:N0}",
                $"Signature verified (extension mismatch): {report.SignatureExtensionMismatchCount:N0}",
                $"Extension-only candidates (not signature verified): {report.ExtensionOnlyCandidateCount:N0}",
                $"Malformed or truncated known signatures: {report.MalformedSignatureCount:N0}",
                $"Unknown formats: {report.UnknownCount:N0}",
                $"GLB/DDS structural inspections passed: {report.StructurallyValidCount:N0}",
                $"GLB/DDS structural inspections rejected: {report.StructurallyInvalidCount:N0}",
                "",
                "Classification evidence:",
                entries.Length == 0 ? "No candidate files were classified." : string.Join(Environment.NewLine, entries),
                "",
                "GLB/DDS structural inspection:",
                report.StructuralChecks.Count == 0
                    ? "No signature-verified GLB or DDS candidates were available for structural inspection."
                    : string.Join(Environment.NewLine, report.StructuralChecks.Select(item =>
                        $"{(item.IsValid ? "STRUCTURALLY ACCEPTED" : "STRUCTURALLY REJECTED")} | {item.Kind} | {item.RelativePath} | {item.Summary}")),
                report.AssetInventory.Files.Count > entries.Length
                    ? $"...and {report.AssetInventory.Files.Count - entries.Length:N0} additional classified files."
                    : "",
                "",
                "This step verifies the export manifest and file hashes, then reads only bounded file prefixes for known signatures. It does not decode assets, infer proprietary formats, or create Xbox 360 output."
            });
            InspectionText.Text = summary;
            StatusText.Text = "ZIP candidate signature inspection complete";
            FooterText.Text = $"Classified {report.AssetInventory.FilesClassified:N0} provenance-verified candidate files; no source archive changes.";
            MessageBox.Show(this, summary, "ZIP candidate asset inspection", MessageBoxButton.OK,
                report.MalformedSignatureCount > 0 || report.SignatureExtensionMismatchCount > 0
                    ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "ZIP candidate asset inspection cancelled";
            FooterText.Text = "No source archive or exported candidate files were modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP candidate asset inspection failed";
            FooterText.Text = "Candidate provenance or signature inspection could not be completed.";
            MessageBox.Show(this, ex.Message, "ZIP candidate asset inspection failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private async void VerifyZipCandidateExport_Click(object sender, RoutedEventArgs e)
    {
        if (_zipInventoryCancellation is not null) return;
        var folderDialog = new OpenFolderDialog
        {
            Title = "Select the ZIP candidate export directory",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true) return;
        var archiveDialog = new OpenFileDialog
        {
            Title = "Select the original ZIP archive to verify candidate export provenance",
            Filter = "ZIP archives (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (archiveDialog.ShowDialog(this) != true) return;

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _zipInventoryCancellation = cancellation;
        System.Windows.Controls.Button? sourceButton = sender as System.Windows.Controls.Button;
        if (sourceButton is not null) sourceButton.IsEnabled = false;
        CancelZipInventoryButton.IsEnabled = true;
        try
        {
            StatusText.Text = "Verifying ZIP candidate export...";
            FooterText.Text = "Checking source archive fingerprint, strict manifest structure, every exported file hash, and unlisted files.";
            ZipArchiveCandidateExportManifest manifest = await Task.Run(
                () => new ZipArchiveCandidateExportService().VerifyExport(folderDialog.FolderName, archiveDialog.FileName, token), token);
            token.ThrowIfCancellationRequested();
            string summary =
                "ZIP CANDIDATE EXPORT VERIFICATION PASSED\n\n" +
                $"Export directory: {folderDialog.FolderName}\n" +
                $"Source archive: {archiveDialog.FileName}\n" +
                $"Verified files: {manifest.ExportedFileCount:N0}\n" +
                $"Verified bytes: {manifest.ExportedBytes:N0}\n" +
                $"Source SHA-256: {manifest.SourceArchiveSha256}\n\n" +
                "Every listed output file matched its recorded size and SHA-256. No unlisted files or reparse-point paths were found. " +
                "This verifies byte-copy integrity and provenance only; it does not validate file formats or game compatibility.";
            InspectionText.Text = summary;
            StatusText.Text = "ZIP candidate export verification passed";
            FooterText.Text = "Exported bytes and source archive fingerprint match the manifest.";
            MessageBox.Show(this, summary, "ZIP candidate export verification", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "ZIP candidate export verification cancelled";
            FooterText.Text = "No files were modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ZIP candidate export verification failed";
            FooterText.Text = "The export could not be confirmed against its manifest and source archive.";
            MessageBox.Show(this, ex.Message, "ZIP candidate export verification failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _zipInventoryCancellation = null;
            CancelZipInventoryButton.IsEnabled = false;
            if (sourceButton is not null) sourceButton.IsEnabled = true;
        }
    }

    private void CancelZipInventory_Click(object sender, RoutedEventArgs e)
    {
        _zipInventoryCancellation?.Cancel();
        StatusText.Text = "ZIP inventory cancellation requested...";
    }
}
