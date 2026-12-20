namespace PortingStudio.Services;

public sealed record ZipArchiveCandidateAssetInspectionReport(
    ZipArchiveCandidateExportManifest ExportManifest,
    SourceAssetInventoryReport AssetInventory,
    int SignatureVerifiedCount,
    int SignatureExtensionMismatchCount,
    int ExtensionOnlyCandidateCount,
    int MalformedSignatureCount,
    int UnknownCount);

/// <summary>
/// Connects verified ZIP candidate exports to the existing bounded source-asset
/// signature classifier. Export provenance and every output hash are checked
/// before any candidate is classified. No format-specific decoder is invoked.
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
        ZipArchiveCandidateExportManifest manifest =
            new ZipArchiveCandidateExportService().VerifyExport(root, sourceArchivePath, cancellationToken);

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

        cancellationToken.ThrowIfCancellationRequested();
        return new ZipArchiveCandidateAssetInspectionReport(
            manifest, inventory, verified, mismatched, extensionOnly, malformed, unknown);
    }
}
