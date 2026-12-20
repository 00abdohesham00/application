using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PortingSampleKitInput(
    string SourcePath,
    string OutputFileName,
    string Purpose);

public sealed record PortingSampleKitEntry(
    string FileName,
    string Purpose,
    long SizeBytes,
    string Sha256);

public sealed record PortingSampleKitManifest(
    int SchemaVersion,
    DateTimeOffset CreatedUtc,
    string Scope,
    int FileCount,
    long TotalBytes,
    IReadOnlyList<PortingSampleKitEntry> Files,
    IReadOnlyList<string> Limitations);

public sealed record PortingSampleKitResult(
    string OutputDirectory,
    string ManifestPath,
    PortingSampleKitManifest Manifest);

public sealed record PortingSampleKitVerificationReport(
    string Directory,
    int FilesDeclared,
    int FilesVerified,
    long BytesVerified,
    IReadOnlyList<string> Issues)
{
    public bool IsValid => Issues.Count == 0 && FilesDeclared == FilesVerified;
}

/// <summary>
/// Creates a small, explicit, read-only-source evidence kit for authorized
/// game-format research. It copies only user-selected files; it never scans a
/// game installation, decrypts content, or changes source files.
/// </summary>
public sealed class PortingSampleKitService
{
    public const string ManifestFileName = "porting-sample-kit.json";
    public const string ReadmeFileName = "README.txt";
    public const int MaximumFiles = 32;
    public const long MaximumFileBytes = 128L * 1024 * 1024;
    public const long MaximumTotalBytes = 512L * 1024 * 1024;
    private const int BufferSize = 128 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public PortingSampleKitResult Create(
        IEnumerable<PortingSampleKitInput> inputs,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        PortingSampleKitInput[] selected = inputs.ToArray();
        if (selected.Length is < 1 or > MaximumFiles)
            throw new InvalidDataException($"Select between 1 and {MaximumFiles} sample files.");

        string destination = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Sample-kit destination already exists; existing files are never overwritten.");
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("Sample-kit destination must have a parent directory.");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "Sample-kit output parent");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(PathComparer());
        var prepared = new List<(PortingSampleKitInput Input, string Source, FileStream Lock)>();
        long declaredTotal = 0;
        try
        {
            foreach (PortingSampleKitInput item in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item is null || string.IsNullOrWhiteSpace(item.SourcePath) ||
                    string.IsNullOrWhiteSpace(item.OutputFileName) ||
                    string.IsNullOrWhiteSpace(item.Purpose) ||
                    item.Purpose.Length > 500 || item.Purpose.Any(char.IsControl))
                    throw new InvalidDataException("Sample-kit input contains a missing or invalid field.");

                string name = item.OutputFileName;
                if (name.Length > 128 || name is "." or ".." ||
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    name.Contains('/') || name.Contains('\\') ||
                    name.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(ReadmeFileName, StringComparison.OrdinalIgnoreCase) ||
                    !names.Add(name))
                    throw new InvalidDataException("Sample-kit output names must be unique, plain filenames and must not replace kit metadata.");

                string source = Path.GetFullPath(item.SourcePath);
                if (!File.Exists(source))
                    throw new FileNotFoundException("A selected sample source file was not found.", source);
                if (!sources.Add(source))
                    throw new InvalidDataException("The same source file was selected more than once.");
                FileSystemPathSafety.RejectReparsePoints(source, "Sample-kit source");
                var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                    BufferSize, FileOptions.SequentialScan);
                if (stream.Length is <= 0 or > MaximumFileBytes)
                {
                    stream.Dispose();
                    throw new InvalidDataException($"Sample '{name}' is empty or exceeds the 128-MiB per-file limit.");
                }
                declaredTotal = checked(declaredTotal + stream.Length);
                if (declaredTotal > MaximumTotalBytes)
                {
                    stream.Dispose();
                    throw new InvalidDataException("Selected sample files exceed the 512-MiB total kit limit.");
                }
                prepared.Add((item, source, stream));
            }

            string staging = Path.Combine(parent,
                "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".partial");
            Directory.CreateDirectory(staging);
            try
            {
                FileSystemPathSafety.RejectReparsePoints(staging, "Sample-kit staging directory");
                var entries = new List<PortingSampleKitEntry>(prepared.Count);
                long copiedTotal = 0;
                foreach (var entry in prepared)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string target = Path.Combine(staging, entry.Input.OutputFileName);
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, BufferSize, FileOptions.SequentialScan);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] buffer = new byte[BufferSize];
                    long copied = 0;
                    int read;
                    while ((read = entry.Lock.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        copied = checked(copied + read);
                        copiedTotal = checked(copiedTotal + read);
                        if (copied > MaximumFileBytes || copiedTotal > MaximumTotalBytes)
                            throw new InvalidDataException("Sample source grew beyond the configured kit limits.");
                        output.Write(buffer, 0, read);
                        hash.AppendData(buffer, 0, read);
                    }
                    output.Flush(flushToDisk: true);
                    if (copied != entry.Lock.Length)
                        throw new IOException($"Sample '{entry.Input.OutputFileName}' changed length while being copied.");
                    entries.Add(new(entry.Input.OutputFileName, entry.Input.Purpose.Trim(),
                        copied, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()));
                }

                var manifest = new PortingSampleKitManifest(
                    1, DateTimeOffset.UtcNow,
                    "User-selected, authorized sample files only; no whole-game scan or decryption.",
                    entries.Count, copiedTotal, entries,
                    new[]
                    {
                        "The kit preserves selected source bytes; it does not decode proprietary formats.",
                        "A hash proves byte identity, not that a format interpretation is correct.",
                        "Do not include copyrighted game files when sharing the kit publicly; share hashes and metadata instead.",
                        "No PS4 PKG/PFS decryption or DRM circumvention is performed."
                    });
                File.WriteAllText(Path.Combine(staging, ManifestFileName),
                    JsonSerializer.Serialize(manifest, JsonOptions));
                File.WriteAllText(Path.Combine(staging, ReadmeFileName),
                    "PORTING STUDIO SAMPLE KIT\n\n" +
                    "This folder contains only files explicitly selected by the user.\n" +
                    "Use the JSON manifest to verify file sizes and SHA-256 hashes.\n" +
                    "The kit is intended for local research and controlled validation.\n" +
                    "Do not redistribute copyrighted game assets without authorization.\n");
                cancellationToken.ThrowIfCancellationRequested();
                FileSystemPathSafety.RejectReparsePoints(parent, "Sample-kit output parent");
                if (Directory.Exists(destination) || File.Exists(destination))
                    throw new IOException("Sample-kit destination appeared while export was running.");
                Directory.Move(staging, destination);
                return new(destination, Path.Combine(destination, ManifestFileName), manifest);
            }
            catch
            {
                try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "Sample-kit staging cleanup"); }
                catch { /* Preserve the original failure. */ }
                throw;
            }
        }
        finally
        {
            foreach (var entry in prepared)
                entry.Lock.Dispose();
        }
    }

    internal static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>Verifies the exact sample-kit file set, sizes and SHA-256 values.</summary>
public sealed class PortingSampleKitVerifier
{
    private const int MaximumManifestBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public PortingSampleKitVerificationReport Verify(
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Sample-kit directory was not found.");
        FileSystemPathSafety.RejectReparsePoints(root, "Sample-kit root");
        string manifestPath = Path.Combine(root, PortingSampleKitService.ManifestFileName);
        string readmePath = Path.Combine(root, PortingSampleKitService.ReadmeFileName);
        FileSystemPathSafety.RejectReparsePoints(manifestPath, "Sample-kit manifest");
        FileSystemPathSafety.RejectReparsePoints(readmePath, "Sample-kit README");
        if (!File.Exists(readmePath))
            throw new InvalidDataException("Sample-kit README is missing.");

        byte[] bytes;
        using (var input = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (input.Length is <= 0 or > MaximumManifestBytes)
                throw new InvalidDataException("Sample-kit manifest is outside the verifier size limit.");
            bytes = new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
        }
        using JsonDocument document = JsonDocument.Parse(bytes,
            new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
        ValidateNoDuplicateProperties(document.RootElement);
        PortingSampleKitManifest? manifest =
            JsonSerializer.Deserialize<PortingSampleKitManifest>(bytes, JsonOptions);
        if (manifest is null || manifest.SchemaVersion != 1 ||
            manifest.CreatedUtc == default || manifest.Files is null ||
            manifest.FileCount != manifest.Files.Count ||
            manifest.FileCount is < 1 or > PortingSampleKitService.MaximumFiles ||
            manifest.TotalBytes is <= 0 or > PortingSampleKitService.MaximumTotalBytes ||
            string.IsNullOrWhiteSpace(manifest.Scope) ||
            manifest.Limitations is null || manifest.Limitations.Count is < 1 or > 32)
            throw new InvalidDataException("Sample-kit manifest schema or summary fields are invalid.");

        var issues = new List<string>();
        var expected = new HashSet<string>(PortingSampleKitService.PathComparer())
        {
            PortingSampleKitService.ManifestFileName,
            PortingSampleKitService.ReadmeFileName
        };
        var names = new HashSet<string>(PortingSampleKitService.PathComparer());
        long verifiedBytes = 0;
        int verifiedFiles = 0;
        foreach (PortingSampleKitEntry entry in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is null || string.IsNullOrWhiteSpace(entry.FileName) ||
                entry.FileName.Length > 128 || entry.FileName is "." or ".." ||
                entry.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                entry.FileName.Contains('/') || entry.FileName.Contains('\\') ||
                entry.FileName.Equals(PortingSampleKitService.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                entry.FileName.Equals(PortingSampleKitService.ReadmeFileName, StringComparison.OrdinalIgnoreCase) ||
                !names.Add(entry.FileName) || entry.SizeBytes is <= 0 or > PortingSampleKitService.MaximumFileBytes ||
                string.IsNullOrWhiteSpace(entry.Purpose) || entry.Purpose.Length > 500 ||
                entry.Sha256 is null || entry.Sha256.Length != 64 ||
                entry.Sha256.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidDataException("Sample-kit manifest contains an invalid or duplicate file entry.");

            expected.Add(entry.FileName);
            string path = Path.Combine(root, entry.FileName);
            FileSystemPathSafety.RejectReparsePoints(path, "Sample-kit payload");
            if (!File.Exists(path))
            {
                issues.Add($"Missing file: {entry.FileName}");
                continue;
            }
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            if (file.Length != entry.SizeBytes)
            {
                issues.Add($"Size mismatch: {entry.FileName}");
                continue;
            }
            string hash = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
            if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add($"SHA-256 mismatch: {entry.FileName}");
                continue;
            }
            verifiedFiles++;
            verifiedBytes = checked(verifiedBytes + file.Length);
        }

        if (manifest.TotalBytes != manifest.Files.Sum(file => file.SizeBytes))
            issues.Add("Manifest aggregate byte count does not match its entries.");
        string[] actual = Directory.EnumerateFileSystemEntries(root)
            .Select(Path.GetFileName).Where(name => name is not null).Cast<string>().ToArray();
        foreach (string unexpected in actual.Where(name => !expected.Contains(name)))
            issues.Add($"Unexpected file or directory: {unexpected}");
        foreach (string missing in expected.Where(name => !actual.Contains(name, PortingSampleKitService.PathComparer())))
            issues.Add($"Missing expected kit file: {missing}");

        return new(root, manifest.FileCount, verifiedFiles, verifiedBytes, issues);
    }

    private static void ValidateNoDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException("Sample-kit manifest contains duplicate JSON properties.");
                ValidateNoDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in element.EnumerateArray())
                ValidateNoDuplicateProperties(item);
    }
}
