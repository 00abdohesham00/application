namespace PortingStudio.Services;

public sealed record Xbox360TextureMipStorageExtent(
    int MipLevel,
    int WidthTexels,
    int HeightTexels,
    int WidthInBlocks,
    int HeightInBlocks,
    int ReferencePitchInBlocks,
    int AlignedHeightInBlocks,
    long AllBlocksBytes,
    long VisibleBlocksBytes,
    long RegionOffsetBytes,
    long RequiredStoredBytes,
    bool UsesVisibleExtentForStoredSize,
    bool DescriptorPitchMatchesReferencePitch);

public sealed record Xbox360TextureResourceStoragePlan(
    bool IsAssessable,
    string? Limitation,
    Xbox360TextureResourceDimension Dimension,
    int Width,
    int Height,
    int LayerCount,
    Xbox360TextureResourceFormat Format,
    long RequiredBaseRegionBytes,
    long RequiredMipRegionBytes,
    long DeclaredBaseRegionBytes,
    long DeclaredMipRegionBytes,
    bool BaseRegionCoversReferenceSize,
    bool MipRegionCoversReferenceSize,
    bool AllDescriptorPitchesMatchReference,
    IReadOnlyList<Xbox360TextureMipStorageExtent> MipLevels,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Calculates Xenia's guest TextureExtent storage bookkeeping for explicit
/// non-packed 2D and cube resources. Base/final mips use visible block rows;
/// intermediate mips use the full 32x32-aligned block extent. This is an
/// emulator-reference size estimate, not an official hardware guarantee.
/// </summary>
public sealed class Xbox360TextureResourceStoragePlanner
{
    private readonly Xbox360TextureResourceLayoutReader _reader;

    public Xbox360TextureResourceStoragePlanner(
        Xbox360TextureResourceLayoutReader? reader = null)
    {
        _reader = reader ?? new Xbox360TextureResourceLayoutReader();
    }

    public Xbox360TextureResourceStoragePlan Plan(
        Xbox360TextureResourceLayout layout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        cancellationToken.ThrowIfCancellationRequested();

        Xbox360TextureResourceLayoutValidation validation =
            _reader.Validate(layout, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Cannot plan storage for an invalid Xenos resource layout: " +
                string.Join(" ", validation.Errors));

        string? limitation = layout.Dimension switch
        {
            Xbox360TextureResourceDimension.Texture2D => null,
            Xbox360TextureResourceDimension.Cube when layout.ArraySize == 6 => null,
            Xbox360TextureResourceDimension.Cube =>
                "The pinned Xenia reference handles one six-face cube, not cube arrays.",
            Xbox360TextureResourceDimension.Texture3D =>
                "3D volume depth and mip storage use separate rules and are not covered by this 2D/cube planner.",
            Xbox360TextureResourceDimension.Texture1D =>
                "The pinned Xenia reference treats 1D resources through a special 2D path; this planner does not infer that layout.",
            _ => "The resource dimension is not supported by this storage planner."
        };

        if (limitation is not null)
        {
            return new(
                false, limitation, layout.Dimension, layout.Width, layout.Height,
                layout.ArraySize, layout.Format, 0, 0,
                layout.BaseDataLength, layout.MipDataLength,
                false, false, false,
                Array.Empty<Xbox360TextureMipStorageExtent>(),
                new[] { limitation });
        }

        if (layout.PackedMipTail)
        {
            const string packedLimitation =
                "Packed mip tails require shared-tile storage placement and are not covered by the non-packed planner.";
            return new(
                false, packedLimitation, layout.Dimension, layout.Width, layout.Height,
                layout.ArraySize, layout.Format, 0, 0,
                layout.BaseDataLength, layout.MipDataLength,
                false, false, false,
                Array.Empty<Xbox360TextureMipStorageExtent>(),
                new[] { packedLimitation });
        }

        Xbox360TextureResourceFormatGeometry geometry =
            Xbox360TextureResourceLayoutReader.GetGeometry(layout.Format);
        int layerCount = layout.Dimension == Xbox360TextureResourceDimension.Cube
            ? 6 : layout.ArraySize;
        int basePitch = layout.Subresources
            .Single(item => item.MipLevel == 0 && item.ArraySlice == 0)
            .PitchInBlocks;

        var mipPlans = new List<Xbox360TextureMipStorageExtent>(
            layout.MaximumMipLevel + 1);
        var warnings = new List<string>();
        long requiredBaseBytes = 0;
        long requiredMipBytes = 0;
        long mipOffset = 0;

        for (int mip = 0; mip <= layout.MaximumMipLevel; mip++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int mipWidth = mip == 0
                ? layout.Width
                : Math.Max(1, NextPowerOfTwo(layout.Width) >> mip);
            int mipHeight = mip == 0
                ? layout.Height
                : Math.Max(1, NextPowerOfTwo(layout.Height) >> mip);
            int widthBlocks = DivideRoundUp(mipWidth, geometry.BlockWidth);
            int heightBlocks = DivideRoundUp(mipHeight, geometry.BlockHeight);
            int referencePitchBlocks = mip == 0
                ? AlignUp(basePitch, 32)
                : AlignUp(widthBlocks, 32);
            int alignedHeightBlocks = AlignUp(heightBlocks, 32);

            if (referencePitchBlocks < widthBlocks)
                throw new InvalidDataException(
                    $"Reference pitch for mip {mip} does not cover its visible block width.");

            long allBlocksBytes = checked(
                (long)referencePitchBlocks * alignedHeightBlocks *
                layerCount * geometry.BytesPerBlock);
            long visibleBlocksBytes = checked(
                (long)referencePitchBlocks * heightBlocks *
                layerCount * geometry.BytesPerBlock);
            bool isBaseOrFinalMip = mip == 0 || mip == layout.MaximumMipLevel;
            long storedBytes = isBaseOrFinalMip
                ? visibleBlocksBytes
                : allBlocksBytes;
            bool descriptorPitchMatches = layout.Subresources
                .Where(item => item.MipLevel == mip)
                .All(item => item.PitchInBlocks == referencePitchBlocks);

            if (!descriptorPitchMatches)
            {
                warnings.Add(
                    $"Mip {mip} descriptor pitch values do not all match the Xenia-reference pitch of {referencePitchBlocks} blocks.");
            }

            mipPlans.Add(new(
                mip, mipWidth, mipHeight, widthBlocks, heightBlocks,
                referencePitchBlocks, alignedHeightBlocks,
                allBlocksBytes, visibleBlocksBytes,
                mip == 0 ? 0 : mipOffset,
                storedBytes, isBaseOrFinalMip, descriptorPitchMatches));

            if (mip == 0)
                requiredBaseBytes = storedBytes;
            else
            {
                requiredMipBytes = checked(requiredMipBytes + storedBytes);
                if (mip < layout.MaximumMipLevel)
                    mipOffset = checked(mipOffset + allBlocksBytes);
            }
        }

        bool baseCovered = layout.BaseDataLength >= requiredBaseBytes;
        bool mipCovered = layout.MipDataLength >= requiredMipBytes;
        if (!baseCovered)
            warnings.Add(
                $"Declared base region is {layout.BaseDataLength} bytes; Xenia-reference visible base extent requires {requiredBaseBytes} bytes.");
        if (!mipCovered)
            warnings.Add(
                $"Declared mip region is {layout.MipDataLength} bytes; Xenia-reference non-packed mip bookkeeping requires {requiredMipBytes} bytes.");

        return new(
            true, null, layout.Dimension, layout.Width, layout.Height,
            layerCount, layout.Format,
            requiredBaseBytes, requiredMipBytes,
            layout.BaseDataLength, layout.MipDataLength,
            baseCovered, mipCovered,
            mipPlans.All(item => item.DescriptorPitchMatchesReferencePitch),
            mipPlans.AsReadOnly(),
            warnings.AsReadOnly());
    }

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
