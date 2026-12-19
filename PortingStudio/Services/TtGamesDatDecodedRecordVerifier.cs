using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDatDecodedVerificationIssue(
    string Code, string Path, string Message);

public sealed record TtGamesDatDecodedVerificationReport(
    string OutputDirectory,
    bool IsValid,
    int RecordsExpected,
    int RecordsVerified,
    long OutputBytesVerified,
    int StoredSourceRangesVerified,
    IReadOnlyList<TtGamesDatDecodedVerificationIssue> Issues,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Verifies decoded CC4 record files against their extraction manifest. When
/// the original DAT is supplied, it also re-hashes each stored source range.
/// This verifies provenance and bytes, not the correctness of the codec itself.
/// </summary>
public sealed class TtGamesDatDecodedRecordVerifier
{
    private const int MaximumManifestBytes = 64 * 1024 * 1024;
    private const int BufferBytes = 128 * 1024;
    private const int MaximumRecords = 100_000;
    private const uint MaximumRecordBytes = 512 * 1024 * 1024;
    private const long MaximumAggregateBytes = 2L * 1024 * 1024 * 1024;

    public TtGamesDatDecodedVerificationReport Verify(
        string outputDirectory,
        string? sourceDatPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(outputDirectory);
        var issues = new List<TtGamesDatDecodedVerificationIssue>();
        var warnings = new List<string>();
        if (!Directory.Exists(root))
        {
            issues.Add(new("missing-directory", root, "Decoded-record output directory was not found."));
            return Result(root, 0, 0, 0, 0, issues, warnings);
        }
        FileSystemPathSafety.RejectReparsePoints(root, "Decoded-record output directory");
        string manifestPath = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            issues.Add(new("missing-manifest", "manifest.json", "Decoded-record manifest was not found."));
            return Result(root, 0, 0, 0, 0, issues, warnings);
        }

        JsonDocument document;
        try
        {
            FileSystemPathSafety.RejectReparsePoints(manifestPath, "Decoded-record manifest");
            var manifestInfo = new FileInfo(manifestPath);
            if (manifestInfo.Length is <= 0 or > MaximumManifestBytes)
                throw new InvalidDataException("Decoded-record manifest is empty or exceeds the 64 MiB limit.");
            document = JsonDocument.Parse(File.ReadAllBytes(manifestPath),
                new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            issues.Add(new("invalid-manifest", "manifest.json", ex.Message));
            return Result(root, 0, 0, 0, 0, issues, warnings);
        }

        using (document)
        {
            try
            {
                JsonElement manifest = document.RootElement;
                RejectDuplicateProperties(manifest, "$", cancellationToken);
                if (manifest.ValueKind != JsonValueKind.Object ||
                    manifest.GetProperty("schemaVersion").GetInt32() != 1 ||
                    manifest.GetProperty("format").GetString() != "tt-games-cc4-decoded-record-inventory")
                    throw new InvalidDataException("Decoded-record manifest format or schema version is unsupported.");

                long sourceLength = manifest.GetProperty("sourceLength").GetInt64();
                int declaredRecords = manifest.GetProperty("recordsWritten").GetInt32();
                long declaredStoredBytes = manifest.GetProperty("storedBytesRead").GetInt64();
                long declaredOutputBytes = manifest.GetProperty("unpackedBytesWritten").GetInt64();
                JsonElement records = manifest.GetProperty("records");
                if (sourceLength <= 0 || declaredRecords is < 1 or > MaximumRecords ||
                    declaredStoredBytes < 0 || declaredOutputBytes < 0 ||
                    records.ValueKind != JsonValueKind.Array ||
                    records.GetArrayLength() != declaredRecords)
                    throw new InvalidDataException("Decoded-record manifest totals or records array are invalid.");

                FileStream? source = null;
                if (!string.IsNullOrWhiteSpace(sourceDatPath))
                {
                    string sourcePath = Path.GetFullPath(sourceDatPath);
                    FileSystemPathSafety.RejectReparsePoints(sourcePath, "Source DAT");
                    source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                        BufferBytes, FileOptions.RandomAccess);
                    if (source.Length != sourceLength)
                    {
                        source.Dispose();
                        source = null;
                        issues.Add(new("source-length-mismatch", sourcePath,
                            $"Source DAT length differs from the manifest ({sourceLength:N0} bytes)."));
                    }
                }
                else
                {
                    warnings.Add("The original DAT was not supplied; stored source-range hashes were not rechecked.");
                }

                using (source)
                {
                    var expectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "manifest.json"
                    };
                    string inventorySidecar = Path.Combine(root, TtGamesDecodedAssetIdentifier.ReportFileName);
                    if (File.Exists(inventorySidecar))
                    {
                        FileSystemPathSafety.RejectReparsePoints(
                            inventorySidecar, "Decoded asset-identification sidecar");
                        expectedFiles.Add(TtGamesDecodedAssetIdentifier.ReportFileName);
                        warnings.Add("The asset-identification JSON sidecar is permitted but is not covered by the decoded-record manifest hashes.");
                    }
                    var indexes = new HashSet<uint>();
                    long storedTotal = 0;
                    long outputTotal = 0;
                    int verified = 0;
                    int sourceVerified = 0;

                    foreach (JsonElement item in records.EnumerateArray())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        uint index = item.GetProperty("index").GetUInt32();
                        string fileName = item.GetProperty("fileName").GetString() ?? string.Empty;
                        ulong offset = item.GetProperty("payloadOffset").GetUInt64();
                        uint storedSize = item.GetProperty("storedSize").GetUInt32();
                        uint unpackedSize = item.GetProperty("unpackedSize").GetUInt32();
                        string storedHash = item.GetProperty("storedSha256").GetString() ?? string.Empty;
                        string outputHash = item.GetProperty("outputSha256").GetString() ?? string.Empty;

                        string expectedName = $"record-{index:D8}.decoded.bin";
                        if (!indexes.Add(index) || fileName != expectedName ||
                            storedSize is 0 or > MaximumRecordBytes ||
                            unpackedSize is 0 or > MaximumRecordBytes ||
                            !IsSha256(storedHash) || !IsSha256(outputHash) ||
                            offset > (ulong)sourceLength ||
                            storedSize > (ulong)sourceLength - offset)
                        {
                            issues.Add(new("invalid-record-entry", fileName,
                                $"Manifest entry for record {index} has invalid identity, size, range or hash metadata."));
                            continue;
                        }
                        expectedFiles.Add(fileName);
                        storedTotal = checked(storedTotal + storedSize);
                        outputTotal = checked(outputTotal + unpackedSize);
                        if (storedTotal > MaximumAggregateBytes || outputTotal > MaximumAggregateBytes)
                        {
                            issues.Add(new("aggregate-limit", fileName,
                                "Manifest record totals exceed the 2 GiB verification limit."));
                            break;
                        }

                        string outputPath = Path.Combine(root, fileName);
                        if (!File.Exists(outputPath))
                        {
                            issues.Add(new("missing-record", fileName, "Decoded record file is missing."));
                            continue;
                        }
                        FileSystemPathSafety.RejectReparsePoints(outputPath, "Decoded record file");
                        using (var stream = new FileStream(outputPath, FileMode.Open, FileAccess.Read,
                            FileShare.Read, BufferBytes, FileOptions.SequentialScan))
                        {
                            if (stream.Length != unpackedSize)
                            {
                                issues.Add(new("output-size-mismatch", fileName,
                                    $"Decoded output size is {stream.Length:N0}; manifest declares {unpackedSize:N0}."));
                                continue;
                            }
                            string actualHash = HashStream(stream, cancellationToken);
                            if (!string.Equals(actualHash, outputHash, StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add(new("output-hash-mismatch", fileName,
                                    "Decoded output SHA-256 does not match the manifest."));
                                continue;
                            }
                        }
                        verified++;

                        if (source is not null)
                        {
                            string actualStoredHash = HashRange(source, offset, storedSize, cancellationToken);
                            if (!string.Equals(actualStoredHash, storedHash, StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add(new("stored-hash-mismatch", fileName,
                                    "Original DAT stored-range SHA-256 does not match the manifest."));
                            }
                            else
                            {
                                sourceVerified++;
                            }
                        }
                    }

                    if (storedTotal != declaredStoredBytes)
                        issues.Add(new("stored-total-mismatch", "manifest.json",
                            "Sum of record stored sizes does not match storedBytesRead."));
                    if (outputTotal != declaredOutputBytes)
                        issues.Add(new("output-total-mismatch", "manifest.json",
                            "Sum of record unpacked sizes does not match unpackedBytesWritten."));

                    foreach (string entry in Directory.EnumerateFileSystemEntries(root))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string name = Path.GetFileName(entry);
                        if (!expectedFiles.Contains(name) || Directory.Exists(entry))
                            issues.Add(new("unlisted-entry", name,
                                "Unexpected file or directory exists in the decoded-record output."));
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    return Result(root, declaredRecords, verified, outputTotal,
                        sourceVerified, issues, warnings);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or
                                       KeyNotFoundException or FormatException or OverflowException or
                                       InvalidDataException or IOException or UnauthorizedAccessException)
            {
                issues.Add(new("invalid-manifest", "manifest.json", ex.Message));
                return Result(root, 0, 0, 0, 0, issues, warnings);
            }
        }
    }

    private static TtGamesDatDecodedVerificationReport Result(
        string root, int expected, int verified, long bytes, int sourceVerified,
        List<TtGamesDatDecodedVerificationIssue> issues, List<string> warnings) =>
        new(root, issues.Count == 0, expected, verified, bytes, sourceVerified,
            issues.AsReadOnly(), warnings.AsReadOnly());

    private static string HashStream(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[BufferBytes];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string HashRange(FileStream stream, ulong offset, uint length,
        CancellationToken cancellationToken)
    {
        stream.Position = checked((long)offset);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[BufferBytes];
        uint remaining = length;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int requested = (int)Math.Min((uint)buffer.Length, remaining);
            int read = stream.Read(buffer, 0, requested);
            if (read == 0)
                throw new EndOfStreamException("Source DAT ended while verifying a stored record range.");
            hash.AppendData(buffer, 0, read);
            remaining -= checked((uint)read);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Duplicate JSON property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement child in element.EnumerateArray())
                RejectDuplicateProperties(child, path + "[" + index++ + "]", cancellationToken);
        }
    }
}