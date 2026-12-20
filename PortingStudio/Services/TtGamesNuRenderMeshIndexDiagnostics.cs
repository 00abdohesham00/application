using System.Buffers.Binary;
namespace PortingStudio.Services;
public sealed record TtGamesNuIndexInterpretation(
    int BufferIndex, int ElementSize, string ByteOrder, long CandidateByteLength,
    bool FitsDeclaredOuterBlock, bool ReadsBeyondProvisionalExtent,
    uint DecodedCount, uint InRangeCount, uint OutOfRangeCount,
    uint? MinimumIndex, uint? MaximumIndex, uint? FirstOutOfRangeValue,
    int? FirstOutOfRangeElement, IReadOnlyList<uint> SampleValues, string Caveat);
/// <summary>Reports bounded 16/32-bit and big/little-endian index hypotheses without selecting one.</summary>
public static class TtGamesNuRenderMeshIndexDiagnostics
{
    public const int MaximumDiagnosticIndices = 250_000;

    public static IReadOnlyList<TtGamesNuIndexInterpretation> Analyze(
        ReadOnlySpan<byte> source, TtGamesNuRenderMeshBlockSummary block,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        cancellationToken.ThrowIfCancellationRequested();
        var indices = block.IndexBuffers.Where(x => x.DeclaredSize != 0 && x.IndexCount != 0).ToArray();
        var vertices = block.VertexBuffers.Where(x => x.DeclaredSize != 0 && x.VertexCount != 0).ToArray();
        if (indices.Length != 1 || vertices.Length != 1) return Array.Empty<TtGamesNuIndexInterpretation>();
        var index = indices[0];
        uint vertexCount = vertices[0].VertexCount;
        if (index.IndexCount > TtGamesNuRenderMeshBlockReader.MaximumIndexCount)
            throw new InvalidDataException("Index count exceeds the NuRenderMesh diagnostic safety limit.");
        long blockEnd = checked(block.MarkerOffset + block.OuterBlockSize);
        if (block.MarkerOffset < 0 || blockEnd > source.Length ||
            index.DataOffset < block.MarkerOffset || index.DataOffset > blockEnd)
            throw new InvalidDataException("Index diagnostic range is outside the bounded MESH block.");
        var results = new List<TtGamesNuIndexInterpretation>(4);
        foreach (int width in new[] { 2, 4 })
        foreach (bool bigEndian in new[] { true, false })
        {
            cancellationToken.ThrowIfCancellationRequested();
            long byteLength = checked((long)index.IndexCount * width);
            bool fits = byteLength <= blockEnd - index.DataOffset;
            string order = bigEndian ? "big-endian" : "little-endian";
            if (!fits)
            {
                results.Add(new(index.Index, width, order, byteLength, false,
                    byteLength > index.DataLength, 0, 0, 0, null, null, null, null,
                    Array.Empty<uint>(),
                    "Candidate payload exceeds the provisional outer MESH boundary; no bytes were decoded."));
                continue;
            }
            if (index.IndexCount > MaximumDiagnosticIndices)
            {
                results.Add(new(index.Index, width, order, byteLength, true,
                    byteLength > index.DataLength, 0, 0, 0, null, null, null, null,
                    Array.Empty<uint>(),
                    $"Candidate payload fits the provisional outer block, but {index.IndexCount:N0} indices exceed the {MaximumDiagnosticIndices:N0}-element diagnostic limit; no bytes were decoded."));
                continue;
            }
            uint inside = 0, outside = 0;
            uint? min = null, max = null, firstBad = null;
            int? firstBadElement = null;
            var sampleValues = new List<uint>(Math.Min(16, checked((int)index.IndexCount)));
            int offset = checked((int)index.DataOffset);
            for (uint i = 0; i < index.IndexCount; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                int at = checked(offset + (int)(i * (uint)width));
                ReadOnlySpan<byte> bytes = source.Slice(at, width);
                uint value = width == 2
                    ? (bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes))
                    : (bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes));
                min = min is null ? value : Math.Min(min.Value, value);
                max = max is null ? value : Math.Max(max.Value, value);
                if (sampleValues.Count < 16) sampleValues.Add(value);
                if (value < vertexCount) inside++;
                else { outside++; if (firstBadElement is null) { firstBadElement = checked((int)i); firstBad = value; } }
            }
            results.Add(new(index.Index, width, order, byteLength, true,
                byteLength > index.DataLength, index.IndexCount, inside, outside, min, max,
                firstBad, firstBadElement, sampleValues.AsReadOnly(),
                "Range fit and index-range statistics are not proof. Restart-index semantics, draw offsets, topology and retail-game correspondence remain unknown."));
        }
        return results.AsReadOnly();
    }
}