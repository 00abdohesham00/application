namespace PortingStudio.Services;

public static class Xbox360TextureAddressExtentCalculator
{
    /// <summary>
    /// Calculates Xenia's conservative 2D tiled address upper bound for a
    /// subresource whose visible extent is expressed in format blocks.
    /// This is an independently implemented emulator-reference calculation,
    /// not an official hardware allocation guarantee.
    /// </summary>
    public static long Calculate2DUpperBound(
        int rightBlocks,
        int bottomBlocks,
        int pitchInBlocks,
        int bytesPerBlock)
    {
        ValidateBlockSize(bytesPerBlock);
        if (rightBlocks is < 1 or > 8192 || bottomBlocks is < 1 or > 8192)
            throw new ArgumentOutOfRangeException(nameof(rightBlocks),
                "Visible 2D block extents must be between 1 and 8192.");
        ValidatePitch(pitchInBlocks, 8192);
        if (rightBlocks > pitchInBlocks)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Tiled pitch must cover the visible 2D width.");

        int originX = (rightBlocks - 1) & ~31;
        int originY = (bottomBlocks - 1) & ~31;
        int log2BytesPerBlock = Log2(bytesPerBlock);
        long upperBound = Xbox360TextureTiling.GetTiled2DOffset(
            originX, originY, pitchInBlocks, bytesPerBlock);

        long extentFromTileOrigin = log2BytesPerBlock switch
        {
            0 => 0xA00,
            1 => 0xC00,
            _ => checked(0x400L << log2BytesPerBlock)
        };
        return checked(upperBound + extentFromTileOrigin);
    }

    /// <summary>
    /// Calculates Xenia's conservative 3D tiled address upper bound for a
    /// volume subresource. Height is explicitly supplied as the storage-aligned
    /// block-row count used by the 3D address function.
    /// </summary>
    public static long Calculate3DUpperBound(
        int rightBlocks,
        int bottomBlocks,
        int backBlocks,
        int pitchInBlocks,
        int heightAlignedInBlocks,
        int bytesPerBlock)
    {
        ValidateBlockSize(bytesPerBlock);
        if (rightBlocks is < 1 or > 2048 || bottomBlocks is < 1 or > 2048 ||
            backBlocks is < 1 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(rightBlocks),
                "Visible 3D block extents exceed the supported 2048x2048x1024 bounds.");
        ValidatePitch(pitchInBlocks, 2048);
        ValidatePitch(heightAlignedInBlocks, 2048);
        if (rightBlocks > pitchInBlocks || bottomBlocks > heightAlignedInBlocks)
            throw new ArgumentException("Aligned 3D pitch and height must cover the visible volume.");

        int originX = (rightBlocks - 1) & ~31;
        int originY = (bottomBlocks - 1) & ~31;
        int originZ = (backBlocks - 1) & ~3;
        int log2BytesPerBlock = Log2(bytesPerBlock);
        long upperBound = Xbox360Texture3DTiling.GetTiled3DOffset(
            originX, originY, originZ, pitchInBlocks,
            heightAlignedInBlocks, bytesPerBlock);

        long extentFromTileOrigin = log2BytesPerBlock == 0
            ? checked(((long)(pitchInBlocks >> 6) << 12) + 0xC00 +
                ((long)(pitchInBlocks & 32) << 5))
            : checked((((long)pitchInBlocks << 6) + 0x800) << log2BytesPerBlock);
        return checked(upperBound + extentFromTileOrigin);
    }

    private static void ValidatePitch(int pitchInBlocks, int maximum)
    {
        if (pitchInBlocks < 32 || pitchInBlocks > maximum || pitchInBlocks % 32 != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchInBlocks),
                "Xenos storage pitch/height must be a positive multiple of 32 blocks within the supported limit.");
    }

    private static void ValidateBlockSize(int bytesPerBlock) => _ = Log2(bytesPerBlock);

    private static int Log2(int value) => value switch
    {
        1 => 0,
        2 => 1,
        4 => 2,
        8 => 3,
        16 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(value),
            "Xenos block size must be a power of two from 1 to 16 bytes.")
    };
}
