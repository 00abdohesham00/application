namespace PortingStudio.Services;

/// <summary>
/// Planning-only Xbox 360 resource estimator. It estimates logical texture payloads
/// and render-target footprints; it does not model Xenos tiling, swizzling, cache
/// behavior, compression metadata, surface packing, or runtime allocation.
/// </summary>
public static class Xbox360ResourcePlanner
{
    public const long NominalUnifiedMemoryBytes = 512L * 1024 * 1024;
    public const long NominalEdramBytes = 10L * 1024 * 1024;
    public const int MaximumTextureRequests = 100_000;

    public enum TextureFormat
    {
        Rgba32,
        Rgb565,
        Alpha8,
        Bc1,
        Bc2,
        Bc3,
        Bc4,
        Bc5
    }

    public sealed record TextureEstimate(
        int Width,
        int Height,
        TextureFormat Format,
        int MipLevels,
        long BaseLevelBytes,
        long MipChainBytes,
        long AlignedAllocationBytes,
        int BlockWidth,
        int BlockHeight,
        int BytesPerBlock,
        string Qualification);

    public sealed record VolumeTextureEstimate(
        int Width,
        int Height,
        int Depth,
        TextureFormat Format,
        int MipLevels,
        long BaseLevelBytes,
        long MipChainBytes,
        long AlignedAllocationBytes,
        int BlockWidth,
        int BlockHeight,
        int BytesPerBlock,
        string Qualification);

    public sealed record TextureRequest(int Width, int Height, TextureFormat Format, int? MipLevels = null);

    public sealed record TextureSetEstimate(
        IReadOnlyList<TextureEstimate> Textures,
        long TotalLogicalBytes,
        long TotalAlignedBytes,
        long UnifiedMemoryBudgetBytes,
        bool ExceedsUnifiedMemoryBudget,
        double BudgetUtilizationPercent,
        string Qualification);

    public static TextureSetEstimate EstimateTextureSet(
        IEnumerable<TextureRequest> textures,
        long unifiedMemoryBudgetBytes = NominalUnifiedMemoryBytes,
        int allocationAlignmentBytes = 4096,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(textures);
        cancellationToken.ThrowIfCancellationRequested();
        if (unifiedMemoryBudgetBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(unifiedMemoryBudgetBytes));
        if (allocationAlignmentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(allocationAlignmentBytes));

        var estimates = new List<TextureEstimate>();
        long logicalTotal = 0;
        long alignedTotal = 0;

        int requestCount = 0;
        foreach (TextureRequest texture in textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++requestCount > MaximumTextureRequests)
                throw new InvalidDataException(
                    $"Texture set exceeds the {MaximumTextureRequests:N0}-request planning limit.");
            ArgumentNullException.ThrowIfNull(texture);
            TextureEstimate estimate = EstimateTexture(
                texture.Width, texture.Height, texture.Format,
                texture.MipLevels, allocationAlignmentBytes);
            estimates.Add(estimate);
            logicalTotal = checked(logicalTotal + estimate.MipChainBytes);
            alignedTotal = checked(alignedTotal + estimate.AlignedAllocationBytes);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TextureSetEstimate(
            estimates, logicalTotal, alignedTotal, unifiedMemoryBudgetBytes,
            alignedTotal > unifiedMemoryBudgetBytes,
            alignedTotal * 100d / unifiedMemoryBudgetBytes,
            "Aggregate texture payload planning only. The nominal unified-memory figure is not memory available exclusively to textures or to one title; code, geometry, audio, render targets, runtime overhead and platform allocation are not deducted. Xenos tiling/swizzling and runtime residency are not modeled.");
    }

    public sealed record VolumeTextureRequest(
        int Width, int Height, int Depth, TextureFormat Format, int? MipLevels = null);

    public sealed record VolumeTextureSetEstimate(
        IReadOnlyList<VolumeTextureEstimate> Textures,
        long TotalLogicalBytes,
        long TotalAlignedBytes,
        long UnifiedMemoryBudgetBytes,
        bool ExceedsUnifiedMemoryBudget,
        double BudgetUtilizationPercent,
        string Qualification);

    /// <summary>
    /// Aggregates conventional 3D texture estimates with bounded iteration,
    /// cancellation and a caller-supplied planning budget.
    /// </summary>
    public static VolumeTextureSetEstimate EstimateVolumeTextureSet(
        IEnumerable<VolumeTextureRequest> textures,
        long unifiedMemoryBudgetBytes = NominalUnifiedMemoryBytes,
        int allocationAlignmentBytes = 4096,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(textures);
        cancellationToken.ThrowIfCancellationRequested();
        if (unifiedMemoryBudgetBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(unifiedMemoryBudgetBytes));
        if (allocationAlignmentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(allocationAlignmentBytes));

        var estimates = new List<VolumeTextureEstimate>();
        long logicalTotal = 0;
        long alignedTotal = 0;
        int requestCount = 0;
        foreach (VolumeTextureRequest texture in textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++requestCount > MaximumTextureRequests)
                throw new InvalidDataException(
                    $"Volume texture set exceeds the {MaximumTextureRequests:N0}-request planning limit.");
            ArgumentNullException.ThrowIfNull(texture);
            VolumeTextureEstimate estimate = EstimateVolumeTexture(
                texture.Width, texture.Height, texture.Depth, texture.Format,
                texture.MipLevels, allocationAlignmentBytes);
            estimates.Add(estimate);
            logicalTotal = checked(logicalTotal + estimate.MipChainBytes);
            alignedTotal = checked(alignedTotal + estimate.AlignedAllocationBytes);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new VolumeTextureSetEstimate(
            estimates, logicalTotal, alignedTotal, unifiedMemoryBudgetBytes,
            alignedTotal > unifiedMemoryBudgetBytes,
            alignedTotal * 100d / unifiedMemoryBudgetBytes,
            "Aggregate logical 3D texture planning only. Nominal unified memory is not exclusively available to textures. Xenos volume tiling/swizzling, slice layout, packed mip tails, runtime residency, metadata and other title memory are not modeled.");
    }

    public sealed record RenderTargetEstimate(
        int Width,
        int Height,
        int ColorBitsPerPixel,
        int DepthBitsPerPixel,
        int Samples,
        long LogicalBytes,
        long EdramBudgetBytes,
        bool ExceedsEdramBudget,
        string Qualification);

    public static TextureEstimate EstimateTexture(
        int width,
        int height,
        TextureFormat format,
        int? mipLevels = null,
        int allocationAlignmentBytes = 4096)
    {
        ValidateDimensions(width, height);
        if (allocationAlignmentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(allocationAlignmentBytes));

        (int blockWidth, int blockHeight, int bytesPerBlock, int bitsPerPixel) = format switch
        {
            TextureFormat.Rgba32 => (1, 1, 0, 32),
            TextureFormat.Rgb565 => (1, 1, 0, 16),
            TextureFormat.Alpha8 => (1, 1, 0, 8),
            TextureFormat.Bc1 => (4, 4, 8, 0),
            TextureFormat.Bc2 => (4, 4, 16, 0),
            TextureFormat.Bc3 => (4, 4, 16, 0),
            TextureFormat.Bc4 => (4, 4, 8, 0),
            TextureFormat.Bc5 => (4, 4, 16, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        int maximumMipLevels = 1 + (int)Math.Floor(Math.Log2(Math.Max(width, height)));
        int levels = mipLevels ?? maximumMipLevels;
        if (levels < 1 || levels > maximumMipLevels)
            throw new ArgumentOutOfRangeException(nameof(mipLevels),
                $"Mip level count must be between 1 and {maximumMipLevels} for these dimensions.");

        long total = 0;
        long baseLevel = 0;
        int mipWidth = width;
        int mipHeight = height;

        for (int level = 0; level < levels; level++)
        {
            long levelBytes;
            if (bitsPerPixel != 0)
            {
                long pixelCount = checked((long)mipWidth * mipHeight);
                levelBytes = checked((pixelCount * bitsPerPixel + 7) / 8);
            }
            else
            {
                long blocksWide = Math.Max(1L, ((long)mipWidth + blockWidth - 1) / blockWidth);
                long blocksHigh = Math.Max(1L, ((long)mipHeight + blockHeight - 1) / blockHeight);
                levelBytes = checked(blocksWide * blocksHigh * bytesPerBlock);
            }

            if (level == 0)
                baseLevel = levelBytes;
            total = checked(total + levelBytes);
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
        }

        long aligned = AlignUp(total, allocationAlignmentBytes);
        return new TextureEstimate(
            width, height, format, levels, baseLevel, total, aligned,
            blockWidth, blockHeight, bytesPerBlock,
            "Logical payload estimate only. Does not model Xbox 360 Xenos tiled/swizzled layout, pitch, cache lines, metadata, residency, or runtime allocation. Alignment is a configurable planning assumption, not a hardware guarantee.");
    }

    /// <summary>
    /// Estimates a conventional 3D texture payload and its mip chain. This is a
    /// logical size estimate only; it does not model Xenos tiling, slice swizzles,
    /// packed mip tails, hardware pitch or runtime allocation.
    /// </summary>
    public static VolumeTextureEstimate EstimateVolumeTexture(
        int width,
        int height,
        int depth,
        TextureFormat format,
        int? mipLevels = null,
        int allocationAlignmentBytes = 4096)
    {
        ValidateDimensions(width, height);
        if (depth is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(depth),
                "Depth must be between 1 and 16384.");
        if (allocationAlignmentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(allocationAlignmentBytes));

        (int blockWidth, int blockHeight, int bytesPerBlock, int bitsPerPixel) = format switch
        {
            TextureFormat.Rgba32 => (1, 1, 0, 32),
            TextureFormat.Rgb565 => (1, 1, 0, 16),
            TextureFormat.Alpha8 => (1, 1, 0, 8),
            TextureFormat.Bc1 => (4, 4, 8, 0),
            TextureFormat.Bc2 => (4, 4, 16, 0),
            TextureFormat.Bc3 => (4, 4, 16, 0),
            TextureFormat.Bc4 => (4, 4, 8, 0),
            TextureFormat.Bc5 => (4, 4, 16, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        int maximumMipLevels = 1 + (int)Math.Floor(
            Math.Log2(Math.Max(Math.Max(width, height), depth)));
        int levels = mipLevels ?? maximumMipLevels;
        if (levels < 1 || levels > maximumMipLevels)
            throw new ArgumentOutOfRangeException(nameof(mipLevels),
                $"Mip level count must be between 1 and {maximumMipLevels} for these dimensions.");

        long total = 0;
        long baseLevel = 0;
        int mipWidth = width;
        int mipHeight = height;
        int mipDepth = depth;
        for (int level = 0; level < levels; level++)
        {
            long levelBytes;
            if (bitsPerPixel != 0)
            {
                long voxels = checked(checked((long)mipWidth * mipHeight) * mipDepth);
                levelBytes = checked((voxels * bitsPerPixel + 7) / 8);
            }
            else
            {
                long blocksWide = Math.Max(1L, ((long)mipWidth + blockWidth - 1) / blockWidth);
                long blocksHigh = Math.Max(1L, ((long)mipHeight + blockHeight - 1) / blockHeight);
                levelBytes = checked(checked(blocksWide * blocksHigh) * mipDepth * bytesPerBlock);
            }

            if (level == 0)
                baseLevel = levelBytes;
            total = checked(total + levelBytes);
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
            mipDepth = Math.Max(1, mipDepth / 2);
        }

        long aligned = AlignUp(total, allocationAlignmentBytes);
        return new VolumeTextureEstimate(
            width, height, depth, format, levels, baseLevel, total, aligned,
            blockWidth, blockHeight, bytesPerBlock,
            "Logical 3D texture payload estimate only. Does not model Xbox 360 Xenos tiled/swizzled volume addressing, slice layout, packed mip tails, pitch, metadata, residency or runtime allocation. Alignment is a configurable planning assumption, not a hardware guarantee.");
    }

    public static RenderTargetEstimate EstimateRenderTarget(
        int width,
        int height,
        int colorBitsPerPixel = 32,
        int depthBitsPerPixel = 32,
        int samples = 1,
        long edramBudgetBytes = NominalEdramBytes)
    {
        ValidateDimensions(width, height);
        if (colorBitsPerPixel < 0 || colorBitsPerPixel > 64 || colorBitsPerPixel % 8 != 0)
            throw new ArgumentOutOfRangeException(nameof(colorBitsPerPixel));
        if (depthBitsPerPixel < 0 || depthBitsPerPixel > 64 || depthBitsPerPixel % 8 != 0)
            throw new ArgumentOutOfRangeException(nameof(depthBitsPerPixel));
        if (colorBitsPerPixel == 0 && depthBitsPerPixel == 0)
            throw new ArgumentException("At least one color or depth format must be specified.");
        if (samples is not (1 or 2 or 4))
            throw new ArgumentOutOfRangeException(nameof(samples), "Use 1x, 2x or 4x sample planning values.");
        if (edramBudgetBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(edramBudgetBytes));

        long pixels = checked((long)width * height);
        long bitsPerPixel = checked((long)(colorBitsPerPixel + depthBitsPerPixel) * samples);
        long bytes = checked((pixels * bitsPerPixel + 7) / 8);

        return new RenderTargetEstimate(
            width, height, colorBitsPerPixel, depthBitsPerPixel, samples,
            bytes, edramBudgetBytes, bytes > edramBudgetBytes,
            "Logical color/depth footprint estimate only. Actual Xenos eDRAM layout, compression, multisample storage, tile allocation, resolve surfaces and hardware packing are not modeled; validate against a legitimate Xbox 360 development toolchain.");
    }

    public sealed record GeometryBufferEstimate(
        int VertexCount,
        int VertexStrideBytes,
        int IndexCount,
        int IndexElementBits,
        long VertexBufferBytes,
        long IndexBufferBytes,
        long LogicalBytes,
        long AlignedAllocationBytes,
        long UnifiedMemoryBudgetBytes,
        bool ExceedsUnifiedMemoryBudget,
        string Qualification);

    /// <summary>
    /// Estimates conventional vertex/index buffer payloads for planning. This is not
    /// a claim about Xenos fetch formats, cache-line layout, tiling or runtime residency.
    /// </summary>
    public static GeometryBufferEstimate EstimateGeometryBuffers(
        int vertexCount,
        int vertexStrideBytes,
        int indexCount,
        int indexElementBits = 16,
        long unifiedMemoryBudgetBytes = NominalUnifiedMemoryBytes,
        int allocationAlignmentBytes = 4096,
        int? maximumReferencedVertexIndex = null)
    {
        if (vertexCount < 1 || vertexCount > 20_000_000)
            throw new ArgumentOutOfRangeException(nameof(vertexCount),
                "Vertex count must be between 1 and 20,000,000.");
        if (vertexStrideBytes is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(vertexStrideBytes),
                "Vertex stride must be between 1 and 4096 bytes.");
        if (indexCount < 1 || indexCount > 120_000_000)
            throw new ArgumentOutOfRangeException(nameof(indexCount),
                "Index count must be between 1 and 120,000,000.");
        if (indexElementBits is not (16 or 32))
            throw new ArgumentOutOfRangeException(nameof(indexElementBits),
                "Index elements must be 16-bit or 32-bit.");
        if (maximumReferencedVertexIndex is int maximumIndex)
        {
            if (maximumIndex < 0 || maximumIndex >= vertexCount)
                throw new ArgumentOutOfRangeException(nameof(maximumReferencedVertexIndex),
                    "The maximum referenced vertex index must be within the vertex array.");
            if (indexElementBits == 16 && maximumIndex > ushort.MaxValue)
                throw new ArgumentException(
                    "A 16-bit index buffer cannot address a referenced vertex index above 65,535.",
                    nameof(maximumReferencedVertexIndex));
        }
        else if (indexElementBits == 16 && vertexCount > ushort.MaxValue + 1)
        {
            throw new ArgumentException(
                "A 16-bit index buffer cannot be proven safe for more than 65,536 vertices without the maximum referenced vertex index.",
                nameof(vertexCount));
        }
        if (unifiedMemoryBudgetBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(unifiedMemoryBudgetBytes));
        if (allocationAlignmentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(allocationAlignmentBytes));

        long vertexBytes = checked((long)vertexCount * vertexStrideBytes);
        long indexBytes = checked((long)indexCount * (indexElementBits / 8));
        long logicalBytes = checked(vertexBytes + indexBytes);
        long alignedBytes = checked(
            AlignUp(vertexBytes, allocationAlignmentBytes) +
            AlignUp(indexBytes, allocationAlignmentBytes));

        return new GeometryBufferEstimate(
            vertexCount, vertexStrideBytes, indexCount, indexElementBits,
            vertexBytes, indexBytes, logicalBytes, alignedBytes,
            unifiedMemoryBudgetBytes, alignedBytes > unifiedMemoryBudgetBytes,
            "Conventional vertex/index payload planning only. The estimate excludes vertex fetch format rules, Xenos cache-line and memory layout, duplicated runtime buffers, animation/skinning buffers, GPU residency and all other title memory. Alignment is configurable and is not a hardware guarantee.");
    }

    public sealed record UnifiedMemoryEstimate(
        long TexturePayloadBytes,
        long GeometryAllocationBytes,
        long OtherReservedBytes,
        long TotalPlannedBytes,
        long BudgetBytes,
        bool ExceedsBudget,
        double BudgetUtilizationPercent,
        string Qualification);

    /// <summary>
    /// Combines logical texture payload and aligned geometry-buffer estimates into a
    /// conservative unified-memory planning view. This is not a measurement of actual
    /// Xbox 360 title memory use or available memory.
    /// </summary>
    public static UnifiedMemoryEstimate EstimateUnifiedMemory(
        long texturePayloadBytes,
        long geometryAllocationBytes,
        long otherReservedBytes = 0,
        long unifiedMemoryBudgetBytes = NominalUnifiedMemoryBytes)
    {
        if (texturePayloadBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(texturePayloadBytes));
        if (geometryAllocationBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(geometryAllocationBytes));
        if (otherReservedBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(otherReservedBytes));
        if (unifiedMemoryBudgetBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(unifiedMemoryBudgetBytes));

        long total = checked(checked(texturePayloadBytes + geometryAllocationBytes) + otherReservedBytes);
        return new UnifiedMemoryEstimate(
            texturePayloadBytes, geometryAllocationBytes, otherReservedBytes,
            total, unifiedMemoryBudgetBytes, total > unifiedMemoryBudgetBytes,
            total * 100d / unifiedMemoryBudgetBytes,
            "Combined planning estimate only. Texture bytes are logical payload estimates; geometry bytes may include assumed allocation alignment. Other title memory (code, audio, animation, render targets, runtime overhead, caches and platform reservations) is not inferred unless explicitly supplied. This is not a Xenos layout, runtime residency or SDK measurement.");
    }

    /// <summary>
    /// Combines the typed outputs of the texture, volume-texture and geometry planners.
    /// Texture payloads remain logical byte counts; geometry uses its aligned allocation.
    /// </summary>
    public static UnifiedMemoryEstimate EstimateUnifiedMemory(
        TextureSetEstimate? textures,
        VolumeTextureSetEstimate? volumeTextures,
        GeometryBufferEstimate? geometry,
        long otherReservedBytes = 0,
        long unifiedMemoryBudgetBytes = NominalUnifiedMemoryBytes)
    {
        if (textures is not null)
            ValidateTextureSetEstimate(textures);

        if (volumeTextures is not null)
            ValidateVolumeTextureSetEstimate(volumeTextures);

        if (geometry is not null)
            ValidateGeometryEstimate(geometry);

        long textureBytes = checked(
            (textures?.TotalLogicalBytes ?? 0) +
            (volumeTextures?.TotalLogicalBytes ?? 0));
        long geometryBytes = geometry?.AlignedAllocationBytes ?? 0;
        return EstimateUnifiedMemory(
            textureBytes, geometryBytes, otherReservedBytes, unifiedMemoryBudgetBytes) with
        {
            Qualification = "Combined typed planner output. 2D and 3D texture values are logical payload estimates; geometry uses its configured aligned allocation estimate. Other title memory must be supplied explicitly. No Xenos tiling, residency or hardware allocation measurement is implied."
        };
    }

    /// <summary>
    /// Chooses a conventional index element width from the highest referenced vertex.
    /// This is a planning helper; it does not encode or validate a platform-specific
    /// Xbox 360 vertex declaration or runtime index buffer.
    /// </summary>
    public static int RecommendIndexElementBits(int vertexCount, int maximumReferencedVertexIndex)
    {
        if (vertexCount is < 1 or > 20_000_000)
            throw new ArgumentOutOfRangeException(nameof(vertexCount),
                "Vertex count must be between 1 and 20,000,000.");
        if (maximumReferencedVertexIndex < 0 || maximumReferencedVertexIndex >= vertexCount)
            throw new ArgumentOutOfRangeException(nameof(maximumReferencedVertexIndex),
                "The maximum referenced vertex index must be within the vertex array.");

        return maximumReferencedVertexIndex <= ushort.MaxValue ? 16 : 32;
    }

    private static void ValidateTextureSetEstimate(TextureSetEstimate estimate)
    {
        if (estimate.Textures is null ||
            estimate.Textures.Count > MaximumTextureRequests ||
            estimate.UnifiedMemoryBudgetBytes <= 0 ||
            estimate.TotalLogicalBytes < 0 ||
            estimate.TotalAlignedBytes < estimate.TotalLogicalBytes ||
            !double.IsFinite(estimate.BudgetUtilizationPercent) ||
            estimate.BudgetUtilizationPercent < 0)
            throw new ArgumentException("The supplied 2D texture-set estimate contains invalid metadata or totals.", nameof(estimate));

        long logicalTotal = 0;
        long alignedTotal = 0;
        foreach (TextureEstimate? item in estimate.Textures)
        {
            if (item is null)
                throw new ArgumentException("The supplied 2D texture-set estimate contains a null entry.", nameof(estimate));
            TextureEstimate expected = EstimateTexture(
                item.Width, item.Height, item.Format, item.MipLevels);
            if (item.BaseLevelBytes != expected.BaseLevelBytes ||
                item.MipChainBytes != expected.MipChainBytes ||
                item.BlockWidth != expected.BlockWidth ||
                item.BlockHeight != expected.BlockHeight ||
                item.BytesPerBlock != expected.BytesPerBlock ||
                item.AlignedAllocationBytes < item.MipChainBytes)
                throw new ArgumentException("The supplied 2D texture-set estimate contains an inconsistent texture entry.", nameof(estimate));
            logicalTotal = checked(logicalTotal + item.MipChainBytes);
            alignedTotal = checked(alignedTotal + item.AlignedAllocationBytes);
        }

        ValidateSetTotals(
            logicalTotal, alignedTotal, estimate.TotalLogicalBytes,
            estimate.TotalAlignedBytes, estimate.UnifiedMemoryBudgetBytes,
            estimate.ExceedsUnifiedMemoryBudget, estimate.BudgetUtilizationPercent,
            "2D texture");
    }

    private static void ValidateVolumeTextureSetEstimate(VolumeTextureSetEstimate estimate)
    {
        if (estimate.Textures is null ||
            estimate.Textures.Count > MaximumTextureRequests ||
            estimate.UnifiedMemoryBudgetBytes <= 0 ||
            estimate.TotalLogicalBytes < 0 ||
            estimate.TotalAlignedBytes < estimate.TotalLogicalBytes ||
            !double.IsFinite(estimate.BudgetUtilizationPercent) ||
            estimate.BudgetUtilizationPercent < 0)
            throw new ArgumentException("The supplied 3D texture-set estimate contains invalid metadata or totals.", nameof(estimate));

        long logicalTotal = 0;
        long alignedTotal = 0;
        foreach (VolumeTextureEstimate? item in estimate.Textures)
        {
            if (item is null)
                throw new ArgumentException("The supplied 3D texture-set estimate contains a null entry.", nameof(estimate));
            VolumeTextureEstimate expected = EstimateVolumeTexture(
                item.Width, item.Height, item.Depth, item.Format, item.MipLevels);
            if (item.BaseLevelBytes != expected.BaseLevelBytes ||
                item.MipChainBytes != expected.MipChainBytes ||
                item.BlockWidth != expected.BlockWidth ||
                item.BlockHeight != expected.BlockHeight ||
                item.BytesPerBlock != expected.BytesPerBlock ||
                item.AlignedAllocationBytes < item.MipChainBytes)
                throw new ArgumentException("The supplied 3D texture-set estimate contains an inconsistent texture entry.", nameof(estimate));
            logicalTotal = checked(logicalTotal + item.MipChainBytes);
            alignedTotal = checked(alignedTotal + item.AlignedAllocationBytes);
        }

        ValidateSetTotals(
            logicalTotal, alignedTotal, estimate.TotalLogicalBytes,
            estimate.TotalAlignedBytes, estimate.UnifiedMemoryBudgetBytes,
            estimate.ExceedsUnifiedMemoryBudget, estimate.BudgetUtilizationPercent,
            "3D texture");
    }

    private static void ValidateSetTotals(
        long calculatedLogical,
        long calculatedAligned,
        long declaredLogical,
        long declaredAligned,
        long budget,
        bool declaredOverBudget,
        double declaredUtilization,
        string description)
    {
        double expectedUtilization = calculatedAligned * 100d / budget;
        double tolerance = Math.Max(1e-9, Math.Abs(expectedUtilization) * 1e-9);
        if (calculatedLogical != declaredLogical ||
            calculatedAligned != declaredAligned ||
            declaredOverBudget != (calculatedAligned > budget) ||
            Math.Abs(declaredUtilization - expectedUtilization) > tolerance)
            throw new ArgumentException(
                $"The supplied {description} set totals, budget status or utilization do not match its entries.");
    }

    private static void ValidateGeometryEstimate(GeometryBufferEstimate estimate)
    {
        if (estimate.VertexCount is < 1 or > 20_000_000 ||
            estimate.VertexStrideBytes is < 1 or > 4096 ||
            estimate.IndexCount is < 1 or > 120_000_000 ||
            estimate.IndexElementBits is not (16 or 32) ||
            estimate.UnifiedMemoryBudgetBytes <= 0)
            throw new ArgumentException("The supplied geometry estimate contains invalid dimensions or metadata.", nameof(estimate));

        long expectedVertexBytes = checked((long)estimate.VertexCount * estimate.VertexStrideBytes);
        long expectedIndexBytes = checked((long)estimate.IndexCount * (estimate.IndexElementBits / 8));
        long expectedLogicalBytes = checked(expectedVertexBytes + expectedIndexBytes);
        if (estimate.VertexBufferBytes != expectedVertexBytes ||
            estimate.IndexBufferBytes != expectedIndexBytes ||
            estimate.LogicalBytes != expectedLogicalBytes ||
            estimate.AlignedAllocationBytes < expectedLogicalBytes ||
            estimate.ExceedsUnifiedMemoryBudget !=
                (estimate.AlignedAllocationBytes > estimate.UnifiedMemoryBudgetBytes))
            throw new ArgumentException("The supplied geometry estimate contains inconsistent byte totals or budget status.", nameof(estimate));
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(width), "Dimension must be between 1 and 16384.");
        if (height is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(height), "Dimension must be between 1 and 16384.");
    }

    private static long AlignUp(long value, int alignment)
    {
        long remainder = value % alignment;
        return remainder == 0 ? value : checked(value + alignment - remainder);
    }
}
