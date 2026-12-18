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

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement manifest = document.RootElement;
        if (GetString(manifest, "format", "Format") != "tt-games-cc4-opaque-record-inventory")
            throw new InvalidDataException("Manifest format is not a supported TT Games CC4 opaque-record inventory.");

        if (!manifest.TryGetProperty("records", out JsonElement recordsElement) ||
            recordsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Manifest does not contain a records array.");
        if (recordsElement.GetArrayLength() > TtGamesDatOpaqueRecordExtractor.MaximumRecords)
            throw new InvalidDataException("Manifest record count exceeds the verifier limit.");

        var issues = new List<TtGamesDatOpaqueVerificationIssue>();
        var listedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexes = new HashSet<uint>();
        int declared = recordsElement.GetArrayLength();
        int verified = 0;
        long bytesVerified = 0;

        foreach (JsonElement record in recordsElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint index = GetUInt32(record, "Index", "index");
            string fileName = GetString(record, "FileName", "fileName")
                ?? throw new InvalidDataException($"Record {index} has no file name.");
            uint storedSize = GetUInt32(record, "StoredSize", "storedSize");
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
            bytesVerified = checked(bytesVerified + storedSize);
            if (bytesVerified > TtGamesDatOpaqueRecordExtractor.MaximumTotalBytes)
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
            var info = new FileInfo(filePath);
            if (info.Length != storedSize)
            {
                issues.Add(new("size-mismatch", $"Record {index}: expected {storedSize} bytes but found {info.Length}."));
                continue;
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            byte[] actualHash = SHA256.HashData(stream);
            if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(expectedHash), actualHash))
            {
                issues.Add(new("hash-mismatch", $"Record {index}: SHA-256 does not match the manifest."));
                continue;
            }
            verified++;
        }

        foreach (string extraFile in Directory.EnumerateFiles(root, "*.bin", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(extraFile);
            if (!listedFiles.Contains(name))
                issues.Add(new("unlisted-file", $"File '{name}' is not listed in the manifest."));
        }

        return new(root, declared, verified, bytesVerified, issues.AsReadOnly());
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
}
