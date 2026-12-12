namespace PortingStudio.Services;

/// <summary>
/// Xenos texture element byte-order modes. Select the mode from the texture
/// fetch metadata or a verified file-format definition; do not infer it from
/// the pixel format alone.
/// </summary>
public enum Xbox360TextureEndianMode
{
    None,
    Swap8In16,
    Swap8In32,
    Swap16In32
}

/// <summary>
/// Untiles one 2D Xenos texture mip from macro-tiled block storage into row-major
/// blocks. It does not decode BC formats; an explicit endian transform can be applied while copying.
/// </summary>
public static class Xbox360TextureUntiler
{
    public const int StorageAlignmentBlocks = 32;
    public const int MaximumDimensionBlocks = 16384;
    public const long MaximumOutputBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Converts one independently stored 2D mip. widthBlocks and heightBlocks are
    /// visible block dimensions; pitchBlocks is aligned to 32 blocks. The source
    /// must include every byte addressed by the visible block rectangle; the
    /// hardware allocation may include additional page padding.
    /// bytesPerBlock must be a power of two from 1 through 16.
    /// </summary>
    public static byte[] Untile2D(
        ReadOnlySpan<byte> tiledData,
        int widthBlocks,
        int heightBlocks,
        int pitchBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default) =>
        Untile2D(tiledData, widthBlocks, heightBlocks, pitchBlocks, bytesPerBlock,
            Xbox360TextureEndianMode.None, cancellationToken);

    /// <summary>
    /// Untiles one mip and applies the explicitly supplied Xenos byte-order mode
    /// to each element while copying, avoiding a second full-size output buffer.
    /// </summary>
    public static byte[] Untile2D(
        ReadOnlySpan<byte> tiledData,
        int widthBlocks,
        int heightBlocks,
        int pitchBlocks,
        int bytesPerBlock,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateDimensions(widthBlocks, heightBlocks, pitchBlocks, bytesPerBlock);
        int endianUnitSize = GetEndianUnitSize(endianMode);
        if (bytesPerBlock % endianUnitSize != 0)
            throw new InvalidDataException(
                $"The {bytesPerBlock}-byte block size is incompatible with {endianMode}.");

        long requiredSourceBytes = 0;
        for (int y = 0; y < heightBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthBlocks; x++)
            {
                int offset = CalculateTiledBlockOffsetUnchecked(x, y, pitchBlocks, bytesPerBlock);
                requiredSourceBytes = Math.Max(requiredSourceBytes, (long)offset + bytesPerBlock);
            }
        }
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
                CopyEndianTransformedElement(
                    tiledData.Slice(sourceOffset, bytesPerBlock),
                    linear.AsSpan(destinationOffset, bytesPerBlock),
                    endianMode);
            }
        }

        return linear;
    }

    private static int GetEndianUnitSize(Xbox360TextureEndianMode endianMode) =>
        endianMode switch
        {
            Xbox360TextureEndianMode.None => 1,
            Xbox360TextureEndianMode.Swap8In16 => 2,
            Xbox360TextureEndianMode.Swap8In32 or
                Xbox360TextureEndianMode.Swap16In32 => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(endianMode))
        };

    private static void CopyEndianTransformedElement(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        Xbox360TextureEndianMode endianMode)
    {
        int unitSize = GetEndianUnitSize(endianMode);
        for (int offset = 0; offset < source.Length; offset += unitSize)
        {
            if (unitSize == 1)
            {
                destination[offset] = source[offset];
            }
            else if (endianMode == Xbox360TextureEndianMode.Swap8In16)
            {
                destination[offset] = source[offset + 1];
                destination[offset + 1] = source[offset];
            }
            else if (endianMode == Xbox360TextureEndianMode.Swap8In32)
            {
                destination[offset] = source[offset + 3];
                destination[offset + 1] = source[offset + 2];
                destination[offset + 2] = source[offset + 1];
                destination[offset + 3] = source[offset];
            }
            else
            {
                destination[offset] = source[offset + 2];
                destination[offset + 1] = source[offset + 3];
                destination[offset + 2] = source[offset];
                destination[offset + 3] = source[offset + 1];
            }
        }
    }

    /// <summary>
    /// Applies the Xenos element byte-order transform to linear block data.
    /// This returns a new buffer and leaves the input unchanged.
    /// </summary>
    public static byte[] ApplyEndianTransform(
        ReadOnlySpan<byte> linearData,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int unitSize = endianMode switch
        {
            Xbox360TextureEndianMode.None => 1,
            Xbox360TextureEndianMode.Swap8In16 => 2,
            Xbox360TextureEndianMode.Swap8In32 or
                Xbox360TextureEndianMode.Swap16In32 => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(endianMode))
        };

        if (linearData.Length % unitSize != 0)
            throw new InvalidDataException(
                $"The data length must be a multiple of {unitSize} bytes for {endianMode}.");

        byte[] transformed = new byte[linearData.Length];
        for (int offset = 0; offset < linearData.Length; offset += unitSize)
        {
            if ((offset & 0x3fff) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (unitSize == 1)
            {
                transformed[offset] = linearData[offset];
            }
            else if (endianMode == Xbox360TextureEndianMode.Swap8In16)
            {
                transformed[offset] = linearData[offset + 1];
                transformed[offset + 1] = linearData[offset];
            }
            else if (endianMode == Xbox360TextureEndianMode.Swap8In32)
            {
                transformed[offset] = linearData[offset + 3];
                transformed[offset + 1] = linearData[offset + 2];
                transformed[offset + 2] = linearData[offset + 1];
                transformed[offset + 3] = linearData[offset];
            }
            else
            {
                transformed[offset] = linearData[offset + 2];
                transformed[offset + 1] = linearData[offset + 3];
                transformed[offset + 2] = linearData[offset];
                transformed[offset + 3] = linearData[offset + 1];
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return transformed;
    }

    /// <summary>
    /// Returns the Xenos 2D address-mapping period in blocks: 128 for
    /// one-byte elements, 64 for two-byte elements, and 32 for four-byte or
    /// larger elements. This is distinct from the 32-block storage alignment.
    /// </summary>
    public static int GetAddressPeriodBlocks(int bytesPerBlock)
    {
        ValidateBytesPerBlock(bytesPerBlock);
        return bytesPerBlock switch
        {
            1 => 128,
            2 => 64,
            _ => 32
        };
    }

    /// <summary>
    /// Returns the Xenos 2D tiled byte offset for a block coordinate. This uses
    /// Xenia's documented Tiled2D address decomposition. Coordinates are in
    /// compression blocks for BC formats, not texels.
    /// </summary>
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
        if (pitchBlocks < StorageAlignmentBlocks || pitchBlocks > MaximumDimensionBlocks ||
            pitchBlocks % StorageAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchBlocks),
                $"Xenos 2D storage pitch must be a multiple of {StorageAlignmentBlocks} blocks.");
        ValidateBytesPerBlock(bytesPerBlock);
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
        if (pitchBlocks < widthBlocks || pitchBlocks > MaximumDimensionBlocks ||
            pitchBlocks % StorageAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchBlocks),
                $"Storage pitch must cover the visible width and be a multiple of {StorageAlignmentBlocks} blocks.");
        ValidateBytesPerBlock(bytesPerBlock);
    }

    private static void ValidateBytesPerBlock(int bytesPerBlock)
    {
        if (bytesPerBlock is not (1 or 2 or 4 or 8 or 16))
            throw new ArgumentOutOfRangeException(nameof(bytesPerBlock),
                "Block size must be 1, 2, 4, 8 or 16 bytes.");
    }

}
