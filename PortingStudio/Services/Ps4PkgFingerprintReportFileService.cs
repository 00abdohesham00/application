using System.Text.Json;

namespace PortingStudio.Services;

/// <summary>
/// Writes and reopens bounded PS4 raw-entry fingerprint inventories. The
/// reader validates the report structure and summary invariants; without the
/// original PKG it cannot independently prove the stored payload hashes.
/// </summary>
public sealed class Ps4PkgFingerprintReportFileService
{
    public const int MaximumReportBytes = 64 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly string[] ReportProperties =
    [
        "schemaVersion", "sourceFileName", "sourceLength", "contentId",
        "entryCount", "bytesHashed", "encryptedEntryCount", "entries", "limitations"
    ];

    private static readonly string[] EntryProperties =
    [
        "entryId", "entryName", "offset", "size", "isEncrypted", "rawPayloadSha256"
    ];

    public async Task WriteAtomicAsync(
        string reportPath,
        Ps4PkgFingerprintReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateModel(report, cancellationToken);

        string output = Path.GetFullPath(reportPath);
        string? parent = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("Fingerprint report destination folder does not exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "PKG fingerprint report destination");
        if (File.Exists(output) && (File.GetAttributes(output) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Refusing to replace a reparse-point fingerprint report.");

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions);
        if (bytes.Length is <= 0 or > MaximumReportBytes)
            throw new InvalidDataException("Serialized PKG fingerprint report exceeds the 64 MiB report limit.");

        string temporary = Path.Combine(parent,
            "." + Path.GetFileName(output) + "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            _ = Read(temporary, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, output, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch { /* Preserve the original write, validation, or publication error. */ }
        }
    }

    public Ps4PkgFingerprintReport Read(
        string reportPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(reportPath);
        if (!File.Exists(path))
            throw new FileNotFoundException("PKG fingerprint report was not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "PKG fingerprint report");

        byte[] bytes;
        using (var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            if (stream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("PKG fingerprint report size is outside the 64 MiB reader limit.");
            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("PKG fingerprint report grew beyond its inspected size.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using JsonDocument document = JsonDocument.Parse(bytes,
            new JsonDocumentOptions { MaxDepth = 16, CommentHandling = JsonCommentHandling.Disallow });
        ValidateJson(document.RootElement);
        Ps4PkgFingerprintReport? report =
            JsonSerializer.Deserialize<Ps4PkgFingerprintReport>(bytes, JsonOptions);
        if (report is null)
            throw new InvalidDataException("PKG fingerprint report could not be deserialized.");
        ValidateModel(report, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return report;
    }

    public Ps4PkgFingerprintComparisonReport CompareSavedReports(
        string beforeReportPath,
        string afterReportPath,
        CancellationToken cancellationToken = default)
    {
        Ps4PkgFingerprintReport before = Read(beforeReportPath, cancellationToken);
        Ps4PkgFingerprintReport after = Read(afterReportPath, cancellationToken);
        return new Ps4PkgFingerprintComparisonService().Compare(before, after, cancellationToken);
    }

    public Ps4PkgFingerprintReport VerifyAgainstPackage(
        string reportPath,
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        Ps4PkgFingerprintReport saved = Read(reportPath, cancellationToken);
        Ps4PkgFingerprintReport current =
            new Ps4PkgEntryFingerprintService().Fingerprint(packagePath, cancellationToken);
        if (!string.Equals(saved.SourceFileName, current.SourceFileName, StringComparison.Ordinal) ||
            saved.SourceLength != current.SourceLength ||
            !string.Equals(saved.ContentId, current.ContentId, StringComparison.Ordinal) ||
            saved.EntryCount != current.EntryCount ||
            saved.BytesHashed != current.BytesHashed ||
            saved.EncryptedEntryCount != current.EncryptedEntryCount)
            throw new InvalidDataException("Saved PKG fingerprint summary does not match the selected source package.");

        for (int i = 0; i < saved.Entries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Ps4PkgEntryFingerprint expected = saved.Entries[i];
            Ps4PkgEntryFingerprint actual = current.Entries[i];
            if (expected.EntryId != actual.EntryId ||
                !string.Equals(expected.EntryName, actual.EntryName, StringComparison.Ordinal) ||
                expected.Offset != actual.Offset || expected.Size != actual.Size ||
                expected.IsEncrypted != actual.IsEncrypted ||
                !string.Equals(expected.RawPayloadSha256, actual.RawPayloadSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Saved PKG fingerprint entry at index {i} does not match the selected source package.");
        }

        return saved;
    }

    private static void ValidateModel(
        Ps4PkgFingerprintReport report, CancellationToken cancellationToken)
    {
        _ = new Ps4PkgFingerprintComparisonService().Compare(report, report, cancellationToken);
    }

    private static void ValidateJson(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("PKG fingerprint report root must be a JSON object.");
        ValidateObject(root, ReportProperties, "report");
        RequireProperties(root, ReportProperties, "report");

        JsonElement entries = root.GetProperty("entries");
        if (entries.ValueKind != JsonValueKind.Array ||
            entries.GetArrayLength() > Ps4PkgEntryFingerprintService.MaximumEntries)
            throw new InvalidDataException("PKG fingerprint entries must be a bounded JSON array.");
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("PKG fingerprint entries must be JSON objects.");
            ValidateObject(entry, EntryProperties, "entry");
            RequireProperties(entry, EntryProperties, "entry");
        }

        JsonElement limitations = root.GetProperty("limitations");
        if (limitations.ValueKind != JsonValueKind.Array ||
            limitations.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            throw new InvalidDataException("PKG fingerprint limitations must be an array of strings.");
    }

    private static void ValidateObject(
        JsonElement element, IReadOnlyCollection<string> allowedProperties, string label)
    {
        var allowed = new HashSet<string>(allowedProperties, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                throw new InvalidDataException($"PKG fingerprint {label} contains a duplicate or case-variant JSON property.");
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException($"PKG fingerprint {label} contains unsupported JSON property '{property.Name}'.");
        }
    }

    private static void RequireProperties(
        JsonElement element, IReadOnlyCollection<string> requiredProperties, string label)
    {
        foreach (string required in requiredProperties)
            if (!element.TryGetProperty(required, out _))
                throw new InvalidDataException($"PKG fingerprint {label} is missing required JSON property '{required}'.");
    }
}
