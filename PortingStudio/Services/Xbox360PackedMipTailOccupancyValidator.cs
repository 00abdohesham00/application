namespace PortingStudio.Services;

public sealed record Xbox360PackedMipTailOccupancyReport(
    bool IsValid,
    IReadOnlyList<int> CheckedMipLevels,
    IReadOnlyList<string> Errors);

/// <summary>
/// Checks the 2D/cube packed-mip rectangles produced by the reference planner
/// for overlap and containment within the shared 32x32-block tile. This does
/// not calculate the tile's byte allocation or enable packed-tail resources.
/// </summary>
public sealed class Xbox360PackedMipTailOccupancyValidator
{
    public Xbox360PackedMipTailOccupancyReport Validate(
        Xbox360PackedMipTailPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        if (plan.Dimension is not Xbox360TextureResourceDimension.Texture2D and
            not Xbox360TextureResourceDimension.Cube)
        {
            return new(false, Array.Empty<int>(),
                new[] { "Packed-tail rectangle occupancy validation currently supports 2D and cube resources only." });
        }
        if (plan.Width is < 1 or > 8192 || plan.Height is < 1 or > 8192 ||
            !Enum.IsDefined(plan.Format) || plan.Levels is null)
        {
            return new(false, Array.Empty<int>(),
                new[] { "Packed-tail plan dimensions, format, or mip list are invalid." });
        }

        Xbox360TextureResourceFormatGeometry geometry =
            Xbox360TextureResourceLayoutReader.GetGeometry(plan.Format);
        int paddedWidth = NextPowerOfTwo(plan.Width);
        int paddedHeight = NextPowerOfTwo(plan.Height);
        var checkedMips = new List<int>();
        var errors = new List<string>();
        var occupied = new List<(int Mip, int X, int Y, int Width, int Height)>();
        var identities = new HashSet<int>();

        foreach (Xbox360PackedMipLevelOffset level in plan.Levels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (level.MipLevel < 0 || level.MipLevel >= Xbox360TextureResourceLayoutReader.MaximumMipLevels ||
                !identities.Add(level.MipLevel))
            {
                errors.Add($"Mip {level.MipLevel} has an invalid or duplicate mip identity.");
                continue;
            }

            if (!level.IsPacked)
                continue;

            int mipWidth = Math.Max(1, paddedWidth >> level.MipLevel);
            int mipHeight = Math.Max(1, paddedHeight >> level.MipLevel);
            int widthBlocks = DivideRoundUp(mipWidth, geometry.BlockWidth);
            int heightBlocks = DivideRoundUp(mipHeight, geometry.BlockHeight);

            if (level.OffsetXInBlocks is < 0 or >= 32 ||
                level.OffsetYInBlocks is < 0 or >= 32)
            {
                errors.Add($"Mip {level.MipLevel} has a negative or out-of-tile packed offset.");
                continue;
            }

            int right = level.OffsetXInBlocks + widthBlocks;
            int bottom = level.OffsetYInBlocks + heightBlocks;
            if (right > 32 || bottom > 32)
            {
                errors.Add(
                    $"Mip {level.MipLevel} occupies block rectangle " +
                    $"({level.OffsetXInBlocks},{level.OffsetYInBlocks}) {widthBlocks}x{heightBlocks}, " +
                    "which exceeds the shared 32x32-block tile.");
                continue;
            }

            foreach (var prior in occupied)
            {
                bool overlaps = level.OffsetXInBlocks < prior.X + prior.Width &&
                    prior.X < right &&
                    level.OffsetYInBlocks < prior.Y + prior.Height &&
                    prior.Y < bottom;
                if (overlaps)
                {
                    errors.Add(
                        $"Packed mip {level.MipLevel} overlaps mip {prior.Mip} inside the shared tile.");
                }
            }

            occupied.Add((
                level.MipLevel,
                level.OffsetXInBlocks,
                level.OffsetYInBlocks,
                widthBlocks,
                heightBlocks));
            checkedMips.Add(level.MipLevel);
        }

        return new(
            errors.Count == 0,
            checkedMips.AsReadOnly(),
            errors.AsReadOnly());
    }

    private static int DivideRoundUp(int value, int divisor) =>
        checked((value + divisor - 1) / divisor);

    private static int NextPowerOfTwo(int value)
    {
        int result = 1;
        while (result < value)
            result = checked(result << 1);
        return result;
    }
}
