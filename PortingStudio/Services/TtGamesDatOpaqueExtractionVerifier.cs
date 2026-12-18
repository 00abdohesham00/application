using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDatOpaqueVerificationIssue(string Code, string Message);

public sealed record TtGamesDatOpaqueVerificationReport(
    string OutputDirectory,
    int RecordsDeclared,
    int RecordsVerified,
    long BytesVerified,
    IReadOnlyList<TtGamesDatOpaqueVerificationIssue> Issues)
{
    public bool IsValid => Issues.Count == 0 && RecordsVerified == RecordsDeclared;
}

/// <summary>
/// Verifies opaque CC4 record files against their extraction manifest.
/// It never interprets or decompresses record contents.
/// </summary>
public sealed class TtGamesDatOpaqueExtractionVerifier
{
    private const int HashBufferBytes = 128 * 1024;
    private const int MaximumManifestBytes = 64 * 1024 * 1024;
    private const int MaximumManifestDepth = 32;
    private const int MaximumInventoryEntries = 200_000;

    public TtGamesDatOpaqueVerificationReport Verify(
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(outputDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Opaque extraction directory was not found.");
        FileSystemPathSafety.RejectReparsePoints(root, "Opaque extraction directory");

        string manifestPath = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException("Opaque extraction manifest.json was not found.", manifestPath);
        FileSystemPathSafety.RejectReparsePoints(manifestPath, "Opaque extraction manifest");

        byte[] manifestBytes;
        using (var manifestStream = new FileStream(
            manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            HashBufferBytes, FileOptions.SequentialScan))
        {
            if (manifestStream.Length > MaximumManifestBytes)
                throw new InvalidDataException("Opaque extraction manifest exceeds the 64 MiB verifier limit.");
            manifestBytes = new byte[checked((int)manifestStream.Length)];
            int offset = 0;
            while (offset < manifestBytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = manifestStream.Read(manifestBytes, offset, manifestBytes.Length - offset);
                if (read == 0)
                    throw new EndOfStreamException("Opaque extraction manifest changed or ended during reading.");
                offset += read;
            }
        }

        using JsonDocument document = JsonDocument.Parse(manifestBytes, new JsonDocumentOptions
        {
            MaxDepth = MaximumManifestDepth,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false
        });
        JsonElement manifest = document.RootElement;
        if (manifest.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Opaque extraction manifest root must be an object.");
        RejectDuplicateProperties(manifest, cancellationToken);
        RejectUnknownProperties(manifest,
            ["format", "sourceFile", "sourceLength", "recordsWritten", "bytesWritten", "interpretation", "records"],
            "manifest");

        if (GetString(manifest, "format", "Format") != "tt-games-cc4-opaque-record-inventory")
            throw new InvalidDataException("Manifest format is not a supported TT Games CC4 opaque-record inventory.");

        string sourceFile = GetString(manifest, "sourceFile", "SourceFile")
            ?? throw new InvalidDataException("Manifest is missing its source filename.");
        if (string.IsNullOrWhiteSpace(sourceFile) || Path.GetFileName(sourceFile) != sourceFile)
            throw new InvalidDataException("Manifest source filename must not contain directory components.");
        long sourceLength = GetInt64(manifest, "sourceLength", "SourceLength");
        if (sourceLength < 0)
            throw new InvalidDataException("Manifest source length cannot be negative.");
        string manifestInterpretation = GetString(manifest, "interpretation", "Interpretation")
            ?? throw new InvalidDataException("Manifest interpretation is missing.");
        if (string.IsNullOrWhiteSpace(manifestInterpretation))
            throw new InvalidDataException("Manifest interpretation cannot be empty.");

        if (!manifest.TryGetProperty("records", out JsonElement recordsElement) ||
            recordsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Manifest does not contain a records array.");
        if (recordsElement.GetArrayLength() > TtGamesDatOpaqueRecordExtractor.MaximumRecords)
            throw new InvalidDataException("Manifest record count exceeds the verifier limit.");

        int declared = recordsElement.GetArrayLength();
        if (GetInt32(manifest, "recordsWritten", "RecordsWritten") != declared)
            throw new InvalidDataException("Manifest recordsWritten does not match the records array length.");

        var issues = new List<TtGamesDatOpaqueVerificationIssue>();
        var listedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexes = new HashSet<uint>();
        int verified = 0;
        long declaredBytes = 0;
        long bytesVerified = 0;

        foreach (JsonElement record in recordsElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Manifest records must contain JSON objects.");
            RejectUnknownProperties(record,
                ["Index", "index", "FileName", "fileName", "PayloadOffset", "payloadOffset",
                 "StoredSize", "storedSize", "UnpackedSize", "unpackedSize",
                 "IsCompressed", "isCompressed", "Sha256", "sha256", "Interpretation", "interpretation"],
                "record");

            uint index = GetUInt32(record, "Index", "index");
            string fileName = GetString(record, "FileName", "fileName")
                ?? throw new InvalidDataException($"Record {index} has no file name.");
            ulong payloadOffset = GetUInt64(record, "PayloadOffset", "payloadOffset");
            uint storedSize = GetUInt32(record, "StoredSize", "storedSize");
            _ = GetUInt32(record, "UnpackedSize", "unpackedSize");
            _ = GetBoolean(record, "IsCompressed", "isCompressed");
            string interpretation = GetString(record, "Interpretation", "interpretation")
                ?? throw new InvalidDataException("Record interpretation is missing.");
            if (string.IsNullOrWhiteSpace(interpretation))
                throw new InvalidDataException("Record interpretation cannot be empty.");
            ulong payloadEnd;
            try { payloadEnd = checked(payloadOffset + storedSize); }
            catch (OverflowException ex) { throw new InvalidDataException("Record payload range overflows.", ex); }
            if (payloadEnd > (ulong)sourceLength)
                throw new InvalidDataException("Record payload range exceeds the source length recorded in the manifest.");
            string expectedHash = GetString(record, "Sha256", "sha256")
                ?? throw new InvalidDataException($"Record {index} has no SHA-256 value.");

            if (!indexes.Add(index))
                throw new InvalidDataException($"Manifest contains duplicate record index {index}.");
            string expectedName = $"record-{index:D8}.bin";
            if (!string.Equals(fileName, expectedName, StringComparison.Ordinal) ||
                !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
                throw new InvalidDataException($"Record {index} has an unsafe or unexpected output filename.");
            if (!listedFiles.Add(fileName))
                throw new InvalidDataException($"Manifest contains duplicate output filename '{fileName}'.");
            if (storedSize > TtGamesDatOpaqueRecordExtractor.MaximumRecordBytes)
                throw new InvalidDataException($"Record {index} exceeds the verifier's per-record size limit.");
            declaredBytes = checked(declaredBytes + storedSize);
            if (declaredBytes > TtGamesDatOpaqueRecordExtractor.MaximumTotalBytes)
                throw new InvalidDataException("Manifest total stored bytes exceed the verifier limit.");
            if (expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Record {index} has an invalid SHA-256 value.");

            string filePath = Path.Combine(root, fileName);
            if (!File.Exists(filePath))
            {
                issues.Add(new("missing-file", $"Record {index}: expected file '{fileName}' is missing."));
                continue;
            }

            FileSystemPathSafety.RejectReparsePoints(filePath, $"Opaque record {index}");
            using var stream = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                HashBufferBytes, FileOptions.SequentialScan);
            if (stream.Length != storedSize)
            {
                issues.Add(new("size-mismatch", $"Record {index}: expected {storedSize} bytes but found {stream.Length}."));
                continue;
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[HashBufferBytes];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }

            if (stream.Length != storedSize)
            {
                issues.Add(new("size-mismatch", $"Record {index}: file length changed while it was being verified."));
                continue;
            }

            byte[] expectedHashBytes = Convert.FromHexString(expectedHash);
            byte[] actualHash = hash.GetHashAndReset();
            if (!CryptographicOperations.FixedTimeEquals(expectedHashBytes, actualHash))
            {
                issues.Add(new("hash-mismatch", $"Record {index}: SHA-256 does not match the manifest."));
                continue;
            }

            verified++;
            bytesVerified = checked(bytesVerified + storedSize);
        }

        if (GetInt64(manifest, "bytesWritten", "BytesWritten") != declaredBytes)
            throw new InvalidDataException("Manifest bytesWritten does not match the sum of record stored sizes.");

        // The extractor publishes a flat directory. Audit every entry (not
        // merely *.bin files) without following links, so extra nested files,
        // folders, or reparse points cannot hide outside the manifest inventory.
        var expectedFiles = new HashSet<string>(listedFiles, StringComparer.OrdinalIgnoreCase)
        {
            "manifest.json"
        };
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);
        int inventoryEntries = 0;
        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++inventoryEntries > MaximumInventoryEntries)
                    throw new InvalidDataException("Opaque extraction folder exceeds the 200,000-entry verification limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Opaque extraction folders cannot contain reparse points.");
                string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    issues.Add(new("unlisted-directory", $"Directory '{relative}' is not part of the flat extraction format."));
                    pendingDirectories.Push(entry);
                }
                else if (!expectedFiles.Contains(relative))
                {
                    issues.Add(new("unlisted-file", $"File '{relative}' is not listed in the manifest."));
                }
            }
        }

        return new(root, declared, verified, bytesVerified, issues.AsReadOnly());
    }

    private static void RejectUnknownProperties(
        JsonElement element,
        IReadOnlyCollection<string> allowedNames,
        string description)
    {
        var allowed = new HashSet<string>(allowedNames, StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException("Manifest " + description + " contains unsupported property: " + property.Name);
        }
    }
    private static void RejectDuplicateProperties(JsonElement element, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Manifest contains duplicate or case-variant JSON property '{property.Name}'.");
                RejectDuplicateProperties(property.Value, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, cancellationToken);
        }
    }

    private static string? GetString(JsonElement element, string first, string second)
    {
        if (element.TryGetProperty(first, out JsonElement value) ||
            element.TryGetProperty(second, out value))
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return null;
    }

    private static uint GetUInt32(JsonElement element, string first, string second)
    {
        if (element.TryGetProperty(first, out JsonElement value) ||
            element.TryGetProperty(second, out value))
        {
            if (value.TryGetUInt32(out uint result))
                return result;
        }
        throw new InvalidDataException($"Manifest record is missing a valid '{first}' value.");
    }

    private static ulong GetUInt64(JsonElement element, string first, string second)
    {
        if (element.TryGetProperty(first, out JsonElement value) || element.TryGetProperty(second, out value))
        {
            if (value.TryGetUInt64(out ulong result)) return result;
        }
        throw new InvalidDataException("Manifest record is missing a valid " + first + " value.");
    }

    private static bool GetBoolean(JsonElement element, string first, string second)
    {
        if (element.TryGetProperty(first, out JsonElement value) || element.TryGetProperty(second, out value))
        {
            if (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False) return value.GetBoolean();
        }
        throw new InvalidDataException("Manifest record is missing a valid " + first + " value.");
    }

    private static int GetInt32(JsonElement element, string first, string second)
    {
        if (element.TryGetProperty(first, out JsonElement value) ||
            element.TryGetProperty(second, out value))
        {
            if (value.TryGetInt32(out int result))
                return result;
        }
        throw new InvalidDataException($"Manifest is missing a valid '{first}' value.");
    }

    private static long GetInt64(JsonElement element, string first, string second)
    {
        if (element.TryGetProperty(first, out JsonElement value) ||
            element.TryGetProperty(second, out value))
        {
            if (value.TryGetInt64(out long result))
                return result;
        }
        throw new InvalidDataException($"Manifest is missing a valid '{first}' value.");
    }
}
