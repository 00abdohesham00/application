namespace PortingStudio.Services;

public sealed record Xbox360PackedMipLevelOffset(
    int MipLevel,
    bool IsPacked,
    int OffsetXInBlocks,
    int OffsetYInBlocks,
    int OffsetZInBlocks);

public sealed record Xbox360PackedMipTailPlan(
    Xbox360TextureResourceDimension Dimension,
    int Width,
    int Height,
    int Depth,
    Xbox360TextureResourceFormat Format,
    int FirstPackedMipLevel,
    IReadOnlyList<Xbox360PackedMipLevelOffset> Levels);

/// <summary>
/// Plans per-level coordinates within an Xenos packed mip tail using the
/// reverse-engineered GetPackedMipOffset algorithm implemented by Xenia.
/// This computes offsets only: it does not calculate storage extents, place
/// base/mip memory regions, or create a native XPR/XG resource.
/// </summary>
public sealed class Xbox360PackedMipTailPlanner
{
    public Xbox360PackedMipTailPlan Plan(
        Xbox360TextureResourceDimension dimension,
        int width,
        int height,
        int depth,
        Xbox360TextureResourceFormat format,
        int maximumMipLevel,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(dimension) || !Enum.IsDefined(format))
            throw new ArgumentOutOfRangeException(nameof(dimension), "Texture dimension or format is unsupported.");
        if (dimension == Xbox360TextureResourceDimension.Texture1D)
            throw new NotSupportedException("Xenos 1D resources do not support packed mip tails in the reference implementation.");
        if (width is < 1 or > 8192 || height is < 1 or > 8192 ||
            depth is < 1 or > 2048)
            throw new ArgumentOutOfRangeException(nameof(width), "Texture dimensions are outside supported limits.");

        int maximumDimension = dimension == Xbox360TextureResourceDimension.Texture3D
            ? Math.Max(width, Math.Max(height, depth))
            : Math.Max(width, height);
        int maximumLegalMip = MaximumMipLevelForDimension(maximumDimension);
        if (maximumMipLevel < 0 || maximumMipLevel > maximumLegalMip ||
            maximumMipLevel >= Xbox360TextureResourceLayoutReader.MaximumMipLevels)
            throw new ArgumentOutOfRangeException(nameof(maximumMipLevel),
                "Maximum mip level exceeds the legal chain for the supplied dimensions.");

        if (dimension == Xbox360TextureResourceDimension.Texture3D && depth == 1)
            throw new ArgumentException("A 3D packed-mip resource must have depth greater than one.", nameof(depth));
        if (dimension != Xbox360TextureResourceDimension.Texture3D && depth != 1)
            throw new ArgumentException("Only 3D resources may declare depth greater than one.", nameof(depth));
        if (dimension == Xbox360TextureResourceDimension.Cube && width != height)
            throw new ArgumentException("Cube resources must be square.", nameof(width));

        Xbox360TextureResourceFormatGeometry geometry =
            Xbox360TextureResourceLayoutReader.GetGeometry(format);
        int log2Width = Log2Ceiling(width);
        int log2Height = Log2Ceiling(height);
        int firstPackedMip = Math.Max(0, Math.Min(log2Width, log2Height) - 4);
        var levels = new List<Xbox360PackedMipLevelOffset>(maximumMipLevel + 1);

        for (int mip = 0; mip <= maximumMipLevel; mip++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mip < firstPackedMip)
            {
                levels.Add(new(mip, false, 0, 0, 0));
                continue;
            }

            (int x, int y, int z) = GetPackedOffset(
                log2Width, log2Height, depth, geometry, mip, firstPackedMip);
            levels.Add(new(mip, true, x, y, z));
        }

        return new(
            dimension, width, height, depth, format, firstPackedMip,
            levels.AsReadOnly());
    }

    private static (int X, int Y, int Z) GetPackedOffset(
        int log2Width,
        int log2Height,
        int depth,
        Xbox360TextureResourceFormatGeometry geometry,
        int mip,
        int firstPackedMip)
    {
        int packedMip = checked(mip - firstPackedMip);
        int xTexels;
        int yTexels;
        int zBlocks = 0;

        if (packedMip < 3)
        {
            if (log2Width > log2Height)
            {
                xTexels = 0;
                yTexels = 16 >> packedMip;
            }
            else
            {
                xTexels = 16 >> packedMip;
                yTexels = 0;
            }
        }
        else
        {
            int offset;
            if (log2Width > log2Height)
            {
                offset = checked(1 << (log2Width - firstPackedMip))  >> (packedMip - 1);
                xTexels = offset;
                yTexels = 0;
            }
            else
            {
                offset = checked(1 << (log2Height - firstPackedMip)) >> (packedMip - 2);
                xTexels = 0;
                yTexels = offset;
            }

            if (offset < 4)
            {
                int log2Depth = Log2Ceiling(depth);
                zBlocks = log2Depth > 1 + packedMip
                    ? checked((log2Depth - packedMip) * 4)
                    : 4;
            }
        }

        return (
            xTexels / geometry.BlockWidth,
            yTexels / geometry.BlockHeight,
            zBlocks);
    }

    private static int Log2Ceiling(int value)
    {
        int result = 0;
        int power = 1;
        while (power < value)
        {
            power = checked(power << 1);
            result++;
        }
        return result;
    }

    private static int MaximumMipLevelForDimension(int dimension)
    {
        int level = 0;
        while (dimension > 1)
        {
            dimension >>= 1;
            level++;
        }
        return level;
    }
}
