using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageTgaTextureBatchVerificationReport(
    bool IsValid,
    int SourcesVerified,
    int PackagesVerified,
    int UnsupportedSourcesVerified,
    long SourceBytesVerified,
    long TiledPayloadBytesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Reconciles the TGA batch report with source identities, caller-selected
/// endian settings, replay-verified Xenos surface packages and exact output
/// directory inventory.
/// </summary>
public sealed class PreparedPackageTgaTextureBatchVerifier
{
    private const int MaximumReportBytes = 4 * 1024 * 1024;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    public PreparedPackageTgaTextureBatchVerificationReport Verify(
        string packageRoot, CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        int sourcesVerified = 0, packagesVerified = 0, skippedVerified = 0;
        long sourceBytesVerified = 0, payloadBytesVerified = 0;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
            cancellationToken.ThrowIfCancellationRequested();
            string root = Path.GetFullPath(packageRoot);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("Prepared package directory does not exist.");
            FileSystemPathSafety.RejectReparsePoints(root, "TGA batch verification root");

            string outputRoot = Path.Combine(root, "Xbox360-Preparation", "TgaTexturePackages");
            FileSystemPathSafety.RejectReparsePoints(outputRoot, "TGA batch output directory");
            string reportPath = Path.Combine(outputRoot, PreparedPackageTgaTextureBatchService.ReportFileName);
            FileSystemPathSafety.RejectReparsePoints(reportPath, "TGA batch report");
            using var stream = new FileStream(
                reportPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan);
            if (stream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("TGA batch report must be between 1 byte and 4 MiB.");
            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.Length != bytes.LongLength)
                throw new IOException("TGA batch report changed while being read.");
            cancellationToken.ThrowIfCancellationRequested();

            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                MaxDepth = 24,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
            RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
            PreparedPackageTgaTextureBatchReport report =
                JsonSerializer.Deserialize<PreparedPackageTgaTextureBatchReport>(bytes, JsonOptions)
                ?? throw new InvalidDataException("TGA batch report is empty.");
            if (!string.Equals(report.Schema, "PortingStudio.PreparedPackageTgaTextureBatch.v2",
                StringComparison.Ordinal))
                issues.Add("TGA batch report schema is unsupported.");
            if (report.GeneratedUtc == default || !Enum.IsDefined(report.EndianMode))
                issues.Add("TGA batch report timestamp or explicit endian mode is invalid.");
            if (report.Items is null || report.Skipped is null || report.Limitations is null ||
                report.Limitations.Count is < 1 or > 32 ||
                report.Limitations.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 4096))
                throw new InvalidDataException("TGA batch report arrays or limitations are missing or invalid.");
            if (report.SourcesDiscovered is < 0 or > PreparedPackageTgaTextureBatchService.MaximumSources ||
                report.PackagesGenerated != report.Items.Count ||
                report.UnsupportedSourcesSkipped != report.Skipped.Count ||
                report.SourcesDiscovered != report.Items.Count + report.Skipped.Count)
                issues.Add("TGA batch report source, package and skipped counts do not reconcile.");
            if (issues.Count > 0)
                return Result();

            StringComparer comparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var sourcePaths = new HashSet<string>(comparer);
            var expectedPackageDirectories = new HashSet<string>(comparer);
            long sourceBytesReported = 0;

            foreach (PreparedPackageTgaTextureItem item in report.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourcePath = ResolveRelative(root, item.SourceRelativePath, "TGA source");
                string outputPath = ResolveRelative(root, item.OutputRelativePath, "TGA package");
                string normalizedSource = item.SourceRelativePath.Replace('\\', '/');
                if (!sourcePaths.Add(normalizedSource))
                    issues.Add($"TGA batch report contains a duplicate source path: {item.SourceRelativePath}");
                string normalizedOutput = item.OutputRelativePath.Replace('\\', '/');
                const string outputPrefix = "Xbox360-Preparation/TgaTexturePackages/";
                if (!normalizedOutput.StartsWith(outputPrefix, StringComparison.Ordinal))
                    issues.Add($"TGA package output is outside the designated texture output directory: {item.OutputRelativePath}");
                string packageDirectory = outputPath;
                if (!expectedPackageDirectories.Add(packageDirectory))
                    issues.Add($"TGA batch report contains a duplicate package directory: {item.OutputRelativePath}");

                if (!Path.GetExtension(sourcePath).Equals(".tga", StringComparison.OrdinalIgnoreCase) ||
                    IsInsidePreparation(root, sourcePath) ||
                    item.SourceBytes is < 18 or > MaximumSourceBytes ||
                    item.Width is < 1 or > 8192 || item.Height is < 1 or > 8192 ||
                    item.PitchInBlocks < item.Width || item.PitchInBlocks > 8192 ||
                    item.PitchInBlocks % 32 != 0 ||
                    item.EndianMode != report.EndianMode ||
                    item.TiledPayloadBytes <= 0 || !IsSha256(item.SourceSha256) ||
                    !IsSha256(item.OutputSha256))
                {
                    issues.Add($"TGA batch item metadata is invalid: {item.SourceRelativePath}");
                    continue;
                }
                sourceBytesReported = checked(sourceBytesReported + item.SourceBytes);
                if (sourceBytesReported > PreparedPackageTgaTextureBatchService.MaximumAggregateSourceBytes)
                    throw new InvalidDataException("TGA batch report exceeds the 4 GiB aggregate source-byte safety limit.");
                if (!File.Exists(sourcePath))
                {
                    issues.Add($"TGA source is missing: {item.SourceRelativePath}");
                    continue;
                }

                FileSystemPathSafety.RejectReparsePoints(sourcePath, "TGA batch source");
                using (var source = new FileStream(
                    sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.SequentialScan))
                {
                    if (source.Length != item.SourceBytes)
                    {
                        issues.Add($"TGA source size changed: {item.SourceRelativePath}");
                        continue;
                    }
                    string sourceHash = ComputeSha256(source, cancellationToken);
                    if (!string.Equals(sourceHash, item.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add($"TGA source SHA-256 changed: {item.SourceRelativePath}");
                        continue;
                    }
                }
                sourceBytesVerified = checked(sourceBytesVerified + item.SourceBytes);
                sourcesVerified++;

                string manifestPath = Path.Combine(outputPath,
                    TgaXbox360TexturePackageBuilder.ManifestFileName);
                string layoutDescriptorPath = Path.Combine(outputPath,
                    Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName);
                if (!File.Exists(layoutDescriptorPath))
                {
                    issues.Add($"TGA package is missing its Xenos resource layout descriptor: {item.SourceRelativePath}");
                    continue;
                }
                string tiledPayloadPath = Path.Combine(outputPath, TgaXbox360TexturePackageBuilder.DataFileName);
                Xbox360TextureResourcePackageVerificationReport layoutVerification =
                    new Xbox360TextureResourcePackageVerifier().Verify(
                        layoutDescriptorPath, tiledPayloadPath, cancellationToken);
                if (!layoutVerification.IsValid || layoutVerification.Layout is null)
                {
                    issues.Add($"TGA Xenos layout descriptor failed package verification ({item.SourceRelativePath}): " +
                        string.Join("; ", layoutVerification.Errors.Take(16)));
                    continue;
                }
                TgaXbox360TextureVerificationReport verification =
                    new TgaXbox360TexturePackageVerifier().Verify(
                        manifestPath, sourcePath, cancellationToken);
                if (!verification.IsValid || !verification.SourceVerified ||
                    !verification.ConversionReplayed)
                {
                    issues.Add($"TGA package failed source replay verification ({item.SourceRelativePath}): " +
                        string.Join("; ", verification.Issues.Take(16)));
                    continue;
                }

                TgaXbox360TexturePackageManifest manifest;
                using (var manifestStream = new FileStream(
                    manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (manifestStream.Length is <= 0 or > 1024 * 1024)
                        throw new InvalidDataException("TGA package manifest exceeds the 1 MiB limit.");
                    manifest = JsonSerializer.Deserialize<TgaXbox360TexturePackageManifest>(
                        manifestStream, new JsonSerializerOptions
                        {
                            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                            PropertyNameCaseInsensitive = false
                        }) ?? throw new InvalidDataException("TGA package manifest is empty.");
                }
                if (manifest.Width != item.Width || manifest.Height != item.Height ||
                    manifest.PitchInBlocks != item.PitchInBlocks ||
                    manifest.EndianMode != item.EndianMode ||
                    manifest.SourceBytes != item.SourceBytes ||
                    !string.Equals(manifest.SourceSha256, item.SourceSha256, StringComparison.OrdinalIgnoreCase) ||
                    manifest.OutputBytes != item.TiledPayloadBytes ||
                    !string.Equals(manifest.OutputSha256, item.OutputSha256, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetFileName(sourcePath), manifest.SourceFileName, StringComparison.Ordinal))
                {
                    issues.Add($"TGA batch item does not reconcile with its package manifest: {item.SourceRelativePath}");
                    continue;
                }

                Xbox360TextureResourceLayout layout = layoutVerification.Layout;
                bool layoutMatchesManifest =
                    layout.Dimension == Xbox360TextureResourceDimension.Texture2D &&
                    layout.Width == manifest.Width &&
                    layout.Height == manifest.Height &&
                    layout.Depth == 1 &&
                    layout.ArraySize == 1 &&
                    layout.Format == Xbox360TextureResourceFormat.RGBA8 &&
                    layout.EndianMode == manifest.EndianMode &&
                    layout.IsTiled &&
                    !layout.PackedMipTail &&
                    layout.MinimumMipLevel == 0 &&
                    layout.MaximumMipLevel == 0 &&
                    layout.BaseDataOffset == 0 &&
                    layout.BaseDataLength == manifest.OutputBytes &&
                    layout.MipDataOffset == manifest.OutputBytes &&
                    layout.MipDataLength == 0 &&
                    layout.Subresources.Count == 1 &&
                    layout.Subresources[0].MipLevel == 0 &&
                    layout.Subresources[0].ArraySlice == 0 &&
                    layout.Subresources[0].DataOffset == 0 &&
                    layout.Subresources[0].DataLength == manifest.OutputBytes &&
                    layout.Subresources[0].WidthInBlocks == manifest.Width &&
                    layout.Subresources[0].HeightInBlocks == manifest.Height &&
                    layout.Subresources[0].DepthInBlocks == 1 &&
                    layout.Subresources[0].PitchInBlocks == manifest.PitchInBlocks &&
                    string.Equals(layoutVerification.PackageSha256, manifest.OutputSha256,
                        StringComparison.OrdinalIgnoreCase);
                if (!layoutMatchesManifest)
                {
                    issues.Add($"TGA Xenos layout descriptor does not match its package manifest: {item.SourceRelativePath}");
                    continue;
                }

                packagesVerified++;
                payloadBytesVerified = checked(payloadBytesVerified + manifest.OutputBytes);
            }

            foreach (PreparedPackageTgaTextureSkip skipped in report.Skipped)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourcePath = ResolveRelative(root, skipped.SourceRelativePath, "Skipped TGA source");
                string normalizedSource = skipped.SourceRelativePath.Replace('\\', '/');
                if (!sourcePaths.Add(normalizedSource))
                    issues.Add($"TGA batch report contains a duplicate source/skip path: {skipped.SourceRelativePath}");
                if (!Path.GetExtension(sourcePath).Equals(".tga", StringComparison.OrdinalIgnoreCase) ||
                    IsInsidePreparation(root, sourcePath) ||
                    skipped.SourceBytes is < 18 or > MaximumSourceBytes ||
                    !IsSha256(skipped.SourceSha256) ||
                    string.IsNullOrWhiteSpace(skipped.Reason) || skipped.Reason.Length > 4096)
                {
                    issues.Add($"TGA skipped-source record is invalid: {skipped.SourceRelativePath}");
                    continue;
                }
                sourceBytesReported = checked(sourceBytesReported + skipped.SourceBytes);
                if (sourceBytesReported > PreparedPackageTgaTextureBatchService.MaximumAggregateSourceBytes)
                    throw new InvalidDataException("TGA batch report exceeds the 4 GiB aggregate source-byte safety limit.");
                if (!File.Exists(sourcePath))
                {
                    issues.Add($"Skipped TGA source is missing: {skipped.SourceRelativePath}");
                    continue;
                }

                FileSystemPathSafety.RejectReparsePoints(sourcePath, "Skipped TGA source");
                using (var source = new FileStream(
                    sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.SequentialScan))
                {
                    if (source.Length != skipped.SourceBytes)
                    {
                        issues.Add($"Skipped TGA source size changed: {skipped.SourceRelativePath}");
                        continue;
                    }
                    string sourceHash = ComputeSha256(source, cancellationToken);
                    if (source.Length != skipped.SourceBytes ||
                        !string.Equals(sourceHash, skipped.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add($"Skipped TGA source SHA-256 changed or byte count changed: {skipped.SourceRelativePath}");
                        continue;
                    }
                }
                try
                {
                    _ = new TgaTextureDecoder().Decode(sourcePath, cancellationToken);
                    issues.Add($"TGA source is marked unsupported but decodes successfully: {skipped.SourceRelativePath}");
                }
                catch (NotSupportedException)
                {
                    skippedVerified++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    InvalidDataException or ArgumentException or InvalidOperationException or OverflowException)
                {
                    issues.Add($"Skipped TGA source is malformed rather than a supported skip case ({skipped.SourceRelativePath}): {ex.Message}");
                }
            }

            string[] discoveredSources = EnumerateTgaSources(root, cancellationToken)
                .Where(path => !IsInsidePreparation(root, path))
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .ToArray();
            foreach (string discovered in discoveredSources)
                if (!sourcePaths.Contains(discovered))
                    issues.Add($"TGA source is missing from the batch report: {discovered}");
            foreach (string reported in sourcePaths)
                if (!discoveredSources.Contains(reported, comparer))
                    issues.Add($"TGA report references a source that is no longer in the package: {reported}");

            foreach (string entry in Directory.EnumerateFileSystemEntries(outputRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileSystemPathSafety.RejectReparsePoints(entry, "TGA batch output entry");
                if (comparer.Equals(entry, reportPath))
                    continue;
                if (!Directory.Exists(entry) || !expectedPackageDirectories.Contains(Path.GetFullPath(entry)))
                    issues.Add($"TGA batch output contains an unexpected entry: {Path.GetFileName(entry)}");
            }
            foreach (string expected in expectedPackageDirectories)
                if (!Directory.Exists(expected))
                    issues.Add($"TGA package directory is missing: {Path.GetRelativePath(root, expected)}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or InvalidOperationException or
            OverflowException or JsonException or NotSupportedException)
        {
            issues.Add(ex.Message);
        }

        return Result();

        PreparedPackageTgaTextureBatchVerificationReport Result() =>
            new(issues.Count == 0, sourcesVerified, packagesVerified, skippedVerified,
                sourceBytesVerified, payloadBytesVerified, issues.AsReadOnly());
    }

    private static IEnumerable<string> EnumerateTgaSources(
        string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        int entries = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "TGA source inventory directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entries > 100_000)
                    throw new InvalidDataException("TGA source inventory exceeds the 100,000-entry safety limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("TGA source inventory refuses symbolic links and reparse points.");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                else if (string.Equals(Path.GetExtension(entry), ".tga", StringComparison.OrdinalIgnoreCase))
                    yield return entry;
            }
        }
    }

    private static string ResolveRelative(string root, string relative, string description)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Contains(':') || relative.Contains('\\') || relative.Contains('\0'))
            throw new InvalidDataException($"{description} path is empty, rooted or non-portable.");
        string[] segments = relative.Split('/');
        if (segments.Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException($"{description} path contains an unsafe segment.");
        string full = Path.GetFullPath(Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsWithin(root, full))
            throw new InvalidDataException($"{description} path escapes the prepared package.");
        return full;
    }

    private static bool IsInsidePreparation(string root, string path)
    {
        string preparation = Path.Combine(root, "Xbox360-Preparation");
        string relative = Path.GetRelativePath(preparation, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long bytesRead = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            bytesRead = checked(bytesRead + read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (bytesRead != stream.Length)
            throw new IOException("TGA source length changed while its SHA-256 was being verified.");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsSha256(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length == 64 && value.All(Uri.IsHexDigit);

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Duplicate JSON property at {path}.{property.Name}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, path + "[" + index++ + "]", cancellationToken);
        }
    }
}