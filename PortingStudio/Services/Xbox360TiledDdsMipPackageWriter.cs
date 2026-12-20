using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360TiledDdsMipPackageEntry(
    int MipLevel,
    int Width,
    int Height,
    int WidthInBlocks,
    int HeightInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    string EndianMode,
    string RelativePath,
    long SizeBytes,
    string Sha256);

public sealed record Xbox360TiledDdsMipPackageManifest(
    string Schema,
    string PackageStatus,
    string Format,
    DateTimeOffset CreatedUtc,
    int MipCount,
    long TotalBytes,
    IReadOnlyList<Xbox360TiledDdsMipPackageEntry> Mips,
    IReadOnlyList<string> Limitations)
{
    public string? SourceFileName { get; init; }
    public long? SourceBytes { get; init; }
    public string? SourceSha256 { get; init; }
}

/// <summary>
/// Writes an auditable intermediate folder for independently tiled DDS mip buffers.
/// This is an application-defined interchange package, not an Xbox 360 XPR/XG resource.
/// </summary>
public static class Xbox360TiledDdsMipPackageWriter
{
    public const long MaximumPackageBytes = 512L * 1024 * 1024;
    public const int MaximumMipCount = 32;
    public const string ManifestFileName = "xenos-tiled-mip-manifest.json";
    public const string AssembledResourcePackageFileName = "texture.xenos2d";
    public const string AssembledResourceLayoutFileName = "texture.xenos2d.layout.json";

    public static void EnsureNoReparsePoints(string path, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (HasReparsePointInPath(path))
            throw new InvalidDataException($"{description} path traverses a symbolic link or reparse point.");
    }

    public static Xbox360TiledDdsMipPackageManifest WriteNew(
        IReadOnlyList<Xbox360TiledDdsBaseLevel> mips,
        string outputDirectory,
        CancellationToken cancellationToken = default,
        string? sourceFileName = null,
        long? sourceBytes = null,
        string? sourceSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(mips);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        bool hasSourceIdentity = sourceFileName is not null || sourceBytes.HasValue || sourceSha256 is not null;
        if (hasSourceIdentity &&
            (string.IsNullOrWhiteSpace(sourceFileName) || sourceFileName != Path.GetFileName(sourceFileName) ||
             !sourceBytes.HasValue || sourceBytes.Value <= 0 ||
             sourceSha256 is not { Length: 64 } || !sourceSha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("Source identity must include a safe file name, positive byte count and SHA-256 digest.");
        if (mips.Count is < 1 or > MaximumMipCount)
            throw new ArgumentOutOfRangeException(nameof(mips),
                $"A tiled mip package must contain between 1 and {MaximumMipCount} levels.");
        var mipSnapshot = new Xbox360TiledDdsBaseLevel[mips.Count];
        for (int i = 0; i < mipSnapshot.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            mipSnapshot[i] = mips[i]
                ?? throw new InvalidDataException($"Mip {i} is null.");
        }

        string output = Path.GetFullPath(outputDirectory);
        string parent = Path.GetDirectoryName(output)
            ?? throw new InvalidOperationException("Package output must have a parent directory.");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("Package output already exists. Choose a new destination.");
        if (HasReparsePointInPath(parent))
            throw new InvalidOperationException("Package parent path cannot contain symbolic links or reparse points.");

        Directory.CreateDirectory(parent);
        if (HasReparsePointInPath(parent))
            throw new InvalidOperationException("Package parent path changed to a symbolic link or reparse point.");

        string staging = Path.Combine(parent,
            "." + Path.GetFileName(output) + ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        if (HasReparsePointInPath(staging))
            throw new InvalidOperationException("Package staging path cannot contain symbolic links or reparse points.");
        var entries = new List<Xbox360TiledDdsMipPackageEntry>(mipSnapshot.Length);
        long totalBytes = 0;
        string? format = null;
        int bytesPerBlock = 0;
        Xbox360TextureEndianMode endianMode = Xbox360TextureEndianMode.None;
        int previousWidth = int.MaxValue, previousHeight = int.MaxValue;

        try
        {
            for (int level = 0; level < mipSnapshot.Length; level++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Xbox360TiledDdsBaseLevel mip = mipSnapshot[level];
                if (string.IsNullOrWhiteSpace(mip.Format) ||
                    mip.Width <= 0 || mip.Height <= 0 ||
                    mip.Width > Xbox360DdsBaseLevelTiler.MaximumDimensionTexels ||
                    mip.Height > Xbox360DdsBaseLevelTiler.MaximumDimensionTexels)
                    throw new InvalidDataException($"Mip {level} has invalid format or dimensions.");
                if (level == 0 && mipSnapshot.Length > MaximumMipLevels(mip.Width, mip.Height))
                    throw new InvalidDataException("Package mip count exceeds the maximum legal chain for its base dimensions.");

                int expectedWidthBlocks = Math.Max(1, checked((mip.Width + 3) / 4));
                int expectedHeightBlocks = Math.Max(1, checked((mip.Height + 3) / 4));
                int expectedBytesPerBlock = mip.Format switch
                {
                    "BC1" => 8,
                    "BC2" or "BC3" or "BC5" => 16,
                    _ => 0
                };
                if (expectedBytesPerBlock == 0 ||
                    mip.WidthInBlocks != expectedWidthBlocks ||
                    mip.HeightInBlocks != expectedHeightBlocks ||
                    mip.PitchInBlocks < Math.Max(
                        mip.WidthInBlocks, Xbox360TextureUntiler.StorageAlignmentBlocks) ||
                    mip.PitchInBlocks > Xbox360TextureUntiler.MaximumDimensionBlocks ||
                    mip.PitchInBlocks % Xbox360TextureUntiler.StorageAlignmentBlocks != 0 ||
                    mip.BytesPerBlock != expectedBytesPerBlock ||
                    !Enum.IsDefined(typeof(Xbox360TextureEndianMode), mip.EndianMode) ||
                    mip.Data is null || mip.Data.Length == 0 ||
                    mip.Data.Length > Xbox360DdsBaseLevelTiler.MaximumOutputBytes ||
                    mip.Data.Length % 4096 != 0)
                    throw new InvalidDataException($"Mip {level} has unsupported format or inconsistent Xenos layout metadata.");

                if (level > 0)
                {
                    int expectedWidth = Math.Max(1, previousWidth / 2);
                    int expectedHeight = Math.Max(1, previousHeight / 2);
                    if (mip.Width != expectedWidth || mip.Height != expectedHeight)
                        throw new InvalidDataException(
                            $"Mip {level} dimensions must be exactly {expectedWidth}x{expectedHeight} after the preceding level.");
                }
                previousWidth = mip.Width;
                previousHeight = mip.Height;

                if (level == 0)
                {
                    format = mip.Format;
                    bytesPerBlock = mip.BytesPerBlock;
                    endianMode = mip.EndianMode;
                }
                else if (!string.Equals(format, mip.Format, StringComparison.Ordinal) ||
                         bytesPerBlock != mip.BytesPerBlock ||
                         endianMode != mip.EndianMode)
                {
                    throw new InvalidDataException("All package mips must use the same format, block size and endian mode.");
                }

                long highestAddressedByte = 0;
                for (int y = 0; y < mip.HeightInBlocks; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (int x = 0; x < mip.WidthInBlocks; x++)
                    {
                        int offset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                            x, y, mip.PitchInBlocks, mip.BytesPerBlock);
                        highestAddressedByte = Math.Max(
                            highestAddressedByte, (long)offset + mip.BytesPerBlock);
                    }
                }
                if (highestAddressedByte > mip.Data.Length)
                    throw new InvalidDataException($"Mip {level} data does not cover its visible tiled block region.");

                totalBytes = checked(totalBytes + mip.Data.LongLength);
                if (totalBytes > MaximumPackageBytes)
                    throw new InvalidDataException(
                        $"Tiled mip package exceeds the {MaximumPackageBytes:N0}-byte limit.");

                string relativePath = $"mip-{level:D2}.bin";
                string filePath = Path.Combine(staging, relativePath);
                string hash = WriteAndHash(mip.Data, filePath, cancellationToken);
                entries.Add(new Xbox360TiledDdsMipPackageEntry(
                    level, mip.Width, mip.Height, mip.WidthInBlocks, mip.HeightInBlocks,
                    mip.PitchInBlocks, mip.BytesPerBlock, mip.EndianMode.ToString(),
                    relativePath, mip.Data.LongLength, hash));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var manifest = new Xbox360TiledDdsMipPackageManifest(
                "PortingStudio.XenosTiledDdsMipPackage.v1",
                "INTERMEDIATE_ASSET_DATA_ONLY",
                format!,
                DateTimeOffset.UtcNow,
                entries.Count,
                totalBytes,
                entries,
                [
                    "This is an application-defined intermediate package, not an Xbox 360 XPR/XG resource.",
                    "Each mip is stored independently; packed Xenos mip tails and GPU fetch constants are not generated.",
                    "No shader bytecode, XEX, SDK build, runtime residency or hardware compatibility is produced or certified."
                ])
            {
                SourceFileName = sourceFileName,
                SourceBytes = sourceBytes,
                SourceSha256 = sourceSha256
            };

            string manifestPath = Path.Combine(staging, ManifestFileName);
            using (var stream = new FileStream(
                       manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, manifest,
                    new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (HasReparsePointInPath(parent))
                throw new InvalidOperationException("Package parent path changed during package creation.");
            Directory.Move(staging, output);
            return manifest;
        }
        catch
        {
            try
            {
                if (Directory.Exists(staging))
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "Tiled DDS mip staging cleanup");
            }
            catch { /* preserve the original failure */ }
            throw;
        }
    }

    private static int MaximumMipLevels(int width, int height)
    {
        int levels = 1;
        int dimension = Math.Max(width, height);
        while (dimension > 1)
        {
            dimension >>= 1;
            levels++;
        }
        return levels;
    }

    private static string WriteAndHash(
        byte[] data,
        string path,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        const int chunkSize = 128 * 1024;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(chunkSize, data.Length - offset);
            ReadOnlySpan<byte> chunk = data.AsSpan(offset, count);
            stream.Write(chunk);
            hash.AppendData(chunk);
        }
        cancellationToken.ThrowIfCancellationRequested();
        stream.Flush(flushToDisk: true);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;
        if (PathExists(current) && IsReparsePoint(current))
            return true;

        foreach (string segment in fullPath[root.Length..].Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (PathExists(current) && IsReparsePoint(current))
                return true;
        }
        return false;
    }

    private static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
}
