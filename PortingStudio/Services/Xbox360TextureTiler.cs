using System.Buffers.Binary;
using System.IO;

namespace PortingStudio.Services;

public sealed record Xbox360TiledSurface(
    string Format, int Width, int Height, int WidthInBlocks, int HeightInBlocks,
    int PitchInBlocks, int BytesPerBlock, Xbox360TextureEndianMode EndianMode,
    int SourceMipCount, byte[] Data);

/// <summary>
/// Forward counterpart of <see cref="Xbox360TextureTiling.Untile2D"/> for block-compressed textures.
/// Converts only the base level of a plain 2D DDS to a padded, tiled, 8-in-16 swapped surface.
/// No mip chain, mip tail, XPR/XEX container or GPU fetch constant is produced.
/// </summary>
public static class Xbox360TextureTiler
{
    private const int MaximumTexels = 8192;
    private const int AlignmentBlocks = 32;

    public static Xbox360TiledSurface ConvertDdsBaseLevel(ReadOnlySpan<byte> dds, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (dds.Length < 128 || !dds[..4].SequenceEqual("DDS "u8) || Read(dds, 4) != 124 || Read(dds, 76) != 32)
            throw new InvalidDataException("The input is not a DDS file with a valid header.");
        if (Read(dds, 112) != 0)
            throw new InvalidDataException("Cubemap and volume DDS textures are not supported.");

        uint height = Read(dds, 12), width = Read(dds, 16), mips = Math.Max(1, Read(dds, 28));
        if (width == 0 || height == 0 || width > MaximumTexels || height > MaximumTexels || mips > 14)
            throw new InvalidDataException("DDS dimensions or mip count are outside the supported limits.");
        if ((Read(dds, 80) & 0x4) == 0)
            throw new InvalidDataException("Only block-compressed DDS textures are supported.");

        int dataOffset = 128;
        string fourCc = System.Text.Encoding.ASCII.GetString(dds.Slice(84, 4));
        if (fourCc == "DX10")
        {
            if (dds.Length < 148 || Read(dds, 132) != 3 || Read(dds, 136) != 0 || Read(dds, 140) != 1)
                throw new InvalidDataException("Only a single plain 2D DX10 texture is supported.");
            dataOffset = 148;
            fourCc = Read(dds, 128) switch
            {
                71 or 72 => "DXT1", 74 or 75 => "DXT3", 77 or 78 => "DXT5", 83 => "ATI2",
                uint other => throw new InvalidDataException($"DXGI format {other} is not supported.")
            };
        }
        var (format, blockBytes) = fourCc switch
        {
            "DXT1" => ("BC1", 8),
            "DXT3" => ("BC2", 16),
            "DXT5" => ("BC3", 16),
            "ATI2" or "BC5U" => ("BC5", 16),
            _ => throw new InvalidDataException($"DDS format '{fourCc}' is not supported.")
        };

        int widthBlocks = ((int)width + 3) / 4, heightBlocks = ((int)height + 3) / 4;
        int length = checked(widthBlocks * heightBlocks * blockBytes);
        if (dds.Length - dataOffset < length)
            throw new InvalidDataException("The DDS base level is truncated.");

        int pitch = Align(widthBlocks, AlignmentBlocks);
        byte[] swapped = Xbox360TextureEndian.Apply(dds.Slice(dataOffset, length), Xbox360TextureEndianMode.Swap8In16, cancellationToken);
        byte[] tiled = Tile2D(swapped, widthBlocks, heightBlocks, pitch, blockBytes, cancellationToken);
        return new(format, (int)width, (int)height, widthBlocks, heightBlocks, pitch, blockBytes,
            Xbox360TextureEndianMode.Swap8In16, (int)mips, tiled);
    }

    /// <summary>
    /// Scatters tightly packed linear blocks into tiled order. The result covers the 32-block padded
    /// extent, rounded up to 4 KiB; padding blocks are zero.
    /// </summary>
    public static byte[] Tile2D(ReadOnlySpan<byte> linear, int widthInBlocks, int heightInBlocks,
        int pitchInBlocks, int bytesPerBlock, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytesPerBlock is not (1 or 2 or 4 or 8 or 16))
            throw new ArgumentOutOfRangeException(nameof(bytesPerBlock));
        int maximumBlocks = MaximumTexels / 4;
        if (widthInBlocks <= 0 || heightInBlocks <= 0 || widthInBlocks > maximumBlocks || heightInBlocks > maximumBlocks ||
            pitchInBlocks < widthInBlocks || pitchInBlocks > maximumBlocks || pitchInBlocks % AlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks), "Surface dimensions or pitch are invalid.");
        if (linear.Length != (long)widthInBlocks * heightInBlocks * bytesPerBlock)
            throw new InvalidDataException("The linear payload length does not match the surface dimensions.");

        // Tiled addresses are not monotonic, so the extent is measured rather than assumed.
        long end = 0;
        for (int y = 0; y < Align(heightInBlocks, AlignmentBlocks); y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < pitchInBlocks; x++)
                end = Math.Max(end, Xbox360TextureTiling.GetTiled2DOffset(x, y, pitchInBlocks, bytesPerBlock) + bytesPerBlock);
        }

        byte[] tiled = new byte[checked((int)((end + 4095) / 4096 * 4096))];
        for (int y = 0; y < heightInBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthInBlocks; x++)
            {
                int offset = checked((int)Xbox360TextureTiling.GetTiled2DOffset(x, y, pitchInBlocks, bytesPerBlock));
                linear.Slice((y * widthInBlocks + x) * bytesPerBlock, bytesPerBlock).CopyTo(tiled.AsSpan(offset, bytesPerBlock));
            }
        }
        return tiled;
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
    private static uint Read(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
