using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfDecodedIndexList(
    string Parser, string ByteOrder, int ListId, uint IndexCount,
    long SourceOffset, IReadOnlyList<ushort> Indices);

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
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"MESH source exceeds the {MaximumSourceBytes:N0}-byte index-decoding limit.");
        if (indexCount > MaximumIndexCount)
            throw new InvalidDataException(
                $"Index count {indexCount:N0} exceeds the {MaximumIndexCount:N0} decode limit.");
        long expectedLength = checked((long)indexCount * 2);
        if (dataLength != expectedLength)
            throw new InvalidDataException(
                $"Index payload length {dataLength:N0} does not equal indexCount * 2 ({expectedLength:N0}).");
        if (dataOffset < 0 || dataOffset > source.Length ||
            dataLength > source.Length - dataOffset)
            throw new InvalidDataException("Index payload range is outside the supplied source bytes.");

        var decoded = new ushort[checked((int)indexCount)];
        for (int index = 0; index < decoded.Length; index++)
        {
            if ((index & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            int offset = checked((int)(dataOffset + (long)index * 2));
            ReadOnlySpan<byte> value = source.Slice(offset, 2);
            decoded[index] = bigEndian
                ? BinaryPrimitives.ReadUInt16BigEndian(value)
                : BinaryPrimitives.ReadUInt16LittleEndian(value);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesMeshAfDecodedIndexList(
            parser, bigEndian ? "big" : "little", listId,
            indexCount, dataOffset, decoded);
    }
}
