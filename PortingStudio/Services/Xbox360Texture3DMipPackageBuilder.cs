using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

/// <summary>
/// Builds an auditable linear texture-data package from explicitly described
/// Xenos 3D volume mip subresources. It does not infer title-specific layouts
/// or create a native Xbox 360 GPU resource.
/// </summary>
public sealed class Xbox360Texture3DMipPackageBuilder
{
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public Xbox360TextureMipPackageResult Build(
        string sourcePath,
        string outputDirectory,
        IReadOnlyList<Xbox360Texture3DMipLevelDescriptor> levels,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(levels);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(sourcePath);
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (!File.Exists(source))
            throw new FileNotFoundException("Tiled Xenos 3D texture source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "Xenos 3D texture source");

        string? outputParent = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(outputParent))
            throw new InvalidOperationException("3D texture package output must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputParent, "3D texture package output parent");
        string sourcePrefix = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
        if (source.Equals(output, StringComparison.OrdinalIgnoreCase) ||
            output.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("3D texture package output and source file paths must not overlap.");
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("3D texture package output already exists; choose a new directory.");

        Xbox360Texture3DMipLevelDescriptor[] snapshot = levels.ToArray();
        if (snapshot.Length is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(levels),
                "An explicit 3D mip package must contain between 1 and 32 levels.");

        byte[] sourceBytes;
        string sourceHash;
        using (var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            if (input.Length <= 0 || input.Length > MaximumSourceBytes)
                throw new InvalidDataException("Tiled Xenos 3D source must be between 1 byte and 512 MiB.");
            sourceBytes = new byte[checked((int)input.Length)];
            int readTotal = 0;
            using var sourceHasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (readTotal < sourceBytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = input.Read(sourceBytes, readTotal,
                    Math.Min(128 * 1024, sourceBytes.Length - readTotal));
                if (read == 0)
                    throw new EndOfStreamException("3D texture source ended before its original length.");
                sourceHasher.AppendData(sourceBytes.AsSpan(readTotal, read));
                readTotal += read;
            }
            if (input.Length != sourceBytes.LongLength)
                throw new IOException("3D texture source length changed while it was being read.");
            sourceHash = Convert.ToHexString(sourceHasher.GetHashAndReset());
        }

        IReadOnlyList<byte[]> converted = Xbox360TextureSurfaceConverter3D.ConvertTiledMipChain3D(
            sourceBytes, snapshot, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        long outputLength = 0;
        var records = new List<Xbox360TextureMipPackageLevel>(snapshot.Length);
        for (int index = 0; index < snapshot.Length; index++)
        {
            Xbox360Texture3DMipLevelDescriptor level = snapshot[index];
            byte[] payload = converted[index];
            records.Add(new Xbox360TextureMipPackageLevel(
                index, level.WidthInBlocks, level.HeightInBlocks, level.PitchInBlocks,
                level.BytesPerBlock, level.EndianMode, level.DataOffset, level.DataLength,
                outputLength, payload.Length)
            {
                DepthInBlocks = level.DepthInBlocks
            });
            outputLength = checked(outputLength + payload.Length);
        }
        if (outputLength <= 0 || outputLength > MaximumSourceBytes)
            throw new InvalidDataException("Converted 3D mip-chain output is empty or exceeds the 512 MiB package limit.");

        string staging = output + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            FileSystemPathSafety.RejectReparsePoints(outputParent, "3D texture package output parent");
            FileSystemPathSafety.RejectReparsePoints(staging, "3D texture package staging directory");
            string dataPath = Path.Combine(staging, Xbox360TextureMipPackageBuilder.DataFileName);
            string outputHash;
            long writtenBytes = 0;
            using (var stream = new FileStream(
                dataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.SequentialScan))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                foreach (byte[] payload in converted)
                {
                    for (int offset = 0; offset < payload.Length;)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int count = Math.Min(128 * 1024, payload.Length - offset);
                        stream.Write(payload, offset, count);
                        hash.AppendData(payload.AsSpan(offset, count));
                        offset += count;
                        writtenBytes = checked(writtenBytes + count);
                    }
                }
                stream.Flush(flushToDisk: true);
                outputHash = Convert.ToHexString(hash.GetHashAndReset());
            }
            if (writtenBytes != outputLength)
                throw new IOException("3D texture mip package length does not match its conversion plan.");

            var manifest = new Xbox360TextureMipPackageManifest(
                1, DateTimeOffset.UtcNow, Path.GetFileName(source), sourceBytes.LongLength,
                sourceHash, Xbox360TextureMipPackageBuilder.DataFileName, outputLength,
                outputHash, Xbox360TextureMipPackageBuilder.ConversionDescription3D,
                records.AsReadOnly(),
                [
                    "Mip dimensions, depths, byte ranges, pitches, block sizes and endian modes are caller-supplied; no title-specific layout is inferred.",
                    "Only independently described 3D volume mip subresources are supported; arrays, cubemaps, packed mip tails and native GPU metadata are not handled.",
                    "The output is linear block data, not a native Xbox 360 texture resource or a decoded image.",
                    "Format interpretation, GPU register metadata, and runtime binding remain unimplemented."
                ]);
            string manifestPath = Path.Combine(staging, Xbox360TextureMipPackageBuilder.ManifestFileName);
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
                    "Staged 3D texture mip package failed package/source verification: " +
                    string.Join("; ", verification.Errors.Take(16)));

            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("3D texture package destination appeared during conversion.");
            Directory.Move(staging, output);
            return new Xbox360TextureMipPackageResult(
                output, Path.Combine(output, Xbox360TextureMipPackageBuilder.DataFileName),
                Path.Combine(output, Xbox360TextureMipPackageBuilder.ManifestFileName), manifest);
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "3D texture mip staging cleanup"); }
            catch { /* preserve the original conversion failure */ }
            throw;
        }
    }
}
