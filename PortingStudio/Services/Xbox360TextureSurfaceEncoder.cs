namespace PortingStudio.Services;

/// <summary>
/// Encodes explicitly described linear 2D/3D block surfaces into Xenos tiled
/// address order after applying the caller-selected endian transform. Output
/// spans only the addresses referenced by logical blocks; this does not
/// generate native XPR/XG metadata, full GPU allocation padding or mip tails.
/// </summary>
public static class Xbox360TextureSurfaceEncoder
{
    public static byte[] EncodeTiled2D(
        ReadOnlySpan<byte> linearData,
        Xbox360Texture2DDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(descriptor.EndianMode))
            throw new ArgumentOutOfRangeException(nameof(descriptor.EndianMode));

        byte[] endianAdjusted = Xbox360TextureEndian.Apply(
            linearData, descriptor.EndianMode, cancellationToken);
        return Xbox360TextureTiling.Tile2D(
            endianAdjusted,
            descriptor.WidthInBlocks,
            descriptor.HeightInBlocks,
            descriptor.PitchInBlocks,
            descriptor.BytesPerBlock,
            cancellationToken);
    }

    public static byte[] EncodeTiled3D(
        ReadOnlySpan<byte> linearData,
        Xbox360Texture3DDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(descriptor.EndianMode))
            throw new ArgumentOutOfRangeException(nameof(descriptor.EndianMode));

        byte[] endianAdjusted = Xbox360TextureEndian.Apply(
            linearData, descriptor.EndianMode, cancellationToken);
        return Xbox360Texture3DTiling.Tile3D(
            endianAdjusted,
            descriptor.WidthInBlocks,
            descriptor.HeightInBlocks,
            descriptor.DepthInBlocks,
            descriptor.PitchInBlocks,
            descriptor.BytesPerBlock,
            cancellationToken);
    }
}
