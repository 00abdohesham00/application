using System;
using System.IO;
using System.Threading;

namespace PortingStudio.Services;

/// <summary>
/// Converts a single 2D Xbox 360 Xenos tiled subresource into linear block order.
/// This implements address calculation only: it does not decode a container,
/// swap Xenos endian modes, unpack mip tails, or create a native GPU resource.
/// </summary>
public static class Xbox360TextureTiling
{
    private const int MaximumDimensionInBlocks = 8_192;
    private const int StoragePitchHeightAlignmentBlocks = 32;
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
    /// Tiles tightly packed linear 2D blocks into the minimum address span
    /// referenced by the Xenos 2D address function. Padding bytes are zero.
    /// This is an address-layout transform, not a certified GPU allocation size.
    /// </summary>
    public static byte[] Tile2D(
        ReadOnlySpan<byte> linearData,
        int widthInBlocks,
        int heightInBlocks,
        int pitchInBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = BitOperationsLog2(bytesPerBlock);
        if (widthInBlocks <= 0 || heightInBlocks <= 0 ||
            widthInBlocks > MaximumDimensionInBlocks ||
            heightInBlocks > MaximumDimensionInBlocks)
            throw new ArgumentOutOfRangeException(nameof(widthInBlocks),
                "Texture block dimensions must be between 1 and 8192.");
        if (pitchInBlocks < widthInBlocks ||
            pitchInBlocks > MaximumDimensionInBlocks ||
            pitchInBlocks % StoragePitchHeightAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos 2D tiled pitch must cover the width and be aligned to 32 blocks.");

        long expectedInputBytes = checked((long)widthInBlocks * heightInBlocks * bytesPerBlock);
        if (expectedInputBytes > MaximumBufferBytes || linearData.Length != expectedInputBytes)
            throw new InvalidDataException("Linear 2D block data length does not match the bounded dimensions.");

        long maximumEnd = 0;
        for (int y = 0; y < heightInBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthInBlocks; x++)
            {
                if ((x & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                long end = checked(GetTiled2DOffset(x, y, pitchInBlocks, bytesPerBlock) + bytesPerBlock);
                if (end > maximumEnd) maximumEnd = end;
            }
        }
        if (maximumEnd <= 0 || maximumEnd > MaximumBufferBytes)
            throw new InvalidDataException("Minimum Xenos 2D tiled address span exceeds the 512 MiB safety limit.");

        byte[] tiled = new byte[checked((int)maximumEnd)];
        for (int y = 0; y < heightInBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthInBlocks; x++)
            {
                if ((x & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                long sourceOffset = ((long)y * widthInBlocks + x) * bytesPerBlock;
                long destinationOffset = GetTiled2DOffset(x, y, pitchInBlocks, bytesPerBlock);
                linearData.Slice(checked((int)sourceOffset), bytesPerBlock)
                    .CopyTo(tiled.AsSpan(checked((int)destinationOffset), bytesPerBlock));
            }
        }
        return tiled;
    }

    /// <summary>
    /// Untiles a 2D surface from Xenos block order into tightly packed linear
    /// block order. The input must contain the full format-specific padded
    /// storage extent (128, 64 or 32 blocks per axis). Only logical blocks are copied.
    /// </summary>
    public static byte[] Untile2D(
        ReadOnlySpan<byte> tiledData,
        int widthInBlocks,
        int heightInBlocks,
        int pitchInBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Validate the block size before computing output dimensions or allocating
        // the potentially large destination buffer. Invalid descriptors must fail cheaply.
        _ = BitOperationsLog2(bytesPerBlock);
        if (widthInBlocks <= 0 || heightInBlocks <= 0 ||
            widthInBlocks > MaximumDimensionInBlocks ||
            heightInBlocks > MaximumDimensionInBlocks)
            throw new ArgumentOutOfRangeException(nameof(widthInBlocks),
                "Texture block dimensions must be between 1 and 8192.");

        if (pitchInBlocks < widthInBlocks ||
            pitchInBlocks > MaximumDimensionInBlocks ||
            pitchInBlocks % StoragePitchHeightAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos 2D tiled pitch must cover the width and be aligned to 32 blocks.");

        long outputBytes = checked((long)widthInBlocks * heightInBlocks * bytesPerBlock);
        if (outputBytes > MaximumBufferBytes || tiledData.Length > MaximumBufferBytes)
            throw new InvalidDataException("Xenos texture surface exceeds the 512 MiB conversion safety limit.");

        // Tiled2D interleaves bank/pipe bits into the address. Consequently,
        // pitch * height * bytesPerBlock is not necessarily the byte extent
        // containing the highest referenced address (especially for 1/2 B blocks).
        // Validate each computed address against the actual supplied allocation.
        byte[] linear = new byte[checked((int)outputBytes)];
        for (int y = 0; y < heightInBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthInBlocks; x++)
            {
                if ((x & 63) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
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
        if (pitchInBlocks < StoragePitchHeightAlignmentBlocks ||
            pitchInBlocks > MaximumDimensionInBlocks ||
            pitchInBlocks % StoragePitchHeightAlignmentBlocks != 0 ||
            x >= pitchInBlocks)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos 2D tiled pitch must be a 32-block multiple and contain the X coordinate.");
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

}
