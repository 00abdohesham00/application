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
    int FilesHashedForDuplicates,
    long DuplicateAuditBytesHashed,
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
        CancellationToken cancellationToken = default,
        string? inventoryRoot = null)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(duplicateAudit);
        cancellationToken.ThrowIfCancellationRequested();

        if (inventory.Files is null || inventory.KindCounts is null || inventory.Warnings is null ||
            inventory.FilesClassified < 0 || inventory.TotalBytes < 0)
            throw new InvalidDataException("Source inventory summary contains invalid totals or collections.");
        if (inventory.Files.Count > MaximumInventoryItems)
            throw new InvalidDataException(
                $"Readiness report exceeds the {MaximumInventoryItems:N0}-item limit.");
        if (inventory.FilesClassified != inventory.Files.Count)
            throw new InvalidDataException(
                "Inventory summary count does not match its classified file list.");

        long calculatedInventoryBytes = 0;
        var calculatedKindCounts = new Dictionary<SourceAssetKind, int>();
        foreach (SourceAssetClassification? file in inventory.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file is null || string.IsNullOrWhiteSpace(file.FileName) ||
                string.IsNullOrWhiteSpace(file.FormatId) || string.IsNullOrWhiteSpace(file.Assessment) ||
                file.SizeBytes < 0 || !Enum.IsDefined(file.Kind) || !Enum.IsDefined(file.Evidence))
                throw new InvalidDataException("Source inventory contains an invalid classification entry.");
            calculatedInventoryBytes = checked(calculatedInventoryBytes + file.SizeBytes);
            calculatedKindCounts[file.Kind] = calculatedKindCounts.GetValueOrDefault(file.Kind) + 1;
        }

        if (calculatedInventoryBytes != inventory.TotalBytes)
            throw new InvalidDataException("Inventory byte total does not match the classified file sizes.");
        if (inventory.KindCounts.Count != calculatedKindCounts.Count ||
            calculatedKindCounts.Any(pair => !inventory.KindCounts.TryGetValue(pair.Key, out int count) || count != pair.Value))
            throw new InvalidDataException("Inventory kind counts do not match the classified file list.");
        if (duplicateAudit.FilesHashed < 0 || duplicateAudit.FilesHashed > MaximumInventoryItems ||
            duplicateAudit.BytesHashed < 0 || duplicateAudit.DuplicateGroups is null ||
            duplicateAudit.Warnings is null)
            throw new InvalidDataException("Duplicate audit summary contains invalid totals or collections.");

        string? normalizedRoot = string.IsNullOrWhiteSpace(inventoryRoot)
            ? null
            : Path.GetFullPath(inventoryRoot);
        Dictionary<string, long>? inventoryPathSizes = null;
        if (normalizedRoot is not null)
        {
            if (!Directory.Exists(normalizedRoot))
                throw new DirectoryNotFoundException("Source readiness inventory root does not exist.");
            FileSystemPathSafety.RejectReparsePoints(normalizedRoot, "Source readiness inventory root");
            inventoryPathSizes = new Dictionary<string, long>(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (SourceAssetClassification file in inventory.Files)
            {
                if (string.IsNullOrWhiteSpace(file.RelativePath))
                    throw new InvalidDataException("Root-aware readiness validation requires a relative path for every inventory item.");
                string fullPath = Path.GetFullPath(Path.Combine(normalizedRoot,
                    file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                string relative = Path.GetRelativePath(normalizedRoot, fullPath);
                if (Path.IsPathRooted(relative) || relative.Equals("..", StringComparison.Ordinal) ||
                    relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    !inventoryPathSizes.TryAdd(relative.Replace(Path.DirectorySeparatorChar, '/'), file.SizeBytes))
                    throw new InvalidDataException("Source inventory contains an unsafe or repeated relative path.");
            }
        }

        long duplicateFileCount = 0;
        long duplicateBytes = 0;
        var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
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
                if (inventoryPathSizes is not null)
                {
                    string fullPath = Path.GetFullPath(file.Path);
                    string relative = Path.GetRelativePath(normalizedRoot!, fullPath);
                    if (Path.IsPathRooted(relative) || relative.Equals("..", StringComparison.Ordinal) ||
                        relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        throw new InvalidDataException("Duplicate audit references a file outside the selected source inventory root.");
                    string normalizedRelative = relative.Replace(Path.DirectorySeparatorChar, '/');
                    if (!inventoryPathSizes.TryGetValue(normalizedRelative, out long inventorySize) ||
                        inventorySize != file.SizeBytes)
                        throw new InvalidDataException("Duplicate audit file path or size does not match the classified source inventory.");
                    FileSystemPathSafety.RejectReparsePoints(fullPath, "Readiness duplicate-audit file");
                    var currentFile = new FileInfo(fullPath);
                    currentFile.Refresh();
                    if (!currentFile.Exists || currentFile.Length != file.SizeBytes)
                        throw new InvalidDataException("Duplicate audit file is missing or its size changed after hashing.");
                }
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
                    nextStep = GetVerifiedFormatNextStep(file);
                    verified++;
                    break;
                case SourceAssetEvidence.ExtensionCandidate:
                    state = SourceAssetReadinessState.CandidateNeedsInspector;
                    nextStep = GetCandidateNextStep(file);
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
            duplicateAudit.FilesHashed,
            duplicateAudit.BytesHashed,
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
    private static string GetVerifiedFormatNextStep(SourceAssetClassification file) =>
        file.Kind switch
        {
            SourceAssetKind.Ps4Package =>
                "Run Ps4PkgHeaderInspector to validate the package header, entry table, content identity and payload ranges. This does not decrypt package content.",
            SourceAssetKind.Ps4ParamSfo =>
                "Run Ps4SfoInspector to validate PARAM.SFO entries and extract the available title/content metadata.",
            SourceAssetKind.DdsTexture =>
                "Run DdsTextureInspector to validate the DDS header, dimensions, resource type, mip count and supported pixel format before texture conversion.",
            SourceAssetKind.PngTexture =>
                "Run PngStructuralInspector to validate PNG chunks and CRCs, then decode and read back the image before using it.",
            SourceAssetKind.BmpTexture or SourceAssetKind.TiffTexture or
                SourceAssetKind.JpegTexture or SourceAssetKind.TgaTexture =>
                "Run RasterTextureHeaderInspector for dimensions, then use the matching decoder and read-back validation. Header dimensions alone do not prove full image integrity.",
            SourceAssetKind.GltfBinary =>
                "Run GlbStructuralInspector, then validate supported accessors, geometry, materials and dependencies before generating intermediate mesh assets.",
            SourceAssetKind.Ktx2Texture =>
                "The KTX2 identifier and fixed header were recognized, but a complete KTX2 structural inspector/decoder is not integrated yet. Preserve the source and validate its level index and data-format descriptor before conversion.",
            _ =>
                "Run the format-specific structural inspector; signature recognition alone is not full validation."
        };

    private static string GetCandidateNextStep(SourceAssetClassification file) =>
        file.Kind switch
        {
            SourceAssetKind.ObjMeshCandidate =>
                "Run ObjModelInspector to validate vertex, normal, UV and face references; then resolve and inspect every referenced MTL and texture. The .obj extension is not proof of format.",
            SourceAssetKind.MtlMaterialCandidate =>
                "Parse the MTL with the material preparation workflow and validate every referenced texture path against the selected source root. The .mtl extension is not proof of format.",
            SourceAssetKind.TtGamesDatCandidate =>
                "Run TtGamesDatHeaderInspector and provide its matching HDR companion when required. Do not infer archive layout from the .dat extension alone.",
            SourceAssetKind.TtGamesHdrCandidate =>
                "Locate the corresponding DAT using verified package/game metadata; only inspect the pair when the relationship is unambiguous. Do not pair files by directory proximity alone.",
            SourceAssetKind.TtGamesGhGResourceCandidate =>
                "Run the TT Games GHG/GSC chunk inventory on the selected file. Opt in to bounded NuRenderMesh structural parsing for MESH >= 0xAD, export candidate HSEM samples for external format validation, and export raw payloads for buffer-level research. Candidate boundaries, marker discovery and point-cloud positions are not proof of complete geometry, topology, or native conversion.",
            SourceAssetKind.GameSpecificBinaryCandidate =>
                "Identify the resource using authorized documentation and samples from the exact game/build. Keep it unchanged until its container, compression and encryption are established.",
            SourceAssetKind.Ktx2Texture =>
                "KTX2 is only an extension candidate here. Verify its identifier, fixed header, level index and data-format descriptor with a dedicated parser before decoding.",
            _ =>
                "Inspect the content with a format-specific parser; do not trust the extension alone."
        };

}
