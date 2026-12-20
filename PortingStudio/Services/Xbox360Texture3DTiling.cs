using System;
using System.IO;
using System.Threading;

namespace PortingStudio.Services;

/// <summary>
/// Bounded 3D Xenos texture address calculation and untile conversion.
/// 3D surfaces use 32x16x4 macro tiles and a different bank/pipe mapping
/// from 2D surfaces; they must not be processed as stacked 2D slices.
/// </summary>
public static class Xbox360Texture3DTiling
{
    private const int MaximumWidthOrHeightInBlocks = 2_048;
    private const int MaximumDepthInBlocks = 1_024;
    private const int StorageAlignmentBlocks = 32;
    private const long MaximumBufferBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Returns the byte offset of one block in a 3D Xenos tiled subresource.
    /// paddedHeightInBlocks must be the storage height rounded up to 32 blocks.
    /// </summary>
    public static long GetTiled3DOffset(
        int x,
        int y,
        int z,
        int pitchInBlocks,
        int paddedHeightInBlocks,
        int bytesPerBlock)
    {
        ValidateBlockSize(bytesPerBlock);
        if (x < 0 || y < 0 || z < 0 ||
            x >= MaximumWidthOrHeightInBlocks ||
            y >= MaximumWidthOrHeightInBlocks ||
            z >= MaximumDepthInBlocks)
            throw new ArgumentOutOfRangeException(nameof(x),
                "Xenos 3D block coordinates exceed the supported 2048x2048x1024 bounds.");

        if (pitchInBlocks < StorageAlignmentBlocks ||
            pitchInBlocks > MaximumWidthOrHeightInBlocks ||
            pitchInBlocks % StorageAlignmentBlocks != 0 ||
            x >= pitchInBlocks)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos 3D tiled pitch must contain X and be aligned to 32 blocks.");

        if (paddedHeightInBlocks < StorageAlignmentBlocks ||
            paddedHeightInBlocks > MaximumWidthOrHeightInBlocks ||
            paddedHeightInBlocks % StorageAlignmentBlocks != 0 ||
            y >= paddedHeightInBlocks)
            throw new ArgumentOutOfRangeException(nameof(paddedHeightInBlocks),
                "Xenos 3D padded height must contain Y and be aligned to 32 blocks.");

        int log2 = BitOperationsLog2(bytesPerBlock);
        ulong outerBlocks = checked(
            ((((ulong)(z >> 2) * (uint)(paddedHeightInBlocks >> 4) +
                (uint)(y >> 4)) * (uint)(pitchInBlocks >> 5) +
                (uint)(x >> 5)) << 7));
        ulong innerBlocks =
            (((ulong)(z & 0b11) << 5) |
             ((ulong)((y >> 1) & 0b11) << 3) |
             (uint)(x & 0b111));
        ulong outerInnerBytes = checked((outerBlocks | innerBlocks) << log2);

        ulong bank = (uint)(((y >> 3) ^ (z >> 2)) & 1);
        ulong pipe = (uint)(((x >> 3) & 0b11) ^ ((int)bank << 1));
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
    /// Tiles tightly packed linear 3D volume blocks into the minimum address
    /// span referenced by the Xenos 3D address function. Padding bytes are zero.
    /// This is an address-layout transform, not a certified GPU allocation size.
    /// </summary>
    public static byte[] Tile3D(
        ReadOnlySpan<byte> linearData,
        int widthInBlocks,
        int heightInBlocks,
        int depthInBlocks,
        int pitchInBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateBlockSize(bytesPerBlock);
        if (widthInBlocks <= 0 || heightInBlocks <= 0 ||
            widthInBlocks > MaximumWidthOrHeightInBlocks ||
            heightInBlocks > MaximumWidthOrHeightInBlocks)
            throw new ArgumentOutOfRangeException(nameof(widthInBlocks),
                "Xenos 3D width and height must be between 1 and 2048 blocks.");
        if (depthInBlocks <= 0 || depthInBlocks > MaximumDepthInBlocks)
            throw new ArgumentOutOfRangeException(nameof(depthInBlocks),
                "Xenos 3D depth must be between 1 and 1024 blocks.");
        if (pitchInBlocks < widthInBlocks ||
            pitchInBlocks > MaximumWidthOrHeightInBlocks ||
            pitchInBlocks % StorageAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos 3D pitch must cover the width and be aligned to 32 blocks.");

        long expectedInputBytes = checked((long)widthInBlocks * heightInBlocks *
            depthInBlocks * bytesPerBlock);
        if (expectedInputBytes > MaximumBufferBytes || linearData.Length != expectedInputBytes)
            throw new InvalidDataException("Linear 3D block data length does not match the bounded volume dimensions.");

        int paddedHeight = AlignUp(heightInBlocks, StorageAlignmentBlocks);
        long maximumEnd = 0;
        for (int z = 0; z < depthInBlocks; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int y = 0; y < heightInBlocks; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < widthInBlocks; x++)
                {
                    if ((x & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                    long end = checked(GetTiled3DOffset(
                        x, y, z, pitchInBlocks, paddedHeight, bytesPerBlock) + bytesPerBlock);
                    if (end > maximumEnd) maximumEnd = end;
                }
            }
        }
        if (maximumEnd <= 0 || maximumEnd > MaximumBufferBytes)
            throw new InvalidDataException("Minimum Xenos 3D tiled address span exceeds the 512 MiB safety limit.");

        byte[] tiled = new byte[checked((int)maximumEnd)];
        for (int z = 0; z < depthInBlocks; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int y = 0; y < heightInBlocks; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < widthInBlocks; x++)
                {
                    if ((x & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                    long sourceOffset = (((long)z * heightInBlocks + y) * widthInBlocks + x) * bytesPerBlock;
                    long destinationOffset = GetTiled3DOffset(
                        x, y, z, pitchInBlocks, paddedHeight, bytesPerBlock);
                    linearData.Slice(checked((int)sourceOffset), bytesPerBlock)
                        .CopyTo(tiled.AsSpan(checked((int)destinationOffset), bytesPerBlock));
                }
            }
        }
        return tiled;
    }

    /// <summary>
    /// Converts one 3D tiled subresource into tightly packed linear block order.
    /// The source allocation is validated against each computed interleaved address.
    /// </summary>
    public static byte[] Untile3D(
        ReadOnlySpan<byte> tiledData,
        int widthInBlocks,
        int heightInBlocks,
        int depthInBlocks,
        int pitchInBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (widthInBlocks <= 0 || heightInBlocks <= 0 ||
            widthInBlocks > MaximumWidthOrHeightInBlocks ||
            heightInBlocks > MaximumWidthOrHeightInBlocks)
            throw new ArgumentOutOfRangeException(nameof(widthInBlocks),
                "Xenos 3D width and height must be between 1 and 2048 blocks.");
        if (depthInBlocks <= 0 || depthInBlocks > MaximumDepthInBlocks)
            throw new ArgumentOutOfRangeException(nameof(depthInBlocks),
                "Xenos 3D depth must be between 1 and 1024 blocks.");
        ValidateBlockSize(bytesPerBlock);

        if (pitchInBlocks < widthInBlocks ||
            pitchInBlocks > MaximumWidthOrHeightInBlocks ||
            pitchInBlocks % StorageAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos 3D pitch must cover the width and be aligned to 32 blocks.");

        int paddedHeight = AlignUp(heightInBlocks, StorageAlignmentBlocks);
        long outputBytes = checked((long)widthInBlocks * heightInBlocks *
            depthInBlocks * bytesPerBlock);
        if (outputBytes > MaximumBufferBytes || tiledData.Length > MaximumBufferBytes)
            throw new InvalidDataException("Xenos 3D texture exceeds the 512 MiB conversion safety limit.");

        byte[] linear = new byte[checked((int)outputBytes)];
        for (int z = 0; z < depthInBlocks; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int y = 0; y < heightInBlocks; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < widthInBlocks; x++)
                {
                    if ((x & 63) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    long sourceOffset = GetTiled3DOffset(
                        x, y, z, pitchInBlocks, paddedHeight, bytesPerBlock);
                    long destinationOffset =
                        (((long)z * heightInBlocks + y) * widthInBlocks + x) * bytesPerBlock;
                    if (sourceOffset < 0 || sourceOffset > tiledData.Length - bytesPerBlock)
                        throw new InvalidDataException(
                            "Xenos 3D tiled address exceeds the supplied source allocation.");

                    tiledData.Slice(checked((int)sourceOffset), bytesPerBlock)
                        .CopyTo(linear.AsSpan(checked((int)destinationOffset), bytesPerBlock));
                }
            }
        }
        return linear;
    }

    private static void ValidateBlockSize(int bytesPerBlock) =>
        _ = BitOperationsLog2(bytesPerBlock);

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
