using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDatLogicalVerificationIssue(
    string Code, string Path, string Message);

public sealed record TtGamesDatLogicalVerificationReport(
    string OutputDirectory,
    bool IsValid,
    int FilesExpected,
    int FilesVerified,
    long BytesVerified,
    IReadOnlyList<TtGamesDatLogicalVerificationIssue> Issues);

/// <summary>
/// Verifies a logical CC4 extraction against its manifest, including safe
/// relative paths, unique filenames, byte totals, file sizes and SHA-256.
/// It does not certify the reverse-engineered name-to-record mapping.
/// </summary>
public sealed class TtGamesDatLogicalExtractionVerifier
{
    private const long MaximumManifestBytes = 64L * 1024 * 1024;
    private const long MaximumAggregateBytes = 2L * 1024 * 1024 * 1024;
    private const int MaximumFiles = 100_000;
    private const int BufferBytes = 128 * 1024;

    public TtGamesDatLogicalVerificationReport Verify(
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(outputDirectory);
        var issues = new List<TtGamesDatLogicalVerificationIssue>();
        if (!Directory.Exists(root))
        {
            issues.Add(new("missing-directory", root, "Logical extraction directory was not found."));
            return Result(root, 0, 0, 0, issues);
        }
        FileSystemPathSafety.RejectReparsePoints(root, "Logical extraction directory");
        string manifestPath = Path.Combine(root, "logical-extraction-manifest.json");
        if (!File.Exists(manifestPath))
        {
            issues.Add(new("missing-manifest", "logical-extraction-manifest.json",
                "Logical extraction manifest was not found."));
            return Result(root, 0, 0, 0, issues);
        }

        try
        {
            FileSystemPathSafety.RejectReparsePoints(manifestPath, "Logical extraction manifest");
            var info = new FileInfo(manifestPath);
            if (info.Length is <= 0 or > MaximumManifestBytes)
                throw new InvalidDataException("Logical extraction manifest is empty or exceeds the 64 MiB limit.");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifestPath),
                new JsonDocumentOptions { MaxDepth = 32 });
            JsonElement manifest = document.RootElement;
            RejectDuplicateProperties(manifest, "$", cancellationToken);
            if (manifest.ValueKind != JsonValueKind.Object ||
                manifest.GetProperty("schemaVersion").GetInt32() != 1 ||
                manifest.GetProperty("format").GetString() != "tt-games-cc4-logical-extraction")
                throw new InvalidDataException("Logical extraction manifest format or schema version is unsupported.");

            int declaredFiles = manifest.GetProperty("filesWritten").GetInt32();
            long declaredStored = manifest.GetProperty("storedBytesRead").GetInt64();
            long declaredUnpacked = manifest.GetProperty("unpackedBytesWritten").GetInt64();
            JsonElement files = manifest.GetProperty("files");
            if (declaredFiles is < 1 or > MaximumFiles ||
                declaredStored < 0 || declaredUnpacked < 0 ||
                files.ValueKind != JsonValueKind.Array || files.GetArrayLength() != declaredFiles)
                throw new InvalidDataException("Logical extraction manifest totals or files array are invalid.");

            var expectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "logical-extraction-manifest.json"
            };
            var expectedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long storedTotal = 0;
            long unpackedTotal = 0;
            int verified = 0;
            foreach (JsonElement item in files.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string archivePath = item.GetProperty("archivePath").GetString() ?? string.Empty;
                string relative = ValidateRelativePath(archivePath);
                if (!expectedFiles.Add(relative))
                {
                    issues.Add(new("duplicate-path", relative,
                        "Multiple manifest entries target the same logical output path."));
                    continue;
                }
                string[] segments = relative.Split('/');
                for (int i = 1; i < segments.Length; i++)
                    expectedDirectories.Add(string.Join('/', segments.Take(i)));

                long storedBytes = item.GetProperty("storedBytes").GetInt64();
                long unpackedBytes = item.GetProperty("unpackedBytes").GetInt64();
                string hash = item.GetProperty("sha256").GetString() ?? string.Empty;
                if (storedBytes <= 0 || unpackedBytes <= 0 ||
                    storedBytes > MaximumAggregateBytes || unpackedBytes > MaximumAggregateBytes ||
                    !IsSha256(hash))
                {
                    issues.Add(new("invalid-entry", relative,
                        "Logical manifest entry has invalid byte counts or SHA-256 metadata."));
                    continue;
                }
                storedTotal = checked(storedTotal + storedBytes);
                unpackedTotal = checked(unpackedTotal + unpackedBytes);
                if (storedTotal > MaximumAggregateBytes || unpackedTotal > MaximumAggregateBytes)
                {
                    issues.Add(new("aggregate-limit", relative,
                        "Logical manifest totals exceed the 2 GiB verification limit."));
                    break;
                }

                string fullPath = Path.GetFullPath(Path.Combine(root,
                    relative.Replace('/', Path.DirectorySeparatorChar)));
                string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
                    ? root : root + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new("unsafe-path", relative,
                        "Manifest path resolves outside the logical extraction directory."));
                    continue;
                }
                if (!File.Exists(fullPath))
                {
                    issues.Add(new("missing-file", relative, "Logical output file is missing."));
                    continue;
                }
                FileSystemPathSafety.RejectReparsePoints(fullPath, "Logical extracted file");
                using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
                    FileShare.Read, BufferBytes, FileOptions.SequentialScan);
                if (stream.Length != unpackedBytes)
                {
                    issues.Add(new("size-mismatch", relative,
                        $"File size is {stream.Length:N0}; manifest declares {unpackedBytes:N0}."));
                    continue;
                }
                string actualHash = HashStream(stream, cancellationToken);
                if (!string.Equals(actualHash, hash, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new("hash-mismatch", relative,
                        "Logical output SHA-256 does not match the manifest."));
                    continue;
                }
                verified++;
            }

            if (storedTotal != declaredStored)
                issues.Add(new("stored-total-mismatch", "logical-extraction-manifest.json",
                    "Sum of storedBytes values does not match storedBytesRead."));
            if (unpackedTotal != declaredUnpacked)
                issues.Add(new("unpacked-total-mismatch", "logical-extraction-manifest.json",
                    "Sum of unpackedBytes values does not match unpackedBytesWritten."));

            // Enumerate one directory at a time. SearchOption.AllDirectories may
            // descend through a junction/symlink before the reparse-point check
            // runs, allowing an untrusted package to make verification traverse
            // outside the selected output root.
            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(root);
            while (pendingDirectories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string currentDirectory = pendingDirectories.Pop();
                foreach (string entry in Directory.EnumerateFileSystemEntries(currentDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string relative = Path.GetRelativePath(root, entry)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    FileAttributes attributes = File.GetAttributes(entry);
                    bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        issues.Add(new("reparse-point", relative,
                            "Reparse points are not followed during logical extraction verification."));
                        continue;
                    }

                    if (isDirectory)
                    {
                        if (!expectedDirectories.Contains(relative))
                            issues.Add(new("unlisted-entry", relative,
                                "Unexpected directory exists in the logical extraction output."));
                        pendingDirectories.Push(entry);
                    }
                    else if (!expectedFiles.Contains(relative))
                    {
                        issues.Add(new("unlisted-entry", relative,
                            "Unexpected file exists in the logical extraction output."));
                    }
                }
            }

            return Result(root, declaredFiles, verified, unpackedTotal, issues);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   JsonException or InvalidOperationException or
                                   KeyNotFoundException or FormatException or OverflowException)
        {
            issues.Add(new("invalid-manifest", "logical-extraction-manifest.json", ex.Message));
            return Result(root, 0, 0, 0, issues);
        }
    }

    private static TtGamesDatLogicalVerificationReport Result(
        string root, int expected, int verified, long bytes,
        List<TtGamesDatLogicalVerificationIssue> issues) =>
        new(root, issues.Count == 0, expected, verified, bytes, issues.AsReadOnly());

    private static bool IsReservedWindowsDeviceName(string segment)
    {
        string stem = segment.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            return true;
        if (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                                 stem.StartsWith("LPT", StringComparison.Ordinal)))
        {
            char suffix = stem[3];
            if (suffix is >= '1' and <= '9' or '¹' or '²' or '³')
                return true;
        }
        return false;
    }

    private static string ValidateRelativePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1024 ||
            Path.IsPathRooted(value) || value.StartsWith('/') ||
            value.StartsWith('\\') || value.Contains(':'))
            throw new InvalidDataException("Logical manifest path is empty, rooted or contains a drive prefix.");
        string normalized = value.Replace('\\', '/');
        string[] segments = normalized.Split('/');
        if (segments.Length is < 1 or > 32)
            throw new InvalidDataException("Logical manifest path exceeds the 32-segment limit.");
        foreach (string segment in segments)
        {
            if (segment.Length is < 1 or > 255 || segment is "." or ".." ||
                segment.EndsWith(' ') || segment.EndsWith('.') ||
                IsReservedWindowsDeviceName(segment) ||
                segment.Any(character => character < 32 || "<>:\"|?*".Contains(character)))
                throw new InvalidDataException($"Logical manifest path contains an unsafe segment: '{segment}'.");
        }
        return string.Join('/', segments);
    }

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