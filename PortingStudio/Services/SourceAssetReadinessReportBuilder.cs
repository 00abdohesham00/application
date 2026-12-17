namespace PortingStudio.Services;

public enum SourceAssetReadinessState
{
    SignatureVerifiedNeedsInspector,
    CandidateNeedsInspector,
    MalformedOrTruncated,
    UnknownFormat
}

public sealed record SourceAssetReadinessItem(
    string FileName,
    long SizeBytes,
    SourceAssetKind Kind,
    SourceAssetEvidence Evidence,
    SourceAssetReadinessState State,
    string NextStep,
    string Assessment,
    string RelativePath = "");

public sealed record SourceAssetReadinessReport(
    int FilesReviewed,
    long InventoryBytes,
    int SignatureVerifiedCount,
    int CandidateCount,
    int MalformedCount,
    int UnknownCount,
    int DuplicateGroupCount,
    int FilesInDuplicateGroups,
    IReadOnlyList<SourceAssetReadinessItem> Items,
    IReadOnlyList<SourceAssetDuplicateGroup> DuplicateGroups,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Combines source-file signature inventory and byte-duplicate findings into
/// a conservative, read-only readiness summary. "Verified" means only that a
/// recognized file signature was found; it never means decoded or convertible.
/// </summary>
public sealed class SourceAssetReadinessReportBuilder
{
    private const int MaximumInventoryItems = 100_000;

    public SourceAssetReadinessReport Build(
        SourceAssetInventoryReport inventory,
        SourceAssetDuplicateAuditReport duplicateAudit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(duplicateAudit);
        cancellationToken.ThrowIfCancellationRequested();

        if (inventory.Files.Count > MaximumInventoryItems)
            throw new InvalidDataException(
                $"Readiness report exceeds the {MaximumInventoryItems:N0}-item limit.");
        if (inventory.FilesClassified != inventory.Files.Count)
            throw new InvalidDataException(
                "Inventory summary count does not match its classified file list.");
        if (duplicateAudit.FilesHashed < 0 || duplicateAudit.FilesHashed > MaximumInventoryItems ||
            duplicateAudit.BytesHashed < 0 || duplicateAudit.DuplicateGroups is null ||
            duplicateAudit.Warnings is null)
            throw new InvalidDataException("Duplicate audit summary contains invalid totals or collections.");

        long duplicateFileCount = 0;
        long duplicateBytes = 0;
        var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SourceAssetDuplicateGroup? group in duplicateAudit.DuplicateGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group is null || group.Files is null || group.Files.Count < 2 ||
                group.Sha256 is null || group.Sha256.Length != 64 ||
                !group.Sha256.All(char.IsAsciiHexDigit) || group.SizeBytes < 0 ||
                !seenHashes.Add(group.Sha256))
                throw new InvalidDataException("Duplicate audit contains an invalid or repeated duplicate group.");

            foreach (SourceAssetDuplicateFile? file in group.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file is null || string.IsNullOrWhiteSpace(file.Path) ||
                    file.SizeBytes != group.SizeBytes || !seenPaths.Add(file.Path))
                    throw new InvalidDataException("Duplicate audit contains an invalid, mismatched, or repeated file entry.");
            }

            duplicateFileCount = checked(duplicateFileCount + group.Files.Count);
            duplicateBytes = checked(duplicateBytes + checked(group.SizeBytes * group.Files.Count));
        }

        if (duplicateFileCount > duplicateAudit.FilesHashed || duplicateBytes > duplicateAudit.BytesHashed)
            throw new InvalidDataException("Duplicate audit duplicate groups exceed the reported hashing totals.");

        var items = new List<SourceAssetReadinessItem>(inventory.Files.Count);
        int verified = 0, candidates = 0, malformed = 0, unknown = 0;
        foreach (SourceAssetClassification file in inventory.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SourceAssetReadinessState state;
            string nextStep;

            switch (file.Evidence)
            {
                case SourceAssetEvidence.SignatureVerified:
                case SourceAssetEvidence.SignatureExtensionMismatch:
                    state = SourceAssetReadinessState.SignatureVerifiedNeedsInspector;
                    nextStep = "Run the format-specific structural inspector; signature recognition alone is not full validation.";
                    verified++;
                    break;
                case SourceAssetEvidence.ExtensionCandidate:
                    state = SourceAssetReadinessState.CandidateNeedsInspector;
                    nextStep = "Inspect the content with a format-specific parser; do not trust the extension alone.";
                    candidates++;
                    break;
                case SourceAssetEvidence.MalformedSignature:
                    state = SourceAssetReadinessState.MalformedOrTruncated;
                    nextStep = "Quarantine from automated conversion and inspect the malformed or truncated header.";
                    malformed++;
                    break;
                default:
                    state = SourceAssetReadinessState.UnknownFormat;
                    nextStep = "Keep unchanged and identify the format using authorized format documentation or samples.";
                    unknown++;
                    break;
            }

            items.Add(new SourceAssetReadinessItem(
                file.FileName, file.SizeBytes, file.Kind, file.Evidence,
                state, nextStep, file.Assessment, file.RelativePath));
        }

        items.Sort((left, right) =>
        {
            int byName = StringComparer.OrdinalIgnoreCase.Compare(left.FileName, right.FileName);
            return byName != 0 ? byName : left.SizeBytes.CompareTo(right.SizeBytes);
        });

        cancellationToken.ThrowIfCancellationRequested();
        string[] limitations =
        [
            "This report is triage, not a conversion approval or compatibility certification.",
            "A recognized signature does not establish that the complete file structure is valid.",
            "Extension-only candidates remain unverified until a format-specific inspector accepts them.",
            "Duplicate groups mean byte-identical SHA-256 matches only; semantic equivalence is not inferred.",
            "Encrypted or proprietary resources are not decrypted, extracted, decoded, or rewritten by this report.",
            "No native Xbox 360 XPR/XG texture, compiled shader bytecode, XEX, or playable port is produced."
        ];
        string[] warnings = inventory.Warnings
            .Concat(duplicateAudit.Warnings)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new SourceAssetReadinessReport(
            items.Count,
            inventory.TotalBytes,
            verified,
            candidates,
            malformed,
            unknown,
            duplicateAudit.DuplicateGroups.Count,
            duplicateAudit.DuplicateGroups.Sum(group => group.Files.Count),
            items,
            duplicateAudit.DuplicateGroups,
            warnings,
            limitations);
    }
}
