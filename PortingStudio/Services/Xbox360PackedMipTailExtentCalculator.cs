namespace PortingStudio.Services;

public sealed record Xbox360PackedMipTailExtentReport(
    bool IsAssessable,
    bool HasPackedMipLevels,
    string? Limitation,
    int FirstPackedMipLevel,
    int PackedMipLevelCount,
    int WidthInBlocks,
    int HeightInBlocks,
    int DepthInBlocks,
    int RowPitchInBlocks,
    int AlignedHeightInBlocks,
    long ConservativeAddressUpperBoundBytes,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Calculates the occupied X/Y/Z block extent of a packed mip tail using
/// Xenia's GetGuestTextureLayout aggregation rules, then applies the existing
/// conservative Xenos tiled-address upper-bound calculation. This is not a
/// native XPR/XG allocation or official hardware-size guarantee.
/// </summary>
public sealed class Xbox360PackedMipTailExtentCalculator
{
    public Xbox360PackedMipTailExtentReport Calculate(
        Xbox360PackedMipTailPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        if (plan.Dimension is not Xbox360TextureResourceDimension.Texture2D and
            not Xbox360TextureResourceDimension.Cube and
            not Xbox360TextureResourceDimension.Texture3D)
        {
            return NotAssessable(plan, "Packed mip-tail extent calculation supports 2D, cube, and 3D resources only.");
        }
        if (plan.Width is < 1 or > 8192 || plan.Height is < 1 or > 8192 ||
            plan.Depth is < 1 or > 2048 || !Enum.IsDefined(plan.Format) ||
            plan.Levels is null || plan.FirstPackedMipLevel < 0 ||
            plan.FirstPackedMipLevel >= Xbox360TextureResourceLayoutReader.MaximumMipLevels)
        {
            return NotAssessable(plan, "Packed mip plan dimensions, format, mip list, or first packed level are invalid.");
        }

        if (plan.Levels.Count is < 1 or > Xbox360TextureResourceLayoutReader.MaximumMipLevels)
            return NotAssessable(plan, "Packed mip plan must contain between 1 and 32 explicit mip entries.");

        int maximumMipLevel = plan.Levels.Max(level => level.MipLevel);
        if (maximumMipLevel < 0 ||
            plan.Levels.Count != maximumMipLevel + 1 ||
            plan.Levels.Select(level => level.MipLevel).Distinct().Count() != plan.Levels.Count)
            return NotAssessable(plan, "Packed mip plan must contain one unique, contiguous entry for every level from zero through its maximum.");

        Xbox360PackedMipTailPlan canonicalPlan;
        try
        {
            canonicalPlan = new Xbox360PackedMipTailPlanner().Plan(
                plan.Dimension, plan.Width, plan.Height, plan.Depth,
                plan.Format, maximumMipLevel, cancellationToken);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or OverflowException)
        {
            return NotAssessable(plan, "Packed mip plan parameters cannot be independently reproduced: " + ex.Message);
        }

        for (int i = 0; i < canonicalPlan.Levels.Count; i++)
        {
            Xbox360PackedMipLevelOffset supplied = plan.Levels[i];
            Xbox360PackedMipLevelOffset expected = canonicalPlan.Levels[i];
            if (supplied != expected)
                return NotAssessable(plan,
                    $"Packed mip level {i} does not match the independently regenerated Xenia-reference mip coordinate plan.");
        }
        if (plan.FirstPackedMipLevel != canonicalPlan.FirstPackedMipLevel)
            return NotAssessable(plan, "Packed mip first-level boundary does not match the independently regenerated plan.");

        Xbox360TextureResourceFormatGeometry geometry =
            Xbox360TextureResourceLayoutReader.GetGeometry(plan.Format);
        Xbox360PackedMipLevelOffset[] packedLevels = plan.Levels
            .Where(level => level.IsPacked)
            .OrderBy(level => level.MipLevel)
            .ToArray();

        if (packedLevels.Length == 0)
        {
            return new(
                true, false, null, plan.FirstPackedMipLevel, 0,
                0, 0, 0, 0, 0, 0, Array.Empty<string>());
        }

        var errors = new List<string>();
        var identities = new HashSet<int>();
        int paddedWidth = NextPowerOfTwo(plan.Width);
        int paddedHeight = NextPowerOfTwo(plan.Height);
        int packedMipLevel = packedLevels[0].MipLevel;
        int rowPitchTexels = Math.Max(1, paddedWidth >> packedMipLevel);
        int heightStrideTexels = Math.Max(1, paddedHeight >> packedMipLevel);
        int rowPitchBlocks = AlignUp(
            DivideRoundUp(rowPitchTexels, geometry.BlockWidth), 32);
        int alignedHeightBlocks = AlignUp(
            DivideRoundUp(heightStrideTexels, geometry.BlockHeight), 32);

        int widthExtentBlocks = 0;
        int heightExtentBlocks = 0;
        int depthExtentBlocks = 0;

        foreach (Xbox360PackedMipLevelOffset level in packedLevels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (level.MipLevel < plan.FirstPackedMipLevel ||
                level.MipLevel >= Xbox360TextureResourceLayoutReader.MaximumMipLevels ||
                !identities.Add(level.MipLevel))
            {
                errors.Add($"Packed mip {level.MipLevel} has an invalid or duplicate mip identity.");
                continue;
            }
            if (level.OffsetXInBlocks is < 0 or > 8192 ||
                level.OffsetYInBlocks is < 0 or > 8192 ||
                level.OffsetZInBlocks is < 0 or > 2048)
            {
                errors.Add($"Packed mip {level.MipLevel} has a negative or out-of-range block offset.");
                continue;
            }

            int mipWidth = Math.Max(1, plan.Width >> level.MipLevel);
            int mipHeight = Math.Max(1, plan.Height >> level.MipLevel);
            int mipDepth = plan.Dimension == Xbox360TextureResourceDimension.Texture3D
                ? Math.Max(1, plan.Depth >> level.MipLevel)
                : 1;
            int widthBlocks = DivideRoundUp(mipWidth, geometry.BlockWidth);
            int heightBlocks = DivideRoundUp(mipHeight, geometry.BlockHeight);

            widthExtentBlocks = Math.Max(
                widthExtentBlocks, checked(level.OffsetXInBlocks + widthBlocks));
            heightExtentBlocks = Math.Max(
                heightExtentBlocks, checked(level.OffsetYInBlocks + heightBlocks));
            depthExtentBlocks = Math.Max(
                depthExtentBlocks, checked(level.OffsetZInBlocks + mipDepth));
        }

        if (errors.Count > 0)
        {
            return new(
                false, true, string.Join(" ", errors),
                plan.FirstPackedMipLevel, packedLevels.Length,
                widthExtentBlocks, heightExtentBlocks, depthExtentBlocks,
                rowPitchBlocks, alignedHeightBlocks, 0,
                errors.AsReadOnly());
        }

        try
        {
            long addressUpperBound = plan.Dimension == Xbox360TextureResourceDimension.Texture3D
                ? Xbox360TextureAddressExtentCalculator.Calculate3DUpperBound(
                    widthExtentBlocks, heightExtentBlocks, depthExtentBlocks,
                    rowPitchBlocks, alignedHeightBlocks, geometry.BytesPerBlock)
                : Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
                    widthExtentBlocks, heightExtentBlocks,
                    rowPitchBlocks, geometry.BytesPerBlock);

            return new(
                true, true, null, plan.FirstPackedMipLevel, packedLevels.Length,
                widthExtentBlocks, heightExtentBlocks,
                plan.Dimension == Xbox360TextureResourceDimension.Texture3D ? depthExtentBlocks : 1,
                rowPitchBlocks, alignedHeightBlocks, addressUpperBound,
                Array.Empty<string>());
        }
        catch (ArgumentException ex)
        {
            return NotAssessable(
                plan, "Packed-tail extent exceeds the supported tiled-address bounds: " + ex.Message,
                packedLevels.Length, widthExtentBlocks, heightExtentBlocks, depthExtentBlocks,
                rowPitchBlocks, alignedHeightBlocks);
        }
        catch (OverflowException)
        {
            return NotAssessable(
                plan, "Packed-tail extent arithmetic overflowed the supported integer range.",
                packedLevels.Length, widthExtentBlocks, heightExtentBlocks, depthExtentBlocks,
                rowPitchBlocks, alignedHeightBlocks);
        }
    }

    private static Xbox360PackedMipTailExtentReport NotAssessable(
        Xbox360PackedMipTailPlan plan,
        string limitation,
        int packedMipCount = 0,
        int widthBlocks = 0,
        int heightBlocks = 0,
        int depthBlocks = 0,
        int pitchBlocks = 0,
        int alignedHeightBlocks = 0) =>
        new(
            false, packedMipCount > 0, limitation,
            plan.FirstPackedMipLevel, packedMipCount,
            widthBlocks, heightBlocks, depthBlocks,
            pitchBlocks, alignedHeightBlocks, 0,
            new[] { limitation });

    private static int DivideRoundUp(int value, int divisor) =>
        checked((value + divisor - 1) / divisor);

    private static int AlignUp(int value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);

    private static int NextPowerOfTwo(int value)
    {
        int result = 1;
        while (result < value)
            result = checked(result << 1);
        return result;
    }
}
