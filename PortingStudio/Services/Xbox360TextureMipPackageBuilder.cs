using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360TextureMipPackageLevel(
    int Level,
    int WidthInBlocks,
    int HeightInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode,
    long SourceOffset,
    int SourceLength,
    long OutputOffset,
    int OutputLength)
{
    public int DepthInBlocks { get; init; } = 1;
}

public sealed record Xbox360TextureMipPackageManifest(
    int SchemaVersion,
    DateTimeOffset CreatedUtc,
    string SourceFileName,
    long SourceBytes,
    string SourceSha256,
    string OutputFileName,
    long OutputBytes,
    string OutputSha256,
    string Conversion,
    IReadOnlyList<Xbox360TextureMipPackageLevel> Levels,
    IReadOnlyList<string> Limitations);

public sealed record Xbox360TextureMipPackageResult(
    string OutputDirectory,
    string TextureDataPath,
    string ManifestPath,
    Xbox360TextureMipPackageManifest Manifest);

/// <summary>
/// Builds an auditable linear texture-data package from explicitly described
/// Xenos 2D mip subresources. It does not infer game-specific texture metadata,
/// decode image formats, or create a native Xbox 360 GPU resource.
/// </summary>
public sealed class Xbox360TextureMipPackageBuilder
{
    public const string DataFileName = "texture-mips.linear.bin";
    public const string ManifestFileName = "texture-mips.manifest.json";
    public const string ConversionDescription = "Xenos 2D tiled block untile followed by the explicitly selected endian transform for each supplied mip level.";
    public const string ConversionDescription3D = "Xenos 3D tiled volume untile followed by the explicitly selected endian transform for each supplied volume mip level.";
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public Xbox360TextureMipPackageResult Build(
        string sourcePath,
        string outputDirectory,
        IReadOnlyList<Xbox360TextureMipLevelDescriptor> levels,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(levels);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(sourcePath);
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (!File.Exists(source))
            throw new FileNotFoundException("Tiled Xenos texture source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "Xenos texture source");

        string? outputParent = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(outputParent))
            throw new InvalidOperationException("Texture package output must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputParent, "Texture package output parent");
        string sourcePrefix = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
        if (source.Equals(output, StringComparison.OrdinalIgnoreCase) ||
            output.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Texture package output and source file paths must not overlap.");

        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("Texture package output already exists; choose a new directory.");

        Xbox360TextureMipLevelDescriptor[] levelSnapshot = levels.ToArray();
        if (levelSnapshot.Length == 0 || levelSnapshot.Length > 32)
            throw new ArgumentOutOfRangeException(nameof(levels),
                "An explicit mip package must contain between 1 and 32 levels.");

        byte[] sourceBytes;
        string sourceHash;
        using (var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            if (input.Length <= 0 || input.Length > MaximumSourceBytes)
                throw new InvalidDataException("Tiled Xenos texture source must be between 1 byte and 512 MiB.");
            sourceBytes = new byte[checked((int)input.Length)];
            int readTotal = 0;
            while (readTotal < sourceBytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = input.Read(sourceBytes, readTotal,
                    Math.Min(128 * 1024, sourceBytes.Length - readTotal));
                if (read == 0)
                    throw new EndOfStreamException("Texture source ended before its original length.");
                readTotal += read;
            }
            if (input.Length != sourceBytes.LongLength)
                throw new IOException("Texture source length changed while it was being read.");
            sourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes));
        }

        IReadOnlyList<byte[]> converted = Xbox360TextureSurfaceConverter.ConvertTiledMipChain(
            sourceBytes, levelSnapshot, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        long outputLength = 0;
        var levelRecords = new List<Xbox360TextureMipPackageLevel>(levelSnapshot.Length);
        for (int index = 0; index < levelSnapshot.Length; index++)
        {
            Xbox360TextureMipLevelDescriptor level = levelSnapshot[index];
            byte[] payload = converted[index];
            levelRecords.Add(new Xbox360TextureMipPackageLevel(
                index, level.WidthInBlocks, level.HeightInBlocks, level.PitchInBlocks,
                level.BytesPerBlock, level.EndianMode, level.DataOffset, level.DataLength,
                outputLength, payload.Length));
            outputLength = checked(outputLength + payload.Length);
        }
        if (outputLength <= 0 || outputLength > MaximumSourceBytes)
            throw new InvalidDataException("Converted mip-chain output is empty or exceeds the 512 MiB package limit.");

        string staging = output + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Texture package output parent");
            FileSystemPathSafety.RejectReparsePoints(staging, "Texture package staging directory");
            string dataPath = Path.Combine(staging, DataFileName);
            string outputHash;
            long writtenBytes = 0;
            using (var stream = new FileStream(
                dataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.SequentialScan))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                foreach (byte[] payload in converted)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    stream.Write(payload);
                    hash.AppendData(payload);
                    writtenBytes = checked(writtenBytes + payload.LongLength);
                }
                stream.Flush(flushToDisk: true);
                outputHash = Convert.ToHexString(hash.GetHashAndReset());
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (writtenBytes != outputLength)
                throw new IOException("Texture mip package length does not match its conversion plan.");

            var manifest = new Xbox360TextureMipPackageManifest(
                1, DateTimeOffset.UtcNow, Path.GetFileName(source), sourceBytes.LongLength,
                sourceHash, DataFileName, outputLength, outputHash,
                ConversionDescription,
                levelRecords.AsReadOnly(),
                [
                    "Mip dimensions, byte ranges, pitches, block sizes and endian modes are caller-supplied; no title-specific layout is inferred.",
                    "Only independently described 2D mip subresources are supported; packed mip tails, arrays, cubemaps and volumes are not handled by this package builder.",
                    "The output is linear block data, not a native Xbox 360 texture resource or a decoded image.",
                    "Format interpretation, GPU register metadata, swizzles beyond the selected endian transform, and runtime binding remain unimplemented."
                ]);

            string manifestPath = Path.Combine(staging, ManifestFileName);
            using (var manifestStream = new FileStream(
                manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(manifestStream, manifest, JsonOptions);
                manifestStream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TextureMipPackageVerificationReport verification =
                new Xbox360TextureMipPackageVerifier().Verify(manifestPath, source, cancellationToken);
            if (!verification.IsValid || !verification.SourceVerified)
                throw new InvalidDataException(
                    "Staged texture mip package failed package/source verification: " +
                    string.Join("; ", verification.Errors.Take(16)));

            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("Texture package destination appeared during conversion.");
            Directory.Move(staging, output);
            return new Xbox360TextureMipPackageResult(
                output, Path.Combine(output, DataFileName),
                Path.Combine(output, ManifestFileName), manifest);
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "Texture mip staging cleanup"); }
            catch { /* preserve the original conversion failure */ }
            throw;
        }
    }
}
