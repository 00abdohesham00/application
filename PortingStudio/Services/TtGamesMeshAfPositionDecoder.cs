using System.Buffers.Binary;
using System.Numerics;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfPositionList(
    string Parser, string ByteOrder, int ListId, uint VertexCount,
    int Stride, long SourceOffset, IReadOnlyList<Vector3> Positions);

public sealed record TtGamesMeshAfPartPositionWindow(
    string Parser, string ByteOrder, int PartIndex, int PositionListId,
    uint FirstVertex, uint VertexCount, IReadOnlyList<Vector3> Positions);

/// <summary>
/// Experimental position-only decoder for the source-derived DX11 and NXG MESH 0xAF
/// layouts. It decodes only semantic position / vec3float and leaves every other
/// attribute, index, topology and coordinate convention untouched.
/// </summary>
public static class TtGamesMeshAfPositionDecoder
{
    public const int MaximumVertexCount = 10_000_000;
    public const long MaximumSourceBytes = 512L * 1024 * 1024;
    private const byte PositionSemantic = 0;
    private const byte Vec3FloatType = 3;

    public static TtGamesMeshAfPositionList DecodeDx11(
        ReadOnlySpan<byte> source,
        TtGamesDx11MeshAfVertexList vertexList,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vertexList);
        return Decode(
            source, vertexList.Id, vertexList.VertexCount, vertexList.Stride,
            vertexList.DataOffset, vertexList.DataLength, vertexList.Attributes,
            bigEndian: false, "LegacyDX11MESHAF", cancellationToken);
    }

    public static TtGamesMeshAfPositionList DecodeNxg(
        ReadOnlySpan<byte> source,
        TtGamesNxgMeshAfVertexList vertexList,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vertexList);
        return Decode(
            source, vertexList.Id, vertexList.VertexCount, vertexList.Stride,
            vertexList.DataOffset, vertexList.DataLength, vertexList.Attributes,
            bigEndian: true, "NXGMESHAF", cancellationToken);
    }

    public static TtGamesMeshAfPartPositionWindow DecodeDx11PartWindow(
        ReadOnlySpan<byte> source,
        TtGamesDx11MeshAfVertexList vertexList,
        int partIndex,
        uint firstVertex,
        uint vertexCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vertexList);
        return DecodePartWindow(
            source, vertexList.Id, vertexList.VertexCount, vertexList.Stride,
            vertexList.DataOffset, vertexList.DataLength, vertexList.Attributes,
            partIndex, firstVertex, vertexCount, bigEndian: false,
            "LegacyDX11MESHAF", cancellationToken);
    }

    public static TtGamesMeshAfPartPositionWindow DecodeNxgPartWindow(
        ReadOnlySpan<byte> source,
        TtGamesNxgMeshAfVertexList vertexList,
        int partIndex,
        uint firstVertex,
        uint vertexCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vertexList);
        return DecodePartWindow(
            source, vertexList.Id, vertexList.VertexCount, vertexList.Stride,
            vertexList.DataOffset, vertexList.DataLength, vertexList.Attributes,
            partIndex, firstVertex, vertexCount, bigEndian: true,
            "NXGMESHAF", cancellationToken);
    }

    private static TtGamesMeshAfPartPositionWindow DecodePartWindow(
        ReadOnlySpan<byte> source,
        int listId,
        uint totalVertexCount,
        int stride,
        long dataOffset,
        long dataLength,
        IReadOnlyList<TtGamesMeshAfVertexAttribute> attributes,
        int partIndex,
        uint firstVertex,
        uint vertexCount,
        bool bigEndian,
        string parser,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"MESH source exceeds the {MaximumSourceBytes:N0}-byte position-decoding limit.");
        if (attributes is null)
            throw new InvalidDataException("Vertex attribute metadata is missing.");
        if (totalVertexCount > MaximumVertexCount)
            throw new InvalidDataException(
                $"Vertex count {totalVertexCount:N0} exceeds the {MaximumVertexCount:N0} position-decoding limit.");
        if (stride <= 0)
            throw new InvalidDataException("Vertex stride must be positive.");

        long expectedLength = checked((long)totalVertexCount * stride);
        if (dataLength != expectedLength)
            throw new InvalidDataException(
                $"Vertex payload length {dataLength:N0} does not equal vertexCount * stride ({expectedLength:N0}).");
        if (dataOffset < 0 || dataOffset > source.Length ||
            dataLength > source.Length - dataOffset)
            throw new InvalidDataException("Vertex payload range is outside the supplied source bytes.");
        if (firstVertex > totalVertexCount || vertexCount > totalVertexCount - firstVertex)
            throw new InvalidDataException(
                $"Part {partIndex} vertex window [{firstVertex}, {firstVertex + (ulong)vertexCount}) exceeds position list {listId} with {totalVertexCount} vertices.");

        TtGamesMeshAfVertexAttribute[] positionAttributes = attributes
            .Where(attribute => attribute.Semantic == PositionSemantic)
            .ToArray();
        if (positionAttributes.Length == 0)
            throw new NotSupportedException("Vertex list has no position semantic.");
        if (positionAttributes.Length != 1)
            throw new InvalidDataException("Vertex list contains more than one position semantic.");

        TtGamesMeshAfVertexAttribute position = positionAttributes[0];
        if (position.Type != Vec3FloatType || position.SizeBytes != 12)
            throw new NotSupportedException(
                $"Position semantic uses unsupported {position.TypeName}; only vec3float is decoded.");
        if ((long)position.Offset + 12 > stride)
            throw new InvalidDataException("Position attribute extends beyond the vertex stride.");

        var decoded = new Vector3[checked((int)vertexCount)];
        int attributeOffset = position.Offset;
        for (int index = 0; index < decoded.Length; index++)
        {
            if ((index & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            long sourceVertex = (long)firstVertex + index;
            int offset = checked((int)(dataOffset + sourceVertex * stride + attributeOffset));
            float x = ReadFloat(source.Slice(offset, 4), bigEndian);
            float y = ReadFloat(source.Slice(offset + 4, 4), bigEndian);
            float z = ReadFloat(source.Slice(offset + 8, 4), bigEndian);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                throw new InvalidDataException(
                    $"Part {partIndex} vertex {sourceVertex} position contains a non-finite component.");
            decoded[index] = new Vector3(x, y, z);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesMeshAfPartPositionWindow(
            parser, bigEndian ? "big" : "little", partIndex,
            listId, firstVertex, vertexCount, decoded);
    }

    public static TtGamesMeshAfPartPositionWindow SlicePart(
        TtGamesMeshAfPositionList decodedPositions,
        int partIndex,
        uint firstVertex,
        uint vertexCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decodedPositions);
        cancellationToken.ThrowIfCancellationRequested();
        if (decodedPositions.Positions is null ||
            decodedPositions.Positions.Count != decodedPositions.VertexCount)
            throw new InvalidDataException("Decoded position count does not match its source vertex-list metadata.");
        if (firstVertex > decodedPositions.VertexCount ||
            vertexCount > decodedPositions.VertexCount - firstVertex)
            throw new InvalidDataException(
                $"Part {partIndex} vertex window [{firstVertex}, {firstVertex + (ulong)vertexCount}) exceeds position list {decodedPositions.ListId} with {decodedPositions.VertexCount} vertices.");

        var positions = new Vector3[checked((int)vertexCount)];
        for (int index = 0; index < positions.Length; index++)
        {
            if ((index & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            positions[index] = decodedPositions.Positions[checked((int)firstVertex + index)];
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesMeshAfPartPositionWindow(
            decodedPositions.Parser, decodedPositions.ByteOrder, partIndex,
            decodedPositions.ListId, firstVertex, vertexCount, positions);
    }

    private static TtGamesMeshAfPositionList Decode(
        ReadOnlySpan<byte> source,
        int listId,
        uint vertexCount,
        int stride,
        long dataOffset,
        long dataLength,
        IReadOnlyList<TtGamesMeshAfVertexAttribute> attributes,
        bool bigEndian,
        string parser,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"MESH source exceeds the {MaximumSourceBytes:N0}-byte position-decoding limit.");
        if (attributes is null)
            throw new InvalidDataException("Vertex attribute metadata is missing.");
        if (vertexCount > MaximumVertexCount)
            throw new InvalidDataException(
                $"Vertex count {vertexCount:N0} exceeds the {MaximumVertexCount:N0} position-decoding limit.");
        if (stride <= 0)
            throw new InvalidDataException("Vertex stride must be positive.");

        long expectedLength = checked((long)vertexCount * stride);
        if (dataLength != expectedLength)
            throw new InvalidDataException(
                $"Vertex payload length {dataLength:N0} does not equal vertexCount * stride ({expectedLength:N0}).");
        if (dataOffset < 0 || dataOffset > source.Length ||
            dataLength > source.Length - dataOffset)
            throw new InvalidDataException("Vertex payload range is outside the supplied source bytes.");

        TtGamesMeshAfVertexAttribute[] positionAttributes = attributes
            .Where(attribute => attribute.Semantic == PositionSemantic)
            .ToArray();
        if (positionAttributes.Length == 0)
            throw new NotSupportedException("Vertex list has no position semantic.");
        if (positionAttributes.Length != 1)
            throw new InvalidDataException("Vertex list contains more than one position semantic.");

        TtGamesMeshAfVertexAttribute position = positionAttributes[0];
        if (position.Type != Vec3FloatType || position.SizeBytes != 12)
            throw new NotSupportedException(
                $"Position semantic uses unsupported {position.TypeName}; only vec3float is decoded.");
        if ((long)position.Offset + 12 > stride)
            throw new InvalidDataException("Position attribute extends beyond the vertex stride.");

        var decoded = new Vector3[checked((int)vertexCount)];
        int attributeOffset = position.Offset;
        for (int vertex = 0; vertex < decoded.Length; vertex++)
        {
            if ((vertex & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            int offset = checked((int)(dataOffset + (long)vertex * stride + attributeOffset));
            float x = ReadFloat(source.Slice(offset, 4), bigEndian);
            float y = ReadFloat(source.Slice(offset + 4, 4), bigEndian);
            float z = ReadFloat(source.Slice(offset + 8, 4), bigEndian);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                throw new InvalidDataException(
                    $"Vertex {vertex} position contains a non-finite component.");
            decoded[vertex] = new Vector3(x, y, z);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesMeshAfPositionList(
            parser, bigEndian ? "big" : "little", listId, vertexCount,
            stride, dataOffset, decoded);
    }

    private static float ReadFloat(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        int bits = bigEndian
            ? BinaryPrimitives.ReadInt32BigEndian(bytes)
            : BinaryPrimitives.ReadInt32LittleEndian(bytes);
        return BitConverter.Int32BitsToSingle(bits);
    }
}
