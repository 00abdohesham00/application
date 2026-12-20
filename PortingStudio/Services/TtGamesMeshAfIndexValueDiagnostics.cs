namespace PortingStudio.Services;

public sealed record TtGamesMeshAfIndexValueDiagnosticSummary(
    int PartIndex,
    int IndexListId,
    uint FirstIndex,
    uint IndexCount,
    uint FirstVertex,
    uint VertexCount,
    uint? MinimumNonRestartValue,
    uint? MaximumNonRestartValue,
    uint PotentialRestartValueCount,
    uint ValuesWithinPartLocalRange,
    uint ValuesWithinSourceVertexWindow,
    uint ValuesOutsideBothCandidateRanges,
    uint IndexCountModuloThree,
    string Interpretation);

/// <summary>
/// Reports range evidence for raw 16-bit indices without changing them or asserting
/// topology, primitive-restart semantics, or an index-base convention.
/// </summary>
public static class TtGamesMeshAfIndexValueDiagnostics
{
    public const ushort PotentialRestartValue = ushort.MaxValue;

    public static TtGamesMeshAfIndexValueDiagnosticSummary Analyze(
        TtGamesMeshAfPartDataCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        cancellationToken.ThrowIfCancellationRequested();

        if (candidate.RawIndices.Count != candidate.IndexCount)
            throw new InvalidDataException(
                $"Part {candidate.PartIndex} raw index count does not match its declared index count.");
        if ((ulong)candidate.FirstVertex + candidate.VertexCount > uint.MaxValue)
            throw new InvalidDataException(
                $"Part {candidate.PartIndex} source vertex window overflows the supported range.");

        uint? minimum = null;
        uint? maximum = null;
        uint potentialRestartCount = 0;
        uint localRangeCount = 0;
        uint sourceWindowCount = 0;
        uint outsideBothCount = 0;
        ulong sourceWindowEnd = (ulong)candidate.FirstVertex + candidate.VertexCount;

        for (int index = 0; index < candidate.RawIndices.Count; index++)
        {
            if ((index & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            ushort value = candidate.RawIndices[index];
            if (value == PotentialRestartValue)
            {
                potentialRestartCount++;
                continue;
            }

            uint numericValue = value;
            minimum = minimum is null ? numericValue : Math.Min(minimum.Value, numericValue);
            maximum = maximum is null ? numericValue : Math.Max(maximum.Value, numericValue);

            bool isPartLocal = numericValue < candidate.VertexCount;
            bool isSourceWindow = numericValue >= candidate.FirstVertex &&
                (ulong)numericValue < sourceWindowEnd;
            if (isPartLocal) localRangeCount++;
            if (isSourceWindow) sourceWindowCount++;
            if (!isPartLocal && !isSourceWindow) outsideBothCount++;
        }

        uint nonRestartCount = checked(candidate.IndexCount - potentialRestartCount);
        string interpretation;
        if (nonRestartCount == 0)
            interpretation = "no-non-restart-values";
        else if (localRangeCount == nonRestartCount && sourceWindowCount == nonRestartCount)
            interpretation = "both-local-and-source-window-candidates";
        else if (localRangeCount == nonRestartCount)
            interpretation = "part-local-range-candidate";
        else if (sourceWindowCount == nonRestartCount)
            interpretation = "source-window-range-candidate";
        else
            interpretation = "mixed-or-unresolved";

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesMeshAfIndexValueDiagnosticSummary(
            candidate.PartIndex, candidate.IndexListId, candidate.FirstIndex,
            candidate.IndexCount, candidate.FirstVertex, candidate.VertexCount,
            minimum, maximum, potentialRestartCount, localRangeCount,
            sourceWindowCount, outsideBothCount, candidate.IndexCount % 3,
            interpretation);
    }
}
