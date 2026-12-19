using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageTgaTextureItem(
    string SourceRelativePath,
    string OutputRelativePath,
    long SourceBytes,
    string SourceSha256,
    int Width,
    int Height,
    int PitchInBlocks,
    Xbox360TextureEndianMode EndianMode,
    long TiledPayloadBytes,
    string OutputSha256);

public sealed record PreparedPackageTgaTextureSkip(
    string SourceRelativePath,
    long SourceBytes,
    string SourceSha256,
    string Reason);

public sealed record PreparedPackageTgaTextureBatchResult(
    string PackageRoot,
    string OutputRoot,
    Xbox360TextureEndianMode EndianMode,
    int SourcesDiscovered,
    int PackagesGenerated,
    int UnsupportedSourcesSkipped,
    IReadOnlyList<PreparedPackageTgaTextureItem> Items,
    IReadOnlyList<PreparedPackageTgaTextureSkip> Skipped,
    string? ReportPath);

public sealed record PreparedPackageTgaTextureBatchReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    Xbox360TextureEndianMode EndianMode,
    int SourcesDiscovered,
    int PackagesGenerated,
    int UnsupportedSourcesSkipped,
    IReadOnlyList<PreparedPackageTgaTextureItem> Items,
    IReadOnlyList<PreparedPackageTgaTextureSkip> Skipped,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Converts bounded prepared-package TGA sources into explicit RGBA8 Xenos
/// tiled-surface intermediates. The caller must choose the endian mode; pitch
/// is deterministically padded to the encoder's 32-pixel alignment requirement.
/// Every output is replay-verified against its source before staged publication.
/// </summary>
public sealed class PreparedPackageTgaTextureBatchService
{
    public const string ReportFileName = "tga-texture-batch-report.json";
    public const int MaximumSources = 256;
    public const long MaximumAggregateSourceBytes = 4L * 1024 * 1024 * 1024;
    private const int MaximumEntries = 100_000;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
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
        FileSystemPathSafety.RejectReparsePoints(root, "TGA discovery package root");
        return EnumerateTgaSources(root, cancellationToken)
            .Any(path => !IsInsidePreparation(root, path));
    }

    public Task<PreparedPackageTgaTextureBatchResult> ConvertAsync(
        string packageRoot,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Convert(packageRoot, endianMode, cancellationToken), cancellationToken);

    private static PreparedPackageTgaTextureBatchResult Convert(
        string packageRoot,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(endianMode))
            throw new ArgumentOutOfRangeException(nameof(endianMode));

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "TGA texture batch package root");

        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "TgaTexturePackages");
        if (File.Exists(outputRoot) || Directory.Exists(outputRoot))
            throw new IOException("Prepared-package TGA texture output already exists. Use a fresh package.");

        string[] sources = EnumerateTgaSources(root, cancellationToken)
            .Where(path => !IsInsidePreparation(root, path))
            .OrderBy(path => Path.GetRelativePath(root, path), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sources.Length > MaximumSources)
            throw new InvalidDataException($"Prepared package contains more than {MaximumSources} TGA textures.");

        long aggregateBytes = 0;
        foreach (string source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(source, "Prepared-package TGA source");
            long length = new FileInfo(source).Length;
            if (length is < 18 or > MaximumSourceBytes)
                throw new InvalidDataException($"TGA source size is outside the supported range: {Path.GetRelativePath(root, source)}");
            aggregateBytes = checked(aggregateBytes + length);
            if (aggregateBytes > MaximumAggregateSourceBytes)
                throw new InvalidDataException("Prepared-package TGA sources exceed the 4 GiB aggregate safety limit.");
        }

        if (sources.Length == 0)
            return new PreparedPackageTgaTextureBatchResult(
                root, outputRoot, endianMode, 0, 0, 0,
                Array.Empty<PreparedPackageTgaTextureItem>(),
                Array.Empty<PreparedPackageTgaTextureSkip>(), null);

        string parent = Path.GetDirectoryName(root)
            ?? throw new InvalidOperationException("Prepared package must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "TGA texture batch staging parent");
        string staging = Path.Combine(parent, ".portingstudio-tga-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "TGA texture batch staging directory");

        try
        {
            var items = new List<PreparedPackageTgaTextureItem>();
            var skipped = new List<PreparedPackageTgaTextureSkip>();
            foreach (string source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, source).Replace('\\', '/');
                string identity = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)))
                    .ToLowerInvariant()[..16];
                string packageName = SafeSegment(Path.GetFileNameWithoutExtension(source)) + "__" + identity;
                string stagedPackage = Path.Combine(staging, packageName);

                try
                {
                    TgaDecodedTexture decoded = new TgaTextureDecoder().Decode(source, cancellationToken);
                    int pitchInBlocks = checked(((decoded.Width + 31) / 32) * 32);
                    if (pitchInBlocks > 8192)
                        throw new InvalidDataException($"TGA width cannot be represented by the supported Xenos pitch: {relative}");

                    TgaXbox360TexturePackageResult built =
                        new TgaXbox360TexturePackageBuilder().Build(
                            source, stagedPackage, pitchInBlocks, endianMode, cancellationToken);
                    TgaXbox360TextureVerificationReport verification =
                        new TgaXbox360TexturePackageVerifier().Verify(
                            built.ManifestPath, source, cancellationToken);
                    if (!verification.IsValid || !verification.SourceVerified ||
                        !verification.ConversionReplayed ||
                        verification.ActualOutputBytes != built.Manifest.OutputBytes ||
                        !string.Equals(verification.ActualOutputSha256,
                            built.Manifest.OutputSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(
                            $"TGA Xenos package failed source replay verification for {relative}: " +
                            string.Join("; ", verification.Issues.Take(16)));

                    items.Add(new PreparedPackageTgaTextureItem(
                        relative,
                        Path.Combine("Xbox360-Preparation", "TgaTexturePackages", packageName)
                            .Replace('\\', '/'),
                        built.Manifest.SourceBytes,
                        built.Manifest.SourceSha256,
                        built.Manifest.Width,
                        built.Manifest.Height,
                        built.Manifest.PitchInBlocks,
                        built.Manifest.EndianMode,
                        built.Manifest.OutputBytes,
                        built.Manifest.OutputSha256));
                }
                catch (NotSupportedException ex)
                {
                    using var skippedSource = new FileStream(
                        source, FileMode.Open, FileAccess.Read, FileShare.Read,
                        128 * 1024, FileOptions.SequentialScan);
                    long skippedBytes = skippedSource.Length;
                    string skippedHash = ComputeSha256(skippedSource, cancellationToken);
                    if (skippedSource.Length != skippedBytes)
                        throw new IOException($"Skipped TGA source changed while its identity was recorded: {relative}");
                    skipped.Add(new PreparedPackageTgaTextureSkip(
                        relative, skippedBytes, skippedHash, ex.Message));
                    if (Directory.Exists(stagedPackage))
                    {
                        FileSystemPathSafety.RejectReparsePoints(stagedPackage, "Skipped TGA package cleanup");
                        Directory.Delete(stagedPackage, true);
                    }
                }
            }

            string[] finalSources = EnumerateTgaSources(root, cancellationToken)
                .Where(path => !IsInsidePreparation(root, path))
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string[] initialSources = sources
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (!initialSources.SequenceEqual(finalSources, StringComparer.OrdinalIgnoreCase))
                throw new IOException(
                    "TGA source inventory changed during batch conversion; refusing to publish a stale report.");

            var report = new PreparedPackageTgaTextureBatchReport(
                "PortingStudio.PreparedPackageTgaTextureBatch.v2",
                DateTimeOffset.UtcNow,
                endianMode,
                sources.Length,
                items.Count,
                skipped.Count,
                items,
                skipped,
                [
                    "Only TGA variants accepted by the bounded TGA decoder are converted; unsupported variants are listed as skipped.",
                    "RGBA8 is an explicit intermediate surface format and is not inferred from a game's native texture metadata.",
                    "Pitch is padded to the next 32-pixel boundary; endian mode is explicitly selected by the caller and is not inferred.",
                    "Outputs are Xenos-tiled intermediate surfaces, not native XPR/XG resources or proof of game-specific texture compatibility."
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
            FileSystemPathSafety.RejectReparsePoints(outputParent, "TGA texture output parent");
            Directory.CreateDirectory(outputParent);
            FileSystemPathSafety.RejectReparsePoints(outputParent, "TGA texture output parent");
            if (Directory.Exists(outputRoot) || File.Exists(outputRoot))
                throw new IOException("Prepared-package TGA output appeared during generation; refusing to overwrite it.");
            Directory.Move(staging, outputRoot);

            return new PreparedPackageTgaTextureBatchResult(
                root, outputRoot, endianMode, sources.Length, items.Count, skipped.Count,
                items, skipped, Path.Combine(outputRoot, ReportFileName));
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    FileSystemPathSafety.RejectReparsePoints(staging, "TGA texture batch staging cleanup");
                    Directory.Delete(staging, true);
                }
            }
            catch { }
        }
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
            throw new IOException("Skipped TGA source length changed while its SHA-256 was being recorded.");
        return System.Convert.ToHexString(hash.GetHashAndReset());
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
            FileSystemPathSafety.RejectReparsePoints(directory, "Prepared-package TGA directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entries > MaximumEntries)
                    throw new InvalidDataException("Prepared package exceeds the 100,000-entry TGA discovery limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Prepared-package TGA discovery refuses symbolic links and reparse points.");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                else if (string.Equals(Path.GetExtension(entry), ".tga", StringComparison.OrdinalIgnoreCase))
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
