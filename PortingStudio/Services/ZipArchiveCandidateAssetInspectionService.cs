namespace PortingStudio.Services;

public sealed record ZipArchiveCandidateAssetStructuralCheck(
    string RelativePath,
    SourceAssetKind Kind,
    bool IsValid,
    string Summary,
    IReadOnlyList<string> Warnings);

public sealed record ZipArchiveCandidateAssetInspectionReport(
    ZipArchiveCandidateExportManifest ExportManifest,
    SourceAssetInventoryReport AssetInventory,
    int SignatureVerifiedCount,
    int SignatureExtensionMismatchCount,
    int ExtensionOnlyCandidateCount,
    int MalformedSignatureCount,
    int UnknownCount,
    IReadOnlyList<ZipArchiveCandidateAssetStructuralCheck> StructuralChecks,
    int StructurallyValidCount,
    int StructurallyInvalidCount);

/// <summary>
/// Connects verified ZIP candidate exports to bounded signature classification
/// and existing GLB/DDS structural inspectors. Export provenance and every
/// output hash are checked before inspection and rechecked before returning.
/// No mesh, texture, animation, or proprietary resource decoding is performed.
/// </summary>
public sealed class ZipArchiveCandidateAssetInspectionService
{
    public ZipArchiveCandidateAssetInspectionReport Inspect(
        string exportDirectory,
        string sourceArchivePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceArchivePath);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(exportDirectory);
        ZipArchiveCandidateExportService exportService = new();
        ZipArchiveCandidateExportManifest manifest =
            exportService.VerifyExport(root, sourceArchivePath, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        string[] candidatePaths = manifest.Files
            .Select(item => Path.GetFullPath(Path.Combine(
                root, item.OutputPath.Replace('/', Path.DirectorySeparatorChar))))
            .ToArray();

        SourceAssetInventoryReport inventory =
            new SourceAssetClassifier().ClassifyFiles(candidatePaths, root, cancellationToken);

        if (inventory.FilesClassified != manifest.ExportedFileCount)
            throw new InvalidDataException(
                "Not every manifest-listed candidate could be classified. The export may have changed during inspection.");

        int verified = inventory.Files.Count(item =>
            item.Evidence == SourceAssetEvidence.SignatureVerified);
        int mismatched = inventory.Files.Count(item =>
            item.Evidence == SourceAssetEvidence.SignatureExtensionMismatch);
        int extensionOnly = inventory.Files.Count(item =>
            item.Evidence == SourceAssetEvidence.ExtensionCandidate);
        int malformed = inventory.Files.Count(item =>
            item.Evidence == SourceAssetEvidence.MalformedSignature);
        int unknown = inventory.Files.Count(item =>
            item.Evidence == SourceAssetEvidence.Unknown);

        var structuralChecks = new List<ZipArchiveCandidateAssetStructuralCheck>();
        foreach (SourceAssetClassification item in inventory.Files.Where(item =>
                     item.HasVerifiedFormatSignature &&
                     item.Kind is SourceAssetKind.GltfBinary or SourceAssetKind.DdsTexture))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fullPath = Path.GetFullPath(Path.Combine(
                root, item.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            try
            {
                if (item.Kind == SourceAssetKind.GltfBinary)
                {
                    GlbStructuralInspectionReport glb = new GlbStructuralInspector().Inspect(fullPath, cancellationToken);
                    structuralChecks.Add(new ZipArchiveCandidateAssetStructuralCheck(
                        item.RelativePath, item.Kind, true,
                        $"GLB 2.0 container: {glb.MeshCount:N0} meshes, {glb.NodeCount:N0} nodes, " +
                        $"{glb.MaterialCount:N0} materials, {glb.BufferCount:N0} embedded buffers.",
                        glb.Warnings));
                }
                else
                {
                    DdsTextureInspectionReport dds = new DdsTextureInspector().Inspect(fullPath, cancellationToken);
                    structuralChecks.Add(new ZipArchiveCandidateAssetStructuralCheck(
                        item.RelativePath, item.Kind, true,
                        $"DDS metadata: {dds.Width}x{dds.Height}x{dds.Depth}, {dds.PixelFormat}, " +
                        $"{dds.MipCount:N0} mip(s), estimated payload {dds.EstimatedPayloadBytes:N0} bytes. " +
                        dds.CompatibilityAssessment,
                        dds.Warnings));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or
                                       UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                structuralChecks.Add(new ZipArchiveCandidateAssetStructuralCheck(
                    item.RelativePath, item.Kind, false,
                    $"Signature was recognized, but the format-specific structural inspector rejected the file: {ex.Message}",
                    Array.Empty<string>()));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        // A second manifest verification catches candidate files changed after
        // the initial provenance check while classification/inspection ran.
        ZipArchiveCandidateExportManifest finalManifest =
            exportService.VerifyExport(root, sourceArchivePath, cancellationToken);

        return new ZipArchiveCandidateAssetInspectionReport(
            finalManifest, inventory, verified, mismatched, extensionOnly, malformed, unknown,
            structuralChecks.AsReadOnly(),
            structuralChecks.Count(item => item.IsValid),
            structuralChecks.Count(item => !item.IsValid));
    }
}
