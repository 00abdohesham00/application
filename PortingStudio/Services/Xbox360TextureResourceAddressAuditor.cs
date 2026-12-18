namespace PortingStudio.Services;

public sealed record Xbox360TextureSubresourceAddressAudit(
    int MipLevel,
    int ArraySlice,
    bool IsAssessable,
    long ConservativeAddressUpperBoundBytes,
    long DeclaredDataBytes,
    bool DeclaredRangeCoversConservativeUpperBound,
    string? Limitation);

public sealed record Xbox360TextureResourceAddressAuditReport(
    bool LayoutIsStructurallyValid,
    bool AllSubresourcesAssessable,
    bool AllDeclaredRangesCoverConservativeUpperBounds,
    IReadOnlyList<Xbox360TextureSubresourceAddressAudit> Subresources,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Audits explicit subresource byte ranges against the address upper bounds
/// produced by the Xenos tiled address functions. This is a conservative
/// emulator-reference check, not a certified GPU allocation calculation.
/// </summary>
public sealed class Xbox360TextureResourceAddressAuditor
{
    private readonly Xbox360TextureResourceLayoutReader _reader;

    public Xbox360TextureResourceAddressAuditor(
        Xbox360TextureResourceLayoutReader? reader = null)
    {
        _reader = reader ?? new Xbox360TextureResourceLayoutReader();
    }

    public Xbox360TextureResourceAddressAuditReport Audit(
        Xbox360TextureResourceLayout layout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        cancellationToken.ThrowIfCancellationRequested();

        Xbox360TextureResourceLayoutValidation validation =
            _reader.Validate(layout, cancellationToken);
        if (!validation.IsValid)
        {
            return new(
                false, false, false,
                Array.Empty<Xbox360TextureSubresourceAddressAudit>(),
                validation.Errors,
                Array.Empty<string>());
        }

        Xbox360TextureResourceFormatGeometry geometry =
            Xbox360TextureResourceLayoutReader.GetGeometry(layout.Format);
        var results = new List<Xbox360TextureSubresourceAddressAudit>(layout.Subresources.Count);
        var warnings = new List<string>();

        foreach (Xbox360TextureResourceSubresource subresource in layout.Subresources
                     .OrderBy(item => item.MipLevel)
                     .ThenBy(item => item.ArraySlice))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (layout.Dimension == Xbox360TextureResourceDimension.Texture1D)
            {
                const string limitation =
                    "The current Xenos tiled-address reference calculator does not assess 1D resources.";
                results.Add(new(
                    subresource.MipLevel, subresource.ArraySlice,
                    false, 0, subresource.DataLength, false, limitation));
                warnings.Add($"Mip {subresource.MipLevel}, slice {subresource.ArraySlice}: {limitation}");
                continue;
            }

            long requiredBytes;
            try
            {
                if (layout.Dimension == Xbox360TextureResourceDimension.Texture3D)
                {
                    int alignedHeight = AlignUp(subresource.HeightInBlocks, 32);
                    requiredBytes = Xbox360TextureAddressExtentCalculator.Calculate3DUpperBound(
                        subresource.WidthInBlocks,
                        subresource.HeightInBlocks,
                        subresource.DepthInBlocks,
                        subresource.PitchInBlocks,
                        alignedHeight,
                        geometry.BytesPerBlock);
                }
                else
                {
                    requiredBytes = Xbox360TextureAddressExtentCalculator.Calculate2DUpperBound(
                        subresource.WidthInBlocks,
                        subresource.HeightInBlocks,
                        subresource.PitchInBlocks,
                        geometry.BytesPerBlock);
                }
            }
            catch (ArgumentException ex)
            {
                string limitation = "The subresource metadata is outside the address calculator's supported bounds: " + ex.Message;
                results.Add(new(
                    subresource.MipLevel, subresource.ArraySlice,
                    false, 0, subresource.DataLength, false, limitation));
                warnings.Add($"Mip {subresource.MipLevel}, slice {subresource.ArraySlice}: {limitation}");
                continue;
            }
            catch (OverflowException)
            {
                const string limitation = "The calculated tiled address extent overflowed the supported integer range.";
                results.Add(new(
                    subresource.MipLevel, subresource.ArraySlice,
                    false, 0, subresource.DataLength, false, limitation));
                warnings.Add($"Mip {subresource.MipLevel}, slice {subresource.ArraySlice}: {limitation}");
                continue;
            }

            bool covered = subresource.DataLength >= requiredBytes;
            results.Add(new(
                subresource.MipLevel, subresource.ArraySlice,
                true, requiredBytes, subresource.DataLength, covered, null));

            if (!covered)
            {
                warnings.Add(
                    $"Mip {subresource.MipLevel}, slice {subresource.ArraySlice} declares " +
                    $"{subresource.DataLength} bytes, below the conservative reference tiled-address upper bound " +
                    $"of {requiredBytes} bytes. This is a screening warning, not proof that a native allocation is undersized.");
            }
        }

        bool allAssessable = results.All(item => item.IsAssessable);
        bool allCovered = allAssessable &&
            results.All(item => item.DeclaredRangeCoversConservativeUpperBound);
        return new(
            true, allAssessable, allCovered,
            results.AsReadOnly(),
            Array.Empty<string>(),
            warnings.AsReadOnly());
    }

    private static int AlignUp(int value, int alignment) =>
        checked((value + alignment - 1) / alignment * alignment);
}
