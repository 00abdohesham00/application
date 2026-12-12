namespace PortingStudio.Services;

/// <summary>
/// Untiles one 2D Xenos texture mip from macro-tiled block storage into row-major
/// blocks. This does not decode BC formats or apply Xenos endian conversion.
/// </summary>
public static class Xbox360TextureUntiler
{
    public const int MinimumTileAlignmentBlocks = 32;
    public const int MaximumDimensionBlocks = 16384;
    public const long MaximumOutputBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Converts one independently stored 2D mip. widthBlocks and heightBlocks are
    /// visible block dimensions; pitchBlocks follows the Xenos element-size-dependent
    /// storage alignment. The source must include the complete aligned tile
    /// allocation. bytesPerBlock must be a power of two from 1 through 16.
    /// </summary>
    public static byte[] Untile2D(
        ReadOnlySpan<byte> tiledData,
        int widthBlocks,
        int heightBlocks,
        int pitchBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateDimensions(widthBlocks, heightBlocks, pitchBlocks, bytesPerBlock);

        int tileAlignmentBlocks = GetTileAlignmentBlocks(bytesPerBlock);
        int storageHeightBlocks = AlignUp(heightBlocks, tileAlignmentBlocks);
        long requiredSourceBytes = checked((long)pitchBlocks * storageHeightBlocks * bytesPerBlock);
        long outputBytes = checked((long)widthBlocks * heightBlocks * bytesPerBlock);
        if (requiredSourceBytes > int.MaxValue || outputBytes > MaximumOutputBytes)
            throw new InvalidDataException(
                $"The requested tiled texture exceeds the supported in-memory output limit of {MaximumOutputBytes:N0} bytes.");
        if (tiledData.Length < requiredSourceBytes)
            throw new InvalidDataException(
                $"Tiled mip is truncated: expected at least {requiredSourceBytes:N0} bytes for its aligned storage, got {tiledData.Length:N0}.");

        byte[] linear = new byte[(int)outputBytes];
        for (int y = 0; y < heightBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthBlocks; x++)
            {
                int sourceOffset = CalculateTiledBlockOffsetUnchecked(x, y, pitchBlocks, bytesPerBlock);
                int destinationOffset = checked((y * widthBlocks + x) * bytesPerBlock);
                if ((long)sourceOffset + bytesPerBlock > tiledData.Length)
                    throw new InvalidDataException("Xenos tiled address points outside the supplied mip data.");
                tiledData.Slice(sourceOffset, bytesPerBlock)
                    .CopyTo(linear.AsSpan(destinationOffset, bytesPerBlock));
            }
        }

        return linear;
    }

    /// <summary>
    /// Returns the Xenos 2D tiled byte offset for a block coordinate. This uses
    /// Xenia's documented Tiled2D address decomposition. Coordinates are in
    /// compression blocks for BC formats, not texels.
    /// </summary>
    /// <summary>
    /// Returns the Xenos 2D storage alignment in compression blocks: 128 for
    /// one-byte elements, 64 for two-byte elements, and 32 for four-byte or
    /// larger elements.
    /// </summary>
    public static int GetTileAlignmentBlocks(int bytesPerBlock)
    {
        ValidateBytesPerBlock(bytesPerBlock);
        return bytesPerBlock switch
        {
            1 => 128,
            2 => 64,
            _ => 32
        };
    }

    public static int CalculateTiledBlockOffset(
        int x,
        int y,
        int pitchBlocks,
        int bytesPerBlock)
    {
        if (x < 0 || x >= pitchBlocks)
            throw new ArgumentOutOfRangeException(nameof(x));
        if (y < 0 || y >= MaximumDimensionBlocks)
            throw new ArgumentOutOfRangeException(nameof(y));
        int tileAlignmentBlocks = GetTileAlignmentBlocks(bytesPerBlock);
        if (pitchBlocks < tileAlignmentBlocks || pitchBlocks > MaximumDimensionBlocks ||
            pitchBlocks % tileAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchBlocks),
                $"Xenos 2D storage pitch must be a multiple of {tileAlignmentBlocks} blocks for this element size.");
        return CalculateTiledBlockOffsetUnchecked(x, y, pitchBlocks, bytesPerBlock);
    }

    // Address decomposition follows the documented Xenia Tiled2D algorithm:
    // https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_address.h
    // Xenia is BSD-licensed; the corresponding copyright and license notice is
    // retained in THIRD-PARTY-NOTICES.md. This C# implementation is an independent
    // adaptation of the address formula, not a copied translation of its source.
    private static int CalculateTiledBlockOffsetUnchecked(
        int x,
        int y,
        int pitchBlocks,
        int bytesPerBlock)
    {
        int bytesPerBlockLog2 = System.Numerics.BitOperations.TrailingZeroCount((uint)bytesPerBlock);
        int outerBlocks = (((y >> 5) * (pitchBlocks >> 5) + (x >> 5)) << 6);
        int innerBlocks = (((y >> 1) & 0b111) << 3) | (x & 0b111);
        int outerInnerBytes = checked((outerBlocks | innerBlocks) << bytesPerBlockLog2);
        int bank = (y >> 4) & 1;
        int pipe = ((x >> 3) & 0b11) ^ (((y >> 3) & 1) << 1);
        int yLsb = y & 1;

        return checked(
            ((yLsb << 4) | (pipe << 6) | (bank << 11)) |
            (outerInnerBytes & 0b1111) |
            (((outerInnerBytes >> 4) & 1) << 5) |
            (((outerInnerBytes >> 5) & 0b111) << 8) |
            ((outerInnerBytes >> 8) << 12));
    }

    private static void ValidateDimensions(
        int widthBlocks,
        int heightBlocks,
        int pitchBlocks,
        int bytesPerBlock)
    {
        if (widthBlocks is < 1 or > MaximumDimensionBlocks)
            throw new ArgumentOutOfRangeException(nameof(widthBlocks));
        if (heightBlocks is < 1 or > MaximumDimensionBlocks)
            throw new ArgumentOutOfRangeException(nameof(heightBlocks));
        int tileAlignmentBlocks = GetTileAlignmentBlocks(bytesPerBlock);
        if (pitchBlocks < widthBlocks || pitchBlocks > MaximumDimensionBlocks ||
            pitchBlocks % tileAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchBlocks),
                $"Storage pitch must cover the visible width and be a multiple of {tileAlignmentBlocks} blocks for this element size.");
    }

    private static void ValidateBytesPerBlock(int bytesPerBlock)
    {
        if (bytesPerBlock is not (1 or 2 or 4 or 8 or 16))
            throw new ArgumentOutOfRangeException(nameof(bytesPerBlock),
                "Block size must be 1, 2, 4, 8 or 16 bytes.");
    }

    private static int AlignUp(int value, int alignment) =>
        checked(((value + alignment - 1) / alignment) * alignment);
}
