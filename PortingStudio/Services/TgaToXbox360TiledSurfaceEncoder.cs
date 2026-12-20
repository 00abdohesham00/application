using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record TgaXbox360TiledSurfaceResult(
    int Width,
    int Height,
    int PitchInBlocks,
    Xbox360TextureEndianMode EndianMode,
    long SourceBytes,
    string SourceSha256,
    long OutputBytes,
    string OutputSha256,
    byte[] TiledData,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Encodes a decoded TGA image as an explicitly described Xenos 2D RGBA8 tiled
/// surface. The caller must supply the storage pitch and endian mode; this does
/// not infer a game's texture layout or create a native XPR/XG resource.
/// </summary>
public sealed class TgaToXbox360TiledSurfaceEncoder
{
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
    private const long MaximumOutputBytes = 512L * 1024 * 1024;

    public TgaXbox360TiledSurfaceResult Encode(
        string sourcePath,
        int pitchInBlocks,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(sourcePath);
        FileSystemPathSafety.RejectReparsePoints(source, "TGA source");
        if (!File.Exists(source))
            throw new FileNotFoundException("TGA source was not found.", source);
        if (!Enum.IsDefined(endianMode))
            throw new ArgumentOutOfRangeException(nameof(endianMode));

        long sourceBytes;
        string sourceHashBefore;
        using (var stream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            sourceBytes = stream.Length;
            if (sourceBytes < 18 || sourceBytes > MaximumSourceBytes)
                throw new InvalidDataException("TGA source must be between 18 bytes and 512 MiB.");
            sourceHashBefore = Convert.ToHexString(SHA256.HashData(stream));
        }

        cancellationToken.ThrowIfCancellationRequested();
        TgaDecodedTexture decoded = new TgaTextureDecoder().Decode(source, cancellationToken);
        if (pitchInBlocks < decoded.Width || pitchInBlocks > 8192 || pitchInBlocks % 32 != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "RGBA8 Xenos pitch must cover the image width and be aligned to 32 pixels.");
        if (decoded.Width > 8192 || decoded.Height > 8192)
            throw new InvalidDataException("TGA dimensions exceed the Xenos 2D surface encoder limit.");

        // The TGA decoder returns BGRA. The explicit RGBA8 surface path stores
        // channels in RGBA order before applying the caller-selected Xenos endian.
        byte[] rgba = decoded.BgraPixels;
        for (int offset = 0; offset < rgba.Length; offset += 4)
        {
            if ((offset & 0x3ffff) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            (rgba[offset], rgba[offset + 2]) = (rgba[offset + 2], rgba[offset]);
        }

        byte[] tiled = Xbox360TextureSurfaceEncoder.EncodeTiled2D(
            rgba,
            new Xbox360Texture2DDescriptor(
                decoded.Width, decoded.Height, pitchInBlocks, 4, endianMode),
            cancellationToken);

        // The address encoder returns the minimum span touched by logical pixels.
        // A reusable resource package must also reserve the full declared pitch
        // rows and the conservative Xenia-reference tiled address upper bound.
        long paddedPitchBytes = checked((long)pitchInBlocks * decoded.Height * 4);
        long addressUpperBound = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
            decoded.Width, decoded.Height, pitchInBlocks, bytesPerBlock: 4);
        long requiredStorageBytes = Math.Max(paddedPitchBytes, addressUpperBound);
        if (requiredStorageBytes <= 0 || requiredStorageBytes > MaximumOutputBytes)
            throw new InvalidDataException("Padded TGA Xenos surface exceeds the 512 MiB output limit.");
        if (tiled.LongLength < requiredStorageBytes)
            Array.Resize(ref tiled, checked((int)requiredStorageBytes));
        if (tiled.Length <= 0 || tiled.LongLength > MaximumOutputBytes)
            throw new InvalidDataException("Encoded Xenos surface is empty or exceeds the 512 MiB output limit.");

        cancellationToken.ThrowIfCancellationRequested();
        string sourceHashAfter;
        using (var stream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            if (stream.Length != sourceBytes)
                throw new IOException("TGA source length changed during surface encoding.");
            sourceHashAfter = Convert.ToHexString(SHA256.HashData(stream));
        }
        if (!string.Equals(sourceHashBefore, sourceHashAfter, StringComparison.Ordinal))
            throw new IOException("TGA source content changed during surface encoding.");

        return new TgaXbox360TiledSurfaceResult(
            decoded.Width, decoded.Height, pitchInBlocks, endianMode,
            sourceBytes, sourceHashAfter, tiled.LongLength,
            Convert.ToHexString(SHA256.HashData(tiled)), tiled,
            Array.AsReadOnly(new[]
            {
                "The source is a decoded TGA image, not an extracted game-native texture resource.",
                "RGBA8 is an explicit caller-selected surface format; no PS4 or TT Games format metadata is inferred.",
                "Pitch and endian mode are caller-supplied; native XPR/XG headers, GPU allocation padding, mip tails and runtime bindings are not generated."
            }));
    }
}
