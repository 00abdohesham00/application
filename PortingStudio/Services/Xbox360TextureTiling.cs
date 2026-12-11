using System;
using System.IO;

namespace PortingStudio.Services;

/// <summary>
/// Converts a single 2D Xbox 360 Xenos tiled subresource into linear block order.
/// This implements address calculation only: it does not decode a container,
/// swap Xenos endian modes, unpack mip tails, or create a native GPU resource.
/// </summary>
public static class Xbox360TextureTiling
{
    private const int MacroTileBlocks = 32;
    private const int MaximumDimensionInBlocks = 8_192;
    private const long MaximumBufferBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Returns the byte offset of one block in a 2D Xenos tiled surface.
    /// Coordinates and pitch are expressed in blocks (texels for uncompressed
    /// formats, compression blocks for BC formats).
    /// </summary>
    public static long GetTiled2DOffset(
        int x,
        int y,
        int pitchInBlocks,
        int bytesPerBlock)
    {
        ValidateBlockLayout(x, y, pitchInBlocks, bytesPerBlock);

        int bytesPerBlockLog2 = BitOperationsLog2(bytesPerBlock);
        ulong outerBlocks = checked(
            ((ulong)(y >> 5) * (uint)(pitchInBlocks >> 5) + (uint)(x >> 5)) << 6);
        ulong innerBlocks = (((ulong)(y >> 1) & 0b111UL) << 3) | (uint)(x & 0b111);
        ulong outerInnerBytes = checked((outerBlocks | innerBlocks) << bytesPerBlockLog2);

        ulong bank = (uint)((y >> 4) & 1);
        ulong pipe = (uint)(((x >> 3) & 0b11) ^ (((y >> 3) & 1) << 1));
        ulong yLsb = (uint)(y & 1);

        ulong address =
            (yLsb << 4) |
            (pipe << 6) |
            (bank << 11) |
            (outerInnerBytes & 0b1111UL) |
            (((outerInnerBytes >> 4) & 1UL) << 5) |
            (((outerInnerBytes >> 5) & 0b111UL) << 8) |
            ((outerInnerBytes >> 8) << 12);

        return checked((long)address);
    }

    /// <summary>
    /// Untiles a 2D surface from Xenos block order into tightly packed linear
    /// block order. The input must contain the full 32x32-block padded storage
    /// extent. Only the requested logical width and height are copied out.
    /// </summary>
    public static byte[] Untile2D(
        ReadOnlySpan<byte> tiledData,
        int widthInBlocks,
        int heightInBlocks,
        int pitchInBlocks,
        int bytesPerBlock)
    {
        if (widthInBlocks <= 0 || heightInBlocks <= 0 ||
            widthInBlocks > MaximumDimensionInBlocks ||
            heightInBlocks > MaximumDimensionInBlocks)
            throw new ArgumentOutOfRangeException(nameof(widthInBlocks),
                "Texture block dimensions must be between 1 and 8192.");

        int tileGranularity = GetTileGranularity(bytesPerBlock);
        if (pitchInBlocks < widthInBlocks ||
            pitchInBlocks > MaximumDimensionInBlocks ||
            pitchInBlocks % tileGranularity != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                $"Xenos tiled pitch must cover the width and be aligned to {tileGranularity} blocks.");

        int paddedHeight = AlignUp(heightInBlocks, tileGranularity);
        long requiredSourceBytes = checked((long)pitchInBlocks * paddedHeight * bytesPerBlock);
        long outputBytes = checked((long)widthInBlocks * heightInBlocks * bytesPerBlock);
        if (requiredSourceBytes > MaximumBufferBytes || outputBytes > MaximumBufferBytes)
            throw new InvalidDataException("Xenos texture surface exceeds the 512 MiB conversion safety limit.");
        if (tiledData.Length < requiredSourceBytes)
            throw new InvalidDataException("Xenos tiled texture payload is shorter than its padded 2D storage extent.");

        byte[] linear = new byte[checked((int)outputBytes)];
        for (int y = 0; y < heightInBlocks; y++)
        {
            for (int x = 0; x < widthInBlocks; x++)
            {
                long sourceOffset = GetTiled2DOffset(x, y, pitchInBlocks, bytesPerBlock);
                long destinationOffset = ((long)y * widthInBlocks + x) * bytesPerBlock;
                if (sourceOffset < 0 || sourceOffset > tiledData.Length - bytesPerBlock)
                    throw new InvalidDataException("Xenos tiled address exceeds the supplied source payload.");

                tiledData.Slice(checked((int)sourceOffset), bytesPerBlock)
                    .CopyTo(linear.AsSpan(checked((int)destinationOffset), bytesPerBlock));
            }
        }

        return linear;
    }

    private static void ValidateBlockLayout(int x, int y, int pitchInBlocks, int bytesPerBlock)
    {
        if (x < 0 || y < 0 ||
            x >= MaximumDimensionInBlocks || y >= MaximumDimensionInBlocks)
            throw new ArgumentOutOfRangeException(nameof(x),
                "Xenos texture block coordinates must be between 0 and 8191.");
        int tileGranularity = GetTileGranularity(bytesPerBlock);
        if (pitchInBlocks < tileGranularity ||
            pitchInBlocks > MaximumDimensionInBlocks ||
            pitchInBlocks % tileGranularity != 0 ||
            x >= pitchInBlocks)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                $"Xenos tiled pitch must be a {tileGranularity}-block multiple and contain the X coordinate.");
    }

    private static int GetTileGranularity(int bytesPerBlock)
    {
        int log2 = BitOperationsLog2(bytesPerBlock);
        // Xenos 2D address periods are 128x128 for 1-byte blocks,
        // 64x64 for 2-byte blocks, and 32x32 for 4-byte-or-larger blocks.
        return 1 << (7 - Math.Min(2, log2));
    }

    private static int BitOperationsLog2(int value) => value switch
    {
        1 => 0,
        2 => 1,
        4 => 2,
        8 => 3,
        16 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(value),
            "Xenos block sizes must be a power of two from 1 to 16 bytes.")
    };

    private static int AlignUp(int value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);
}
