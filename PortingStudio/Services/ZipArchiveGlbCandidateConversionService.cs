using System.Text;
using System.Text.Json;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record ZipArchiveGlbCandidateConversionItem(
    string ArchivePath,
    string ClassificationEvidence,
    bool StructuralValidationPassed,
    bool PsmbProductionReaderValidationPassed,
    bool AssetSceneValidationPassed,
    string? OutputPsmbPath,
    string? OutputAuditPath,
    string? OutputAssetScenePath,
    int MeshesImported,
    int PrimitivesImported,
    int VerticesWritten,
    int TrianglesWritten,
    string? ConversionFailure,
    string? AssetSceneFailure,
    IReadOnlyList<string> Warnings,
    int MaterialsImported = 0,
    int TexturesImported = 0,
    string? OutputMaterialExtractionDirectory = null);

public sealed record ZipArchiveGlbCandidateConversionManifest(
    string Schema,
    DateTimeOffset CreatedUtc,
    string SourceArchiveSha256,
    int GlbCandidatesFound,
    int PsmbConversionsPassed,
    int AssetSceneImportsPassed,
    IReadOnlyList<ZipArchiveGlbCandidateConversionItem> Items,
    int MaterialsImported = 0,
    int TexturesImported = 0);

/// <summary>
/// Converts only provenance-verified ZIP-exported GLB candidates whose content
/// signature and GLB 2.0 structure pass inspection. Each accepted GLB is routed
/// through the existing GLB-to-PSMB converter, production-reader read-back,
/// and typed AssetScene importer/validator. Outputs remain intermediates, not
/// native Xbox 360 resources.
/// </summary>
public sealed class ZipArchiveGlbCandidateConversionService
{
    public const string ManifestSchema = "porting-studio.zip-glb-candidate-conversion.v1";
    public const string ManifestFileName = "zip-glb-conversion-manifest.json";

    public ZipArchiveGlbCandidateConversionManifest ConvertVerifiedCandidates(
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
            ?? throw new InvalidOperationException("Conversion output directory has no parent.");
        if (!Directory.Exists(parent))
            throw new DirectoryNotFoundException("Conversion output parent directory must already exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB candidate conversion output parent");
        FileSystemPathSafety.RejectReparsePoints(source, "GLB candidate conversion source archive");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("GLB candidate conversion destination already exists; existing output is never overwritten.");
        string exportPrefix = Path.TrimEndingDirectorySeparator(exportRoot) + Path.DirectorySeparatorChar;
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(exportRoot, destination, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(exportPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Conversion output must be outside the source archive and verified candidate export directory.");

        var exportService = new ZipArchiveCandidateExportService();
        ZipArchiveCandidateExportManifest exportManifest =
            exportService.VerifyExport(exportRoot, source, cancellationToken);
        string[] candidatePaths = exportManifest.Files.Select(item =>
            Path.GetFullPath(Path.Combine(exportRoot,
                item.OutputPath.Replace('/', Path.DirectorySeparatorChar)))).ToArray();
        SourceAssetInventoryReport inventory =
            new SourceAssetClassifier().ClassifyFiles(candidatePaths, exportRoot, cancellationToken);
        if (inventory.FilesClassified != exportManifest.ExportedFileCount)
            throw new InvalidDataException("Candidate export changed while GLB candidates were being classified.");

        SourceAssetClassification[] glbCandidates = inventory.Files
            .Where(item => item.Kind == SourceAssetKind.GltfBinary && item.HasVerifiedFormatSignature)
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (glbCandidates.Length == 0)
            throw new InvalidDataException("The verified candidate export contains no GLB 2.0 content signatures to convert.");

        string staging = Path.Combine(parent, ".PortingStudio-ZipGlbConversion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "GLB candidate conversion staging directory");
        var items = new List<ZipArchiveGlbCandidateConversionItem>(glbCandidates.Length);
        var outputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (SourceAssetClassification candidate in glbCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourceGlb = Path.GetFullPath(Path.Combine(
                    exportRoot, candidate.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                string outputRelative = Path.ChangeExtension(candidate.RelativePath, ".psmb").Replace('\\', '/');
                if (string.IsNullOrWhiteSpace(outputRelative) || !outputPaths.Add(outputRelative))
                {
                    items.Add(new ZipArchiveGlbCandidateConversionItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), false, false, false,
                        null, null, null, 0, 0, 0, 0,
                        "Multiple GLB candidates map to the same PSMB output path.", null,
                        Array.Empty<string>()));
                    continue;
                }

                string outputPsmb = Path.GetFullPath(Path.Combine(
                    staging, outputRelative.Replace('/', Path.DirectorySeparatorChar)));
                string stagingPrefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                if (!outputPsmb.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Candidate output path escapes conversion staging: {candidate.RelativePath}");
                string outputParent = Path.GetDirectoryName(outputPsmb)
                    ?? throw new InvalidDataException("Candidate PSMB output parent could not be determined.");
                Directory.CreateDirectory(outputParent);
                FileSystemPathSafety.RejectReparsePoints(outputParent, "GLB candidate PSMB output directory");

                bool structuralPassed = false;
                try
                {
                    _ = new GlbStructuralInspector().Inspect(sourceGlb, cancellationToken);
                    structuralPassed = true;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    items.Add(new ZipArchiveGlbCandidateConversionItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), false, false, false,
                        null, null, null, 0, 0, 0, 0,
                        "GLB structural validation failed: " + ex.Message, null,
                        Array.Empty<string>()));
                    continue;
                }

                GlbToPsmbConversionResult conversion;
                try
                {
                    conversion = new GlbToPsmbConversionService().Convert(
                        sourceGlb, outputPsmb, cancellationToken: cancellationToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
                {
                    items.Add(new ZipArchiveGlbCandidateConversionItem(
                        candidate.RelativePath, candidate.Evidence.ToString(), structuralPassed, false, false,
                        null, null, null, 0, 0, 0, 0,
                        ex.Message, null, Array.Empty<string>()));
                    continue;
                }

                string auditRelative = outputRelative + ".json";
                string? sceneRelative = null;
                string? materialExtractionRelative = null;
                bool scenePassed = false;
                string? sceneFailure = null;
                int materialsImported = 0;
                int texturesImported = 0;
                var warnings = new List<string>(conversion.Warnings);
                try
                {
                    AssetScenePsmBImportResult imported =
                        new AssetScenePsmBImporter().ImportToAssetScene(outputPsmb, cancellationToken);
                    string materialExtractionPath = outputPsmb + ".glb-materials";
                    GlbMaterialTextureExtractionResult extraction =
                        new GlbMaterialTextureExtractor().Extract(sourceGlb, materialExtractionPath, cancellationToken);
                    materialExtractionRelative = Path.GetRelativePath(staging, extraction.OutputDirectory).Replace('\\', '/');
                    string candidateSha256 = exportManifest.Files.Single(item =>
                        string.Equals(item.OutputPath, candidate.RelativePath, StringComparison.Ordinal)).Sha256;
                    GlbMaterialAssetSceneImportResult enriched =
                        new GlbMaterialAssetSceneAdapter().MergeFromExtraction(
                            imported.Scene, extraction, candidate.RelativePath, candidateSha256, cancellationToken);
                    ValidationReport validation =
                        AssetSceneValidator.Validate(enriched.Scene, cancellationToken);
                    if (!validation.IsValid)
                        throw new InvalidDataException("Material-enriched AssetScene validation failed: " +
                            string.Join("; ", validation.Findings.Where(item => item.Severity == Severity.Error)
                                .Select(item => $"{item.RuleId} at {item.Location}: {item.Message}")));
                    byte[] sceneBytes = AssetSceneJson.Serialize(enriched.Scene, indented: true);
                    if (sceneBytes.LongLength > AssetSceneJson.DefaultMaxBytes)
                        throw new InvalidDataException("Material-enriched AssetScene JSON exceeds the 256 MiB persistence limit.");
                    sceneRelative = outputRelative + ".assetscene.json";
                    string scenePath = Path.GetFullPath(Path.Combine(staging,
                        sceneRelative.Replace('/', Path.DirectorySeparatorChar)));
                    File.WriteAllBytes(scenePath, sceneBytes);
                    if (!AssetSceneValidator.Validate(AssetSceneJson.Read(scenePath), cancellationToken).IsValid)
                        throw new InvalidDataException("Material-enriched AssetScene JSON did not pass read-back validation.");
                    scenePassed = true;
                    materialsImported = enriched.MaterialsImported;
                    texturesImported = enriched.TexturesImported;
                    warnings.AddRange(imported.Warnings);
                    warnings.AddRange(extraction.Warnings);
                    warnings.AddRange(enriched.Warnings);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or
                                           UnauthorizedAccessException or NotSupportedException or ArgumentException or
                                           OverflowException or FormatException or JsonException)
                {
                    sceneFailure = ex.Message;
                }

                items.Add(new ZipArchiveGlbCandidateConversionItem(
                    candidate.RelativePath, candidate.Evidence.ToString(), structuralPassed,
                    conversion.MeshExport.IsValid, scenePassed,
                    outputRelative, auditRelative, sceneRelative,
                    conversion.GeometryImport.MeshesImported,
                    conversion.GeometryImport.PrimitivesImported,
                    conversion.GeometryImport.VerticesWritten,
                    conversion.GeometryImport.TrianglesWritten,
                    null, sceneFailure, warnings.Distinct(StringComparer.Ordinal).ToArray(),
                    materialsImported, texturesImported, materialExtractionRelative));
            }

            cancellationToken.ThrowIfCancellationRequested();
            ZipArchiveCandidateExportManifest finalExport =
                exportService.VerifyExport(exportRoot, source, cancellationToken);
            if (!string.Equals(finalExport.SourceArchiveSha256, exportManifest.SourceArchiveSha256, StringComparison.Ordinal))
                throw new IOException("Source archive fingerprint changed during GLB candidate conversion.");

            var report = new ZipArchiveGlbCandidateConversionManifest(
                ManifestSchema, DateTimeOffset.UtcNow, finalExport.SourceArchiveSha256,
                glbCandidates.Length,
                items.Count(item => item.PsmbProductionReaderValidationPassed),
                items.Count(item => item.AssetSceneValidationPassed),
                items.AsReadOnly(),
                items.Sum(item => item.MaterialsImported),
                items.Sum(item => item.TexturesImported));
            string reportJson = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(Path.Combine(staging, ManifestFileName), reportJson, new UTF8Encoding(false));
            FileSystemPathSafety.RejectReparsePoints(parent, "GLB candidate conversion output parent");
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("GLB candidate conversion destination was created by another process.");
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
