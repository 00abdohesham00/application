using System.Text;
using System.Text.Json;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record ZipArchiveDdsCandidateMipPackageItem(
    string ArchivePath,
    string ClassificationEvidence,
    bool StructuralInspectionPassed,
    bool PackageVerificationPassed,
    string? PixelFormat,
    int Width,
    int Height,
    int MipCount,
    long TotalTiledBytes,
    string? SourceCandidateSha256,
    string? OutputPackageDirectory,
    string? Failure,
    IReadOnlyList<string> Warnings,
    bool AssetSceneValidationPassed = false,
    string? OutputAssetScenePath = null,
    string? AssetSceneFailure = null);

public sealed record ZipArchiveDdsCandidateMipPackageManifest(
    string Schema,
    DateTimeOffset CreatedUtc,
    string SourceArchiveSha256,
    int DdsCandidatesFound,
    int PackagesVerified,
    int MipsPackaged,
    long TotalTiledBytes,
    IReadOnlyList<ZipArchiveDdsCandidateMipPackageItem> Items,
    int AssetSceneImportsPassed = 0);

/// <summary>
/// Builds complete BC1/BC2/BC3/BC5 Xenos-tiled DDS mip intermediates from
/// provenance-verified ZIP candidates. Each package is replay-verified against
/// the exported source DDS. No native XPR/XG resource or game-specific format
/// mapping is inferred.
/// </summary>
public sealed class ZipArchiveDdsCandidateMipPackageService
{
    public const string ManifestSchema = "porting-studio.zip-dds-mip-package-conversion.v1";
    public const string ManifestFileName = "zip-dds-mip-conversion-manifest.json";

    public async Task<ZipArchiveDdsCandidateMipPackageManifest> BuildVerifiedCandidatesAsync(
        string exportDirectory,
        string sourceArchivePath,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string exportRoot = Path.GetFullPath(exportDirectory);
        string source = Path.GetFullPath(sourceArchivePath);
        string destination = Path.GetFullPath(destinationDirectory);
        string parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("DDS mip-package output directory has no parent.");
        if (!Directory.Exists(parent))
            throw new DirectoryNotFoundException("DDS mip-package output parent directory must already exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "DDS candidate package output parent");
        FileSystemPathSafety.RejectReparsePoints(source, "DDS candidate package source archive");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("DDS mip-package destination already exists; existing output is never overwritten.");
        string exportPrefix = Path.TrimEndingDirectorySeparator(exportRoot) + Path.DirectorySeparatorChar;
        if (string.Equals(destination, exportRoot, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(exportPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DDS mip-package output must be outside the verified candidate export directory.");

        var exportService = new ZipArchiveCandidateExportService();
        ZipArchiveCandidateExportManifest exportManifest =
            exportService.VerifyExport(exportRoot, source, cancellationToken);
        string[] candidatePaths = exportManifest.Files.Select(item =>
            Path.GetFullPath(Path.Combine(exportRoot,
                item.OutputPath.Replace('/', Path.DirectorySeparatorChar)))).ToArray();
        SourceAssetInventoryReport inventory =
            new SourceAssetClassifier().ClassifyFiles(candidatePaths, exportRoot, cancellationToken);
        if (inventory.FilesClassified != exportManifest.ExportedFileCount)
            throw new InvalidDataException("Candidate export changed while DDS candidates were being classified.");

        SourceAssetClassification[] ddsCandidates = inventory.Files
            .Where(item => item.Kind == SourceAssetKind.DdsTexture && item.HasVerifiedFormatSignature)
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (ddsCandidates.Length == 0)
            throw new InvalidDataException("The verified candidate export contains no DDS content signatures to package.");

        string staging = Path.Combine(parent, ".PortingStudio-ZipDdsMipPackages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "DDS candidate package staging directory");
        var items = new List<ZipArchiveDdsCandidateMipPackageItem>(ddsCandidates.Length);
        var outputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (SourceAssetClassification candidate in ddsCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourceDds = Path.GetFullPath(Path.Combine(
                    exportRoot, candidate.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                string packageRelative = Path.ChangeExtension(candidate.RelativePath, null).Replace('\\', '/') + ".xenos-mips";
                if (string.IsNullOrWhiteSpace(packageRelative) || !outputPaths.Add(packageRelative))
                {
                    items.Add(new ZipArchiveDdsCandidateMipPackageItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), false, false,
                        null, 0, 0, 0, 0, null, null,
                        "Multiple DDS candidates map to the same package output path.",
                        Array.Empty<string>()));
                    continue;
                }

                string packagePath = Path.GetFullPath(Path.Combine(
                    staging, packageRelative.Replace('/', Path.DirectorySeparatorChar)));
                string sceneStagingPrefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                if (!packagePath.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Candidate package path escapes staging: {candidate.RelativePath}");
                string packageParent = Path.GetDirectoryName(packagePath)
                    ?? throw new InvalidDataException("DDS package output parent could not be determined.");
                Directory.CreateDirectory(packageParent);
                FileSystemPathSafety.RejectReparsePoints(packageParent, "DDS candidate package output directory");

                DdsTextureInspectionReport inspection;
                try
                {
                    inspection = new DdsTextureInspector().Inspect(sourceDds, cancellationToken);
                    if (inspection.ResourceDimension != "Texture2D" || inspection.Depth != 1 ||
                        inspection.ArraySize != 1 || inspection.IsCubeMap)
                        throw new NotSupportedException("Only one non-cubemap 2D DDS texture can enter the current mip-package builder.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
                {
                    items.Add(new ZipArchiveDdsCandidateMipPackageItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), false, false,
                        null, 0, 0, 0, 0, null, null, ex.Message, Array.Empty<string>()));
                    continue;
                }

                bool scenePassed = false;
                string? sceneRelative = null;
                string? sceneFailure = null;
                var sceneWarnings = new List<string>();
                try
                {
                    DdsAssetSceneImportResult imported = new DdsAssetSceneImporter()
                        .ImportToAssetScene(sourceDds, candidate.RelativePath, cancellationToken: cancellationToken);
                    byte[] sceneJson = AssetSceneJson.Serialize(imported.Scene, indented: true);
                    if (sceneJson.LongLength > AssetSceneJson.DefaultMaxBytes)
                        throw new InvalidDataException("DDS AssetScene JSON exceeds the 256 MiB persistence limit.");
                    sceneRelative = Path.ChangeExtension(candidate.RelativePath, null).Replace('\\', '/') + ".assetscene.json";
                    string scenePath = Path.GetFullPath(Path.Combine(
                        staging, sceneRelative.Replace('/', Path.DirectorySeparatorChar)));
                    string sceneStagingPrefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                    if (!scenePath.StartsWith(sceneStagingPrefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("DDS AssetScene output path escapes conversion staging.");
                    string sceneParent = Path.GetDirectoryName(scenePath)
                        ?? throw new InvalidDataException("DDS AssetScene output parent could not be determined.");
                    Directory.CreateDirectory(sceneParent);
                    FileSystemPathSafety.RejectReparsePoints(sceneParent, "DDS AssetScene output directory");
                    File.WriteAllBytes(scenePath, sceneJson);
                    if (!AssetSceneValidator.Validate(AssetSceneJson.Read(scenePath), cancellationToken).IsValid)
                        throw new InvalidDataException("DDS AssetScene JSON did not pass read-back validation.");
                    scenePassed = true;
                    sceneWarnings.AddRange(imported.Warnings);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
                {
                    sceneFailure = ex.Message;
                    if (sceneRelative is not null)
                    {
                        string partialScenePath = Path.Combine(staging, sceneRelative.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(partialScenePath)) File.Delete(partialScenePath);
                    }
                    sceneRelative = null;
                }

                DdsXbox360MipPackageBuildResult build;
                try
                {
                    build = await new DdsXbox360MipPackageBuilder().BuildAsync(
                        sourceDds, packagePath, cancellationToken).ConfigureAwait(false);
                    Xbox360TiledDdsMipPackageManifest verified =
                        Xbox360TiledDdsMipPackageVerifier.Verify(
                            packagePath, cancellationToken, originalSourcePath: sourceDds);
                    if (verified.MipCount != build.Manifest.MipCount ||
                        verified.TotalBytes != build.Manifest.TotalBytes ||
                        !string.Equals(verified.SourceSha256, build.SourceSha256, StringComparison.Ordinal))
                        throw new InvalidDataException("DDS mip package replay verification did not match its build result.");

                    var warnings = inspection.Warnings.Concat(verified.Limitations).Concat(sceneWarnings)
                        .Distinct(StringComparer.Ordinal).ToArray();
                    items.Add(new ZipArchiveDdsCandidateMipPackageItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), true, true,
                        inspection.PixelFormat, inspection.Width, inspection.Height,
                        verified.MipCount, verified.TotalBytes, build.SourceSha256,
                        packageRelative, null, warnings, scenePassed, sceneRelative, sceneFailure));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
                {
                    if (Directory.Exists(packagePath))
                        Directory.Delete(packagePath, recursive: true);
                    items.Add(new ZipArchiveDdsCandidateMipPackageItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), true, false,
                        inspection.PixelFormat, inspection.Width, inspection.Height,
                        inspection.MipCount, 0, null, null, ex.Message,
                        inspection.Warnings.Concat(sceneWarnings).Distinct(StringComparer.Ordinal).ToArray(),
                        scenePassed, sceneRelative, sceneFailure));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            ZipArchiveCandidateExportManifest finalExport =
                exportService.VerifyExport(exportRoot, source, cancellationToken);
            if (!string.Equals(finalExport.SourceArchiveSha256, exportManifest.SourceArchiveSha256, StringComparison.Ordinal))
                throw new IOException("Source archive fingerprint changed during DDS candidate packaging.");

            var report = new ZipArchiveDdsCandidateMipPackageManifest(
                ManifestSchema, DateTimeOffset.UtcNow, finalExport.SourceArchiveSha256,
                ddsCandidates.Length,
                items.Count(item => item.PackageVerificationPassed),
                items.Where(item => item.PackageVerificationPassed).Sum(item => item.MipCount),
                items.Where(item => item.PackageVerificationPassed).Sum(item => item.TotalTiledBytes),
                items.AsReadOnly(),
                items.Count(item => item.AssetSceneValidationPassed));
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(Path.Combine(staging, ManifestFileName), json, new UTF8Encoding(false));
            FileSystemPathSafety.RejectReparsePoints(parent, "DDS candidate package output parent");
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("DDS candidate package destination was created by another process.");
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            return report;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch
            {
                // Preserve the original conversion or publication result.
            }
        }
    }
}
