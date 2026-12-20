using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record DdsBc23TopMipBlocks(
    string SourcePath,
    string SourcePixelFormat,
    int Width,
    int Height,
    int WidthInBlocks,
    int HeightInBlocks,
    int MipCount,
    long SourceBytes,
    string SourceSha256,
    byte[] LinearBlocks,
    IReadOnlyList<string> Warnings);

public sealed record DdsXbox360TextureConversionManifest(
    int SchemaVersion,
    DateTimeOffset CreatedUtc,
    string SourceFileName,
    long SourceBytes,
    string SourceSha256,
    string SourcePixelFormat,
    int Width,
    int Height,
    int WidthInBlocks,
    int HeightInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode,
    string OutputFileName,
    long OutputBytes,
    string OutputSha256,
    string Conversion,
    IReadOnlyList<string> Limitations);

public sealed record DdsXbox360TextureConversionResult(
    string OutputDirectory,
    string TextureDataPath,
    string ManifestPath,
    DdsXbox360TextureConversionManifest Manifest);

/// <summary>
/// Reads the top mip of a single 2D BC2/BC3 DDS texture without decoding or
/// changing its 16-byte compressed blocks. Other DDS dimensions and formats
/// are deliberately rejected rather than guessed.
/// </summary>
public sealed class DdsBc23TopMipBlockReader
{
    private const int LegacyHeaderBytes = 128;
    private const int Dx10HeaderBytes = 148;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;

    public DdsBc23TopMipBlocks Read(
        string ddsPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ddsPath);
        cancellationToken.ThrowIfCancellationRequested();
        string source = Path.GetFullPath(ddsPath);
        FileSystemPathSafety.RejectReparsePoints(source, "DDS texture");

        using var stream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        long sourceBytes = stream.Length;
        if (sourceBytes < LegacyHeaderBytes || sourceBytes > MaximumSourceBytes)
            throw new InvalidDataException("DDS source must be between 128 bytes and 512 MiB.");

        DdsTextureInspectionReport report = new DdsTextureInspector().Inspect(
            source, cancellationToken);
        // Preserve only formats whose stored block interpretation is explicit.
        // DXT2/DXT4 are premultiplied-alpha variants, while typeless DXGI formats
        // require a concrete view interpretation. Neither should silently enter
        // this byte-preserving BC2/BC3 path.
        bool isSupportedBc2OrBc3 = report.PixelFormat is
            "BC2/DXT3" or "BC3/DXT5" or
            "DXGI BC2_UNORM" or "DXGI BC2_UNORM_SRGB" or
            "DXGI BC3_UNORM" or "DXGI BC3_UNORM_SRGB";
        if (!report.IsBlockCompressed || !isSupportedBc2OrBc3)
            throw new NotSupportedException(
                $"DDS format '{report.PixelFormat}' is not an explicitly supported BC2/BC3 format.");
        if (!string.Equals(report.ResourceDimension, "Texture2D", StringComparison.Ordinal) ||
            report.Depth != 1 || report.ArraySize != 1 || report.IsCubeMap)
            throw new NotSupportedException(
                "Only a single, non-cubemap 2D DDS texture is supported by this top-mip converter.");

        int widthInBlocks = checked((report.Width + 3) / 4);
        int heightInBlocks = checked((report.Height + 3) / 4);
        long payloadBytes = checked((long)widthInBlocks * heightInBlocks * 16);
        if (payloadBytes <= 0 || payloadBytes > MaximumSourceBytes)
            throw new InvalidDataException("DDS top-mip block payload exceeds the 512 MiB safety limit.");

        long dataOffset = report.HasDx10Header ? Dx10HeaderBytes : LegacyHeaderBytes;
        if (dataOffset > sourceBytes || payloadBytes > sourceBytes - dataOffset)
            throw new InvalidDataException("DDS top-mip block payload is truncated.");

        stream.Position = 0;
        string sourceHash = Convert.ToHexString(SHA256.HashData(stream));
        cancellationToken.ThrowIfCancellationRequested();
        stream.Position = dataOffset;
        byte[] blocks = new byte[checked((int)payloadBytes)];
        int totalRead = 0;
        while (totalRead < blocks.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(blocks, totalRead,
                Math.Min(128 * 1024, blocks.Length - totalRead));
            if (read == 0)
                throw new EndOfStreamException("DDS top-mip block payload ended before its declared size.");
            totalRead += read;
        }
        if (stream.Length != sourceBytes)
            throw new IOException("DDS source length changed during top-mip extraction.");

        // The first digest identifies the source before payload extraction. Re-hash
        // after the read so a same-length source replacement during extraction cannot
        // produce output bytes that are attributed to the earlier source identity.
        stream.Position = 0;
        string confirmedSourceHash = Convert.ToHexString(SHA256.HashData(stream));
        if (stream.Length != sourceBytes ||
            !string.Equals(confirmedSourceHash, sourceHash, StringComparison.Ordinal))
            throw new IOException("DDS source content changed during top-mip extraction.");
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = report.Warnings.ToList();
        if (report.MipCount > 1)
            warnings.Add("Only the top mip was extracted; lower mip levels were not converted.");
        warnings.Add("BC2/BC3 block bytes are preserved without decoding; no DXGI/Xenos GPU format code is inferred.");
        return new DdsBc23TopMipBlocks(
            source, report.PixelFormat, report.Width, report.Height,
            widthInBlocks, heightInBlocks, report.MipCount,
            sourceBytes, sourceHash, blocks, warnings.AsReadOnly());
    }
}

/// <summary>
/// Converts the top mip of one BC2/BC3 DDS texture into explicitly pitched
/// Xenos 2D tiled block order and writes a hash-auditable data/manifest package.
/// This does not create a native Xbox 360 GPU resource.
/// </summary>
public sealed class DdsToXbox360TextureConversionService
{
    private const int BytesPerBlock = 16;
    private const long MaximumOutputBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public DdsXbox360TextureConversionResult ConvertTopMip(
        string ddsPath,
        string outputDirectory,
        int pitchInBlocks,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ddsPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(endianMode))
            throw new ArgumentOutOfRangeException(nameof(endianMode));

        DdsBc23TopMipBlocks source = new DdsBc23TopMipBlockReader().Read(
            ddsPath, cancellationToken);
        if (pitchInBlocks < source.WidthInBlocks ||
            pitchInBlocks > 8192 || pitchInBlocks % 32 != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos pitch must cover the top-mip block width and be aligned to 32 blocks.");

        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string? parent = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("Create the texture package parent directory before conversion.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Texture package output parent");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("Texture package output already exists; choose a new directory.");
        if (string.Equals(source.SourcePath, output, StringComparison.OrdinalIgnoreCase) ||
            source.SourcePath.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Texture package output must not overlap the DDS source.");

        byte[] tiled = Xbox360TextureSurfaceEncoder.EncodeTiled2D(
            source.LinearBlocks,
            new Xbox360Texture2DDescriptor(
                source.WidthInBlocks, source.HeightInBlocks, pitchInBlocks,
                BytesPerBlock, endianMode),
            cancellationToken);

        // Reserve both the declared padded rows and the conservative reference
        // tiled-address extent. The logical-pixel span alone is not a complete
        // backing range for the descriptor's declared pitch.
        long paddedPitchBytes = checked((long)pitchInBlocks * source.HeightInBlocks * BytesPerBlock);
        long addressUpperBound = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
            source.WidthInBlocks, source.HeightInBlocks, pitchInBlocks, BytesPerBlock);
        long requiredStorageBytes = Math.Max(paddedPitchBytes, addressUpperBound);
        if (requiredStorageBytes <= 0 || requiredStorageBytes > MaximumOutputBytes)
            throw new InvalidDataException("Padded DDS Xenos surface exceeds the 512 MiB output limit.");
        cancellationToken.ThrowIfCancellationRequested();
        if (tiled.LongLength < requiredStorageBytes)
            Array.Resize(ref tiled, checked((int)requiredStorageBytes));
        if (tiled.Length <= 0 || tiled.LongLength > MaximumOutputBytes)
            throw new InvalidDataException("Encoded Xenos texture exceeds the 512 MiB output limit.");

        const string dataFileName = "texture.xenos2d";
        const string manifestFileName = "texture.xenos2d.json";
        string staging = output + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            FileSystemPathSafety.RejectReparsePoints(parent, "Texture package output parent");
            FileSystemPathSafety.RejectReparsePoints(staging, "Texture package staging directory");
            string dataPath = Path.Combine(staging, dataFileName);
            using (var dataStream = new FileStream(
                dataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.SequentialScan))
            {
                dataStream.Write(tiled);
                dataStream.Flush(flushToDisk: true);
            }

            string outputHash = Convert.ToHexString(SHA256.HashData(tiled));
            var manifest = new DdsXbox360TextureConversionManifest(
                1, DateTimeOffset.UtcNow, Path.GetFileName(source.SourcePath),
                source.SourceBytes, source.SourceSha256, source.SourcePixelFormat,
                source.Width, source.Height, source.WidthInBlocks, source.HeightInBlocks,
                pitchInBlocks, BytesPerBlock, endianMode, dataFileName,
                tiled.LongLength, outputHash,
                "Extract top-mip BC2/BC3 blocks from DDS, apply the explicitly selected endian transform, then map blocks to Xenos 2D tiled address order.",
                [
                    "Only one non-cubemap 2D texture and its top mip are converted; lower mips, arrays, cubemaps and volumes are not handled.",
                    "The 16-byte BC2/BC3 blocks are preserved without decoding; no source-game format mapping or Xenos GPU format code is inferred.",
                    "Pitch and endian mode are explicit caller inputs; no title-specific texture layout is inferred.",
                    "Output is zero-padded to cover the declared pitch rows and conservative Xenia-reference tiled-address upper bound; this is not a certified native Xbox 360 GPU allocation or XPR/XG resource.",
                    "Native GPU metadata, sampler state, runtime binding and game-specific resource registration remain unimplemented."
                ]);
            string manifestPath = Path.Combine(staging, manifestFileName);
            using (var manifestStream = new FileStream(
                manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(manifestStream, manifest, JsonOptions);
                manifestStream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(output) || Directory.Exists(output))
                throw new IOException("Texture package destination appeared during conversion.");
            Directory.Move(staging, output);
            return new DdsXbox360TextureConversionResult(
                output, Path.Combine(output, dataFileName),
                Path.Combine(output, manifestFileName), manifest);
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "DDS-to-Xbox 360 conversion staging cleanup"); }
            catch { /* preserve the original conversion failure */ }
            throw;
        }
    }
}
