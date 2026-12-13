using System;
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

public static class Xbox360TextureSurfaceConverter
{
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

public static partial class Xbox360TextureSurfaceConverter3D
{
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
