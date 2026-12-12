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
public sealed record Xbox360TextureMip2D(
    ReadOnlyMemory<byte> TiledData,
    int WidthBlocks,
    int HeightBlocks,
    int PitchBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode = Xbox360TextureEndianMode.None);

/// <summary>
/// One independently stored 3D Xenos texture mip. Storage dimensions and
/// pitch are supplied from verified metadata; packed mip-tail offsets are not inferred.
/// </summary>
public sealed record Xbox360TextureMip3D(
    ReadOnlyMemory<byte> TiledData,
    int WidthBlocks,
    int HeightBlocks,
    int DepthBlocks,
    int PitchBlocks,
    int StorageHeightBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode = Xbox360TextureEndianMode.None);

public static class Xbox360TextureUntiler
{
    /// <summary>
    /// Untiles independently stored 3D mip payloads. Each level supplies its
    /// own exact slice, visible dimensions, padded storage dimensions and pitch.
    /// Packed mip-tail offsets and container metadata are intentionally not inferred.
    /// Aggregate output is bounded before any level is allocated.
    /// </summary>
    public static IReadOnlyList<byte[]> Untile3DMips(
        IReadOnlyList<Xbox360TextureMip3D> mips,
        long maximumTotalOutputBytes = 512L * 1024 * 1024,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mips);
        cancellationToken.ThrowIfCancellationRequested();
        if (mips.Count is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(mips),
                "A 3D mip set must contain between 1 and 32 independently described levels.");
        var mipSnapshot = new Xbox360TextureMip3D[mips.Count];
        for (int i = 0; i < mipSnapshot.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            mipSnapshot[i] = mips[i];
        }
        if (maximumTotalOutputBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumTotalOutputBytes));

        long totalOutputBytes = 0;
        long totalAddressedBlocks = 0;
        Xbox360TextureMip3D? previousMip = null;
        foreach (Xbox360TextureMip3D mip in mipSnapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(mip);
            if (previousMip is not null)
            {
                if (mip.WidthBlocks > previousMip.WidthBlocks ||
                    mip.HeightBlocks > previousMip.HeightBlocks ||
                    mip.DepthBlocks > previousMip.DepthBlocks)
                    throw new InvalidDataException("3D mip dimensions must not grow between successive levels.");
                if (mip.BytesPerBlock != previousMip.BytesPerBlock ||
                    mip.EndianMode != previousMip.EndianMode)
                    throw new InvalidDataException("All 3D mip levels must use the same block size and endian mode.");
            }
            previousMip = mip;
            ValidateVolumeDimensions(mip.WidthBlocks, mip.HeightBlocks, mip.DepthBlocks,
                mip.PitchBlocks, mip.StorageHeightBlocks, mip.BytesPerBlock);
            int endianUnitSize = GetEndianUnitSize(mip.EndianMode);
            if (mip.BytesPerBlock % endianUnitSize != 0)
                throw new InvalidDataException(
                    $"The {mip.BytesPerBlock}-byte block size is incompatible with {mip.EndianMode}.");
            long levelAddressedBlocks = checked(
                (long)mip.WidthBlocks * mip.HeightBlocks * mip.DepthBlocks);
            totalAddressedBlocks = checked(totalAddressedBlocks + levelAddressedBlocks);
            if (totalAddressedBlocks > MaximumMipSetAddressedBlocks)
                throw new InvalidDataException(
                    $"3D mip set exceeds the {MaximumMipSetAddressedBlocks:N0}-block aggregate address-validation work limit.");
            long outputBytes = checked(levelAddressedBlocks * mip.BytesPerBlock);
            if (outputBytes > MaximumOutputBytes)
                throw new InvalidDataException(
                    $"A 3D mip exceeds the per-level output limit of {MaximumOutputBytes:N0} bytes.");
            totalOutputBytes = checked(totalOutputBytes + outputBytes);
            if (totalOutputBytes > maximumTotalOutputBytes)
                throw new InvalidDataException(
                    $"3D mip set output exceeds the configured aggregate limit of {maximumTotalOutputBytes:N0} bytes.");
        }

        var results = new List<byte[]>(mipSnapshot.Length);
        foreach (Xbox360TextureMip3D mip in mipSnapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(Untile3D(mip.TiledData.Span, mip.WidthBlocks,
                mip.HeightBlocks, mip.DepthBlocks, mip.PitchBlocks,
                mip.StorageHeightBlocks, mip.BytesPerBlock, mip.EndianMode,
                cancellationToken));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }

    /// <summary>
    /// Untiles a sequence of independently stored 2D mip payloads. The caller
    /// supplies each mip's exact source slice and layout; this method does not
    /// infer packed mip-tail offsets, array-layer strides, or container metadata.
    /// The aggregate output budget is checked before any output buffers are allocated.
    /// </summary>
    public static IReadOnlyList<byte[]> Untile2DMips(
        IReadOnlyList<Xbox360TextureMip2D> mips,
        long maximumTotalOutputBytes = 512L * 1024 * 1024,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mips);
        cancellationToken.ThrowIfCancellationRequested();
        if (mips.Count is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(mips),
                "A mip set must contain between 1 and 32 independently described levels.");
        var mipSnapshot = new Xbox360TextureMip2D[mips.Count];
        for (int i = 0; i < mipSnapshot.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            mipSnapshot[i] = mips[i];
        }
        if (maximumTotalOutputBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumTotalOutputBytes));

        long totalOutputBytes = 0;
        long totalAddressedBlocks = 0;
        Xbox360TextureMip2D? previousMip = null;
        foreach (Xbox360TextureMip2D mip in mipSnapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(mip);
            if (previousMip is not null)
            {
                if (mip.WidthBlocks > previousMip.WidthBlocks ||
                    mip.HeightBlocks > previousMip.HeightBlocks)
                    throw new InvalidDataException("2D mip dimensions must not grow between successive levels.");
                if (mip.BytesPerBlock != previousMip.BytesPerBlock ||
                    mip.EndianMode != previousMip.EndianMode)
                    throw new InvalidDataException("All 2D mip levels must use the same block size and endian mode.");
            }
            previousMip = mip;
            ValidateDimensions(mip.WidthBlocks, mip.HeightBlocks, mip.PitchBlocks, mip.BytesPerBlock);
            int endianUnitSize = GetEndianUnitSize(mip.EndianMode);
            if (mip.BytesPerBlock % endianUnitSize != 0)
                throw new InvalidDataException(
                    $"The {mip.BytesPerBlock}-byte block size is incompatible with {mip.EndianMode}.");
            long levelAddressedBlocks = checked((long)mip.WidthBlocks * mip.HeightBlocks);
            totalAddressedBlocks = checked(totalAddressedBlocks + levelAddressedBlocks);
            if (totalAddressedBlocks > MaximumMipSetAddressedBlocks)
                throw new InvalidDataException(
                    $"2D mip set exceeds the {MaximumMipSetAddressedBlocks:N0}-block aggregate address-validation work limit.");
            long outputBytes = checked(levelAddressedBlocks * mip.BytesPerBlock);
            if (outputBytes > MaximumOutputBytes)
                throw new InvalidDataException(
                    $"A mip exceeds the per-level output limit of {MaximumOutputBytes:N0} bytes.");
            totalOutputBytes = checked(totalOutputBytes + outputBytes);
            if (totalOutputBytes > maximumTotalOutputBytes)
                throw new InvalidDataException(
                    $"Mip set output exceeds the configured aggregate limit of {maximumTotalOutputBytes:N0} bytes.");
        }

        var results = new List<byte[]>(mipSnapshot.Length);
        foreach (Xbox360TextureMip2D mip in mipSnapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(Untile2D(mip.TiledData.Span, mip.WidthBlocks,
                mip.HeightBlocks, mip.PitchBlocks, mip.BytesPerBlock,
                mip.EndianMode, cancellationToken));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }

    public const int StorageAlignmentBlocks = 32;
    public const int MaximumDimensionBlocks = 16384;
    public const int MaximumVolumeDimensionBlocks = 2048;
    public const long MaximumOutputBytes = 256L * 1024 * 1024;
    public const long MaximumAddressedBlocks = 32L * 1024 * 1024;
    public const long MaximumMipSetAddressedBlocks = 64L * 1024 * 1024;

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
        long requiredSourceBytes = GetRequiredSourceBytes2D(
            widthBlocks, heightBlocks, pitchBlocks, bytesPerBlock, cancellationToken);
        int endianUnitSize = GetEndianUnitSize(endianMode);
        if (bytesPerBlock % endianUnitSize != 0)
            throw new InvalidDataException(
                $"The {bytesPerBlock}-byte block size is incompatible with {endianMode}.");
        long outputBytes = checked((long)widthBlocks * heightBlocks * bytesPerBlock);
        if (requiredSourceBytes > int.MaxValue || outputBytes > MaximumOutputBytes)
            throw new InvalidDataException(
                $"The requested tiled texture exceeds the supported in-memory output limit of {MaximumOutputBytes:N0} bytes.");
        if (tiledData.Length < requiredSourceBytes)
            throw new InvalidDataException(
                $"Tiled mip is truncated: expected at least {requiredSourceBytes:N0} bytes addressed bytes, got {tiledData.Length:N0}.");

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

        cancellationToken.ThrowIfCancellationRequested();
        return linear;
    }

    /// <summary>
    /// Converts one independently stored 3D Xenos mip from tiled block storage
    /// into row-major Z/Y/X block order. Volume row pitch and height are rounded to 32 blocks, and depth storage
    /// is rounded to four slices. The address mapping itself repeats at
    /// 64x32x8 for one-byte elements or 32x32x8 for larger elements.
    /// </summary>
    public static byte[] Untile3D(
        ReadOnlySpan<byte> tiledData,
        int widthBlocks,
        int heightBlocks,
        int depthBlocks,
        int pitchBlocks,
        int storageHeightBlocks,
        int bytesPerBlock,
        Xbox360TextureEndianMode endianMode = Xbox360TextureEndianMode.None,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long requiredSourceBytes = GetRequiredSourceBytes3D(
            widthBlocks, heightBlocks, depthBlocks, pitchBlocks,
            storageHeightBlocks, bytesPerBlock, cancellationToken);
        int endianUnitSize = GetEndianUnitSize(endianMode);
        if (bytesPerBlock % endianUnitSize != 0)
            throw new InvalidDataException(
                $"The {bytesPerBlock}-byte block size is incompatible with {endianMode}.");

        long outputBytes = checked((long)widthBlocks * heightBlocks * depthBlocks * bytesPerBlock);
        if (requiredSourceBytes > int.MaxValue || outputBytes > MaximumOutputBytes)
            throw new InvalidDataException(
                $"The requested tiled volume exceeds the supported in-memory output limit of {MaximumOutputBytes:N0} bytes.");
        if (tiledData.Length < requiredSourceBytes)
            throw new InvalidDataException(
                $"Tiled volume is truncated: expected at least {requiredSourceBytes:N0} addressed bytes, got {tiledData.Length:N0}.");

        byte[] linear = new byte[(int)outputBytes];
        for (int z = 0; z < depthBlocks; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int y = 0; y < heightBlocks; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < widthBlocks; x++)
                {
                    long sourceOffset = CalculateTiledBlockOffset3DUnchecked(
                        x, y, z, pitchBlocks, storageHeightBlocks, bytesPerBlock);
                    int destinationOffset = checked(
                        ((z * heightBlocks + y) * widthBlocks + x) * bytesPerBlock);
                    CopyEndianTransformedElement(
                        tiledData.Slice(checked((int)sourceOffset), bytesPerBlock),
                        linear.AsSpan(destinationOffset, bytesPerBlock),
                        endianMode);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return linear;
    }

    /// <summary>
    /// Computes the minimum source-buffer length needed to address every visible
    /// block in a 2D Xenos mip. The result is metadata validation only; it does not
    /// include optional allocation/page padding beyond the highest addressed byte.
    /// </summary>
    public static long GetRequiredSourceBytes2D(
        int widthBlocks,
        int heightBlocks,
        int pitchBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateDimensions(widthBlocks, heightBlocks, pitchBlocks, bytesPerBlock);
        long outputBytes = checked((long)widthBlocks * heightBlocks * bytesPerBlock);
        if (outputBytes > MaximumOutputBytes)
            throw new InvalidDataException(
                $"The requested 2D mip exceeds the supported output limit of {MaximumOutputBytes:N0} bytes.");
        long addressedBlocks = checked((long)widthBlocks * heightBlocks);
        if (addressedBlocks > MaximumAddressedBlocks)
            throw new InvalidDataException(
                $"The requested 2D mip exceeds the {MaximumAddressedBlocks:N0}-block address-validation work limit.");
        long required = 0;
        for (int y = 0; y < heightBlocks; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < widthBlocks; x++)
            {
                int offset = CalculateTiledBlockOffsetUnchecked(x, y, pitchBlocks, bytesPerBlock);
                required = Math.Max(required, (long)offset + bytesPerBlock);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return required;
    }

    /// <summary>
    /// Computes the minimum source-buffer length needed to address every visible
    /// block in a 3D Xenos mip. The result does not infer packed mip-tail offsets
    /// or additional allocation/page padding.
    /// </summary>
    public static long GetRequiredSourceBytes3D(
        int widthBlocks,
        int heightBlocks,
        int depthBlocks,
        int pitchBlocks,
        int storageHeightBlocks,
        int bytesPerBlock,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateVolumeDimensions(widthBlocks, heightBlocks, depthBlocks,
            pitchBlocks, storageHeightBlocks, bytesPerBlock);
        long outputBytes = checked((long)widthBlocks * heightBlocks * depthBlocks * bytesPerBlock);
        if (outputBytes > MaximumOutputBytes)
            throw new InvalidDataException(
                $"The requested 3D mip exceeds the supported output limit of {MaximumOutputBytes:N0} bytes.");
        long addressedBlocks = checked((long)widthBlocks * heightBlocks * depthBlocks);
        if (addressedBlocks > MaximumAddressedBlocks)
            throw new InvalidDataException(
                $"The requested 3D mip exceeds the {MaximumAddressedBlocks:N0}-block address-validation work limit.");
        long required = 0;
        for (int z = 0; z < depthBlocks; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int y = 0; y < heightBlocks; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < widthBlocks; x++)
                {
                    long offset = CalculateTiledBlockOffset3DUnchecked(
                        x, y, z, pitchBlocks, storageHeightBlocks, bytesPerBlock);
                    required = Math.Max(required, checked(offset + bytesPerBlock));
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return required;
    }

    /// <summary>
    /// Returns the Xenos 3D tiled byte offset for a block coordinate.
    /// Coordinates are compression blocks for BC formats, not texels.
    /// </summary>
    public static long CalculateTiledBlockOffset3D(
        int x,
        int y,
        int z,
        int pitchBlocks,
        int storageHeightBlocks,
        int bytesPerBlock)
    {
        ValidateVolumeStorage(pitchBlocks, storageHeightBlocks, bytesPerBlock);
        if (x < 0 || x >= pitchBlocks)
            throw new ArgumentOutOfRangeException(nameof(x));
        if (y < 0 || y >= storageHeightBlocks)
            throw new ArgumentOutOfRangeException(nameof(y));
        if (z < 0 || z >= 1024)
            throw new ArgumentOutOfRangeException(nameof(z));
        return CalculateTiledBlockOffset3DUnchecked(
            x, y, z, pitchBlocks, storageHeightBlocks, bytesPerBlock);
    }

    private static long CalculateTiledBlockOffset3DUnchecked(
        int x,
        int y,
        int z,
        int pitchBlocks,
        int storageHeightBlocks,
        int bytesPerBlock)
    {
        int bytesPerBlockLog2 = System.Numerics.BitOperations.TrailingZeroCount((uint)bytesPerBlock);
        long outerBlocks = (((((long)(z >> 2) * (storageHeightBlocks >> 4) +
            (y >> 4)) * (pitchBlocks >> 5) + (x >> 5)) << 7));
        long innerBlocks = ((long)(z & 0b11) << 5) |
            ((long)((y >> 1) & 0b11) << 3) | (uint)(x & 0b111);
        long outerInnerBytes = checked((outerBlocks | innerBlocks) << bytesPerBlockLog2);
        int bank = ((y >> 3) ^ (z >> 2)) & 1;
        int pipe = ((x >> 3) & 0b11) ^ (bank << 1);
        return ((long)(y & 1) << 4) | ((long)pipe << 6) | ((long)bank << 11) |
            (outerInnerBytes & 0b1111) |
            (((outerInnerBytes >> 4) & 1) << 5) |
            (((outerInnerBytes >> 5) & 0b111) << 8) |
            ((outerInnerBytes >> 8) << 12);
    }

    private static void ValidateVolumeDimensions(
        int widthBlocks,
        int heightBlocks,
        int depthBlocks,
        int pitchBlocks,
        int storageHeightBlocks,
        int bytesPerBlock)
    {
        if (widthBlocks is < 1 or > MaximumVolumeDimensionBlocks)
            throw new ArgumentOutOfRangeException(nameof(widthBlocks));
        if (heightBlocks is < 1 or > MaximumVolumeDimensionBlocks)
            throw new ArgumentOutOfRangeException(nameof(heightBlocks));
        if (depthBlocks is < 1 or > 1024)
            throw new ArgumentOutOfRangeException(nameof(depthBlocks));
        ValidateVolumeStorage(pitchBlocks, storageHeightBlocks, bytesPerBlock);
        if (pitchBlocks < widthBlocks)
            throw new ArgumentOutOfRangeException(nameof(pitchBlocks),
                "Xenos 3D pitch must cover the visible width.");
        if (storageHeightBlocks < heightBlocks)
            throw new ArgumentOutOfRangeException(nameof(storageHeightBlocks),
                "Xenos 3D storage height must cover the visible height.");
    }

    private static void ValidateVolumeStorage(
        int pitchBlocks,
        int storageHeightBlocks,
        int bytesPerBlock)
    {
        if (pitchBlocks is < StorageAlignmentBlocks or > MaximumVolumeDimensionBlocks ||
            pitchBlocks % StorageAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(pitchBlocks),
                "Xenos 3D pitch must be aligned to 32 blocks.");
        if (storageHeightBlocks is < StorageAlignmentBlocks or > MaximumVolumeDimensionBlocks ||
            storageHeightBlocks % StorageAlignmentBlocks != 0)
            throw new ArgumentOutOfRangeException(nameof(storageHeightBlocks),
                "Xenos 3D storage height must be aligned to 32 blocks.");
        ValidateBytesPerBlock(bytesPerBlock);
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
    /// Returns the Xenos 3D tiled address-mapping period in blocks.
    /// One-byte elements use 64x32x8; two-byte and larger elements use
    /// 32x32x8. This period is distinct from storage alignment.
    /// </summary>
    public static (int WidthBlocks, int HeightBlocks, int DepthBlocks)
        GetAddressPeriod3DBlocks(int bytesPerBlock)
    {
        ValidateBytesPerBlock(bytesPerBlock);
        return bytesPerBlock == 1
            ? (64, 32, 8)
            : (32, 32, 8);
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
