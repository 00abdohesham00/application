using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageDdsTextureItem(
    string SourceRelativePath,
    string OutputRelativePath,
    long SourceBytes,
    string SourceSha256,
    int Width,
    int Height,
    int MipLevels,
    string PixelFormat,
    long TiledPayloadBytes);

public sealed record PreparedPackageDdsTextureSkip(
    string SourceRelativePath,
    long SourceBytes,
    string SourceSha256,
    string Reason);

public sealed record PreparedPackageDdsTextureBatchResult(
    string PackageRoot,
    string OutputRoot,
    int SourcesDiscovered,
    int PackagesGenerated,
    int UnsupportedSourcesSkipped,
    IReadOnlyList<PreparedPackageDdsTextureItem> Items,
    IReadOnlyList<PreparedPackageDdsTextureSkip> Skipped,
    string? ReportPath);

public sealed record PreparedPackageDdsTextureBatchReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    int SourcesDiscovered,
    int PackagesGenerated,
    int UnsupportedSourcesSkipped,
    IReadOnlyList<PreparedPackageDdsTextureItem> Items,
    IReadOnlyList<PreparedPackageDdsTextureSkip> Skipped,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Converts supported prepared-package 2D BC1/BC2/BC3/BC5 DDS mip chains
/// into independently verified Xenos-tiled intermediate packages. The
/// temporary package tree is outside the source package during conversion,
/// then atomically moved into Xbox360-Preparation after every package verifies.
/// </summary>
public sealed class PreparedPackageDdsTextureBatchService
{
    public const string ReportFileName = "dds-texture-batch-report.json";
    private const int MaximumSources = 256;
    private const long MaximumAggregateSourceBytes = 4L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool HasSources(string packageRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "DDS discovery package root");
        return EnumerateDdsSources(root, cancellationToken)
            .Any(path => !IsInsidePreparation(root, path));
    }

    public Task<PreparedPackageDdsTextureBatchResult> ConvertAsync(
        string packageRoot,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Convert(packageRoot, cancellationToken), cancellationToken);

    private static PreparedPackageDdsTextureBatchResult Convert(
        string packageRoot, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "DDS texture batch package root");

        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "TextureMipPackages");
        if (File.Exists(outputRoot) || Directory.Exists(outputRoot))
            throw new IOException("Prepared-package DDS texture output already exists. Use a fresh package.");

        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string[] sources = EnumerateDdsSources(root, cancellationToken)
            .Where(path => !IsInsidePreparation(root, path))
            .OrderBy(path => Path.GetRelativePath(root, path), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sources.Length > MaximumSources)
            throw new InvalidDataException($"Prepared package contains more than {MaximumSources} DDS textures.");

        long aggregateBytes = 0;
        foreach (string source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(source, "Prepared-package DDS source");
            long length = new FileInfo(source).Length;
            if (length <= 0 || length > DdsXbox360MipPackageBuilder.MaximumSourceBytes)
                throw new InvalidDataException($"DDS source size is outside the supported range: {Path.GetRelativePath(root, source)}");
            aggregateBytes = checked(aggregateBytes + length);
            if (aggregateBytes > MaximumAggregateSourceBytes)
                throw new InvalidDataException("Prepared-package DDS sources exceed the 4 GiB aggregate safety limit.");
        }

        string parent = Path.GetDirectoryName(root)
            ?? throw new InvalidOperationException("Prepared package must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "DDS texture batch staging parent");
        string staging = Path.Combine(parent, ".portingstudio-dds-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "DDS texture batch staging directory");

        try
        {
            var items = new List<PreparedPackageDdsTextureItem>();
            var skipped = new List<PreparedPackageDdsTextureSkip>();
            foreach (string source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, source).Replace('\\', '/');
                string identity = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)))
                    .ToLowerInvariant()[..16];
                string segment = SafeSegment(Path.GetFileNameWithoutExtension(source));
                string packageName = segment + "__" + identity;
                string stagedPackage = Path.Combine(staging, packageName);

                DdsTextureInspectionReport inspection =
                    new DdsTextureInspector().Inspect(source, cancellationToken);
                try
                {
                    DdsXbox360MipPackageBuildResult built =
                        new DdsXbox360MipPackageBuilder().BuildAsync(
                            source, stagedPackage, cancellationToken).GetAwaiter().GetResult();
                    Xbox360TiledDdsMipPackageManifest verified =
                        Xbox360TiledDdsMipPackageVerifier.Verify(stagedPackage, cancellationToken, source);
                    if (verified.Mips.Count != inspection.MipCount ||
                        verified.SourceSha256 != built.SourceSha256)
                        throw new InvalidDataException(
                            $"DDS mip package metadata did not reconcile with its source: {relative}");

                    Xbox360DdsMipResourcePackageAssemblyResult assembled =
                        new Xbox360DdsMipResourcePackageAssembler().Assemble(
                            stagedPackage, cancellationToken);
                    Xbox360TextureResourcePackageVerificationReport assembledVerification =
                        new Xbox360TextureResourcePackageVerifier().Verify(
                            assembled.LayoutPath, assembled.PackagePath, cancellationToken);
                    if (assembled.PackageBytes != verified.TotalBytes ||
                        !assembledVerification.IsValid ||
                        !string.Equals(assembled.PackageSha256, assembledVerification.PackageSha256,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(
                            $"DDS combined Xenos resource package failed final identity reconciliation: {relative}: " +
                            string.Join("; ", assembledVerification.Errors.Take(16)));
                    _ = Xbox360TiledDdsMipPackageVerifier.Verify(stagedPackage, cancellationToken, source);

                    long payloadBytes = verified.Mips.Sum(mip => mip.SizeBytes);
                    items.Add(new PreparedPackageDdsTextureItem(
                        relative,
                        Path.Combine("Xbox360-Preparation", "TextureMipPackages", packageName)
                            .Replace('\\', '/'),
                        built.SourceBytes,
                        built.SourceSha256,
                        inspection.Width,
                        inspection.Height,
                        inspection.MipCount,
                        verified.Format,
                        payloadBytes));
                }
                catch (NotSupportedException ex)
                {
                    using var skippedStream = new FileStream(
                        source, FileMode.Open, FileAccess.Read, FileShare.Read,
                        128 * 1024, FileOptions.SequentialScan);
                    long skippedBytes = skippedStream.Length;
                    string skippedHash = ComputeSha256(skippedStream, cancellationToken);
                    if (skippedStream.Length != skippedBytes)
                        throw new IOException($"Skipped DDS source changed while its identity was recorded: {relative}");
                    skipped.Add(new PreparedPackageDdsTextureSkip(
                        relative, skippedBytes, skippedHash, ex.Message));
                    if (Directory.Exists(stagedPackage))
                    {
                        FileSystemPathSafety.RejectReparsePoints(stagedPackage, "Skipped DDS package cleanup");
                        FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    stagedPackage, "Staged DDS package cleanup");
                    }
                }
            }

            if (sources.Length == 0)
            {
                return new PreparedPackageDdsTextureBatchResult(
                    root, outputRoot, 0, 0, 0, items, skipped, null);
            }

            var report = new PreparedPackageDdsTextureBatchReport(
                "PortingStudio.PreparedPackageDdsTextureBatch.v2",
                DateTimeOffset.UtcNow,
                sources.Length,
                items.Count,
                skipped.Count,
                items,
                skipped,
                [
                    "Only single, non-cubemap 2D BC1/BC2/BC3/BC5 DDS resources accepted by the existing tiler are packaged.",
                    "Payloads are Xenos-tiled intermediate mip data, not native XPR/XG resources or proof of game-specific format selection.",
                    "Unsupported DDS variants are listed as skipped; malformed or inconsistent supported inputs fail the batch.",
                    "TGA sources are not auto-converted here because pitch and endian mode require explicit caller configuration."
                ]);
            using (var stream = new FileStream(
                Path.Combine(staging, ReportFileName),
                FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, report, JsonOptions);
                stream.Flush(true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            string outputParent = Path.GetDirectoryName(outputRoot)!;
            FileSystemPathSafety.RejectReparsePoints(outputParent, "DDS texture output parent");
            Directory.CreateDirectory(outputParent);
            FileSystemPathSafety.RejectReparsePoints(outputParent, "DDS texture output parent");
            if (Directory.Exists(outputRoot) || File.Exists(outputRoot))
                throw new IOException("DDS texture batch output appeared during generation; refusing to overwrite it.");
            Directory.Move(staging, outputRoot);

            return new PreparedPackageDdsTextureBatchResult(
                root, outputRoot, sources.Length, items.Count, skipped.Count, items, skipped,
                Path.Combine(outputRoot, ReportFileName));
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    FileSystemPathSafety.RejectReparsePoints(staging, "DDS texture batch staging cleanup");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "DDS texture batch staging cleanup");
                }
            }
            catch { }
        }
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
            throw new IOException("DDS source length changed while its SHA-256 was being calculated.");
        return System.Convert.ToHexString(hash.GetHashAndReset());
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
            FileSystemPathSafety.RejectReparsePoints(directory, "Prepared-package DDS directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entries > maximumEntries)
                    throw new InvalidDataException("Prepared package exceeds the 100,000-entry DDS discovery limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Prepared-package DDS discovery refuses symbolic links and reparse points.");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                else if (string.Equals(Path.GetExtension(entry), ".dds", StringComparison.OrdinalIgnoreCase))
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

    private static string SafeSegment(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length, 48));
        foreach (char ch in value)
        {
            if (builder.Length >= 48) break;
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') builder.Append(ch);
            else if (builder.Length == 0 || builder[^1] != '_') builder.Append('_');
        }
        string result = builder.ToString().Trim('_');
        return result.Length == 0 ? "texture" : result;
    }
}
