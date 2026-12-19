using System.Security.Cryptography;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record AssetSceneXenosBlockMipEncodingResult(
    int Level,
    int WidthInBlocks,
    int HeightInBlocks,
    int PitchInBlocks,
    long PayloadOffset,
    long PayloadBytes,
    string PayloadSha256);

public sealed record AssetSceneXenosBlockTextureEncodingResult(
    string TextureId,
    string TextureName,
    TextureFormat Format,
    int Width,
    int Height,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode,
    string SourcePayloadSha256,
    long TiledPayloadBytes,
    string TiledPayloadSha256,
    byte[] TiledPayload,
    IReadOnlyList<AssetSceneXenosBlockMipEncodingResult> Mips);

/// <summary>
/// Converts explicitly described linear BC1/BC2/BC3/BC5 AssetScene textures
/// into independently tiled Xenos block-surface intermediates. Each mip is
/// read-back verified. This does not produce native XPR/XG resources or packed
/// mip tails, and caller-selected endian mode is not inferred from a game.
/// </summary>
public sealed class AssetSceneXenosBlockTextureEncoder
{
    private const long MaximumSourceBytes = 128L * 1024 * 1024;
    private const long MaximumOutputBytes = 512L * 1024 * 1024;
    private const int MaximumMipLevels = 16;
    private const int PageAlignmentBytes = 4096;

    public AssetSceneXenosBlockTextureEncodingResult Encode(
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
            throw new NotSupportedException("Only non-array 2D AssetScene block-compressed textures are supported.");
        if (texture.Format is not (TextureFormat.Bc1 or TextureFormat.Bc2 or TextureFormat.Bc3 or TextureFormat.Bc5))
            throw new NotSupportedException("Only BC1, BC2, BC3 and BC5 AssetScene textures are supported.");
        if (texture.Layout != MemoryLayout.Linear)
            throw new NotSupportedException("The source AssetScene block texture must be declared linear.");
        if (texture.Width is < 1 or > 8192 || texture.Height is < 1 or > 8192)
            throw new InvalidDataException("AssetScene block texture dimensions must be between 1 and 8192 pixels.");
        if (texture.Data.LongLength > MaximumSourceBytes)
            throw new InvalidDataException("AssetScene block texture payload exceeds 128 MiB.");
        if (texture.Mips is null || texture.Mips.Count is < 1 or > MaximumMipLevels)
            throw new NotSupportedException($"AssetScene block texture must contain between 1 and {MaximumMipLevels} explicit mip levels.");

        int maximumMipLevels = 1;
        for (int dimension = Math.Max(texture.Width, texture.Height); dimension > 1; dimension >>= 1)
            maximumMipLevels++;
        if (texture.Mips.Count > maximumMipLevels)
            throw new InvalidDataException(
                $"AssetScene block texture declares {texture.Mips.Count} mip levels, exceeding the {maximumMipLevels}-level chain allowed by its dimensions.");

        int bytesPerBlock = texture.Format == TextureFormat.Bc1 ? 8 : 16;
        int baseWidthBlocks = DivideRoundUp(texture.Width, 4);
        int baseHeightBlocks = DivideRoundUp(texture.Height, 4);
        if (pitchInBlocks < baseWidthBlocks || pitchInBlocks > 8192 || pitchInBlocks % 32 != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Base BC Xenos pitch must cover the block width and be aligned to 32 blocks.");

        long expectedOffset = 0;
        for (int level = 0; level < texture.Mips.Count; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MipLevel mip = texture.Mips[level];
            int expectedWidth = Math.Max(1, texture.Width >> level);
            int expectedHeight = Math.Max(1, texture.Height >> level);
            int widthBlocks = DivideRoundUp(expectedWidth, 4);
            int heightBlocks = DivideRoundUp(expectedHeight, 4);
            long expectedLength = checked((long)widthBlocks * heightBlocks * bytesPerBlock);
            if (mip.Level != level || mip.Width != expectedWidth || mip.Height != expectedHeight ||
                mip.Depth != 1 || mip.Offset != expectedOffset || mip.Length != expectedLength)
                throw new InvalidDataException(
                    $"AssetScene BC mip {level} metadata must describe tightly packed, contiguous {texture.Format} blocks with no gaps.");
            expectedOffset = checked(expectedOffset + expectedLength);
        }
        if (expectedOffset != texture.Data.LongLength)
            throw new InvalidDataException(
                "AssetScene BC mip descriptors must cover the complete embedded block payload without unreferenced trailing bytes.");

        string sourceHash = Convert.ToHexString(SHA256.HashData(texture.Data));
        using var output = new MemoryStream();
        var mipResults = new List<AssetSceneXenosBlockMipEncodingResult>(texture.Mips.Count);
        foreach (MipLevel mip in texture.Mips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int widthBlocks = DivideRoundUp(mip.Width, 4);
            int heightBlocks = DivideRoundUp(mip.Height, 4);
            int pitch = mip.Level == 0 ? pitchInBlocks : AlignUp(widthBlocks, 32);
            int length = checked((int)mip.Length);
            ReadOnlySpan<byte> linearBlocks = texture.Data.AsSpan(checked((int)mip.Offset), length);
            byte[] endianAdjusted = Xbox360TextureEndian.Apply(linearBlocks, endianMode, cancellationToken);
            byte[] tiled = Xbox360TextureTiling.Tile2D(
                endianAdjusted, widthBlocks, heightBlocks, pitch, bytesPerBlock, cancellationToken);
            long addressUpperBound = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
                widthBlocks, heightBlocks, pitch, bytesPerBlock);
            long paddedPitchBytes = checked((long)pitch * heightBlocks * bytesPerBlock);
            long requiredBytes = AlignUp(
                Math.Max(Math.Max(tiled.LongLength, addressUpperBound), paddedPitchBytes),
                PageAlignmentBytes);
            if (requiredBytes <= 0 || requiredBytes > MaximumOutputBytes ||
                output.Length > MaximumOutputBytes - requiredBytes)
                throw new InvalidDataException("AssetScene Xenos BC mip chain exceeds the 512 MiB output limit.");
            if (tiled.LongLength < requiredBytes)
                Array.Resize(ref tiled, checked((int)requiredBytes));

            byte[] restored = Xbox360TextureUntiler.Untile2D(
                tiled, widthBlocks, heightBlocks, pitch, bytesPerBlock, endianMode, cancellationToken);
            if (!restored.AsSpan().SequenceEqual(linearBlocks))
                throw new InvalidDataException(
                    $"AssetScene Xenos {texture.Format} mip {mip.Level} failed independent untile/read-back verification.");

            long payloadOffset = output.Position;
            output.Write(tiled);
            mipResults.Add(new AssetSceneXenosBlockMipEncodingResult(
                mip.Level, widthBlocks, heightBlocks, pitch,
                payloadOffset, tiled.LongLength,
                Convert.ToHexString(SHA256.HashData(tiled))));
        }

        byte[] combined = output.ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new AssetSceneXenosBlockTextureEncodingResult(
            texture.Id, texture.Name, texture.Format, texture.Width, texture.Height,
            bytesPerBlock, endianMode, sourceHash, combined.LongLength,
            Convert.ToHexString(SHA256.HashData(combined)), combined,
            mipResults.AsReadOnly());
    }

    private static int DivideRoundUp(int value, int divisor) =>
        checked((value + divisor - 1) / divisor);

    private static int AlignUp(int value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);

    private static long AlignUp(long value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);
}
