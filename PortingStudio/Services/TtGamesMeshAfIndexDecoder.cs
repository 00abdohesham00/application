using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfDecodedIndexList(
    string Parser, string ByteOrder, int ListId, uint IndexCount,
    long SourceOffset, IReadOnlyList<ushort> Indices);

public sealed record TtGamesMeshAfPartIndexWindow(
    string Parser, string ByteOrder, int PartIndex, int IndexListId,
    uint FirstIndex, uint IndexCount, uint VertexOffsetHint, uint VertexCount,
    IReadOnlyList<ushort> RawIndices);

/// <summary>
/// Decodes raw 16-bit MESH 0xAF index values using the source-specific community
/// extractor byte order. It does not infer triangle topology or base-vertex rules.
/// </summary>
public static class TtGamesMeshAfIndexDecoder
{
    public const long MaximumSourceBytes = 512L * 1024 * 1024;
    public const int MaximumIndexCount = 100_000_000;

    public static TtGamesMeshAfDecodedIndexList DecodeDx11(
        ReadOnlySpan<byte> source,
        TtGamesDx11MeshAfIndexList indexList,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(indexList);
        return Decode(source, indexList.Id, indexList.IndexCount,
            indexList.DataOffset, indexList.DataLength, bigEndian: false,
            "LegacyDX11MESHAF", cancellationToken);
    }

    public static TtGamesMeshAfDecodedIndexList DecodeNxg(
        ReadOnlySpan<byte> source,
        TtGamesNxgMeshAfIndexList indexList,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(indexList);
        return Decode(source, indexList.Id, indexList.IndexCount,
            indexList.DataOffset, indexList.DataLength, bigEndian: true,
            "NXGMESHAF", cancellationToken);
    }

    public static TtGamesMeshAfPartIndexWindow DecodeDx11PartWindow(
        ReadOnlySpan<byte> source,
        TtGamesDx11MeshAfSummary summary,
        TtGamesDx11MeshAfPart part,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(part);
        TtGamesDx11MeshAfIndexList indexList = summary.IndexLists.SingleOrDefault(
            item => item.Id == part.IndexListId)
            ?? throw new InvalidDataException(
                $"DX11 part {part.Index} references missing index list {part.IndexListId}.");
        ushort[] values = DecodePartRange(
            source, indexList.IndexCount, indexList.DataOffset, indexList.DataLength,
            part.IndexOffset, part.IndexCount, bigEndian: false, cancellationToken);
        return new TtGamesMeshAfPartIndexWindow(
            "LegacyDX11MESHAF", "little", part.Index, part.IndexListId,
            part.IndexOffset, part.IndexCount, part.VertexOffset, part.VertexCount, values);
    }

    public static TtGamesMeshAfPartIndexWindow DecodeDx11PartWindow(
        Stream source,
        long sourceLength,
        TtGamesDx11MeshAfSummary summary,
        TtGamesDx11MeshAfPart part,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(part);
        TtGamesDx11MeshAfIndexList indexList = summary.IndexLists.SingleOrDefault(
            item => item.Id == part.IndexListId)
            ?? throw new InvalidDataException(
                $"DX11 part {part.Index} references missing index list {part.IndexListId}.");
        ushort[] values = DecodePartRange(
            source, sourceLength, indexList.IndexCount, indexList.DataOffset,
            indexList.DataLength, part.IndexOffset, part.IndexCount,
            bigEndian: false, cancellationToken);
        return new TtGamesMeshAfPartIndexWindow(
            "LegacyDX11MESHAF", "little", part.Index, part.IndexListId,
            part.IndexOffset, part.IndexCount, part.VertexOffset, part.VertexCount, values);
    }

    public static TtGamesMeshAfPartIndexWindow DecodeNxgPartWindow(
        ReadOnlySpan<byte> source,
        TtGamesNxgMeshAfSummary summary,
        TtGamesNxgMeshAfPart part,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(part);
        TtGamesNxgMeshAfIndexList indexList = summary.IndexLists.SingleOrDefault(
            item => item.Id == part.IndexListId)
            ?? throw new InvalidDataException(
                $"NXG part {part.Index} references missing index list {part.IndexListId}.");
        ushort[] values = DecodePartRange(
            source, indexList.IndexCount, indexList.DataOffset, indexList.DataLength,
            part.IndexOffset, part.IndexCount, bigEndian: true, cancellationToken);
        return new TtGamesMeshAfPartIndexWindow(
            "NXGMESHAF", "big", part.Index, part.IndexListId,
            part.IndexOffset, part.IndexCount, part.PartVertexOffset, part.VertexCount, values);
    }

    private static TtGamesMeshAfDecodedIndexList Decode(
        ReadOnlySpan<byte> source,
        int listId,
        uint indexCount,
        long dataOffset,
        long dataLength,
        bool bigEndian,
        string parser,
        CancellationToken cancellationToken)
    {
        ushort[] decoded = DecodePartRange(
            source, indexCount, dataOffset, dataLength, 0, indexCount,
            bigEndian, cancellationToken);
        return new TtGamesMeshAfDecodedIndexList(
            parser, bigEndian ? "big" : "little", listId,
            indexCount, dataOffset, decoded);
    }

    public static TtGamesMeshAfPartIndexWindow DecodeNxgPartWindow(
        Stream source,
        long sourceLength,
        TtGamesNxgMeshAfSummary summary,
        TtGamesNxgMeshAfPart part,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(part);
        TtGamesNxgMeshAfIndexList indexList = summary.IndexLists.SingleOrDefault(
            item => item.Id == part.IndexListId)
            ?? throw new InvalidDataException(
                $"NXG part {part.Index} references missing index list {part.IndexListId}.");
        ushort[] values = DecodePartRange(
            source, sourceLength, indexList.IndexCount, indexList.DataOffset,
            indexList.DataLength, part.IndexOffset, part.IndexCount,
            bigEndian: true, cancellationToken);
        return new TtGamesMeshAfPartIndexWindow(
            "NXGMESHAF", "big", part.Index, part.IndexListId,
            part.IndexOffset, part.IndexCount, part.PartVertexOffset, part.VertexCount, values);
    }

    private static ushort[] DecodePartRange(
        Stream source,
        long sourceLength,
        uint totalIndexCount,
        long listDataOffset,
        long listDataLength,
        uint firstIndex,
        uint windowIndexCount,
        bool bigEndian,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!source.CanRead || !source.CanSeek)
            throw new NotSupportedException("Streaming index decoding requires a readable, seekable source.");
        if (source.Length != sourceLength)
            throw new InvalidDataException("Streaming index source length does not match the supplied length.");
        if (sourceLength > MaximumSourceBytes)
            throw new InvalidDataException(
                $"MESH source exceeds the {MaximumSourceBytes:N0}-byte index-decoding limit.");
        if (totalIndexCount > MaximumIndexCount)
            throw new InvalidDataException(
                $"Index count {totalIndexCount:N0} exceeds the {MaximumIndexCount:N0} decode limit.");
        long expectedListLength = checked((long)totalIndexCount * 2);
        if (listDataLength != expectedListLength)
            throw new InvalidDataException(
                $"Index-list payload length {listDataLength:N0} does not equal indexCount * 2 ({expectedListLength:N0}).");
        if (listDataOffset < 0 || listDataOffset > sourceLength ||
            listDataLength > sourceLength - listDataOffset)
            throw new InvalidDataException("Index-list payload range is outside the supplied source bytes.");
        if (firstIndex > totalIndexCount || windowIndexCount > totalIndexCount - firstIndex)
            throw new InvalidDataException(
                $"Part index window [{firstIndex}, {firstIndex + (ulong)windowIndexCount}) exceeds the {totalIndexCount}-index list.");
        if (windowIndexCount > MaximumIndexCount)
            throw new InvalidDataException(
                $"Part index count {windowIndexCount:N0} exceeds the {MaximumIndexCount:N0} decode limit.");

        long windowOffset = checked(listDataOffset + (long)firstIndex * 2);
        long windowLength = checked((long)windowIndexCount * 2);
        byte[] rawBytes = new byte[checked((int)windowLength)];
        source.Position = windowOffset;
        int readOffset = 0;
        while (readOffset < rawBytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(
                rawBytes, readOffset, Math.Min(128 * 1024, rawBytes.Length - readOffset));
            if (read == 0)
                throw new EndOfStreamException("Source ended while reading a bounded MESH index window.");
            readOffset += read;
        }

        var decoded = new ushort[checked((int)windowIndexCount)];
        for (int index = 0; index < decoded.Length; index++)
        {
            if ((index & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> value = rawBytes.AsSpan(index * 2, 2);
            decoded[index] = bigEndian
                ? BinaryPrimitives.ReadUInt16BigEndian(value)
                : BinaryPrimitives.ReadUInt16LittleEndian(value);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return decoded;
    }

    private static ushort[] DecodePartRange(
        ReadOnlySpan<byte> source,
        uint totalIndexCount,
        long listDataOffset,
        long listDataLength,
        uint firstIndex,
        uint windowIndexCount,
        bool bigEndian,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"MESH source exceeds the {MaximumSourceBytes:N0}-byte index-decoding limit.");
        if (totalIndexCount > MaximumIndexCount)
            throw new InvalidDataException(
                $"Index count {totalIndexCount:N0} exceeds the {MaximumIndexCount:N0} decode limit.");
        long expectedListLength = checked((long)totalIndexCount * 2);
        if (listDataLength != expectedListLength)
            throw new InvalidDataException(
                $"Index-list payload length {listDataLength:N0} does not equal indexCount * 2 ({expectedListLength:N0}).");
        if (listDataOffset < 0 || listDataOffset > source.Length ||
            listDataLength > source.Length - listDataOffset)
            throw new InvalidDataException("Index-list payload range is outside the supplied source bytes.");
        if (firstIndex > totalIndexCount || windowIndexCount > totalIndexCount - firstIndex)
            throw new InvalidDataException(
                $"Part index window [{firstIndex}, {firstIndex + (ulong)windowIndexCount}) exceeds the {totalIndexCount}-index list.");
        if (windowIndexCount > MaximumIndexCount)
            throw new InvalidDataException(
                $"Part index count {windowIndexCount:N0} exceeds the {MaximumIndexCount:N0} decode limit.");

        long windowOffset = checked(listDataOffset + (long)firstIndex * 2);
        long windowLength = checked((long)windowIndexCount * 2);
        var decoded = new ushort[checked((int)windowIndexCount)];
        for (int index = 0; index < decoded.Length; index++)
        {
            if ((index & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            int offset = checked((int)(windowOffset + (long)index * 2));
            ReadOnlySpan<byte> value = source.Slice(offset, 2);
            decoded[index] = bigEndian
                ? BinaryPrimitives.ReadUInt16BigEndian(value)
                : BinaryPrimitives.ReadUInt16LittleEndian(value);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return decoded;
    }
}
