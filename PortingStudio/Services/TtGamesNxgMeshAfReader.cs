using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record TtGamesNxgMeshAfVertexList(
    int Id, uint VertexCount, int Stride,
    long DataOffset, long DataLength,
    IReadOnlyList<TtGamesDx11MeshAfVertexAttribute> Attributes);

public sealed record TtGamesNxgMeshAfVertexListReference(
    int Id, uint RawByteOffset, uint EffectiveVertexOffset);

public sealed record TtGamesNxgMeshAfIndexList(
    int Id, uint IndexCount, long DataOffset, long DataLength);

public sealed record TtGamesNxgMeshAfPart(
    int Index, uint UnknownLeadingWord,
    IReadOnlyList<TtGamesNxgMeshAfVertexListReference> VertexLists,
    int IndexListId, uint IndexOffset, uint IndexCount,
    uint PartVertexOffset, uint VertexCount,
    uint UnknownByteRegionLength, long RelativePositionOffset,
    long RelativePositionLength, uint RelativePositionListCount);

public sealed record TtGamesNxgMeshAfSummary(
    long MarkerOffset, uint Version, uint PartCount,
    IReadOnlyList<TtGamesNxgMeshAfVertexList> VertexLists,
    IReadOnlyList<TtGamesNxgMeshAfIndexList> IndexLists,
    IReadOnlyList<TtGamesNxgMeshAfPart> Parts,
    int InitialReferenceCounter, int FinalReferenceCounter,
    long ParsedEndOffset, IReadOnlyList<string> Warnings);

/// <summary>
/// Experimental bounded structural reader for the separate NXG MESH 0xAF layout.
/// It preserves per-stream vertex offsets and raw payload ranges; it never decodes
/// vertex/index values or constructs target geometry.
/// </summary>
public sealed class TtGamesNxgMeshAfReader
{
    public const long MaximumSourceBytes = 512L * 1024 * 1024;
    public const int DefaultInitialReferenceCounter = 5;
    public const int MaximumReferenceId = short.MaxValue;
    public const int MaximumPartCount = 100_000;
    public const int MaximumListSlotsPerPart = 4096;
    public const long MaximumTotalVertexListSlots = 1_000_000;
    public const int MaximumVertexListCount = 65_536;
    public const int MaximumIndexListCount = 65_536;
    public const int MaximumVertexCount = 10_000_000;
    public const int MaximumIndexCount = 100_000_000;
    public const int MaximumAttributeCount = 64;
    public const int MaximumRelativePositionLists = 4096;
    public const int MaximumRelativeRecordCount = 1_000_000;
    public const long MaximumPayloadBytes = 512L * 1024 * 1024;

    private static readonly int[] LegacyAttributeWidths =
    [
        0, 0, 8, 12, 16, 4, 8, 4, 4, 4
    ];

    public TtGamesNxgMeshAfSummary Read(
        ReadOnlySpan<byte> source,
        long markerOffset,
        int initialReferenceCounter = DefaultInitialReferenceCounter,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"NXG MESH source exceeds the {MaximumSourceBytes:N0}-byte safety limit.");
        if (markerOffset < 0 || markerOffset > source.Length - 8 || markerOffset > int.MaxValue)
            throw new InvalidDataException("NXG MESH marker is outside the source or has no complete version word.");

        int marker = checked((int)markerOffset);
        if (!source.Slice(marker, 4).SequenceEqual("HSEM"u8))
            throw new InvalidDataException($"No HSEM marker exists at 0x{markerOffset:X}.");

        uint version = BinaryPrimitives.ReadUInt32BigEndian(source.Slice(marker + 4, 4));
        if (version != 0xAF)
            throw new NotSupportedException($"NXG MESH AF reader accepts only version 0xAF, not 0x{version:X}.");

        if (initialReferenceCounter < 0 || initialReferenceCounter > MaximumReferenceId)
            throw new ArgumentOutOfRangeException(nameof(initialReferenceCounter),
                "Initial NXG reference counter must fit the positive signed 16-bit identifier used by the inspected extractor.");

        var cursor = new BoundedCursor(source, checked(marker + 8), source.Length);
        uint partCount = cursor.ReadUInt32("NXG MESH 0xAF part count");
        ValidateCount(partCount, MaximumPartCount, "NXG MESH 0xAF part count");

        int referenceCounter = initialReferenceCounter;
        var vertexLists = new Dictionary<int, TtGamesNxgMeshAfVertexList>();
        var indexLists = new Dictionary<int, TtGamesNxgMeshAfIndexList>();
        var parts = new List<TtGamesNxgMeshAfPart>(checked((int)partCount));
        long totalVertexListSlots = 0;

        for (int partIndex = 0; partIndex < partCount; partIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint unknownLeadingWord = cursor.ReadUInt32($"NXG part {partIndex} leading unknown word");
            uint vertexSlotCount = cursor.ReadUInt32($"NXG part {partIndex} vertex-list slot count");
            ValidateCount(vertexSlotCount, MaximumListSlotsPerPart,
                $"NXG part {partIndex} vertex-list slot count");
            totalVertexListSlots = checked(totalVertexListSlots + vertexSlotCount);
            if (totalVertexListSlots > MaximumTotalVertexListSlots)
                throw new InvalidDataException(
                    $"NXG MESH total vertex-list references exceed the {MaximumTotalVertexListSlots:N0} safety limit.");

            var references = new List<TtGamesNxgMeshAfVertexListReference>(checked((int)vertexSlotCount));
            for (int slot = 0; slot < vertexSlotCount; slot++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                references.Add(ReadVertexListReference(
                    ref cursor, partIndex, slot, ref referenceCounter, vertexLists, cancellationToken));
            }

            _ = cursor.ReadUInt32($"NXG part {partIndex} unknown word before index-list slot");
            int indexListId = ReadIndexListReference(
                ref cursor, partIndex, ref referenceCounter, indexLists, cancellationToken);

            uint indexOffset = cursor.ReadUInt32($"NXG part {partIndex} index offset");
            uint drawIndexCount = cursor.ReadUInt32($"NXG part {partIndex} index count");
            uint partVertexOffset = cursor.ReadUInt32($"NXG part {partIndex} vertex offset");
            ushort reserved = cursor.ReadUInt16($"NXG part {partIndex} required zero field");
            if (reserved != 0)
                throw new InvalidDataException(
                    $"NXG part {partIndex} reserved 16-bit field is 0x{reserved:X4}; the inspected reader requires zero.");
            uint drawVertexCount = cursor.ReadUInt32($"NXG part {partIndex} vertex count");

            ValidateCount(drawIndexCount, MaximumIndexCount, $"NXG part {partIndex} draw index count");
            ValidateCount(drawVertexCount, MaximumVertexCount, $"NXG part {partIndex} draw vertex count");
            if (!indexLists.TryGetValue(indexListId, out TtGamesNxgMeshAfIndexList? selectedIndexList))
                throw new InvalidDataException($"NXG part {partIndex} references missing index-list ID {indexListId}.");
            if ((ulong)indexOffset + drawIndexCount > selectedIndexList.IndexCount)
                throw new InvalidDataException(
                    $"NXG part {partIndex} index range [{indexOffset}, {(ulong)indexOffset + drawIndexCount}) exceeds index-list {indexListId} count {selectedIndexList.IndexCount}.");

            if (references.Count == 0 && drawVertexCount != 0)
                throw new InvalidDataException($"NXG part {partIndex} declares vertices but has no vertex-list references.");

            var resolvedReferences = new List<TtGamesNxgMeshAfVertexListReference>(references.Count);
            foreach (TtGamesNxgMeshAfVertexListReference reference in references)
            {
                TtGamesNxgMeshAfVertexList list = vertexLists[reference.Id];
                uint effectiveOffset;
                if (partVertexOffset != 0)
                {
                    effectiveOffset = partVertexOffset;
                }
                else if (list.Stride == 0)
                {
                    if (drawVertexCount != 0)
                        throw new InvalidDataException(
                            $"NXG part {partIndex} cannot derive a vertex base from zero-stride list {reference.Id}.");
                    effectiveOffset = 0;
                }
                else
                {
                    if (reference.RawByteOffset % (uint)list.Stride != 0)
                        throw new InvalidDataException(
                            $"NXG part {partIndex} vertex-list {reference.Id} byte offset {reference.RawByteOffset} is not divisible by stride {list.Stride}.");
                    effectiveOffset = reference.RawByteOffset / (uint)list.Stride;
                }

                if ((ulong)effectiveOffset + drawVertexCount > list.VertexCount)
                    throw new InvalidDataException(
                        $"NXG part {partIndex} vertex range [{effectiveOffset}, {(ulong)effectiveOffset + drawVertexCount}) exceeds vertex-list {reference.Id} count {list.VertexCount}.");

                resolvedReferences.Add(reference with { EffectiveVertexOffset = effectiveOffset });
            }

            _ = cursor.ReadUInt32($"NXG part {partIndex} unknown word before byte region");
            uint byteRegionLength = cursor.ReadUInt32($"NXG part {partIndex} byte-region length");
            if (byteRegionLength > MaximumPayloadBytes)
                throw new InvalidDataException(
                    $"NXG part {partIndex} byte-region length {byteRegionLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
            cursor.Skip(byteRegionLength, $"NXG part {partIndex} byte region");
            if (byteRegionLength > 0)
                referenceCounter = IncrementReferenceCounter(referenceCounter, 1);

            uint relativePositionFlag = cursor.ReadUInt32($"NXG part {partIndex} relative-position flag");
            long relativePositionOffset = cursor.Position;
            long relativePositionLength = 0;
            uint relativePositionListCount = 0;
            if (relativePositionFlag != 0)
            {
                RelativePositionResult relative =
                    ReadRelativePositionLists(ref cursor, partIndex, cancellationToken);
                relativePositionLength = cursor.Position - relativePositionOffset;
                relativePositionListCount = relative.ListCount;
                referenceCounter = IncrementReferenceCounter(
                    referenceCounter, relative.ReferenceCounterIncrements);
            }

            // NXG advances one additional word after the optional relative-position block.
            cursor.Skip(4, $"NXG part {partIndex} post-relative-position word");
            cursor.Skip(36, $"NXG part {partIndex} fixed trailing region");
            referenceCounter = IncrementReferenceCounter(referenceCounter, 2);

            parts.Add(new TtGamesNxgMeshAfPart(
                partIndex, unknownLeadingWord, resolvedReferences.AsReadOnly(),
                indexListId, indexOffset, drawIndexCount, partVertexOffset, drawVertexCount,
                byteRegionLength, relativePositionOffset, relativePositionLength,
                relativePositionListCount));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesNxgMeshAfSummary(
            markerOffset, version, partCount,
            vertexLists.Values.OrderBy(item => item.Id).ToArray(),
            indexLists.Values.OrderBy(item => item.Id).ToArray(),
            parts.AsReadOnly(), initialReferenceCounter, referenceCounter,
            cursor.Position,
            new[]
            {
                "This is an experimental structural reader reconstructed from decompiled NXG community tooling; no retail LEGO Batman 3 Xbox 360 sample has validated the complete 0xAF record layout.",
                "The inspected NXG extractor resets its MESH 0xAF reference counter to 5. The caller can override this only when another enclosing-resource context establishes a different starting value.",
                "Vertex and index payloads are retained as raw offsets and lengths. The reader does not decode NXG little-endian vertex scalars, big-endian indices, packed color channels, skinning or animation data.",
                "NXG vertex-list references carry per-stream byte offsets. When the part-level vertex offset is zero, this reader derives an element offset by dividing each list offset by that list's stride; otherwise the part-level element offset is used for every stream.",
                "The NXG relative-position record layout and reference-counter increments differ from the DX11 layout. This reader does not decode their semantics.",
                "The NXG MESH 0xAF layout is not interchangeable with the legacy DX11 MESH 0xAF layout or the newer NuRenderMesh-style layout. A version number alone cannot select a platform parser.",
                "No enclosing MESH block length is established; ParsedEndOffset is the end of parsed records, not proof of the complete chunk boundary."
            });
    }

    private static TtGamesNxgMeshAfVertexListReference ReadVertexListReference(
        ref BoundedCursor cursor, int partIndex, int slot,
        ref int referenceCounter,
        Dictionary<int, TtGamesNxgMeshAfVertexList> vertexLists,
        CancellationToken cancellationToken)
    {
        if (cursor.PeekByte($"NXG part {partIndex} vertex-list slot {slot} tag") == 0xC0)
        {
            int referenceId = ReadReferenceId(ref cursor, $"NXG part {partIndex} vertex-list slot {slot}");
            _ = cursor.ReadUInt32($"NXG part {partIndex} vertex-list reference unknown word");
            uint rawOffset = cursor.ReadUInt32($"NXG part {partIndex} vertex-list reference byte offset");
            if (!vertexLists.ContainsKey(referenceId))
                throw new InvalidDataException(
                    $"NXG part {partIndex} vertex-list slot {slot} references unknown or forward ID {referenceId}.");
            return new TtGamesNxgMeshAfVertexListReference(referenceId, rawOffset, 0);
        }

        _ = cursor.ReadUInt32($"NXG part {partIndex} new vertex-list unknown word 0");
        _ = cursor.ReadUInt32($"NXG part {partIndex} new vertex-list unknown word 1");
        uint vertexCount = cursor.ReadUInt32($"NXG part {partIndex} new vertex-list vertex count");
        ValidateCount(vertexCount, MaximumVertexCount, $"NXG part {partIndex} vertex count");
        _ = cursor.ReadUInt32($"NXG part {partIndex} new vertex-list body preamble");

        TtGamesNxgMeshAfVertexList parsed = ReadVertexListBody(
            ref cursor, referenceCounter, vertexCount, partIndex, slot, cancellationToken);
        uint rawByteOffset = cursor.ReadUInt32($"NXG part {partIndex} new vertex-list byte offset");

        if (vertexLists.Count >= MaximumVertexListCount)
            throw new InvalidDataException($"NXG vertex-list definitions exceed the {MaximumVertexListCount:N0} safety limit.");
        if (vertexLists.ContainsKey(referenceCounter))
            throw new InvalidDataException($"Duplicate generated NXG vertex-list ID {referenceCounter}.");

        int assignedId = referenceCounter;
        vertexLists.Add(assignedId, parsed);
        referenceCounter = IncrementReferenceCounter(referenceCounter, 1);
        return new TtGamesNxgMeshAfVertexListReference(assignedId, rawByteOffset, 0);
    }

    private static TtGamesNxgMeshAfVertexList ReadVertexListBody(
        ref BoundedCursor cursor, int id, uint vertexCount,
        int partIndex, int slot, CancellationToken cancellationToken)
    {
        cursor.Skip(8, $"NXG part {partIndex} vertex-list slot {slot} body header");
        uint descriptorCount = cursor.ReadUInt32($"NXG part {partIndex} vertex descriptor count");
        ValidateCount(descriptorCount, MaximumAttributeCount,
            $"NXG part {partIndex} vertex descriptor count");
        if (descriptorCount == 0 && vertexCount != 0)
            throw new InvalidDataException(
                $"NXG part {partIndex} vertex-list slot {slot} has vertices but no descriptors.");

        var attributes = new List<TtGamesDx11MeshAfVertexAttribute>(checked((int)descriptorCount));
        int stride = 0;
        for (int attributeIndex = 0; attributeIndex < descriptorCount; attributeIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte semantic = cursor.ReadByte($"NXG part {partIndex} vertex attribute {attributeIndex} semantic");
            byte type = cursor.ReadByte($"NXG part {partIndex} vertex attribute {attributeIndex} type");
            byte offset = cursor.ReadByte($"NXG part {partIndex} vertex attribute {attributeIndex} offset");
            if (semantic > 13)
                throw new InvalidDataException(
                    $"NXG part {partIndex} vertex attribute semantic {semantic} is outside the inspected legacy 0-13 range.");
            if (type >= LegacyAttributeWidths.Length || LegacyAttributeWidths[type] == 0)
                throw new InvalidDataException(
                    $"NXG part {partIndex} vertex attribute type {type} is not supported by the inspected legacy descriptor table.");
            if (offset != stride)
                throw new InvalidDataException(
                    $"NXG part {partIndex} vertex attribute {attributeIndex} offset {offset} does not match packed stride offset {stride}.");

            int width = LegacyAttributeWidths[type];
            attributes.Add(new TtGamesDx11MeshAfVertexAttribute(semantic, type, offset, width));
            stride = checked(stride + width);
        }

        cursor.Skip(6, $"NXG part {partIndex} vertex descriptor trailer");
        if (vertexCount != 0 && stride == 0)
            throw new InvalidDataException($"NXG part {partIndex} vertex-list slot {slot} has zero stride.");

        long payloadLength = checked((long)vertexCount * stride);
        if (payloadLength > MaximumPayloadBytes)
            throw new InvalidDataException(
                $"NXG part {partIndex} vertex payload length {payloadLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
        long payloadOffset = cursor.Position;
        cursor.Skip(payloadLength, $"NXG part {partIndex} vertex payload");

        return new TtGamesNxgMeshAfVertexList(
            id, vertexCount, stride, payloadOffset, payloadLength, attributes.AsReadOnly());
    }

    private static int ReadIndexListReference(
        ref BoundedCursor cursor, int partIndex, ref int referenceCounter,
        Dictionary<int, TtGamesNxgMeshAfIndexList> indexLists,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (cursor.PeekByte($"NXG part {partIndex} index-list tag") == 0xC0)
        {
            int referenceId = ReadReferenceId(ref cursor, $"NXG part {partIndex} index-list");
            _ = cursor.ReadUInt32($"NXG part {partIndex} index-list reference unknown word");
            if (!indexLists.ContainsKey(referenceId))
                throw new InvalidDataException(
                    $"NXG part {partIndex} index-list references unknown or forward ID {referenceId}.");
            return referenceId;
        }

        _ = cursor.ReadUInt32($"NXG part {partIndex} index-list unknown word 0");
        _ = cursor.ReadUInt32($"NXG part {partIndex} index-list unknown word 1");
        uint indexCount = cursor.ReadUInt32($"NXG part {partIndex} new index-list count");
        ValidateCount(indexCount, MaximumIndexCount, $"NXG part {partIndex} index-list count");
        _ = cursor.ReadUInt32($"NXG part {partIndex} index-list payload preamble");

        long payloadLength = checked((long)indexCount * 2);
        if (payloadLength > MaximumPayloadBytes)
            throw new InvalidDataException(
                $"NXG part {partIndex} index payload length {payloadLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
        long payloadOffset = cursor.Position;
        cursor.Skip(payloadLength, $"NXG part {partIndex} raw 16-bit index payload");

        if (indexLists.Count >= MaximumIndexListCount)
            throw new InvalidDataException($"NXG index-list definitions exceed the {MaximumIndexListCount:N0} safety limit.");
        if (indexLists.ContainsKey(referenceCounter))
            throw new InvalidDataException($"Duplicate generated NXG index-list ID {referenceCounter}.");

        int assignedId = referenceCounter;
        indexLists.Add(assignedId,
            new TtGamesNxgMeshAfIndexList(assignedId, indexCount, payloadOffset, payloadLength));
        referenceCounter = IncrementReferenceCounter(referenceCounter, 1);
        return assignedId;
    }

    private static int ReadReferenceId(ref BoundedCursor cursor, string label)
    {
        byte marker = cursor.ReadByte(label + " marker");
        if (marker != 0xC0)
            throw new InvalidDataException($"{label} does not begin with the inspected 0xC0 reference marker.");
        _ = cursor.ReadByte(label + " reference flags");
        ushort referenceId = cursor.ReadUInt16(label + " reference ID");
        if (referenceId > MaximumReferenceId)
            throw new InvalidDataException(
                $"{label} reference ID {referenceId} exceeds the inspected signed 16-bit identifier range.");
        return referenceId;
    }

    private static RelativePositionResult ReadRelativePositionLists(
        ref BoundedCursor cursor, int partIndex, CancellationToken cancellationToken)
    {
        long start = cursor.Position;
        cursor.Skip(4, $"NXG part {partIndex} relative-position header");
        uint listCount = 1;
        int referenceCounterIncrements = 0;

        while (cursor.PeekUInt32($"NXG part {partIndex} relative-position sentinel scan") != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (listCount >= MaximumRelativePositionLists)
                throw new InvalidDataException(
                    $"NXG part {partIndex} relative-position table exceeds {MaximumRelativePositionLists:N0} entries.");
            cursor.Skip(8, $"NXG part {partIndex} relative-position table entry");
            listCount++;
        }

        _ = cursor.ReadUInt32($"NXG part {partIndex} relative-position table terminator");
        for (int listIndex = 0; listIndex < listCount; listIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cursor.Skip(4, $"NXG part {partIndex} relative-position list {listIndex} preamble");
            uint recordCount = cursor.ReadUInt32(
                $"NXG part {partIndex} relative-position list {listIndex} record count");
            ValidateCount(recordCount, MaximumRelativeRecordCount,
                $"NXG part {partIndex} relative-position record count");
            cursor.Skip(4, $"NXG part {partIndex} relative-position record header");

            if (recordCount == 0)
            {
                cursor.Skip(4, $"NXG part {partIndex} relative-position empty-record preamble");
                uint positionByteLength = cursor.ReadUInt32(
                    $"NXG part {partIndex} relative-position byte length");
                if (positionByteLength > MaximumPayloadBytes)
                    throw new InvalidDataException(
                        $"NXG part {partIndex} relative-position byte length {positionByteLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
                cursor.Skip(4, $"NXG part {partIndex} relative-position byte-region header");
                cursor.Skip(positionByteLength, $"NXG part {partIndex} relative-position raw bytes");
                referenceCounterIncrements++;

                cursor.Skip(4, $"NXG part {partIndex} relative-position tuple preamble");
                uint tupleCount = cursor.ReadUInt32($"NXG part {partIndex} relative-position tuple count");
                ValidateCount(tupleCount, MaximumRelativeRecordCount,
                    $"NXG part {partIndex} relative-position tuple count");
                cursor.Skip(4, $"NXG part {partIndex} relative-position tuple header");
                cursor.Skip(checked((long)tupleCount * 4),
                    $"NXG part {partIndex} relative-position tuples");
                if (tupleCount > 0)
                    referenceCounterIncrements++;
            }
            else
            {
                cursor.Skip(4, $"NXG part {partIndex} relative-position vector preamble");
                referenceCounterIncrements++;
                cursor.Skip(checked((long)recordCount * 12),
                    $"NXG part {partIndex} relative-position vector records");
                cursor.Skip(12, $"NXG part {partIndex} relative-position vector trailer");
            }
        }

        long consumed = cursor.Position - start;
        if (consumed > MaximumPayloadBytes)
            throw new InvalidDataException(
                $"NXG part {partIndex} relative-position region {consumed:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
        return new RelativePositionResult(listCount, referenceCounterIncrements);
    }

    private static int IncrementReferenceCounter(int value, int increment)
    {
        int result = checked(value + increment);
        if (result > MaximumReferenceId)
            throw new InvalidDataException(
                $"NXG MESH reference counter {result} exceeds the positive signed 16-bit reference-ID range.");
        return result;
    }

    private static void ValidateCount(uint value, int maximum, string label)
    {
        if (value > maximum)
            throw new InvalidDataException($"{label} {value:N0} exceeds the {maximum:N0} safety limit.");
    }

    private readonly record struct RelativePositionResult(
        uint ListCount, int ReferenceCounterIncrements);

    private ref struct BoundedCursor
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly int _end;
        private int _position;

        public BoundedCursor(ReadOnlySpan<byte> data, int start, int end)
        {
            _data = data;
            _position = start;
            _end = end;
        }

        public long Position => _position;

        public byte PeekByte(string label)
        {
            EnsureAvailable(1, label);
            return _data[_position];
        }

        public uint PeekUInt32(string label)
        {
            EnsureAvailable(4, label);
            return BinaryPrimitives.ReadUInt32BigEndian(_data.Slice(_position, 4));
        }

        public byte ReadByte(string label) => ReadSpan(1, label)[0];

        public ushort ReadUInt16(string label) =>
            BinaryPrimitives.ReadUInt16BigEndian(ReadSpan(2, label));

        public uint ReadUInt32(string label) =>
            BinaryPrimitives.ReadUInt32BigEndian(ReadSpan(4, label));

        public void Skip(uint count, string label) => Skip((long)count, label);

        public void Skip(long count, string label)
        {
            if (count < 0 || count > int.MaxValue)
                throw new InvalidDataException($"{label} has invalid byte length {count}.");
            _ = ReadSpan((int)count, label);
        }

        private ReadOnlySpan<byte> ReadSpan(int count, string label)
        {
            EnsureAvailable(count, label);
            ReadOnlySpan<byte> result = _data.Slice(_position, count);
            _position = checked(_position + count);
            return result;
        }

        private void EnsureAvailable(int count, string label)
        {
            if (count < 0 || _position > _end - count)
                throw new InvalidDataException(
                    $"{label} is truncated at source offset 0x{_position:X}.");
        }
    }
}
