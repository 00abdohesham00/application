namespace PortingStudio.Services;

public sealed record Xbox360Texture3DGuestMipLayout(
    int MipLevel,
    int WidthTexels,
    int HeightTexels,
    int DepthTexels,
    int WidthInBlocks,
    int HeightInBlocks,
    int DepthInBlocks,
    int RowPitchInBlocks,
    long RowPitchBytes,
    int ZSliceStrideBlockRows,
    long ZSliceStrideBytes,
    long ArraySliceStrideBytes,
    long AddressDataExtentBytes,
    long RegionOffsetBytes,
    long LevelDataExtentBytes);

public sealed record Xbox360Texture3DGuestLayoutPlan(
    bool IsAssessable,
    string? Limitation,
    long RequiredBaseRegionBytes,
    long RequiredMipRegionBytes,
    long DeclaredBaseRegionBytes,
    long DeclaredMipRegionBytes,
    bool BaseRegionCoversReferenceExtent,
    bool MipRegionCoversReferenceExtent,
    IReadOnlyList<Xbox360Texture3DGuestMipLayout> MipLevels,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Ports the non-packed 3D portion of Xenia's GetGuestTextureLayout bookkeeping:
/// 32x32 block-row/pitch alignment, 4-slice depth alignment, 4 KiB
/// subresource-stride alignment, and tiled/linear data extents.
/// </summary>
public sealed class Xbox360Texture3DGuestLayoutPlanner
{
    private const int TileBlockAlignment = 32;
    private const int TileDepthAlignment = 4;
    private const int LinearRowAlignmentBytes = 256;
    private const int SubresourceAlignmentBytes = 4096;

    private readonly Xbox360TextureResourceLayoutReader _reader;

    public Xbox360Texture3DGuestLayoutPlanner(
        Xbox360TextureResourceLayoutReader? reader = null)
    {
        _reader = reader ?? new Xbox360TextureResourceLayoutReader();
    }

    public Xbox360Texture3DGuestLayoutPlan Plan(
        Xbox360TextureResourceLayout layout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        cancellationToken.ThrowIfCancellationRequested();

        Xbox360TextureResourceLayoutValidation validation =
            _reader.ValidateForGuestLayout(layout, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Cannot plan guest storage for an invalid Xenos resource layout: " +
                string.Join(" ", validation.Errors));

        string? limitation = layout.Dimension switch
        {
            Xbox360TextureResourceDimension.Texture3D when !layout.PackedMipTail &&
                layout.MinimumMipLevel == 0 => null,
            Xbox360TextureResourceDimension.Texture3D =>
                "The 3D guest-layout planner requires a non-packed chain beginning at mip zero.",
            _ => "The guest-layout planner currently handles 3D volumes only."
        };
        if (limitation is not null)
            return NotAssessable(layout, limitation);

        Xbox360TextureResourceFormatGeometry geometry =
            Xbox360TextureResourceLayoutReader.GetGeometry(layout.Format);
        Xbox360TextureResourceSubresource baseSubresource =
            layout.Subresources.Single(item => item.MipLevel == 0 && item.ArraySlice == 0);

        int basePitchTexels = checked(baseSubresource.PitchInBlocks * geometry.BlockWidth);
        if (basePitchTexels % TileBlockAlignment != 0)
            return NotAssessable(
                layout, "The base pitch cannot be represented as Xenia's 32-texel pitch units.");

        int paddedWidth = NextPowerOfTwo(layout.Width);
        int paddedHeight = NextPowerOfTwo(layout.Height);
        var mipPlans = new List<Xbox360Texture3DGuestMipLayout>(
            layout.MaximumMipLevel + 1);
        var warnings = new List<string>();
        long mipOffsetBytes = 0;
        long requiredBaseBytes = 0;
        long requiredMipBytes = 0;

        for (int mip = 0; mip <= layout.MaximumMipLevel; mip++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool isBase = mip == 0;

            int rowPitchTexels = isBase
                ? basePitchTexels
                : Math.Max(paddedWidth >> mip, 1);
            int zSliceStrideTexelRows = isBase
                ? layout.Height
                : Math.Max(paddedHeight >> mip, 1);

            int rowPitchBlocks = AlignUp(
                DivideRoundUp(rowPitchTexels, geometry.BlockWidth),
                TileBlockAlignment);
            long rowPitchBytes = checked((long)rowPitchBlocks * geometry.BytesPerBlock);
            if (!layout.IsTiled && !isBase)
                rowPitchBytes = AlignUp(rowPitchBytes, LinearRowAlignmentBytes);

            int zSliceStrideBlockRows = AlignUp(
                DivideRoundUp(zSliceStrideTexelRows, geometry.BlockHeight),
                TileBlockAlignment);
            long zSliceStrideBytes = checked(rowPitchBytes * zSliceStrideBlockRows);
            long arraySliceStrideBytes = checked(
                zSliceStrideBytes * AlignUp(layout.Depth, TileDepthAlignment));
            arraySliceStrideBytes = AlignUp(arraySliceStrideBytes, SubresourceAlignmentBytes);

            int widthInBlocks = DivideRoundUp(
                Math.Max(layout.Width >> mip, 1), geometry.BlockWidth);
            int heightInBlocks = DivideRoundUp(
                Math.Max(layout.Height >> mip, 1), geometry.BlockHeight);
            int depthInBlocks = Math.Max(layout.Depth >> mip, 1);

            long addressDataExtentBytes;
            if (layout.IsTiled)
            {
                addressDataExtentBytes =
                    Xbox360TextureAddressExtentCalculator.Calculate3DUpperBound(
                        widthInBlocks, heightInBlocks, depthInBlocks,
                        rowPitchBlocks, zSliceStrideBlockRows,
                        geometry.BytesPerBlock);
            }
            else
            {
                addressDataExtentBytes = checked(
                    zSliceStrideBytes * (depthInBlocks - 1L) +
                    rowPitchBytes * (heightInBlocks - 1L) +
                    (long)geometry.BytesPerBlock * widthInBlocks);
            }

            long levelDataExtentBytes = addressDataExtentBytes;
            long regionOffset = isBase ? 0 : mipOffsetBytes;
            if (isBase)
            {
                requiredBaseBytes = levelDataExtentBytes;
            }
            else
            {
                requiredMipBytes = Math.Max(
                    requiredMipBytes,
                    checked(regionOffset + levelDataExtentBytes));
                mipOffsetBytes = checked(
                    mipOffsetBytes + arraySliceStrideBytes);
            }

            mipPlans.Add(new(
                mip,
                Math.Max(layout.Width >> mip, 1),
                Math.Max(layout.Height >> mip, 1),
                Math.Max(layout.Depth >> mip, 1),
                widthInBlocks,
                heightInBlocks,
                depthInBlocks,
                rowPitchBlocks,
                rowPitchBytes,
                zSliceStrideBlockRows,
                zSliceStrideBytes,
                arraySliceStrideBytes,
                addressDataExtentBytes,
                regionOffset,
                levelDataExtentBytes));

            Xbox360TextureResourceSubresource? declared = layout.Subresources
                .SingleOrDefault(item => item.MipLevel == mip && item.ArraySlice == 0);
            if (declared is not null)
            {
                long expectedOffset = isBase
                    ? layout.BaseDataOffset
                    : checked(layout.MipDataOffset + regionOffset);
                if (declared.DataOffset != expectedOffset)
                {
                    warnings.Add(
                        $"Mip {mip} declares offset {declared.DataOffset}; Xenia-reference guest layout places it at {expectedOffset}.");
                }
                if (declared.DataLength < levelDataExtentBytes)
                {
                    warnings.Add(
                        $"Mip {mip} declares {declared.DataLength} bytes; the reference address extent is {levelDataExtentBytes} bytes.");
                }
                if (declared.PitchInBlocks != rowPitchBlocks)
                {
                    warnings.Add(
                        $"Mip {mip} descriptor pitch is {declared.PitchInBlocks} blocks; the reference pitch is {rowPitchBlocks} blocks.");
                }
            }
        }

        bool baseCovered = layout.BaseDataLength >= requiredBaseBytes;
        bool mipCovered = layout.MipDataLength >= requiredMipBytes;
        if (!baseCovered)
            warnings.Add(
                $"Declared base region is {layout.BaseDataLength} bytes; reference address extent requires {requiredBaseBytes} bytes.");
        if (!mipCovered)
            warnings.Add(
                $"Declared mip region is {layout.MipDataLength} bytes; reference mip extent requires {requiredMipBytes} bytes.");

        return new(
            true, null, requiredBaseBytes, requiredMipBytes,
            layout.BaseDataLength, layout.MipDataLength,
            baseCovered, mipCovered,
            mipPlans.AsReadOnly(), warnings.AsReadOnly());
    }

    private static Xbox360Texture3DGuestLayoutPlan NotAssessable(
        Xbox360TextureResourceLayout layout,
        string limitation) =>
        new(
            false, limitation, 0, 0,
            layout.BaseDataLength, layout.MipDataLength,
            false, false, Array.Empty<Xbox360Texture3DGuestMipLayout>(),
            new[] { limitation });

    private static int DivideRoundUp(int value, int divisor) =>
        checked((value + divisor - 1) / divisor);

    private static int AlignUp(int value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);

    private static long AlignUp(long value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);

    private static int NextPowerOfTwo(int value)
    {
        int result = 1;
        while (result < value)
            result = checked(result << 1);
        return result;
    }
}
