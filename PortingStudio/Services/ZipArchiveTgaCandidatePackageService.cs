using System.Text;
using System.Text.Json;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record ZipArchiveTgaCandidatePackageItem(
    string ArchivePath,
    string ClassificationEvidence,
    bool StructuralInspectionPassed,
    bool AssetSceneValidationPassed,
    bool PackageVerificationPassed,
    int Width,
    int Height,
    int PitchInBlocks,
    long TiledPayloadBytes,
    string? OutputPackageDirectory,
    string? OutputAssetScenePath,
    string? Failure,
    IReadOnlyList<string> Warnings);

public sealed record ZipArchiveTgaCandidatePackageManifest(
    string Schema,
    DateTimeOffset CreatedUtc,
    string SourceArchiveSha256,
    Xbox360TextureEndianMode EndianMode,
    int TgaCandidatesFound,
    int AssetSceneImportsPassed,
    int PackagesVerified,
    long TotalTiledBytes,
    IReadOnlyList<ZipArchiveTgaCandidatePackageItem> Items);

/// <summary>
/// Processes provenance-verified TGA extension candidates only after structural
/// inspection and pixel decoding. TGA has no reliable fixed signature. Outputs
/// are BGRA8 AssetScene data and replay-verified Xenos RGBA8 intermediates, not
/// native XPR/XG resources or game-specific texture reconstructions.
/// </summary>
public sealed class ZipArchiveTgaCandidatePackageService
{
    public const string ManifestSchema = "porting-studio.zip-tga-xenos-package.v1";
    public const string ManifestFileName = "zip-tga-xenos-package-manifest.json";

    public ZipArchiveTgaCandidatePackageManifest BuildVerifiedCandidates(
        string exportDirectory,
        string sourceArchivePath,
        string destinationDirectory,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(endianMode))
            throw new ArgumentOutOfRangeException(nameof(endianMode));

        string exportRoot = Path.GetFullPath(exportDirectory);
        string sourceArchive = Path.GetFullPath(sourceArchivePath);
        string destination = Path.GetFullPath(destinationDirectory);
        string parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("TGA package output has no parent directory.");
        if (!Directory.Exists(parent))
            throw new DirectoryNotFoundException("TGA package output parent directory must already exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "ZIP TGA package output parent");
        FileSystemPathSafety.RejectReparsePoints(sourceArchive, "ZIP TGA source archive");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("TGA package destination already exists; existing output is never overwritten.");
        string exportPrefix = Path.TrimEndingDirectorySeparator(exportRoot) + Path.DirectorySeparatorChar;
        if (string.Equals(destination, exportRoot, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(exportPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("TGA package output must be outside the verified candidate export directory.");

        var exportService = new ZipArchiveCandidateExportService();
        ZipArchiveCandidateExportManifest exportManifest =
            exportService.VerifyExport(exportRoot, sourceArchive, cancellationToken);
        string[] candidatePaths = exportManifest.Files.Select(item =>
            Path.GetFullPath(Path.Combine(exportRoot,
                item.OutputPath.Replace('/', Path.DirectorySeparatorChar)))).ToArray();
        SourceAssetInventoryReport inventory =
            new SourceAssetClassifier().ClassifyFiles(candidatePaths, exportRoot, cancellationToken);
        if (inventory.FilesClassified != exportManifest.ExportedFileCount)
            throw new InvalidDataException("Candidate export changed while TGA candidates were being classified.");

        // TGA has no dependable magic value. The extension selects a candidate,
        // but the inspector and decoder must both accept the content.
        SourceAssetClassification[] candidates = inventory.Files
            .Where(item => item.Kind == SourceAssetKind.TgaTexture &&
                           item.Evidence == SourceAssetEvidence.ExtensionCandidate)
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0)
            throw new InvalidDataException("The verified export contains no TGA extension candidates.");

        string staging = Path.Combine(parent, ".PortingStudio-ZipTgaPackages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "ZIP TGA package staging directory");
        var items = new List<ZipArchiveTgaCandidatePackageItem>(candidates.Length);
        var outputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (SourceAssetClassification candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourceTga = Path.GetFullPath(Path.Combine(
                    exportRoot, candidate.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                string stem = Path.ChangeExtension(candidate.RelativePath, null).Replace('\\', '/');
                string packageRelative = stem + ".xenos-surface";
                string sceneRelative = stem + ".assetscene.json";
                if (!outputPaths.Add(packageRelative) || !outputPaths.Add(sceneRelative))
                {
                    items.Add(new ZipArchiveTgaCandidatePackageItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), false, false, false,
                        0, 0, 0, 0, null, null,
                        "Multiple TGA candidates map to a conflicting output path.", Array.Empty<string>()));
                    continue;
                }

                TgaTextureInspectionReport inspection;
                TgaDecodedTexture decoded;
                try
                {
                    inspection = new TgaTextureInspector().Inspect(sourceTga, cancellationToken);
                    decoded = new TgaTextureDecoder().Decode(sourceTga, cancellationToken);
                    if (inspection.Width != decoded.Width || inspection.Height != decoded.Height)
                        throw new InvalidDataException("TGA inspector and decoder dimensions disagree.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
                {
                    items.Add(new ZipArchiveTgaCandidatePackageItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), false, false, false,
                        0, 0, 0, 0, null, null, ex.Message, Array.Empty<string>()));
                    continue;
                }

                int pitch = checked(((decoded.Width + 31) / 32) * 32);
                if (pitch > 8192)
                {
                    items.Add(new ZipArchiveTgaCandidatePackageItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), true, false, false,
                        decoded.Width, decoded.Height, pitch, 0, null, null,
                        "TGA width exceeds the current Xenos RGBA8 pitch policy.", inspection.Warnings));
                    continue;
                }

                string packagePath = Path.GetFullPath(Path.Combine(
                    staging, packageRelative.Replace('/', Path.DirectorySeparatorChar)));
                string scenePath = Path.GetFullPath(Path.Combine(
                    staging, sceneRelative.Replace('/', Path.DirectorySeparatorChar)));
                string stagingPrefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                if (!packagePath.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !scenePath.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"TGA output path escapes staging: {candidate.RelativePath}");
                Directory.CreateDirectory(Path.GetDirectoryName(packagePath)!);
                Directory.CreateDirectory(Path.GetDirectoryName(scenePath)!);
                FileSystemPathSafety.RejectReparsePoints(Path.GetDirectoryName(packagePath)!, "ZIP TGA package output directory");
                FileSystemPathSafety.RejectReparsePoints(Path.GetDirectoryName(scenePath)!, "ZIP TGA AssetScene output directory");

                bool scenePassed = false;
                string? sceneOutput = null;
                string? sceneFailure = null;
                var warnings = inspection.Warnings.ToList();
                try
                {
                    TgaAssetSceneImportResult imported = new TgaAssetSceneImporter()
                        .ImportToAssetScene(sourceTga, candidate.RelativePath, cancellationToken: cancellationToken);
                    byte[] json = AssetSceneJson.Serialize(imported.Scene, indented: true);
                    if (json.LongLength > AssetSceneJson.DefaultMaxBytes)
                        throw new InvalidDataException("TGA AssetScene JSON exceeds the 256 MiB persistence limit.");
                    File.WriteAllBytes(scenePath, json);
                    if (!AssetSceneValidator.Validate(AssetSceneJson.Read(scenePath), cancellationToken).IsValid)
                        throw new InvalidDataException("TGA AssetScene JSON did not pass read-back validation.");
                    scenePassed = true;
                    sceneOutput = sceneRelative;
                    warnings.AddRange(imported.Warnings);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException or FormatException or System.Text.Json.JsonException)
                {
                    sceneFailure = ex.Message;
                    if (File.Exists(scenePath)) File.Delete(scenePath);
                }

                bool packagePassed = false;
                string? packageOutput = null;
                string? packageFailure = null;
                long tiledBytes = 0;
                try
                {
                    TgaXbox360TexturePackageResult built = new TgaXbox360TexturePackageBuilder()
                        .Build(sourceTga, packagePath, pitch, endianMode, cancellationToken);
                    TgaXbox360TextureVerificationReport verified = new TgaXbox360TexturePackageVerifier()
                        .Verify(built.ManifestPath, sourceTga, cancellationToken);
                    if (!verified.IsValid || !verified.SourceVerified || !verified.ConversionReplayed ||
                        verified.ActualOutputBytes != built.Manifest.OutputBytes ||
                        !string.Equals(verified.ActualOutputSha256, built.Manifest.OutputSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("TGA Xenos package failed replay verification: " +
                            string.Join("; ", verified.Issues.Take(16)));
                    packagePassed = true;
                    packageOutput = packageRelative;
                    tiledBytes = verified.ActualOutputBytes;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
                {
                    packageFailure = ex.Message;
                }

                items.Add(new ZipArchiveTgaCandidatePackageItem(
                    candidate.RelativePath, candidate.Evidence.ToString(), true,
                    scenePassed, packagePassed, decoded.Width, decoded.Height, pitch, tiledBytes,
                    packageOutput, sceneOutput, packageFailure ?? sceneFailure,
                    warnings.Distinct(StringComparer.Ordinal).ToArray()));
            }

            cancellationToken.ThrowIfCancellationRequested();
            ZipArchiveCandidateExportManifest finalExport =
                exportService.VerifyExport(exportRoot, sourceArchive, cancellationToken);
            if (!string.Equals(finalExport.SourceArchiveSha256, exportManifest.SourceArchiveSha256, StringComparison.Ordinal))
                throw new IOException("Source archive or candidate export changed during TGA conversion.");

            var report = new ZipArchiveTgaCandidatePackageManifest(
                ManifestSchema, DateTimeOffset.UtcNow, finalExport.SourceArchiveSha256, endianMode,
                candidates.Length, items.Count(item => item.AssetSceneValidationPassed),
                items.Count(item => item.PackageVerificationPassed),
                items.Sum(item => item.TiledPayloadBytes), items.AsReadOnly());
            byte[] reportBytes = JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            File.WriteAllBytes(Path.Combine(staging, ManifestFileName), reportBytes);
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(parent, "ZIP TGA package publication parent");
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("TGA package destination appeared during conversion.");
            Directory.Move(staging, destination);
            return report;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    FileSystemPathSafety.RejectReparsePoints(staging, "ZIP TGA staging cleanup");
                    Directory.Delete(staging, true);
                }
            }
            catch { }
        }
    }
}
