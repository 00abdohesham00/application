using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Ps4PkgMetadataVerificationReport(
    string OutputDirectory,
    int EntriesDeclared,
    int EntriesVerified,
    long BytesVerified,
    IReadOnlyList<string> Issues)
{
    public bool IsValid => Issues.Count == 0 && EntriesDeclared == EntriesVerified;
}

public sealed record Ps4PkgMetadataSourceVerificationReport(
    Ps4PkgMetadataVerificationReport OutputVerification,
    int SourceEntriesMatched,
    long SourceBytesHashed,
    IReadOnlyList<string> Issues)
{
    public bool IsValid => OutputVerification.IsValid && Issues.Count == 0;
}

/// <summary>
/// Reopens a plaintext PKG metadata extraction and verifies its manifest,
/// file boundaries, exact file set, lengths, and SHA-256 hashes. It does not
/// interpret or decrypt the extracted metadata.
/// </summary>
public sealed class Ps4PkgMetadataExtractionVerifier
{
    public const int MaximumReportBytes = 16 * 1024 * 1024;
    private const int BufferSize = 128 * 1024;
    private const int MaximumEntries = 100_000;
    private const int MaximumInventoryEntries = 200_000;

    private static readonly IReadOnlyDictionary<uint, string> AllowedEntryPaths = new Dictionary<uint, string>
    {
        [0x1000] = "param.sfo",
        [0x1001] = "playgo-chunk.dat",
        [0x1002] = "playgo-chunk.sha",
        [0x1003] = "playgo-manifest.xml",
        [0x1004] = "pronunciation.xml",
        [0x1005] = "pronunciation.sig",
        [0x1008] = "app/playgo-chunk.dat",
        [0x1009] = "app/playgo-chunk.sha",
        [0x100A] = "app/playgo-manifest.xml",
        [0x1200] = "icon0.png",
        [0x1220] = "pic0.png",
        [0x1240] = "snd0.at9",
        [0x1260] = "changeinfo/changeinfo.xml",
        [0x1280] = "icon0.dds",
        [0x12A0] = "pic0.dds",
        [0x1400] = "trophy/trophy00.trp"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> AllowedRelativePaths = new(StringComparer.Ordinal)
    {
        "param.sfo", "playgo-chunk.dat", "playgo-chunk.sha",
        "playgo-manifest.xml", "pronunciation.xml", "pronunciation.sig",
        "app/playgo-chunk.dat", "app/playgo-chunk.sha", "app/playgo-manifest.xml",
        "icon0.png", "pic0.png", "snd0.at9", "changeinfo/changeinfo.xml",
        "icon0.dds", "pic0.dds", "trophy/trophy00.trp"
    };

    public Ps4PkgMetadataVerificationReport Verify(
        string outputRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(outputRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("PS4 PKG metadata extraction directory was not found.");
        FileSystemPathSafety.RejectReparsePoints(root, "PS4 PKG metadata output root");

        string reportPath = Path.Combine(root, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        if (!File.Exists(reportPath))
            throw new FileNotFoundException("PS4 PKG metadata extraction report was not found.", reportPath);
        FileSystemPathSafety.RejectReparsePoints(reportPath, "PS4 PKG metadata report");

        byte[] reportBytes;
        using (var stream = new FileStream(
            reportPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.SequentialScan))
        {
            if (stream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("PS4 PKG metadata report size is outside verifier limits.");
            reportBytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(reportBytes);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("PS4 PKG metadata report grew beyond its inspected size.");
        }

        using JsonDocument reportDocument = JsonDocument.Parse(reportBytes,
            new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
        ValidateReportJson(reportDocument.RootElement);
        Ps4PkgMetadataExtractionReport? report =
            JsonSerializer.Deserialize<Ps4PkgMetadataExtractionReport>(reportBytes, JsonOptions);

        if (report is null || report.SchemaVersion != 1 ||
            report.CreatedUtc == default ||
            string.IsNullOrWhiteSpace(report.SourceFileName) ||
            Path.GetFileName(report.SourceFileName) != report.SourceFileName ||
            report.SourceFileName.Length > 260 || report.SourceFileName.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(report.ContentId) || report.ContentId.Length > 64 ||
            report.ContentId.Any(char.IsControl) ||
            report.EntriesExamined < 0 || report.EntriesExamined > MaximumInventoryEntries ||
            report.BytesWritten < 0 || report.BytesWritten > 1024L * 1024 * 1024 ||
            report.Limitations is null || report.Limitations.Count is < 1 or > 32 ||
            report.Limitations.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 2048) ||
            report.ExtractedEntries is null || report.SkippedEntries is null ||
            report.ExtractedEntries.Count > MaximumEntries ||
            report.SkippedEntries.Count > MaximumEntries ||
            report.EntriesExamined != report.ExtractedEntries.Count + report.SkippedEntries.Count)
            throw new InvalidDataException("PS4 PKG metadata report schema or summary fields are invalid.");

        foreach (Ps4PkgSkippedMetadataEntry skipped in report.SkippedEntries)
        {
            if (skipped is null || string.IsNullOrWhiteSpace(skipped.EntryName) ||
                skipped.EntryName.Length > 256 || skipped.EntryName.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(skipped.Reason) || skipped.Reason.Length > 4096 ||
                skipped.Reason.Any(char.IsControl))
                throw new InvalidDataException("PKG metadata report contains an invalid skipped-entry description.");
        }

        var issues = new List<string>();
        var expectedFiles = new HashSet<string>(PathComparer())
        {
            Ps4PkgUnencryptedMetadataExtractor.ReportFileName
        };
        var entryIds = new HashSet<uint>();
        long declaredBytes = 0;
        long verifiedBytes = 0;
        int verifiedEntries = 0;

        foreach (Ps4PkgExtractedMetadataEntry entry in report.ExtractedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is null || entry.SizeBytes is <= 0 or > 256L * 1024 * 1024 ||
                !entryIds.Add(entry.EntryId))
                throw new InvalidDataException("PKG metadata report contains an invalid or duplicate extracted entry.");

            string relative = ValidateRelativePath(entry.RelativePath);
            string manifestRelative = relative.Replace(Path.DirectorySeparatorChar, '/');
            if (!AllowedEntryPaths.TryGetValue(entry.EntryId, out string? expectedRelativePath) ||
                !string.Equals(manifestRelative, expectedRelativePath, StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"PKG metadata entry ID 0x{entry.EntryId:X4} does not match its fixed allowlist output path.");
            if (!expectedFiles.Add(manifestRelative))
                throw new InvalidDataException("PKG metadata report contains duplicate output paths.");
            if (entry.Sha256 is null || entry.Sha256.Length != 64 ||
                !entry.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException($"PKG metadata entry {entry.EntryId} has an invalid SHA-256 value.");

            declaredBytes = checked(declaredBytes + entry.SizeBytes);
            if (declaredBytes > 1024L * 1024 * 1024)
                throw new InvalidDataException("PKG metadata report exceeds the 1 GiB aggregate verifier limit.");

            string filePath = SafePath(root, relative);
            if (!File.Exists(filePath))
            {
                issues.Add($"Missing extracted metadata file: {relative}");
                continue;
            }
            FileSystemPathSafety.RejectReparsePoints(filePath, $"PKG metadata file {relative}");

            using var file = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                BufferSize, FileOptions.SequentialScan);
            if (file.Length != entry.SizeBytes)
            {
                issues.Add($"Size mismatch for {relative}: expected {entry.SizeBytes}, found {file.Length}.");
                continue;
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[BufferSize];
            int read;
            while ((read = file.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            if (file.Length != entry.SizeBytes)
            {
                issues.Add($"File length changed while verifying {relative}.");
                continue;
            }

            byte[] expected = Convert.FromHexString(entry.Sha256);
            if (!CryptographicOperations.FixedTimeEquals(expected, hash.GetHashAndReset()))
            {
                issues.Add($"SHA-256 mismatch for {relative}.");
                continue;
            }

            verifiedEntries++;
            verifiedBytes = checked(verifiedBytes + entry.SizeBytes);
        }

        if (declaredBytes != report.BytesWritten)
            throw new InvalidDataException("PKG metadata report byte total does not match its extracted entries.");

        // Derive the only permitted directory paths from the allowlisted
        // output files. Walk manually so reparse-point directories are rejected
        // before traversal and unexpected empty folders cannot go unnoticed.
        var expectedDirectories = new HashSet<string>(StringComparer.Ordinal);
        foreach (string expectedFile in expectedFiles)
        {
            int separator = expectedFile.LastIndexOf('/');
            while (separator > 0)
            {
                expectedDirectories.Add(expectedFile[..separator]);
                separator = expectedFile.LastIndexOf('/', separator - 1);
            }
        }

        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);
        int inventoryEntries = 0;
        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "PKG metadata output directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++inventoryEntries > MaximumInventoryEntries)
                    throw new InvalidDataException("PKG metadata output exceeds the 200,000-entry inventory limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("PKG metadata output cannot contain reparse points.");
                string relative = Path.GetRelativePath(root, entry).Replace(Path.DirectorySeparatorChar, '/');
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!expectedDirectories.Contains(relative))
                        issues.Add($"Unexpected directory is present in extraction output: {relative}");
                    pendingDirectories.Push(entry);
                }
                else if (!expectedFiles.Contains(relative))
                {
                    issues.Add($"Unexpected file is present in extraction output: {relative}");
                }
            }
        }

        return new Ps4PkgMetadataVerificationReport(
            root, report.ExtractedEntries.Count, verifiedEntries,
            verifiedBytes, issues.AsReadOnly());
    }

    /// <summary>
    /// Verifies the extracted files and confirms that every manifest entry maps
    /// back to the selected source PKG. Extracted plaintext payloads are hashed
    /// again directly from the package; skipped records are matched to the
    /// source entry table. No decryption is performed.
    /// </summary>
    public Ps4PkgMetadataSourceVerificationReport VerifyAgainstPackage(
        string outputRoot,
        string pkgPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pkgPath);
        cancellationToken.ThrowIfCancellationRequested();

        Ps4PkgMetadataVerificationReport outputVerification = Verify(outputRoot, cancellationToken);
        var issues = new List<string>();
        string source = Path.GetFullPath(pkgPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("PS4 PKG source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "PS4 PKG provenance source");

        string root = Path.GetFullPath(outputRoot);
        string reportPath = Path.Combine(root, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        byte[] reportBytes;
        using (var reportStream = new FileStream(
            reportPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.SequentialScan))
        {
            if (reportStream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("PS4 PKG metadata report size is outside verifier limits.");
            reportBytes = new byte[checked((int)reportStream.Length)];
            reportStream.ReadExactly(reportBytes);
            if (reportStream.ReadByte() != -1)
                throw new InvalidDataException("PS4 PKG metadata report grew beyond its inspected size.");
        }

        using JsonDocument document = JsonDocument.Parse(reportBytes,
            new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
        ValidateReportJson(document.RootElement);
        Ps4PkgMetadataExtractionReport report =
            JsonSerializer.Deserialize<Ps4PkgMetadataExtractionReport>(reportBytes, JsonOptions)
            ?? throw new InvalidDataException("PS4 PKG metadata report could not be deserialized.");

        using var sourceStream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.RandomAccess);
        long sourceLength = sourceStream.Length;
        var inspector = new Ps4PkgHeaderInspector();
        Ps4PkgHeaderReport header = inspector.Inspect(source, cancellationToken);
        IReadOnlyList<Ps4PkgEntryReport> sourceEntries = inspector.ReadEntries(source, cancellationToken);
        if (sourceStream.Length != sourceLength || header.ActualPackageSize != sourceLength)
            throw new IOException("PS4 PKG source length changed during provenance verification.");

        if (!string.Equals(report.SourceFileName, Path.GetFileName(source), StringComparison.Ordinal))
            issues.Add("Extraction report source filename does not match the selected PKG.");
        if (!string.Equals(report.ContentId, header.ContentId, StringComparison.Ordinal))
            issues.Add("Extraction report content ID does not match the selected PKG.");
        if (report.EntriesExamined != sourceEntries.Count)
            issues.Add($"Extraction report examined {report.EntriesExamined} entries, but the source PKG contains {sourceEntries.Count}.");

        var matched = new bool[sourceEntries.Count];
        var matchedKinds = new string?[sourceEntries.Count];
        var skippedReasonsBySourceIndex = new string?[sourceEntries.Count];
        var sourceIndexesById = new Dictionary<uint, List<int>>();
        var sourceIndexesByIdAndName = new Dictionary<(uint EntryId, string EntryName), Queue<int>>();
        for (int index = 0; index < sourceEntries.Count; index++)
        {
            Ps4PkgEntryReport sourceEntry = sourceEntries[index];
            if (!sourceIndexesById.TryGetValue(sourceEntry.Id, out List<int>? idIndexes))
            {
                idIndexes = new List<int>();
                sourceIndexesById.Add(sourceEntry.Id, idIndexes);
            }
            idIndexes.Add(index);

            var key = (sourceEntry.Id, sourceEntry.KnownName);
            if (!sourceIndexesByIdAndName.TryGetValue(key, out Queue<int>? namedIndexes))
            {
                namedIndexes = new Queue<int>();
                sourceIndexesByIdAndName.Add(key, namedIndexes);
            }
            namedIndexes.Enqueue(index);
        }

        int matchedCount = 0;
        long sourceBytesHashed = 0;
        foreach (Ps4PkgExtractedMetadataEntry extracted in report.ExtractedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int candidateCount = sourceIndexesById.TryGetValue(extracted.EntryId, out List<int>? candidates)
                ? candidates.Count
                : 0;
            int sourceIndex = candidateCount == 1 ? candidates![0] : -1;
            if (sourceIndex >= 0 && matched[sourceIndex])
            {
                candidateCount = 0;
                sourceIndex = -1;
            }
            if (candidateCount != 1 || sourceIndex < 0)
            {
                issues.Add($"Extracted entry 0x{extracted.EntryId:X4} maps to {candidateCount} unmatched source records; provenance is ambiguous.");
                continue;
            }

            Ps4PkgEntryReport sourceEntry = sourceEntries[sourceIndex];
            matched[sourceIndex] = true;
            matchedKinds[sourceIndex] = "extracted";
            matchedCount++;
            if (sourceEntry.IsEncrypted)
            {
                issues.Add($"Extracted entry 0x{extracted.EntryId:X4} is marked encrypted in the source PKG.");
                continue;
            }
            if (sourceEntry.Size != extracted.SizeBytes)
            {
                issues.Add($"Extracted entry 0x{extracted.EntryId:X4} size differs from the source PKG.");
                continue;
            }

            sourceStream.Position = sourceEntry.Offset;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[BufferSize];
            long remaining = sourceEntry.Size;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int requested = (int)Math.Min(buffer.Length, remaining);
                int read = sourceStream.Read(buffer, 0, requested);
                if (read == 0)
                    throw new EndOfStreamException($"PS4 PKG entry 0x{sourceEntry.Id:X4} ended before its declared size.");
                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }
            sourceBytesHashed = checked(sourceBytesHashed + sourceEntry.Size);
            string sourceHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(sourceHash, extracted.Sha256, StringComparison.OrdinalIgnoreCase))
                issues.Add($"Extracted entry 0x{extracted.EntryId:X4} SHA-256 does not match the original PKG payload.");
        }

        foreach (Ps4PkgSkippedMetadataEntry skipped in report.SkippedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (skipped.EntryId, skipped.EntryName);
            if (!sourceIndexesByIdAndName.TryGetValue(key, out Queue<int>? candidates))
            {
                issues.Add($"Skipped entry 0x{skipped.EntryId:X4} does not map to an unmatched source PKG record.");
                continue;
            }

            while (candidates.Count > 0 && matched[candidates.Peek()])
                candidates.Dequeue();
            if (candidates.Count == 0)
            {
                issues.Add($"Skipped entry 0x{skipped.EntryId:X4} does not map to an unmatched source PKG record.");
                continue;
            }

            int skippedSourceIndex = candidates.Dequeue();
            matched[skippedSourceIndex] = true;
            matchedKinds[skippedSourceIndex] = "skipped";
            skippedReasonsBySourceIndex[skippedSourceIndex] = skipped.Reason;
            matchedCount++;
        }

        // Re-run the extractor's deterministic eligibility policy against the
        // original source table. Provenance alone is insufficient: a tampered
        // report must not be allowed to relabel an eligible plaintext entry as
        // skipped and still pass source verification.
        long policyBytesWritten = 0;
        var policyOutputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < sourceEntries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Ps4PkgEntryReport sourceEntry = sourceEntries[index];
            string? expectedSkipReason = null;

            if (sourceEntry.IsEncrypted)
            {
                expectedSkipReason = "Entry is marked encrypted. Decryption is not attempted.";
            }
            else if (!AllowedEntryPaths.TryGetValue(sourceEntry.Id, out string? allowedPath))
            {
                expectedSkipReason = "Entry is not in the conservative plaintext metadata allowlist.";
            }
            else if (sourceEntry.Size == 0)
            {
                expectedSkipReason = "Entry is empty.";
            }
            else if (sourceEntry.Size > 256L * 1024 * 1024)
            {
                expectedSkipReason = "Entry exceeds the 256 MiB per-file extraction limit.";
            }
            else if (policyBytesWritten > 1024L * 1024 * 1024 - sourceEntry.Size)
            {
                expectedSkipReason = "Entry would exceed the 1024 MiB aggregate extraction limit.";
            }
            else if (!policyOutputPaths.Add(allowedPath))
            {
                issues.Add($"Source PKG contains multiple eligible entries targeting '{allowedPath}'; the extractor must reject this ambiguous output.");
            }

            if (expectedSkipReason is not null)
            {
                if (matchedKinds[index] != "skipped")
                    issues.Add($"Source PKG entry 0x{sourceEntry.Id:X4} must be skipped: {expectedSkipReason}");
                else if (!string.Equals(skippedReasonsBySourceIndex[index], expectedSkipReason, StringComparison.Ordinal))
                    issues.Add($"Skipped source PKG entry 0x{sourceEntry.Id:X4} has an unjustified or inaccurate skip reason.");
                continue;
            }

            if (matchedKinds[index] != "extracted")
            {
                issues.Add($"Eligible plaintext source PKG entry 0x{sourceEntry.Id:X4} was incorrectly reported as skipped.");
                continue;
            }

            policyBytesWritten = checked(policyBytesWritten + sourceEntry.Size);
        }

        if (policyBytesWritten != report.BytesWritten)
            issues.Add("Extraction report byte total does not match the deterministic source-entry extraction policy.");

        int unmatched = matched.Count(value => !value);
        if (unmatched > 0)
            issues.Add($"{unmatched} source PKG entry record(s) are not represented in the extraction report.");
        if (sourceStream.Length != sourceLength)
            issues.Add("PS4 PKG source length changed during provenance verification.");

        issues.AddRange(outputVerification.Issues);
        return new Ps4PkgMetadataSourceVerificationReport(
            outputVerification, matchedCount, sourceBytesHashed, issues.AsReadOnly());
    }

    private static void ValidateReportJson(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("PS4 PKG metadata report root must be a JSON object.");
        string[] reportProperties =
        [
            "schemaVersion", "createdUtc", "sourceFileName", "contentId", "entriesExamined",
            "bytesWritten", "extractedEntries", "skippedEntries", "limitations"
        ];
        ValidateObject(root, reportProperties, "report");
        RequireProperties(root, reportProperties, "report");

        if (root.TryGetProperty("extractedEntries", out JsonElement extracted))
        {
            if (extracted.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("PS4 PKG extractedEntries must be a JSON array.");
            foreach (JsonElement entry in extracted.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("PS4 PKG extracted entries must be JSON objects.");
                string[] properties = ["entryId", "relativePath", "sizeBytes", "sha256"];
                ValidateObject(entry, properties, "extracted entry");
                RequireProperties(entry, properties, "extracted entry");
            }
        }

        if (root.TryGetProperty("skippedEntries", out JsonElement skipped))
        {
            if (skipped.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("PS4 PKG skippedEntries must be a JSON array.");
            foreach (JsonElement entry in skipped.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("PS4 PKG skipped entries must be JSON objects.");
                string[] properties = ["entryId", "entryName", "reason"];
                ValidateObject(entry, properties, "skipped entry");
                RequireProperties(entry, properties, "skipped entry");
            }
        }

        if (root.TryGetProperty("limitations", out JsonElement limitations) &&
            (limitations.ValueKind != JsonValueKind.Array ||
             limitations.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String)))
            throw new InvalidDataException("PS4 PKG limitations must be an array of strings.");
    }

    private static void RequireProperties(
        JsonElement element,
        IReadOnlyCollection<string> requiredProperties,
        string description)
    {
        foreach (string required in requiredProperties)
        {
            if (!element.TryGetProperty(required, out _))
                throw new InvalidDataException(
                    "PS4 PKG " + description + " is missing required JSON property '" + required + "'.");
        }
    }

    private static void ValidateObject(
        JsonElement element,
        IReadOnlyCollection<string> allowedProperties,
        string description)
    {
        var allowed = new HashSet<string>(allowedProperties, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                throw new InvalidDataException(
                    "PS4 PKG " + description + " contains a duplicate or case-variant JSON property '" +
                    property.Name + "'.");
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException(
                    "PS4 PKG " + description + " contains an unsupported JSON property '" +
                    property.Name + "'.");
        }
    }

    private static string ValidateRelativePath(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Contains(':') || relative.Contains('\\') ||
            relative.Split('/').Any(part => part.Length == 0 || part is "." or ".."))
            throw new InvalidDataException("PKG metadata report contains an unsafe relative path.");

        string normalized = relative.Replace('/', Path.DirectorySeparatorChar);
        if (!AllowedRelativePaths.Contains(relative))
            throw new InvalidDataException("PKG metadata report references a path outside the extraction allowlist.");
        return normalized;
    }

    private static string SafePath(string root, string relative)
    {
        string full = Path.GetFullPath(Path.Combine(root, relative));
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, PathComparison()))
            throw new InvalidDataException("PKG metadata report path escapes its output directory.");
        return full;
    }

    private static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
