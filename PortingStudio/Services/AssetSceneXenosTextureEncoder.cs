using System.Security.Cryptography;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record AssetSceneXenosMipEncodingResult(
    int Level, int Width, int Height, int PitchInPixels,
    long PayloadOffset, long PayloadBytes, string PayloadSha256);

public sealed record AssetSceneXenosTextureEncodingResult(
    string TextureId,
    string TextureName,
    int Width,
    int Height,
    int PitchInBlocks,
    Xbox360TextureEndianMode EndianMode,
    TextureFormat SourceFormat,
    string SourcePayloadSha256,
    long TiledPayloadBytes,
    string TiledPayloadSha256,
    byte[] TiledPayload,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<AssetSceneXenosMipEncodingResult> Mips);

/// <summary>
/// Converts linear RGBA8/BGRA8 AssetScene 2D textures, including explicit mip
/// chains, into concatenated Xenos-tiled RGBA8 surface intermediates. Each mip
/// is tiled and read-back verified independently. This is not a native XPR/XG
/// resource, packed mip tail, or game-specific resource layout.
/// </summary>
public sealed class AssetSceneXenosTextureEncoder
{
    private const long MaximumSourceBytes = 128L * 1024 * 1024;
    private const long MaximumOutputBytes = 512L * 1024 * 1024;
    private const int MaximumMipLevels = 16;

    public AssetSceneXenosTextureEncodingResult Encode(
        TextureAsset texture,
        int pitchInBlocks,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texture);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(endianMode))
            throw new ArgumentOutOfRangeException(nameof(endianMode));
        if (texture.Kind != SurfaceKind.Texture2D || texture.Depth != 1 || texture.ArraySize != 1)
            throw new NotSupportedException("Only non-array 2D AssetScene textures are supported.");
        if (texture.Format is not (TextureFormat.Rgba8 or TextureFormat.Bgra8))
            throw new NotSupportedException("Only linear RGBA8 and BGRA8 AssetScene texture payloads are supported.");
        if (texture.Layout != MemoryLayout.Linear)
            throw new NotSupportedException("The source AssetScene texture must be declared linear.");
        if (texture.Width is < 1 or > 8192 || texture.Height is < 1 or > 8192)
            throw new InvalidDataException("AssetScene texture dimensions must be between 1 and 8192 pixels.");
        if (texture.Data.LongLength > MaximumSourceBytes)
            throw new InvalidDataException("AssetScene texture payload exceeds 128 MiB.");
        if (texture.Mips is null || texture.Mips.Count is < 1 or > MaximumMipLevels)
            throw new NotSupportedException($"AssetScene texture must contain between 1 and {MaximumMipLevels} explicit mip levels.");
        int maximumMipLevels = 1;
        for (int dimension = Math.Max(texture.Width, texture.Height); dimension > 1; dimension >>= 1)
            maximumMipLevels++;
        if (texture.Mips.Count > maximumMipLevels)
            throw new InvalidDataException(
                $"AssetScene texture declares {texture.Mips.Count} mip levels, exceeding the {maximumMipLevels}-level chain allowed by its dimensions.");

        long expectedOffset = 0;
        for (int level = 0; level < texture.Mips.Count; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MipLevel mip = texture.Mips[level];
            int expectedWidth = Math.Max(1, texture.Width >> level);
            int expectedHeight = Math.Max(1, texture.Height >> level);
            long expectedLength = checked((long)expectedWidth * expectedHeight * 4);
            if (mip.Level != level || mip.Width != expectedWidth || mip.Height != expectedHeight ||
                mip.Depth != 1 || mip.Offset != expectedOffset || mip.Length != expectedLength)
                throw new InvalidDataException($"AssetScene mip {level} metadata must describe tightly packed, contiguous RGBA8/BGRA8 pixels with no gaps.");
            expectedOffset = checked(mip.Offset + expectedLength);
        }
        if (expectedOffset != texture.Data.LongLength)
            throw new InvalidDataException("AssetScene mip descriptors must cover the complete embedded pixel payload without unreferenced trailing bytes.");
        if (pitchInBlocks < texture.Width || pitchInBlocks > 8192 || pitchInBlocks % 32 != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Base RGBA8 Xenos pitch must cover the image width and be aligned to 32 pixels.");

        string sourceHash = Convert.ToHexString(SHA256.HashData(texture.Data));
        using var output = new MemoryStream();
        var mipResults = new List<AssetSceneXenosMipEncodingResult>(texture.Mips.Count);
        foreach (MipLevel mip in texture.Mips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int pitch = checked((mip.Width + 31) / 32 * 32);
            if (mip.Level == 0) pitch = pitchInBlocks;
            int length = checked((int)mip.Length);
            byte[] rgba = texture.Data.AsSpan(checked((int)mip.Offset), length).ToArray();
            if (texture.Format == TextureFormat.Bgra8)
            {
                for (int offset = 0; offset < rgba.Length; offset += 4)
                {
                    if ((offset & 0x3ffff) == 0) cancellationToken.ThrowIfCancellationRequested();
                    (rgba[offset], rgba[offset + 2]) = (rgba[offset + 2], rgba[offset]);
                }
            }

            byte[] tiled = Xbox360TextureSurfaceEncoder.EncodeTiled2D(
                rgba, new Xbox360Texture2DDescriptor(mip.Width, mip.Height, pitch, 4, endianMode),
                cancellationToken);
            long paddedPitchBytes = checked((long)pitch * mip.Height * 4);
            long addressUpperBound = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
                mip.Width, mip.Height, pitch, bytesPerBlock: 4);
            long requiredBytes = Math.Max(paddedPitchBytes, addressUpperBound);
            if (requiredBytes <= 0 || requiredBytes > MaximumOutputBytes ||
                output.Length > MaximumOutputBytes - requiredBytes)
                throw new InvalidDataException("AssetScene Xenos mip chain exceeds the 512 MiB output limit.");
            if (tiled.LongLength < requiredBytes) Array.Resize(ref tiled, checked((int)requiredBytes));

            byte[] restored = Xbox360TextureUntiler.Untile2D(
                tiled, mip.Width, mip.Height, pitch, 4, endianMode, cancellationToken);
            if (!restored.AsSpan().SequenceEqual(rgba))
                throw new InvalidDataException($"AssetScene Xenos mip {mip.Level} failed independent untile/read-back verification.");

            long payloadOffset = output.Position;
            output.Write(tiled);
            mipResults.Add(new AssetSceneXenosMipEncodingResult(
                mip.Level, mip.Width, mip.Height, pitch, payloadOffset, tiled.LongLength,
                Convert.ToHexString(SHA256.HashData(tiled))));
        }

        byte[] combined = output.ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new AssetSceneXenosTextureEncodingResult(
            texture.Id, texture.Name, texture.Width, texture.Height, pitchInBlocks,
            endianMode, texture.Format, sourceHash, combined.LongLength,
            Convert.ToHexString(SHA256.HashData(combined)), combined,
            Array.AsReadOnly(new[]
            {
                "The source is an embedded neutral AssetScene texture, not a game-native extracted texture resource.",
                "RGBA8 is the explicit intermediate output format; BGRA8 sources are channel-reordered before tiling.",
                "Each mip is independently tiled, stored consecutively, and verified by untile/read-back; offsets and hashes are recorded per level.",
                "Pitch and endian mode are caller-selected and are not inferred from PS4 or Xbox 360 game metadata.",
                "Packed mip tails, arrays, cubemaps, volumes, native XPR/XG serialization and runtime compatibility are not generated."
            }),
            mipResults.AsReadOnly());
    }
}
