using System.Security.Cryptography;
using PortingStudio.Core;

namespace PortingStudio.Services;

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
    IReadOnlyList<string> Limitations);

/// <summary>
/// Converts one explicitly described, single-level linear AssetScene RGBA8/BGRA8
/// texture into an Xenos-tiled RGBA8 intermediate. Pitch and endian mode are
/// caller-selected. This is not a native XPR/XG resource or game-specific layout.
/// </summary>
public sealed class AssetSceneXenosTextureEncoder
{
    private const long MaximumSourceBytes = 128L * 1024 * 1024;
    private const long MaximumOutputBytes = 512L * 1024 * 1024;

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
        if ((long)texture.Width * texture.Height * 4 > MaximumSourceBytes ||
            texture.Data.LongLength != checked((long)texture.Width * texture.Height * 4))
            throw new InvalidDataException("AssetScene RGBA8/BGRA8 payload length is invalid or exceeds 128 MiB.");
        if (texture.Mips is null || texture.Mips.Count != 1)
            throw new NotSupportedException("Only an explicit single-level base texture is supported; mip chains require per-level descriptors.");
        MipLevel mip = texture.Mips[0];
        if (mip.Level != 0 || mip.Width != texture.Width || mip.Height != texture.Height ||
            mip.Depth != 1 || mip.Offset != 0 || mip.Length != texture.Data.LongLength)
            throw new InvalidDataException("AssetScene base-mip metadata does not exactly describe its embedded pixel payload.");
        if (pitchInBlocks < texture.Width || pitchInBlocks > 8192 || pitchInBlocks % 32 != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "RGBA8 Xenos pitch must cover the image width and be aligned to 32 pixels.");

        string sourceHash = Convert.ToHexString(SHA256.HashData(texture.Data));
        byte[] rgba = (byte[])texture.Data.Clone();
        if (texture.Format == TextureFormat.Bgra8)
        {
            for (int offset = 0; offset < rgba.Length; offset += 4)
            {
                if ((offset & 0x3ffff) == 0) cancellationToken.ThrowIfCancellationRequested();
                (rgba[offset], rgba[offset + 2]) = (rgba[offset + 2], rgba[offset]);
            }
        }

        byte[] tiled = Xbox360TextureSurfaceEncoder.EncodeTiled2D(
            rgba, new Xbox360Texture2DDescriptor(
                texture.Width, texture.Height, pitchInBlocks, 4, endianMode),
            cancellationToken);
        long paddedPitchBytes = checked((long)pitchInBlocks * texture.Height * 4);
        long addressUpperBound = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
            texture.Width, texture.Height, pitchInBlocks, bytesPerBlock: 4);
        long requiredBytes = Math.Max(paddedPitchBytes, addressUpperBound);
        if (requiredBytes <= 0 || requiredBytes > MaximumOutputBytes)
            throw new InvalidDataException("AssetScene Xenos surface exceeds the 512 MiB output limit.");
        if (tiled.LongLength < requiredBytes)
            Array.Resize(ref tiled, checked((int)requiredBytes));
        cancellationToken.ThrowIfCancellationRequested();

        byte[] restored = Xbox360TextureUntiler.Untile2D(
            tiled, texture.Width, texture.Height, pitchInBlocks, 4, endianMode,
            cancellationToken);
        if (!restored.AsSpan().SequenceEqual(rgba))
            throw new InvalidDataException("AssetScene Xenos surface failed independent untile/read-back verification.");

        return new AssetSceneXenosTextureEncodingResult(
            texture.Id, texture.Name, texture.Width, texture.Height, pitchInBlocks,
            endianMode, texture.Format, sourceHash, tiled.LongLength,
            Convert.ToHexString(SHA256.HashData(tiled)), tiled,
            Array.AsReadOnly(new[]
            {
                "The source is an embedded neutral AssetScene texture, not a game-native extracted texture resource.",
                "RGBA8 is the explicit intermediate output format; BGRA8 sources are channel-reordered before tiling.",
                "Pitch and endian mode are caller-selected and are not inferred from PS4 or Xbox 360 game metadata.",
                "Only one base mip is converted; mip chains, packed mip tails, arrays, cubemaps and volumes are not generated.",
                "The output is an Xenos-tiled surface intermediate, not a native XPR/XG resource or proof of runtime compatibility."
            }));
    }
}
