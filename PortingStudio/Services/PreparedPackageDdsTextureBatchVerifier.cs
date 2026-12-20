using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageDdsTextureBatchVerificationReport(
    bool IsValid,
    int SourcesVerified,
    int PackagesVerified,
    long SourceBytesVerified,
    long TiledPayloadBytesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Reconciles the DDS batch report with source identities and every tiled mip
/// package. It also rejects duplicate paths and unexpected package directories.
/// </summary>
public sealed class PreparedPackageDdsTextureBatchVerifier
{
    private const int MaximumReportBytes = 4 * 1024 * 1024;
    private const int MaximumSources = 256;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    public PreparedPackageDdsTextureBatchVerificationReport Verify(
        string packageRoot, CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        int sourcesVerified = 0, packagesVerified = 0;
        long sourceBytesVerified = 0, payloadBytesVerified = 0;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
            cancellationToken.ThrowIfCancellationRequested();
            string root = Path.GetFullPath(packageRoot);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("Prepared package directory does not exist.");
            FileSystemPathSafety.RejectReparsePoints(root, "DDS batch verification root");

            string outputRoot = Path.Combine(root, "Xbox360-Preparation", "TextureMipPackages");
            FileSystemPathSafety.RejectReparsePoints(outputRoot, "DDS batch output directory");
            string reportPath = Path.Combine(outputRoot, "dds-texture-batch-report.json");
            FileSystemPathSafety.RejectReparsePoints(reportPath, "DDS batch report");
            using var stream = new FileStream(
                reportPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan);
            if (stream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("DDS batch report must be between 1 byte and 4 MiB.");
            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.Length != bytes.LongLength)
                throw new IOException("DDS batch report changed while being read.");
            cancellationToken.ThrowIfCancellationRequested();

            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                MaxDepth = 24,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
            RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
            PreparedPackageDdsTextureBatchReport report =
                JsonSerializer.Deserialize<PreparedPackageDdsTextureBatchReport>(bytes, JsonOptions)
                ?? throw new InvalidDataException("DDS batch report is empty.");
            if (!string.Equals(report.Schema, "PortingStudio.PreparedPackageDdsTextureBatch.v2",
                StringComparison.Ordinal))
                issues.Add("DDS batch report schema is unsupported.");
            if (report.GeneratedUtc == default)
                issues.Add("DDS batch report timestamp is missing.");
            if (report.Items is null || report.Skipped is null || report.Limitations is null)
                throw new InvalidDataException("DDS batch report arrays must be present.");
            if (report.SourcesDiscovered < 0 || report.PackagesGenerated < 0 ||
                report.UnsupportedSourcesSkipped < 0 ||
                report.SourcesDiscovered > MaximumSources ||
                report.PackagesGenerated != report.Items.Count ||
                report.UnsupportedSourcesSkipped != report.Skipped.Count ||
                report.SourcesDiscovered != report.Items.Count + report.Skipped.Count)
                issues.Add("DDS batch report source, package and skipped counts do not reconcile.");
            if (issues.Count > 0)
                return Result();

            StringComparer comparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var sourcePaths = new HashSet<string>(comparer);
            var outputPaths = new HashSet<string>(comparer);
            var expectedPackageDirectories = new HashSet<string>(comparer);

            foreach (PreparedPackageDdsTextureItem item in report.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourcePath = ResolveRelative(root, item.SourceRelativePath, "DDS source");
                string outputPath = ResolveRelative(root, item.OutputRelativePath, "DDS package");
                if (!sourcePaths.Add(item.SourceRelativePath.Replace('\\', '/')))
                    issues.Add($"DDS batch report contains a duplicate source path: {item.SourceRelativePath}");
                if (!outputPaths.Add(item.OutputRelativePath.Replace('\\', '/')))
                    issues.Add($"DDS batch report contains a duplicate output path: {item.OutputRelativePath}");
                if (!item.OutputRelativePath.Replace('\\', '/').StartsWith(
                    "Xbox360-Preparation/TextureMipPackages/", StringComparison.Ordinal))
                    issues.Add($"DDS package output is outside the designated texture output directory: {item.OutputRelativePath}");
                if (item.SourceBytes <= 0 || item.SourceBytes > MaximumSourceBytes ||
                    item.Width <= 0 || item.Height <= 0 || item.MipLevels is < 1 or > 32 ||
                    item.TiledPayloadBytes <= 0 || !IsSha256(item.SourceSha256) ||
                    string.IsNullOrWhiteSpace(item.PixelFormat))
                {
                    issues.Add($"DDS batch item metadata is invalid: {item.SourceRelativePath}");
                    continue;
                }
                if (!File.Exists(sourcePath))
                {
                    issues.Add($"DDS source is missing: {item.SourceRelativePath}");
                    continue;
                }

                FileSystemPathSafety.RejectReparsePoints(sourcePath, "DDS batch source");
                using (var source = new FileStream(
                    sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.SequentialScan))
                {
                    if (source.Length != item.SourceBytes)
                    {
                        issues.Add($"DDS source byte count changed: {item.SourceRelativePath}");
                        continue;
                    }
                    string hash = ComputeSha256(source, cancellationToken);
                    if (!string.Equals(hash, item.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add($"DDS source SHA-256 changed: {item.SourceRelativePath}");
                        continue;
                    }
                }

                FileSystemPathSafety.RejectReparsePoints(outputPath, "DDS batch output package");
                string assembledPackagePath = Path.Combine(
                    outputPath, Xbox360DdsMipResourcePackageAssembler.PackageFileName);
                string assembledLayoutPath = Path.Combine(
                    outputPath, Xbox360DdsMipResourcePackageAssembler.LayoutFileName);
                if (!File.Exists(assembledPackagePath) || !File.Exists(assembledLayoutPath))
                {
                    issues.Add($"DDS batch package is missing its assembled Xenos resource or layout descriptor: {item.SourceRelativePath}");
                    continue;
                }
                Xbox360TiledDdsMipPackageManifest manifest =
                    Xbox360TiledDdsMipPackageVerifier.Verify(outputPath, cancellationToken, sourcePath);
                if (manifest.SourceBytes != item.SourceBytes ||
                    !string.Equals(manifest.SourceSha256, item.SourceSha256, StringComparison.OrdinalIgnoreCase) ||
                    manifest.MipCount != item.MipLevels || manifest.Mips.Count != item.MipLevels ||
                    manifest.Mips[0].Width != item.Width || manifest.Mips[0].Height != item.Height ||
                    !string.Equals(manifest.Format, item.PixelFormat, StringComparison.OrdinalIgnoreCase) ||
                    manifest.Mips.Sum(mip => mip.SizeBytes) != item.TiledPayloadBytes)
                {
                    issues.Add($"DDS mip package metadata does not reconcile with its source report: {item.SourceRelativePath}");
                    continue;
                }

                expectedPackageDirectories.Add(outputPath);
                sourcesVerified++;
                packagesVerified++;
                sourceBytesVerified = checked(sourceBytesVerified + item.SourceBytes);
                payloadBytesVerified = checked(payloadBytesVerified + item.TiledPayloadBytes);
            }

            foreach (PreparedPackageDdsTextureSkip skipped in report.Skipped)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourcePath = ResolveRelative(root, skipped.SourceRelativePath, "Skipped DDS source");
                string normalizedSkippedPath = Path.GetRelativePath(root, sourcePath).Replace('\\', '/');
                if (!Path.GetExtension(sourcePath).Equals(".dds", StringComparison.OrdinalIgnoreCase) ||
                    normalizedSkippedPath.StartsWith("Xbox360-Preparation/", StringComparison.OrdinalIgnoreCase))
                    issues.Add($"Skipped DDS source path is not an original package DDS file: {skipped.SourceRelativePath}");
                if (!sourcePaths.Add(skipped.SourceRelativePath.Replace('\\', '/')))
                    issues.Add($"DDS batch report contains a duplicate source path: {skipped.SourceRelativePath}");
                if (skipped.SourceBytes is <= 0 or > MaximumSourceBytes ||
                    !IsSha256(skipped.SourceSha256) ||
                    string.IsNullOrWhiteSpace(skipped.Reason) || skipped.Reason.Length > 4096)
                {
                    issues.Add($"Skipped DDS source identity or reason is invalid: {skipped.SourceRelativePath}");
                    continue;
                }
                if (!File.Exists(sourcePath))
                {
                    issues.Add($"Skipped DDS source is missing: {skipped.SourceRelativePath}");
                    continue;
                }

                FileSystemPathSafety.RejectReparsePoints(sourcePath, "Skipped DDS source");
                using (var skippedStream = new FileStream(
                    sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.SequentialScan))
                {
                    if (skippedStream.Length != skipped.SourceBytes)
                    {
                        issues.Add($"Skipped DDS source size changed: {skipped.SourceRelativePath}");
                        continue;
                    }
                    string skippedHash = ComputeSha256(skippedStream, cancellationToken);
                    if (!string.Equals(skippedHash, skipped.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add($"Skipped DDS source SHA-256 changed: {skipped.SourceRelativePath}");
                        continue;
                    }
                }
                sourceBytesVerified = checked(sourceBytesVerified + skipped.SourceBytes);
                sourcesVerified++;
            }

            string[] actualSources = EnumerateDdsSources(root, cancellationToken).ToArray();
            var actualSourcePaths = new HashSet<string>(comparer);
            foreach (string actualSource in actualSources)
                actualSourcePaths.Add(Path.GetRelativePath(root, actualSource).Replace('\\', '/'));
            if (actualSourcePaths.Count != sourcePaths.Count ||
                actualSourcePaths.Any(path => !sourcePaths.Contains(path)))
                issues.Add("DDS source inventory changed after batch conversion.");

            string[] actualDirectories = Directory.EnumerateDirectories(outputRoot)
                .Select(Path.GetFullPath).ToArray();
            if (actualDirectories.Length != expectedPackageDirectories.Count ||
                actualDirectories.Any(path => !expectedPackageDirectories.Contains(path)))
                issues.Add("DDS texture output contains missing or unexpected package directories.");

            string[] rootFiles = Directory.EnumerateFiles(outputRoot).ToArray();
            if (rootFiles.Length != 1 ||
                !string.Equals(Path.GetFileName(rootFiles[0]), "dds-texture-batch-report.json",
                    StringComparison.Ordinal))
                issues.Add("DDS texture output contains unexpected root-level files.");

            return Result();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or InvalidOperationException or
            JsonException or OverflowException or NotSupportedException)
        {
            issues.Add(ex.Message);
            return Result();
        }

        PreparedPackageDdsTextureBatchVerificationReport Result() => new(
            issues.Count == 0, sourcesVerified, packagesVerified,
            sourceBytesVerified, payloadBytesVerified, issues.ToArray());
    }

    private static IEnumerable<string> EnumerateDdsSources(
        string root, CancellationToken cancellationToken)
    {
        const int maximumEntries = 100_000;
        var pending = new Stack<string>();
        pending.Push(root);
        int entries = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "DDS batch source inventory directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entries > maximumEntries)
                    throw new InvalidDataException("Prepared package exceeds the DDS source inventory scan limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"DDS source inventory contains a reparse point: {entry}");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }
                if (Path.GetExtension(entry).Equals(".dds", StringComparison.OrdinalIgnoreCase) &&
                    !IsInsidePreparation(root, entry))
                    yield return entry;
            }
        }
    }

    private static bool IsInsidePreparation(string root, string path)
    {
        string preparation = Path.Combine(root, "Xbox360-Preparation");
        string relative = Path.GetRelativePath(preparation, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long bytesRead = 0;
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
            bytesRead = checked(bytesRead + count);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (bytesRead != stream.Length)
            throw new IOException("DDS source length changed while its SHA-256 was being verified.");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string ResolveRelative(string root, string relative, string description)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Contains(':') || relative.Contains('\\'))
            throw new InvalidDataException($"{description} path is empty, rooted or malformed.");
        string[] segments = relative.Split('/');
        if (segments.Any(segment => segment.Length == 0 || segment is "." or ".."))
            throw new InvalidDataException($"{description} path contains an unsafe segment.");
        string full = Path.GetFullPath(Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        string check = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(check) || check == ".." ||
            check.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            check.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException($"{description} path escapes the prepared package.");
        return full;
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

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
                    throw new InvalidDataException($"DDS batch report contains duplicate JSON property '{path}.{property.Name}'.");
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
