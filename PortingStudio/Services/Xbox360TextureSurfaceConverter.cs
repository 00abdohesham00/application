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

        return Xbox360TextureEndian.Apply(linear, descriptor.EndianMode, cancellationToken);
    }
}
