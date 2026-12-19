namespace PortingStudio.Services;

public sealed record Xbox360PackedMipTailStorageAuditReport(
    bool IsAssessable,
    bool HasPackedMipLevels,
    long DeclaredMipRegionBytes,
    long RequiredAddressUpperBoundBytes,
    bool DeclaredRegionCoversAddressUpperBound,
    Xbox360PackedMipTailPlan Plan,
    Xbox360PackedMipTailExtentReport Extent,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Combines packed-mip coordinate planning and conservative Xenos address-extent
/// calculation to screen a caller-declared mip region. It does not serialize
/// packed mip payloads or certify an official hardware allocation.
/// </summary>
public sealed class Xbox360PackedMipTailStorageAuditor
{
    public const long MaximumDeclaredRegionBytes = 512L * 1024 * 1024;

    private readonly Xbox360PackedMipTailPlanner _planner;
    private readonly Xbox360PackedMipTailExtentCalculator _extentCalculator;

    public Xbox360PackedMipTailStorageAuditor(
        Xbox360PackedMipTailPlanner? planner = null,
        Xbox360PackedMipTailExtentCalculator? extentCalculator = null)
    {
        _planner = planner ?? new Xbox360PackedMipTailPlanner();
        _extentCalculator = extentCalculator ?? new Xbox360PackedMipTailExtentCalculator();
    }

    public Xbox360PackedMipTailStorageAuditReport Audit(
        Xbox360TextureResourceDimension dimension,
        int width,
        int height,
        int depth,
        Xbox360TextureResourceFormat format,
        int maximumMipLevel,
        long declaredMipRegionBytes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (declaredMipRegionBytes < 0 ||
            declaredMipRegionBytes > MaximumDeclaredRegionBytes)
            throw new ArgumentOutOfRangeException(
                nameof(declaredMipRegionBytes),
                $"Declared mip region must be between zero and {MaximumDeclaredRegionBytes} bytes.");

        Xbox360PackedMipTailPlan plan = _planner.Plan(
            dimension, width, height, depth, format, maximumMipLevel,
            cancellationToken);
        Xbox360PackedMipTailExtentReport extent = _extentCalculator.Calculate(
            plan, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (!extent.IsAssessable)
        {
            return new(
                false, extent.HasPackedMipLevels,
                declaredMipRegionBytes, 0, false,
                plan, extent, extent.Warnings);
        }

        if (!extent.HasPackedMipLevels)
        {
            var warnings = declaredMipRegionBytes == 0
                ? Array.Empty<string>()
                : new[] { "The selected mip range contains no packed levels, but a packed-mip region was declared." };
            return new(
                true, false, declaredMipRegionBytes, 0,
                declaredMipRegionBytes == 0,
                plan, extent, warnings);
        }

        long requiredBytes = extent.ConservativeAddressUpperBoundBytes;
        bool covered = declaredMipRegionBytes >= requiredBytes;
        IReadOnlyList<string> resultWarnings = covered
            ? Array.Empty<string>()
            : new[]
            {
                $"Declared packed-mip region contains {declaredMipRegionBytes} bytes, below the conservative Xenos tiled-address upper bound of {requiredBytes} bytes. This is a screening warning, not proof that a native allocation is undersized."
            };

        return new(
            true, true, declaredMipRegionBytes,
            requiredBytes, covered, plan, extent, resultWarnings);
    }
}
