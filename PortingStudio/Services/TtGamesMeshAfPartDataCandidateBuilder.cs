using System.Numerics;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfPartDataCandidate(
    string Parser,
    int PartIndex,
    int PositionListId,
    int IndexListId,
    uint FirstVertex,
    uint VertexCount,
    IReadOnlyList<Vector3> Positions,
    uint FirstIndex,
    uint IndexCount,
    IReadOnlyList<ushort> RawIndices,
    string ByteOrder,
    string PrimitiveTopology,
    string IndexBaseConvention,
    string CoordinateSystem,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Joins the source-declared part vertex window with its raw index-list draw window.
/// This creates a bounded data candidate, not triangles or an AssetScene mesh.
/// </summary>
public static class TtGamesMeshAfPartDataCandidateBuilder
{
    private static readonly string[] UnresolvedGeometryRules =
    [
        "Primitive topology is unresolved; no triangle-list/strip assumption is applied.",
        "Index base / base-vertex adjustment is unresolved; raw 16-bit values are preserved.",
        "Coordinate system, handedness and scale are unknown; source positions are unchanged.",
        "Only semantic position / vec3float is decoded; all other vertex attributes remain raw."
    ];

    public static TtGamesMeshAfPartDataCandidate BuildDx11(
        ReadOnlySpan<byte> source,
        TtGamesDx11MeshAfSummary summary,
        TtGamesDx11MeshAfPart part,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(part);
        cancellationToken.ThrowIfCancellationRequested();

        var positionLists = new List<TtGamesDx11MeshAfVertexList>();
        foreach (int id in part.VertexListIds.Distinct())
        {
            TtGamesDx11MeshAfVertexList list = summary.VertexLists.SingleOrDefault(
                item => item.Id == id)
                ?? throw new InvalidDataException(
                    $"DX11 part {part.Index} references missing vertex list {id}.");
            if (list.Attributes.Any(attribute => attribute.Semantic == 0))
                positionLists.Add(list);
        }

        if (positionLists.Count == 0)
            throw new NotSupportedException(
                $"DX11 part {part.Index} has no referenced position-semantic vertex list.");
        if (positionLists.Count != 1)
            throw new NotSupportedException(
                $"DX11 part {part.Index} references {positionLists.Count} position-semantic lists; the position stream is ambiguous.");

        TtGamesDx11MeshAfVertexList positionList = positionLists[0];
        TtGamesMeshAfPositionList decodedPositions =
            TtGamesMeshAfPositionDecoder.DecodeDx11(source, positionList, cancellationToken);
        TtGamesMeshAfPartPositionWindow positionWindow =
            TtGamesMeshAfPositionDecoder.SlicePart(
                decodedPositions, part.Index, part.VertexOffset, part.VertexCount,
                cancellationToken);
        TtGamesMeshAfPartIndexWindow indexWindow =
            TtGamesMeshAfIndexDecoder.DecodeDx11PartWindow(
                source, summary, part, cancellationToken);

        return new TtGamesMeshAfPartDataCandidate(
            "LegacyDX11MESHAF", part.Index, positionList.Id,
            indexWindow.IndexListId, positionWindow.FirstVertex,
            positionWindow.VertexCount, positionWindow.Positions,
            indexWindow.FirstIndex, indexWindow.IndexCount, indexWindow.RawIndices,
            "little", "unresolved", "unresolved", "unknown",
            UnresolvedGeometryRules);
    }

    public static TtGamesMeshAfPartDataCandidate BuildNxg(
        ReadOnlySpan<byte> source,
        TtGamesNxgMeshAfSummary summary,
        TtGamesNxgMeshAfPart part,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(part);
        cancellationToken.ThrowIfCancellationRequested();

        var positionCandidates = new List<(TtGamesNxgMeshAfVertexListReference Reference,
            TtGamesNxgMeshAfVertexList List)>();
        foreach (TtGamesNxgMeshAfVertexListReference reference in part.VertexLists)
        {
            TtGamesNxgMeshAfVertexList list = summary.VertexLists.SingleOrDefault(
                item => item.Id == reference.Id)
                ?? throw new InvalidDataException(
                    $"NXG part {part.Index} references missing vertex list {reference.Id}.");
            if (list.Attributes.Any(attribute => attribute.Semantic == 0))
                positionCandidates.Add((reference, list));
        }

        if (positionCandidates.Count == 0)
            throw new NotSupportedException(
                $"NXG part {part.Index} has no referenced position-semantic vertex list.");
        if (positionCandidates.Count != 1)
            throw new NotSupportedException(
                $"NXG part {part.Index} references {positionCandidates.Count} position-semantic lists; the position stream is ambiguous.");

        (TtGamesNxgMeshAfVertexListReference positionReference,
            TtGamesNxgMeshAfVertexList positionList) = positionCandidates[0];
        TtGamesMeshAfPositionList decodedPositions =
            TtGamesMeshAfPositionDecoder.DecodeNxg(source, positionList, cancellationToken);
        TtGamesMeshAfPartPositionWindow positionWindow =
            TtGamesMeshAfPositionDecoder.SlicePart(
                decodedPositions, part.Index, positionReference.EffectiveVertexOffset,
                part.VertexCount, cancellationToken);
        TtGamesMeshAfPartIndexWindow indexWindow =
            TtGamesMeshAfIndexDecoder.DecodeNxgPartWindow(
                source, summary, part, cancellationToken);

        return new TtGamesMeshAfPartDataCandidate(
            "NXGMESHAF", part.Index, positionList.Id,
            indexWindow.IndexListId, positionWindow.FirstVertex,
            positionWindow.VertexCount, positionWindow.Positions,
            indexWindow.FirstIndex, indexWindow.IndexCount, indexWindow.RawIndices,
            "big", "unresolved", "unresolved", "unknown",
            UnresolvedGeometryRules);
    }
}
