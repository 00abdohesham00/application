using System;
using System.Collections.Generic;
using System.Threading;

namespace PortingStudio.Services;

/// <summary>
/// Minimal descriptor for one 2D Xenos surface in block coordinates.
/// It deliberately excludes arrays, cubemaps, volumes and mip-chain metadata.
/// </summary>
public sealed record Xbox360Texture2DDescriptor(
    int WidthInBlocks,
    int HeightInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode);

/// <summary>
/// Explicit source range and storage description for one mip level.
/// Dimensions and pitch are format blocks; offsets and lengths are byte ranges.
/// No platform mip dimensions or pitches are inferred.
/// </summary>
public sealed record Xbox360TextureMipLevelDescriptor(
    long DataOffset, int DataLength, int WidthInBlocks, int HeightInBlocks,
    int PitchInBlocks, int BytesPerBlock, Xbox360TextureEndianMode EndianMode);

public static class Xbox360TextureSurfaceConverter
{
    /// <summary>
    /// Converts an explicitly described 2D mip chain. Each level supplies its
    /// own byte range, block dimensions, pitch, block size and endian mode.
    /// Packed mip tails and inferred platform layouts are intentionally excluded.
    /// </summary>
    public static IReadOnlyList<byte[]> ConvertTiledMipChain(
        ReadOnlySpan<byte> tiledData,
        IReadOnlyList<Xbox360TextureMipLevelDescriptor> mipLevels,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mipLevels);
        cancellationToken.ThrowIfCancellationRequested();
        if (mipLevels.Count == 0 || mipLevels.Count > 32)
            throw new ArgumentOutOfRangeException(nameof(mipLevels),
                "An explicit mip chain must contain between 1 and 32 levels.");

        const long MaximumMipChainOutputBytes = 512L * 1024 * 1024;
        long totalOutputBytes = 0;
        var ranges = new (long Start, long End)[mipLevels.Count];
        for (int i = 0; i < mipLevels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TextureMipLevelDescriptor level = mipLevels[i]
                ?? throw new ArgumentException("Mip descriptors cannot contain null entries.", nameof(mipLevels));
            if (level.DataOffset < 0 || level.DataLength <= 0 ||
                level.DataOffset > tiledData.Length - (long)level.DataLength)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"Mip level {i} has a source range outside the supplied payload.");

            if (level.WidthInBlocks <= 0 || level.WidthInBlocks > 8192 ||
                level.HeightInBlocks <= 0 || level.HeightInBlocks > 8192)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"Mip level {i} dimensions must be between 1 and 8192 blocks.");
            if (level.PitchInBlocks < level.WidthInBlocks ||
                level.PitchInBlocks > 8192 || level.PitchInBlocks % 32 != 0)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"Mip level {i} pitch must cover its width and be aligned to 32 blocks.");
            if (level.BytesPerBlock is not (1 or 2 or 4 or 8 or 16))
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"Mip level {i} has an unsupported bytes-per-block value.");
            if (!Enum.IsDefined(level.EndianMode))
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"Mip level {i} has an unsupported endian mode.");

            ranges[i] = (level.DataOffset, checked(level.DataOffset + level.DataLength));
            totalOutputBytes = checked(totalOutputBytes +
                (long)level.WidthInBlocks * level.HeightInBlocks * level.BytesPerBlock);
            if (totalOutputBytes > MaximumMipChainOutputBytes)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    "The combined mip output exceeds the 512 MiB conversion safety limit.");
        }

        for (int i = 0; i < ranges.Length; i++)
        for (int j = i + 1; j < ranges.Length; j++)
            if (ranges[i].Start < ranges[j].End && ranges[j].Start < ranges[i].End)
                throw new ArgumentException($"Mip source ranges {i} and {j} overlap.", nameof(mipLevels));

        var converted = new List<byte[]>(mipLevels.Count);
        for (int i = 0; i < mipLevels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TextureMipLevelDescriptor level = mipLevels[i];
            ReadOnlySpan<byte> levelData = tiledData.Slice(
                checked((int)level.DataOffset), level.DataLength);
            converted.Add(ConvertTiled2D(levelData,
                new Xbox360Texture2DDescriptor(level.WidthInBlocks, level.HeightInBlocks,
                    level.PitchInBlocks, level.BytesPerBlock, level.EndianMode),
                cancellationToken));
        }
        return converted;
    }

    /// <summary>
    /// Converts one padded, tiled 2D Xenos surface to tightly packed linear
    /// blocks, then applies its explicitly supplied endian mode.
    /// No format decoding, mip reconstruction or GPU resource creation occurs.
    /// </summary>
    public static byte[] ConvertTiled2D(
        ReadOnlySpan<byte> tiledData,
        Xbox360Texture2DDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(descriptor.EndianMode))
            throw new ArgumentOutOfRangeException(nameof(descriptor.EndianMode));

        byte[] linear = Xbox360TextureTiling.Untile2D(
            tiledData,
            descriptor.WidthInBlocks,
            descriptor.HeightInBlocks,
            descriptor.PitchInBlocks,
            descriptor.BytesPerBlock,
            cancellationToken);

        Xbox360TextureEndian.ApplyInPlace(linear, descriptor.EndianMode, cancellationToken);
        return linear;
    }
}


/// <summary>
/// Minimal descriptor for one 3D Xenos subresource in block coordinates.
/// Array, cube, packed-mip and native GPU metadata are intentionally excluded.
/// </summary>
public sealed record Xbox360Texture3DDescriptor(
    int WidthInBlocks,
    int HeightInBlocks,
    int DepthInBlocks,
    int PitchInBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode);

/// <summary>
/// Explicit source range and storage description for one 3D volume mip level.
/// Dimensions and pitch are format blocks; offsets and lengths are byte ranges.
/// </summary>
public sealed record Xbox360Texture3DMipLevelDescriptor(
    long DataOffset, int DataLength, int WidthInBlocks, int HeightInBlocks,
    int DepthInBlocks, int PitchInBlocks, int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode);

public static partial class Xbox360TextureSurfaceConverter3D
{
    /// <summary>
    /// Converts an explicitly described chain of independent 3D Xenos mip
    /// subresources. It does not infer mip dimensions, pack tail levels, or
    /// reinterpret a volume as a sequence of 2D slices.
    /// </summary>
    public static IReadOnlyList<byte[]> ConvertTiledMipChain3D(
        ReadOnlySpan<byte> tiledData,
        IReadOnlyList<Xbox360Texture3DMipLevelDescriptor> mipLevels,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mipLevels);
        cancellationToken.ThrowIfCancellationRequested();
        if (mipLevels.Count == 0 || mipLevels.Count > 32)
            throw new ArgumentOutOfRangeException(nameof(mipLevels),
                "An explicit 3D mip chain must contain between 1 and 32 levels.");

        const long MaximumMipChainOutputBytes = 512L * 1024 * 1024;
        long totalOutputBytes = 0;
        var ranges = new (long Start, long End)[mipLevels.Count];
        for (int i = 0; i < mipLevels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360Texture3DMipLevelDescriptor level = mipLevels[i]
                ?? throw new ArgumentException("3D mip descriptors cannot contain null entries.", nameof(mipLevels));
            if (level.DataOffset < 0 || level.DataLength <= 0 ||
                level.DataOffset > tiledData.Length - (long)level.DataLength)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"3D mip level {i} has a source range outside the supplied payload.");
            if (level.WidthInBlocks <= 0 || level.WidthInBlocks > 2048 ||
                level.HeightInBlocks <= 0 || level.HeightInBlocks > 2048 ||
                level.DepthInBlocks <= 0 || level.DepthInBlocks > 1024)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"3D mip level {i} has dimensions outside the supported 2048x2048x1024 block bounds.");
            if (level.PitchInBlocks < level.WidthInBlocks ||
                level.PitchInBlocks > 2048 || level.PitchInBlocks % 32 != 0)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"3D mip level {i} pitch must cover its width and be aligned to 32 blocks.");
            if (level.BytesPerBlock is not (1 or 2 or 4 or 8 or 16))
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"3D mip level {i} has an unsupported bytes-per-block value.");
            if (!Enum.IsDefined(level.EndianMode))
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    $"3D mip level {i} has an unsupported endian mode.");

            ranges[i] = (level.DataOffset, checked(level.DataOffset + level.DataLength));
            totalOutputBytes = checked(totalOutputBytes +
                (long)level.WidthInBlocks * level.HeightInBlocks *
                level.DepthInBlocks * level.BytesPerBlock);
            if (totalOutputBytes > MaximumMipChainOutputBytes)
                throw new ArgumentOutOfRangeException(nameof(mipLevels),
                    "The combined 3D mip output exceeds the 512 MiB conversion safety limit.");
        }

        for (int i = 0; i < ranges.Length; i++)
        for (int j = i + 1; j < ranges.Length; j++)
            if (ranges[i].Start < ranges[j].End && ranges[j].Start < ranges[i].End)
                throw new ArgumentException(
                    $"3D mip source ranges {i} and {j} overlap.", nameof(mipLevels));

        var converted = new List<byte[]>(mipLevels.Count);
        for (int i = 0; i < mipLevels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360Texture3DMipLevelDescriptor level = mipLevels[i];
            ReadOnlySpan<byte> levelData = tiledData.Slice(
                checked((int)level.DataOffset), level.DataLength);
            converted.Add(ConvertTiled3D(levelData,
                new Xbox360Texture3DDescriptor(
                    level.WidthInBlocks, level.HeightInBlocks, level.DepthInBlocks,
                    level.PitchInBlocks, level.BytesPerBlock, level.EndianMode),
                cancellationToken));
        }
        return converted;
    }


    /// <summary>
    /// Converts one padded 3D Xenos subresource to tightly packed linear blocks,
    /// then applies its explicitly supplied endian mode.
    /// </summary>
    public static byte[] ConvertTiled3D(
        ReadOnlySpan<byte> tiledData,
        Xbox360Texture3DDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(descriptor.EndianMode))
            throw new ArgumentOutOfRangeException(nameof(descriptor.EndianMode));

        byte[] linear = Xbox360Texture3DTiling.Untile3D(
            tiledData,
            descriptor.WidthInBlocks,
            descriptor.HeightInBlocks,
            descriptor.DepthInBlocks,
            descriptor.PitchInBlocks,
            descriptor.BytesPerBlock,
            cancellationToken);

        Xbox360TextureEndian.ApplyInPlace(linear, descriptor.EndianMode, cancellationToken);
        return linear;
    }
}
