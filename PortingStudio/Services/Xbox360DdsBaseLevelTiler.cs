using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

public sealed record Xbox360TiledDdsBaseLevel(
    string Format,
    int Width,
    int Height,
    int WidthInBlocks,
    int HeightInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    int SourceMipCount,
    Xbox360TextureEndianMode EndianMode,
    byte[] Data);

/// <summary>
/// Converts the base mip of a plain 2D BC-compressed DDS into Xenos 2D tiled
/// block order. The caller must still supply verified resource/fetch metadata;
/// this does not create XPR/XG resources or reconstruct packed mip tails.
/// </summary>
public static class Xbox360DdsBaseLevelTiler
{
    public const int MaximumDimensionTexels = 16384;
    public const long MaximumOutputBytes = 256L * 1024 * 1024;
    public const long MaximumMipChainSourceBytes = 512L * 1024 * 1024;
    private const int PageAlignmentBytes = 4096;

    public static Xbox360TiledDdsBaseLevel ConvertDdsBaseLevel(
        ReadOnlySpan<byte> dds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (dds.Length < 128 ||
            !dds[..4].SequenceEqual("DDS "u8) ||
            ReadUInt32(dds, 4) != 124 ||
            ReadUInt32(dds, 76) != 32)
            throw new InvalidDataException("Input is not a DDS file with a valid 124-byte header.");

        uint widthValue = ReadUInt32(dds, 16);
        uint heightValue = ReadUInt32(dds, 12);
        uint mipCountValue = Math.Max(1u, ReadUInt32(dds, 28));
        if (widthValue is 0 or > MaximumDimensionTexels ||
            heightValue is 0 or > MaximumDimensionTexels ||
            mipCountValue > 32)
            throw new InvalidDataException("DDS dimensions or mip count exceed supported limits.");

        uint caps2 = ReadUInt32(dds, 112);
        if ((caps2 & 0x0000FE00u) != 0 || (caps2 & 0x00200000u) != 0)
            throw new NotSupportedException("Cubemap and volume DDS resources are not supported.");

        int dataOffset = 128;
        string fourCc = Encoding.ASCII.GetString(dds.Slice(84, 4));
        string format;
        int bytesPerBlock;

        if (fourCc == "DX10")
        {
            if (dds.Length < 148)
                throw new InvalidDataException("DDS DX10 extension header is truncated.");
            uint dimension = ReadUInt32(dds, 132);
            uint miscFlag = ReadUInt32(dds, 136);
            uint arraySize = ReadUInt32(dds, 140);
            if (dimension != 3 || arraySize != 1 || (miscFlag & 0x4) != 0)
                throw new NotSupportedException("Only a single non-cubemap DX10 2D texture is supported.");
            (format, bytesPerBlock) = ReadDxgiFormat(ReadUInt32(dds, 128));
            dataOffset = 148;
        }
        else
        {
            (format, bytesPerBlock) = fourCc switch
            {
                "DXT1" => ("BC1", 8),
                "DXT3" => ("BC2", 16),
                "DXT5" => ("BC3", 16),
                "ATI2" or "BC5U" => ("BC5", 16),
                _ => throw new NotSupportedException($"DDS format '{fourCc}' is not supported.")
            };
        }

        int width = checked((int)widthValue);
        int height = checked((int)heightValue);
        int widthBlocks = Math.Max(1, checked((width + 3) / 4));
        int heightBlocks = Math.Max(1, checked((height + 3) / 4));
        int pitchBlocks = Align(widthBlocks, Xbox360TextureUntiler.StorageAlignmentBlocks);
        if (pitchBlocks > Xbox360TextureUntiler.MaximumDimensionBlocks)
            throw new InvalidDataException("Aligned Xenos texture pitch exceeds the supported block dimension.");

        long linearLength = checked((long)widthBlocks * heightBlocks * bytesPerBlock);
        if (linearLength > MaximumOutputBytes || linearLength > int.MaxValue)
            throw new InvalidDataException("DDS base mip exceeds the supported output size.");
        if (dds.Length - dataOffset < linearLength)
            throw new InvalidDataException("DDS base mip payload is truncated.");

        long highestAddressedByte = 0;
        for (int y = 0; y < heightBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthBlocks; x++)
            {
                int offset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                    x, y, pitchBlocks, bytesPerBlock);
                highestAddressedByte = Math.Max(highestAddressedByte, (long)offset + bytesPerBlock);
            }
        }

        long allocationLength = checked(
            (highestAddressedByte + PageAlignmentBytes - 1) / PageAlignmentBytes * PageAlignmentBytes);
        if (allocationLength > MaximumOutputBytes || allocationLength > int.MaxValue)
            throw new InvalidDataException("Tiled Xenos allocation exceeds the supported output size.");

        byte[] tiled = new byte[(int)allocationLength];
        ReadOnlySpan<byte> source = dds.Slice(dataOffset, (int)linearLength);
        for (int y = 0; y < heightBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthBlocks; x++)
            {
                int sourceOffset = checked((y * widthBlocks + x) * bytesPerBlock);
                int destinationOffset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                    x, y, pitchBlocks, bytesPerBlock);
                Span<byte> destination = tiled.AsSpan(destinationOffset, bytesPerBlock);
                ReadOnlySpan<byte> block = source.Slice(sourceOffset, bytesPerBlock);
                for (int i = 0; i < bytesPerBlock; i += 2)
                {
                    destination[i] = block[i + 1];
                    destination[i + 1] = block[i];
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new Xbox360TiledDdsBaseLevel(
            format, width, height, widthBlocks, heightBlocks, pitchBlocks,
            bytesPerBlock, (int)mipCountValue, Xbox360TextureEndianMode.Swap8In16, tiled);
    }

    /// <summary>
    /// Converts every standard linear DDS mip level into a separately allocated Xenos 2D
    /// tiled buffer. The DDS source must contain the complete declared BC mip chain.
    /// Each result is an independent mip allocation; packed Xenos mip tails are not inferred.
    /// </summary>
    public static IReadOnlyList<Xbox360TiledDdsBaseLevel> ConvertDdsMipChain(
        ReadOnlySpan<byte> dds,
        long maximumTotalOutputBytes = 512L * 1024 * 1024,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maximumTotalOutputBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumTotalOutputBytes));

        // Parse the format and base dimensions through the same strict header path
        // used by the single-level converter.
        Xbox360TiledDdsBaseLevel first = ConvertDdsBaseLevel(dds, cancellationToken);
        int mipCount = first.SourceMipCount;
        int dataOffset = Encoding.ASCII.GetString(dds.Slice(84, 4)) == "DX10" ? 148 : 128;
        if (mipCount > MaximumMipLevels(first.Width, first.Height))
            throw new InvalidDataException("DDS declares more mip levels than its dimensions can contain.");

        long totalSourceBytes = 0;
        long totalTiledBytes = 0;
        int width = first.Width;
        int height = first.Height;
        for (int level = 0; level < mipCount; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int widthBlocks = Math.Max(1, checked((width + 3) / 4));
            int heightBlocks = Math.Max(1, checked((height + 3) / 4));
            long levelBytes = checked((long)widthBlocks * heightBlocks * first.BytesPerBlock);
            totalSourceBytes = checked(totalSourceBytes + levelBytes);

            int pitchBlocks = Align(widthBlocks, Xbox360TextureUntiler.StorageAlignmentBlocks);
            long highestAddressedByte = 0;
            for (int y = 0; y < heightBlocks; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < widthBlocks; x++)
                {
                    int offset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                        x, y, pitchBlocks, first.BytesPerBlock);
                    highestAddressedByte = Math.Max(
                        highestAddressedByte, (long)offset + first.BytesPerBlock);
                }
            }

            long allocationBytes = checked(
                (highestAddressedByte + PageAlignmentBytes - 1) / PageAlignmentBytes * PageAlignmentBytes);
            if (allocationBytes > MaximumOutputBytes)
                throw new InvalidDataException("A tiled DDS mip exceeds the supported per-level output size.");
            totalTiledBytes = checked(totalTiledBytes + allocationBytes);
            if (totalTiledBytes > maximumTotalOutputBytes)
                throw new InvalidDataException(
                    $"Tiled DDS mip chain exceeds the configured {maximumTotalOutputBytes:N0}-byte aggregate output limit.");

            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }

        if (totalSourceBytes > MaximumMipChainSourceBytes || totalSourceBytes > int.MaxValue ||
            dds.Length - dataOffset < totalSourceBytes)
            throw new InvalidDataException("DDS mip-chain payload is truncated or exceeds the supported source limit.");

        var results = new List<Xbox360TiledDdsBaseLevel>(mipCount) { first };
        long sourceOffset = dataOffset;
        width = first.Width;
        height = first.Height;
        long baseLevelBytes = checked(
            (long)Math.Max(1, (width + 3) / 4) *
            Math.Max(1, (height + 3) / 4) * first.BytesPerBlock);
        sourceOffset = checked(sourceOffset + baseLevelBytes);

        for (int level = 1; level < mipCount; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            int widthBlocks = Math.Max(1, checked((width + 3) / 4));
            int heightBlocks = Math.Max(1, checked((height + 3) / 4));
            int levelBytes = checked(widthBlocks * heightBlocks * first.BytesPerBlock);
            byte[] singleMipDds = new byte[checked(dataOffset + levelBytes)];
            dds[..dataOffset].CopyTo(singleMipDds);
            BinaryPrimitives.WriteUInt32LittleEndian(singleMipDds.AsSpan(12, 4), (uint)height);
            BinaryPrimitives.WriteUInt32LittleEndian(singleMipDds.AsSpan(16, 4), (uint)width);
            BinaryPrimitives.WriteUInt32LittleEndian(singleMipDds.AsSpan(28, 4), 1);
            dds.Slice(checked((int)sourceOffset), levelBytes)
                .CopyTo(singleMipDds.AsSpan(dataOffset));
            Xbox360TiledDdsBaseLevel converted =
                ConvertDdsBaseLevel(singleMipDds, cancellationToken);
            results.Add(converted with { SourceMipCount = mipCount });
            sourceOffset = checked(sourceOffset + levelBytes);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return results;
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

    private static (string Format, int BytesPerBlock) ReadDxgiFormat(uint format) => format switch
    {
        71 or 72 => ("BC1", 8),
        74 or 75 => ("BC2", 16),
        77 or 78 => ("BC3", 16),
        83 => ("BC5", 16),
        _ => throw new NotSupportedException($"DXGI format {format} is not supported for Xenos tiling.")
    };

    private static int Align(int value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, sizeof(uint)));
}
