using System.Security.Cryptography;
using System.Text.Json;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record ZipArchiveObjCandidateConversionItem(
    string ArchivePath,
    string ClassificationEvidence,
    bool AssetSceneValidationPassed,
    bool PsmbProductionReaderValidationPassed,
    string? OutputPsmbPath,
    string? OutputAssetScenePath,
    int MeshesImported,
    int VerticesWritten,
    int TrianglesWritten,
    int MaterialsImported,
    int TexturesImported,
    string? AssetSceneFailure,
    string? PsmbFailure,
    IReadOnlyList<string> Warnings);

public sealed record ZipArchiveObjCandidateConversionManifest(
    string Schema,
    DateTimeOffset CreatedUtc,
    string SourceArchiveSha256,
    int ObjCandidatesFound,
    int AssetSceneImportsPassed,
    int PsmbConversionsPassed,
    int MeshesImported,
    int VerticesWritten,
    int TrianglesWritten,
    int MaterialsImported,
    int TexturesImported,
    IReadOnlyList<ZipArchiveObjCandidateConversionItem> Items);

/// <summary>
/// Imports extension-only OBJ candidates from a verified ZIP candidate export.
/// OBJ/MTL/image dependencies remain inside the export tree; coordinates stay
/// explicitly unknown. PSMB is emitted only as a validated neutral intermediate.
/// </summary>
public sealed class ZipArchiveObjCandidateConversionService
{
    public const string ManifestFileName = "obj-candidate-conversion-manifest.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 64
    };

    public ZipArchiveObjCandidateConversionManifest ConvertVerifiedCandidates(
        string exportDirectory,
        string sourceArchivePath,
        string destinationDirectory,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string exportRoot = Path.GetFullPath(exportDirectory);
        string source = Path.GetFullPath(sourceArchivePath);
        string destination = Path.GetFullPath(destinationDirectory);
        ZipArchiveCandidateExportService exportService = new();
        ZipArchiveCandidateExportManifest exportManifest =
            exportService.VerifyExport(exportRoot, source, cancellationToken);

        string exportPrefix = Path.TrimEndingDirectorySeparator(exportRoot) + Path.DirectorySeparatorChar;
        string destinationPrefix = Path.TrimEndingDirectorySeparator(destination) + Path.DirectorySeparatorChar;
        if (string.Equals(destination, source, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(destination, exportRoot, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(exportPrefix, StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(destinationPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("OBJ conversion output must be outside the source archive and verified candidate export tree.");

        FileSystemPathSafety.RejectReparsePoints(destination, "OBJ conversion output directory");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("OBJ conversion output directory already exists.");
        string parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("OBJ conversion output parent could not be determined.");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "OBJ conversion output parent");

        string staging = destination + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "OBJ conversion staging directory");
        var items = new List<ZipArchiveObjCandidateConversionItem>();
        try
        {
            var classifier = new SourceAssetClassifier();
            ZipArchiveCandidateExportFile[] objFiles = exportManifest.Files
                .Where(item => Path.GetExtension(item.OutputPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.ArchivePath, StringComparer.Ordinal)
                .ToArray();
            if (objFiles.Length == 0)
                throw new InvalidOperationException("The verified ZIP candidate export contains no OBJ files.");

            foreach (ZipArchiveCandidateExportFile candidate in objFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourceObj = ResolveExportFile(exportRoot, candidate.OutputPath);
                SourceAssetClassification classification;
                try
                {
                    classification = classifier.Classify(sourceObj, cancellationToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                           ArgumentException or NotSupportedException or InvalidDataException)
                {
                    items.Add(Failed(candidate, "Unknown", ex.Message));
                    continue;
                }

                if (classification.Kind != SourceAssetKind.ObjMeshCandidate ||
                    classification.Evidence != SourceAssetEvidence.ExtensionCandidate)
                {
                    items.Add(Failed(candidate, classification.Evidence.ToString(),
                        "The .obj extension candidate did not retain its expected extension-only classification."));
                    continue;
                }

                string baseRelative = Path.ChangeExtension(candidate.ArchivePath, null).Replace('\\', '/');
                string psmbRelative = baseRelative + ".psmb";
                string sceneRelative = baseRelative + ".assetscene.json";
                string psmbPath = ResolveStagingFile(staging, psmbRelative);
                string scenePath = ResolveStagingFile(staging, sceneRelative);
                Directory.CreateDirectory(Path.GetDirectoryName(psmbPath)!);
                Directory.CreateDirectory(Path.GetDirectoryName(scenePath)!);
                FileSystemPathSafety.RejectReparsePoints(Path.GetDirectoryName(psmbPath)!, "OBJ PSMB output parent");
                FileSystemPathSafety.RejectReparsePoints(Path.GetDirectoryName(scenePath)!, "OBJ AssetScene output parent");

                bool scenePassed = false;
                bool psmbPassed = false;
                string? sceneFailure = null;
                string? psmbFailure = null;
                int meshCount = 0;
                int vertexCount = 0;
                int triangleCount = 0;
                int materialCount = 0;
                int textureCount = 0;
                string? publishedPsmb = null;
                string? publishedScene = null;
                var warnings = new List<string>
                {
                    "OBJ is an extension-only candidate. Its structure was accepted by the bounded OBJ/MTL parser; no content signature was available.",
                    "Coordinate convention remains unknown. The PSMB intermediate uses an identity coordinate transform and is not a native Xbox 360 mesh resource."
                };

                try
                {
                    ObjAssetSceneImportResult imported = new ObjAssetSceneAdapter().ImportToAssetScene(
                        sourceObj, CoordinateSystem.Unknown, gameProfileId, cancellationToken,
                        logicalSourcePath: candidate.ArchivePath, logicalSourceRoot: exportRoot);
                    ValidationReport validation = AssetSceneValidator.Validate(imported.Scene, cancellationToken);
                    if (!validation.IsValid)
                        throw new InvalidDataException("OBJ AssetScene validation failed: " +
                            string.Join("; ", validation.Findings.Where(item => item.Severity == Severity.Error)
                                .Select(item => $"{item.RuleId} at {item.Location}: {item.Message}")));
                    byte[] json = AssetSceneJson.Serialize(imported.Scene, indented: true);
                    if (json.LongLength > AssetSceneJson.DefaultMaxBytes)
                        throw new InvalidDataException("OBJ AssetScene JSON exceeds the 256 MiB persistence limit.");
                    File.WriteAllBytes(scenePath, json);
                    AssetScene readBack = AssetSceneJson.Read(scenePath);
                    if (!AssetSceneValidator.Validate(readBack, cancellationToken).IsValid)
                        throw new InvalidDataException("OBJ AssetScene JSON failed read-back validation.");
                    scenePassed = true;
                    publishedScene = sceneRelative;
                    meshCount = readBack.Meshes.Count;
                    vertexCount = readBack.Meshes.Sum(mesh => mesh.VertexStreams.Count == 0 ? 0 : mesh.VertexStreams.Max(stream => stream.VertexCount));
                    triangleCount = readBack.Meshes.Sum(mesh => mesh.IndexBuffer.IndexCount / 3);
                    materialCount = readBack.Materials.Count;
                    textureCount = readBack.Textures.Count;
                    warnings.AddRange(imported.Warnings);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or
                                           OverflowException or FormatException or System.Text.Json.JsonException)
                {
                    sceneFailure = ex.Message;
                    if (File.Exists(scenePath)) File.Delete(scenePath);
                }

                try
                {
                    IndexedMeshVerifiedExportResult exported =
                        new IndexedMeshBufferExporter().ExportWithReadBackValidation(
                            sourceObj, psmbPath, cancellationToken: cancellationToken);
                    if (!exported.IsValid)
                        throw new InvalidDataException("PSMB production-reader verification failed: " +
                            string.Join("; ", exported.ValidationIssues));
                    AssetScenePsmBImportResult psmbScene =
                        new AssetScenePsmBImporter().ImportToAssetScene(psmbPath, cancellationToken);
                    ValidationReport psmbValidation =
                        AssetSceneValidator.Validate(psmbScene.Scene, cancellationToken);
                    if (!psmbValidation.IsValid)
                        throw new InvalidDataException("PSMB typed AssetScene read-back failed validation: " +
                            string.Join("; ", psmbValidation.Findings.Where(item => item.Severity == Severity.Error)
                                .Select(item => $"{item.RuleId} at {item.Location}: {item.Message}")));
                    psmbPassed = true;
                    publishedPsmb = psmbRelative;
                    warnings.AddRange(exported.Export.Warnings);
                    warnings.AddRange(psmbScene.Warnings);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or
                                           OverflowException or FormatException)
                {
                    psmbFailure = ex.Message;
                    if (File.Exists(psmbPath)) File.Delete(psmbPath);
                }

                items.Add(new ZipArchiveObjCandidateConversionItem(
                    candidate.ArchivePath, classification.Evidence.ToString(),
                    scenePassed, psmbPassed, publishedPsmb, publishedScene,
                    meshCount, vertexCount, triangleCount, materialCount, textureCount,
                    sceneFailure, psmbFailure, warnings.Distinct(StringComparer.Ordinal).ToArray()));
            }

            cancellationToken.ThrowIfCancellationRequested();
            ZipArchiveCandidateExportManifest finalExportManifest =
                exportService.VerifyExport(exportRoot, source, cancellationToken);
            if (!string.Equals(exportManifest.SourceArchiveSha256, finalExportManifest.SourceArchiveSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Source archive fingerprint changed during OBJ candidate conversion.");

            var report = new ZipArchiveObjCandidateConversionManifest(
                "portingstudio.zip-obj-candidate-conversion.v1",
                DateTimeOffset.UtcNow,
                exportManifest.SourceArchiveSha256,
                objFiles.Length,
                items.Count(item => item.AssetSceneValidationPassed),
                items.Count(item => item.PsmbProductionReaderValidationPassed),
                items.Sum(item => item.MeshesImported),
                items.Sum(item => item.VerticesWritten),
                items.Sum(item => item.TrianglesWritten),
                items.Sum(item => item.MaterialsImported),
                items.Sum(item => item.TexturesImported),
                items.AsReadOnly());
            byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions);
            if (manifestBytes.LongLength > 32L * 1024 * 1024)
                throw new InvalidDataException("OBJ conversion manifest exceeds the 32 MiB persistence limit.");
            string manifestPath = Path.Combine(staging, ManifestFileName);
            File.WriteAllBytes(manifestPath, manifestBytes);
            _ = JsonSerializer.Deserialize<ZipArchiveObjCandidateConversionManifest>(
                File.ReadAllBytes(manifestPath), JsonOptions)
                ?? throw new InvalidDataException("OBJ conversion manifest could not be reopened.");

            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(staging, "OBJ conversion staging directory");
            Directory.Move(staging, destination);
            return report;
        }
        catch
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    private static string ResolveExportFile(string root, string relativePath)
    {
        string full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Exported OBJ path escapes the verified candidate directory.");
        FileSystemPathSafety.RejectReparsePoints(full, "Verified OBJ candidate");
        return full;
    }

    private static string ResolveStagingFile(string staging, string relativePath)
    {
        string full = Path.GetFullPath(Path.Combine(staging, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = Path.TrimEndingDirectorySeparator(staging) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("OBJ output path escapes conversion staging.");
        return full;
    }

    private static ZipArchiveObjCandidateConversionItem Failed(
        ZipArchiveCandidateExportFile candidate, string evidence, string failure) =>
        new(candidate.ArchivePath, evidence, false, false, null, null,
            0, 0, 0, 0, 0, failure, failure, Array.Empty<string>());
}
