namespace PortingStudio.Services;

public sealed record TtGamesMeshAfTriangleIndexInterpretation(
    string IndexBaseConvention,
    IReadOnlyList<int> LocalVertexIndices);

public sealed record TtGamesMeshAfTriangleIndexCandidateSummary(
    int PartIndex,
    uint TriangleCount,
    string TopologyAssumption,
    IReadOnlyList<TtGamesMeshAfTriangleIndexInterpretation> Interpretations,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Creates provisional local-index mappings for a triangle-list preview from a
/// bounded DX11/NXG part candidate. Competing base-vertex interpretations are
/// preserved; no topology or source convention is asserted as correct.
/// </summary>
public static class TtGamesMeshAfTriangleIndexCandidateBuilder
{
    public const int MaximumIndexCount = 5_000_000;

    private static readonly string[] Limitations =
    [
        "Triangle-list topology is a preview assumption, not established source metadata.",
        "Part-local and source-vertex-window index bases are competing hypotheses; neither is selected as correct.",
        "0xFFFF suppresses triangle candidates because primitive-restart semantics are unresolved.",
        "Positions remain in source coordinates; no handedness, axis, scale, transform, normals, UVs or materials are inferred.",
        "These mappings are not validated retail geometry and are not an Xbox 360-ready mesh."
    ];

    public static TtGamesMeshAfTriangleIndexCandidateSummary Analyze(
        TtGamesMeshAfPartDataCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        cancellationToken.ThrowIfCancellationRequested();

        if (candidate.RawIndices is null || candidate.Positions is null)
            throw new InvalidDataException("Part candidate is missing its positions or raw indices.");
        if (candidate.RawIndices.Count != candidate.IndexCount)
            throw new InvalidDataException("Raw index count does not match the part's declared index count.");
        if (candidate.Positions.Count != candidate.VertexCount)
            throw new InvalidDataException("Position count does not match the part's declared vertex count.");
        if (candidate.IndexCount > MaximumIndexCount)
            throw new InvalidDataException(
                $"Triangle candidate index count exceeds the {MaximumIndexCount:N0}-value limit.");

        var interpretations = new List<TtGamesMeshAfTriangleIndexInterpretation>(2);
        var warnings = new List<string>();
        if (candidate.IndexCount < 3 || candidate.IndexCount % 3 != 0)
        {
            warnings.Add("No triangle-list candidate was produced because the index count is below three or is not divisible by three.");
            return CreateSummary();
        }

        ulong sourceWindowEnd = (ulong)candidate.FirstVertex + candidate.VertexCount;
        bool partLocalFits = true;
        bool sourceWindowFits = true;

        for (int index = 0; index < candidate.RawIndices.Count; index++)
        {
            if ((index & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            ushort value = candidate.RawIndices[index];
            if (value == TtGamesMeshAfIndexValueDiagnostics.PotentialRestartValue)
            {
                warnings.Add("No triangle-list candidate was produced because the index window contains 0xFFFF; restart handling is unresolved.");
                return CreateSummary();
            }

            if (value >= candidate.VertexCount)
                partLocalFits = false;
            if (value < candidate.FirstVertex || (ulong)value >= sourceWindowEnd)
                sourceWindowFits = false;

            if (!partLocalFits && !sourceWindowFits)
                break;
        }

        if (partLocalFits)
        {
            var mapped = new int[candidate.RawIndices.Count];
            for (int index = 0; index < mapped.Length; index++)
            {
                if ((index & 0xFFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                mapped[index] = candidate.RawIndices[index];
            }
            interpretations.Add(new TtGamesMeshAfTriangleIndexInterpretation(
                "part-local", mapped));
        }

        if (sourceWindowFits)
        {
            var mapped = new int[candidate.RawIndices.Count];
            for (int index = 0; index < mapped.Length; index++)
            {
                if ((index & 0xFFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                mapped[index] = checked((int)(candidate.RawIndices[index] - candidate.FirstVertex));
            }

            if (interpretations.Count == 0)
            {
                interpretations.Add(new TtGamesMeshAfTriangleIndexInterpretation(
                    "source-vertex-window", mapped));
            }
            else if (!interpretations[0].LocalVertexIndices.SequenceEqual(mapped))
            {
                interpretations.Add(new TtGamesMeshAfTriangleIndexInterpretation(
                    "source-vertex-window", mapped));
            }
            else
            {
                interpretations[0] = interpretations[0] with
                {
                    IndexBaseConvention = "equivalent-part-local-and-source-window"
                };
            }
        }

        if (interpretations.Count == 0)
            warnings.Add("No triangle-list candidate was produced because at least one index falls outside both candidate vertex windows.");

        cancellationToken.ThrowIfCancellationRequested();
        return CreateSummary();

        TtGamesMeshAfTriangleIndexCandidateSummary CreateSummary() =>
            new(candidate.PartIndex, candidate.IndexCount / 3, "triangle-list-assumption",
                interpretations.AsReadOnly(), warnings.AsReadOnly(), Limitations);
    }
}
