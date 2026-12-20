using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfVertexAttribute(
    byte Semantic, byte Type, byte Offset, int SizeBytes)
{
    public string SemanticName => Semantic switch
    {
        0 => "position",
        1 => "normal",
        2 => "colorSet0",
        3 => "tangent",
        4 => "colorSet1",
        5 => "uvSet01",
        6 => "unknown6",
        7 => "uvSet2",
        8 => "unknown8",
        9 => "blendIndices0",
        10 => "blendWeight0",
        11 => "unknown11",
        12 => "lightDirSet",
        13 => "lightColSet",
        _ => $"unknown_{Semantic}"
    };

    public string TypeName => Type switch
    {
        2 => "vec2float",
        3 => "vec3float",
        4 => "vec4float",
        5 => "vec2half",
        6 => "vec4half",
        7 => "vec4char",
        8 => "vec4mini",
        9 => "color4char",
        _ => $"unknown_{Type}"
    };
}

public sealed record TtGamesDx11MeshAfVertexList(
    int Id, uint VertexCount, int Stride,
    long DataOffset, long DataLength,
    IReadOnlyList<TtGamesMeshAfVertexAttribute> Attributes);

public sealed record TtGamesDx11MeshAfIndexList(
    int Id, uint IndexCount, long DataOffset, long DataLength);

public sealed record TtGamesDx11MeshAfPart(
    int Index, uint UnknownLeadingWord,
    IReadOnlyList<int> VertexListIds, int IndexListId,
    uint IndexOffset, uint IndexCount, uint VertexOffset, uint VertexCount,
    long UnknownByteRegionOffset, uint UnknownByteRegionLength, long RelativePositionOffset,
    long RelativePositionLength, uint RelativePositionListCount);

public sealed record TtGamesDx11MeshAfSummary(
    long MarkerOffset, uint Version, uint PartCount,
    IReadOnlyList<TtGamesDx11MeshAfVertexList> VertexLists,
    IReadOnlyList<TtGamesDx11MeshAfIndexList> IndexLists,
    IReadOnlyList<TtGamesDx11MeshAfPart> Parts,
    int InitialReferenceCounter, int FinalReferenceCounter,
    long ParsedEndOffset, IReadOnlyList<string> Warnings);

/// <summary>
/// Experimental bounded structural reader for the legacy part-oriented DX11 MESH 0xAF
/// layout described by the decompiled ExtractDx11MESH inheritance chain. It inventories
/// vertex/index list definitions and references but never decodes vertex or index values.
/// </summary>
public sealed class TtGamesDx11MeshAfReader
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

    public TtGamesDx11MeshAfSummary Read(
        ReadOnlySpan<byte> source,
        long markerOffset,
        int initialReferenceCounter = DefaultInitialReferenceCounter,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"Legacy DX11 MESH source exceeds the {MaximumSourceBytes:N0}-byte safety limit.");
        if (markerOffset < 0 || markerOffset > source.Length - 8 || markerOffset > int.MaxValue)
            throw new InvalidDataException("Legacy DX11 MESH marker is outside the source or has no complete version word.");

        int marker = checked((int)markerOffset);
        if (!source.Slice(marker, 4).SequenceEqual("HSEM"u8))
            throw new InvalidDataException($"No HSEM marker exists at 0x{markerOffset:X}.");

        uint version = BinaryPrimitives.ReadUInt32BigEndian(source.Slice(marker + 4, 4));
        if (version != 0xAF)
            throw new NotSupportedException($"Legacy part-oriented DX11 reader accepts only MESH 0xAF, not 0x{version:X}.");

        if (initialReferenceCounter < 0 || initialReferenceCounter > MaximumReferenceId)
            throw new ArgumentOutOfRangeException(nameof(initialReferenceCounter),
                "Initial reference counter must fit the positive signed 16-bit reference identifier used by the inspected extractor.");

        var cursor = new BoundedCursor(source, checked(marker + 8), source.Length);
        uint partCount = cursor.ReadUInt32("MESH 0xAF part count");
        ValidateCount(partCount, MaximumPartCount, "MESH 0xAF part count");

        int referenceCounter = initialReferenceCounter;
        var vertexLists = new Dictionary<int, TtGamesDx11MeshAfVertexList>();
        var indexLists = new Dictionary<int, TtGamesDx11MeshAfIndexList>();
        var parts = new List<TtGamesDx11MeshAfPart>(checked((int)partCount));
        long totalVertexListSlots = 0;

        for (int partIndex = 0; partIndex < partCount; partIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            uint unknownLeadingWord = cursor.ReadUInt32($"part {partIndex} leading unknown word");
            uint vertexListSlotCount = cursor.ReadUInt32($"part {partIndex} vertex-list slot count");
            ValidateCount(vertexListSlotCount, MaximumListSlotsPerPart,
                $"part {partIndex} vertex-list slot count");
            totalVertexListSlots = checked(totalVertexListSlots + vertexListSlotCount);
            if (totalVertexListSlots > MaximumTotalVertexListSlots)
                throw new InvalidDataException(
                    $"MESH 0xAF total vertex-list references exceed the {MaximumTotalVertexListSlots:N0} safety limit.");

            var partVertexListIds = new List<int>(checked((int)vertexListSlotCount));
            for (int slot = 0; slot < vertexListSlotCount; slot++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int id = ReadVertexListSlot(
                    ref cursor, partIndex, slot, ref referenceCounter, vertexLists, cancellationToken);
                partVertexListIds.Add(id);
            }

            _ = cursor.ReadUInt32($"part {partIndex} unknown word before index-list slot");
            int indexListId = ReadIndexListSlot(
                ref cursor, partIndex, ref referenceCounter, indexLists, cancellationToken);

            uint indexOffset = cursor.ReadUInt32($"part {partIndex} index offset");
            uint drawIndexCount = cursor.ReadUInt32($"part {partIndex} index count");
            uint vertexOffset = cursor.ReadUInt32($"part {partIndex} vertex offset");
            ushort requiredZero = cursor.ReadUInt16($"part {partIndex} required zero field");
            if (requiredZero != 0)
                throw new InvalidDataException(
                    $"Part {partIndex} reserved 16-bit field is 0x{requiredZero:X4}; the inspected 0xAF reader requires zero.");

            uint drawVertexCount = cursor.ReadUInt32($"part {partIndex} vertex count");
            ValidateCount(drawIndexCount, MaximumIndexCount, $"part {partIndex} draw index count");
            ValidateCount(drawVertexCount, MaximumVertexCount, $"part {partIndex} draw vertex count");

            if (!indexLists.TryGetValue(indexListId, out TtGamesDx11MeshAfIndexList? selectedIndexList))
                throw new InvalidDataException($"Part {partIndex} references missing index-list ID {indexListId}.");
            if ((ulong)indexOffset + drawIndexCount > selectedIndexList.IndexCount)
                throw new InvalidDataException(
                    $"Part {partIndex} index range [{indexOffset}, {(ulong)indexOffset + drawIndexCount}) exceeds index-list {indexListId} count {selectedIndexList.IndexCount}.");

            if (partVertexListIds.Count == 0 && drawVertexCount != 0)
                throw new InvalidDataException($"Part {partIndex} declares vertices but has no vertex-list references.");
            foreach (int vertexListId in partVertexListIds)
            {
                TtGamesDx11MeshAfVertexList selectedVertexList = vertexLists[vertexListId];
                if ((ulong)vertexOffset + drawVertexCount > selectedVertexList.VertexCount)
                    throw new InvalidDataException(
                        $"Part {partIndex} vertex range [{vertexOffset}, {(ulong)vertexOffset + drawVertexCount}) exceeds vertex-list {vertexListId} count {selectedVertexList.VertexCount}.");
            }

            _ = cursor.ReadUInt32($"part {partIndex} unknown word before byte region");
            uint unknownByteRegionLength = cursor.ReadUInt32($"part {partIndex} byte-region length");
            if (unknownByteRegionLength > MaximumPayloadBytes)
                throw new InvalidDataException(
                    $"Part {partIndex} byte-region length {unknownByteRegionLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
            long unknownByteRegionOffset = cursor.Position;
            cursor.Skip(unknownByteRegionLength, $"part {partIndex} byte region");
            if (unknownByteRegionLength > 0)
                referenceCounter = IncrementReferenceCounter(referenceCounter, 1);

            uint relativePositionFlag = cursor.ReadUInt32($"part {partIndex} relative-position flag");
            long relativePositionOffset = cursor.Position;
            long relativePositionLength = 0;
            uint relativePositionListCount = 0;
            if (relativePositionFlag != 0)
            {
                RelativePositionResult relative = ReadRelativePositionLists(ref cursor, partIndex, cancellationToken);
                relativePositionLength = cursor.Position - relativePositionOffset;
                relativePositionListCount = relative.ListCount;
                referenceCounter = IncrementReferenceCounter(referenceCounter, relative.ReferenceCounterIncrements);
            }
            else
            {
                cursor.Skip(4, $"part {partIndex} absent relative-position trailer");
            }

            cursor.Skip(36, $"part {partIndex} fixed trailing region");
            referenceCounter = IncrementReferenceCounter(referenceCounter, 2);

            parts.Add(new TtGamesDx11MeshAfPart(
                partIndex, unknownLeadingWord, partVertexListIds.AsReadOnly(), indexListId,
                indexOffset, drawIndexCount, vertexOffset, drawVertexCount,
                unknownByteRegionOffset, unknownByteRegionLength, relativePositionOffset, relativePositionLength,
                relativePositionListCount));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesDx11MeshAfSummary(
            markerOffset, version, partCount,
            vertexLists.Values.OrderBy(item => item.Id).ToArray(),
            indexLists.Values.OrderBy(item => item.Id).ToArray(),
            parts.AsReadOnly(), initialReferenceCounter, referenceCounter,
            cursor.Position,
            new[]
            {
                "This is an experimental structural reader reconstructed from decompiled community tooling; no retail LEGO Batman 3 sample has validated the complete 0xAF record layout.",
                "The legacy extractor initializes its shared reference counter to 5. The caller can override this value when another enclosing-resource context establishes a different starting counter.",
                "Vertex and index payloads are retained as source offsets and lengths only. No scalar values, index values, skinning data or animation frames are decoded.",
                "The legacy DX11 extractor reads float vectors and 16-bit indices through host BitConverter methods (little-endian on Windows/.NET); its half conversion is delegated to Half.ToHalf in a helper DLL not present as source, so half byte order is unresolved. The NXG counterpart uses BigEndianBitConverter for float/half vectors and 16-bit indices. Porting Studio does not promote either tool's behavior to a retail-game format rule.",
                "Relative-position records are traversed with explicit bounds and limits, but their semantics are not decoded. The original community implementation used an unbounded sentinel scan.",
                "The MESH 0xAF layout is distinct from the newer NuRenderMesh-style >=0xAD layout. Version alone is not enough to identify which layout a target game resource uses.",
                "No enclosing MESH block length is established by this legacy layout reader; ParsedEndOffset is the end of the parsed records, not proof of the complete chunk boundary."
            });
    }

    private static int ReadVertexListSlot(
        ref BoundedCursor cursor, int partIndex, int slot,
        ref int referenceCounter,
        Dictionary<int, TtGamesDx11MeshAfVertexList> vertexLists,
        CancellationToken cancellationToken)
    {
        if (cursor.PeekByte($"part {partIndex} vertex-list slot {slot} tag") == 0xC0)
        {
            int referenceId = ReadReferenceId(ref cursor, $"part {partIndex} vertex-list slot {slot}");
            cursor.Skip(8, $"part {partIndex} vertex-list reference trailer");
            if (!vertexLists.ContainsKey(referenceId))
                throw new InvalidDataException(
                    $"Part {partIndex} vertex-list slot {slot} references unknown or forward ID {referenceId}.");
            return referenceId;
        }

        cursor.Skip(8, $"part {partIndex} new vertex-list preamble");
        uint vertexCount = cursor.ReadUInt32($"part {partIndex} vertex-list vertex count");
        ValidateCount(vertexCount, MaximumVertexCount, $"part {partIndex} vertex count");
        TtGamesDx11MeshAfVertexList parsed = ReadVertexListBody(
            ref cursor, referenceCounter, vertexCount, partIndex, slot, cancellationToken);
        cursor.Skip(4, $"part {partIndex} new vertex-list trailer");

        if (vertexLists.Count >= MaximumVertexListCount)
            throw new InvalidDataException($"Vertex-list definitions exceed the {MaximumVertexListCount:N0} safety limit.");
        if (vertexLists.ContainsKey(referenceCounter))
            throw new InvalidDataException($"Duplicate generated vertex-list ID {referenceCounter}.");

        vertexLists.Add(referenceCounter, parsed);
        int assignedId = referenceCounter;
        referenceCounter = IncrementReferenceCounter(referenceCounter, 1);
        return assignedId;
    }

    private static TtGamesDx11MeshAfVertexList ReadVertexListBody(
        ref BoundedCursor cursor, int id, uint vertexCount,
        int partIndex, int slot, CancellationToken cancellationToken)
    {
        cursor.Skip(12, $"part {partIndex} DX11 vertex-list body prefix");
        uint descriptorCount = cursor.ReadUInt32($"part {partIndex} vertex-list descriptor count");
        ValidateCount(descriptorCount, MaximumAttributeCount,
            $"part {partIndex} vertex-list descriptor count");
        if (descriptorCount == 0 && vertexCount != 0)
            throw new InvalidDataException(
                $"Part {partIndex} vertex-list slot {slot} has vertices but no attribute descriptors.");

        var attributes = new List<TtGamesMeshAfVertexAttribute>(checked((int)descriptorCount));
        int stride = 0;
        for (int attributeIndex = 0; attributeIndex < descriptorCount; attributeIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte semantic = cursor.ReadByte($"part {partIndex} vertex attribute {attributeIndex} semantic");
            byte type = cursor.ReadByte($"part {partIndex} vertex attribute {attributeIndex} type");
            byte offset = cursor.ReadByte($"part {partIndex} vertex attribute {attributeIndex} offset");
            if (semantic > 13)
                throw new InvalidDataException(
                    $"Part {partIndex} vertex attribute semantic {semantic} is outside the inspected legacy 0-13 range.");
            if (type >= LegacyAttributeWidths.Length || LegacyAttributeWidths[type] == 0)
                throw new InvalidDataException(
                    $"Part {partIndex} vertex attribute type {type} is not supported by the inspected legacy DX11 descriptor table.");
            if (offset != stride)
                throw new InvalidDataException(
                    $"Part {partIndex} vertex attribute {attributeIndex} starts at offset {offset}, but the inspected packed reader expects offset {stride}; stride cannot be inferred safely.");

            int width = LegacyAttributeWidths[type];
            attributes.Add(new TtGamesMeshAfVertexAttribute(semantic, type, offset, width));
            stride = checked(stride + width);
        }

        cursor.Skip(6, $"part {partIndex} vertex descriptor trailer");
        if (vertexCount != 0 && stride == 0)
            throw new InvalidDataException($"Part {partIndex} vertex-list slot {slot} has no usable vertex stride.");

        long payloadLength = checked((long)vertexCount * stride);
        if (payloadLength > MaximumPayloadBytes)
            throw new InvalidDataException(
                $"Part {partIndex} vertex payload length {payloadLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
        long payloadOffset = cursor.Position;
        cursor.Skip(payloadLength, $"part {partIndex} vertex payload");

        return new TtGamesDx11MeshAfVertexList(
            id, vertexCount, stride, payloadOffset, payloadLength, attributes.AsReadOnly());
    }

    private static int ReadIndexListSlot(
        ref BoundedCursor cursor, int partIndex, ref int referenceCounter,
        Dictionary<int, TtGamesDx11MeshAfIndexList> indexLists,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (cursor.PeekByte($"part {partIndex} index-list tag") == 0xC0)
        {
            int referenceId = ReadReferenceId(ref cursor, $"part {partIndex} index-list");
            cursor.Skip(4, $"part {partIndex} index-list reference trailer");
            if (!indexLists.ContainsKey(referenceId))
                throw new InvalidDataException(
                    $"Part {partIndex} index-list references unknown or forward ID {referenceId}.");
            return referenceId;
        }

        _ = cursor.ReadUInt32($"part {partIndex} index-list unknown word 0");
        _ = cursor.ReadUInt32($"part {partIndex} index-list unknown word 1");
        uint indexCount = cursor.ReadUInt32($"part {partIndex} new index-list count");
        ValidateCount(indexCount, MaximumIndexCount, $"part {partIndex} index-list count");
        cursor.Skip(4, $"part {partIndex} index-list payload preamble");

        long payloadLength = checked((long)indexCount * 2);
        if (payloadLength > MaximumPayloadBytes)
            throw new InvalidDataException(
                $"Part {partIndex} index payload length {payloadLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
        long payloadOffset = cursor.Position;
        cursor.Skip(payloadLength, $"part {partIndex} raw 16-bit index payload");

        if (indexLists.Count >= MaximumIndexListCount)
            throw new InvalidDataException($"Index-list definitions exceed the {MaximumIndexListCount:N0} safety limit.");
        if (indexLists.ContainsKey(referenceCounter))
            throw new InvalidDataException($"Duplicate generated index-list ID {referenceCounter}.");

        int assignedId = referenceCounter;
        indexLists.Add(assignedId,
            new TtGamesDx11MeshAfIndexList(assignedId, indexCount, payloadOffset, payloadLength));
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
        cursor.Skip(4, $"part {partIndex} relative-position list header");
        uint listCount = 1;
        int referenceCounterIncrements = 0;

        while (cursor.PeekUInt32($"part {partIndex} relative-position sentinel scan") != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (listCount >= MaximumRelativePositionLists)
                throw new InvalidDataException(
                    $"Part {partIndex} relative-position list table exceeds {MaximumRelativePositionLists:N0} entries.");
            cursor.Skip(8, $"part {partIndex} relative-position list table entry");
            listCount++;
        }

        _ = cursor.ReadUInt32($"part {partIndex} relative-position list table terminator");
        // The inspected MESHAF override advances a second word after consuming the sentinel.
        cursor.Skip(4, $"part {partIndex} relative-position list-array preamble");
        for (int listIndex = 0; listIndex < listCount; listIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint recordCount = cursor.ReadUInt32(
                $"part {partIndex} relative-position list {listIndex} record count");
            ValidateCount(recordCount, MaximumRelativeRecordCount,
                $"part {partIndex} relative-position record count");

            if (recordCount == 0)
            {
                cursor.Skip(4, $"part {partIndex} relative-position empty-record size preamble");
                uint positionByteLength = cursor.ReadUInt32(
                    $"part {partIndex} relative-position byte length");
                if (positionByteLength > MaximumPayloadBytes)
                    throw new InvalidDataException(
                        $"Part {partIndex} relative-position byte length {positionByteLength:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
                cursor.Skip(positionByteLength, $"part {partIndex} relative-position raw bytes");
                referenceCounterIncrements++;

                uint tupleCount = cursor.ReadUInt32($"part {partIndex} relative-position tuple count");
                ValidateCount(tupleCount, MaximumRelativeRecordCount,
                    $"part {partIndex} relative-position tuple count");
                cursor.Skip(checked((long)tupleCount * 4),
                    $"part {partIndex} relative-position tuples");
                if (tupleCount > 0)
                    referenceCounterIncrements++;

                uint unknownValueCount = cursor.ReadUInt32(
                    $"part {partIndex} relative-position unknown-value count");
                ValidateCount(unknownValueCount, MaximumRelativeRecordCount,
                    $"part {partIndex} relative-position unknown-value count");
                cursor.Skip(checked((long)unknownValueCount * 4),
                    $"part {partIndex} relative-position unknown values");
                cursor.Skip(4, $"part {partIndex} relative-position empty-record trailer");
                referenceCounterIncrements++;
            }
            else
            {
                cursor.Skip(checked((long)recordCount * 12),
                    $"part {partIndex} relative-position vector records");
                cursor.Skip(21, $"part {partIndex} relative-position record trailer");
                referenceCounterIncrements = checked(referenceCounterIncrements + 2);
            }
        }

        long consumed = cursor.Position - start;
        if (consumed > MaximumPayloadBytes)
            throw new InvalidDataException(
                $"Part {partIndex} relative-position region {consumed:N0} exceeds the {MaximumPayloadBytes:N0}-byte limit.");
        return new RelativePositionResult(listCount, referenceCounterIncrements);
    }

    private static int IncrementReferenceCounter(int value, int increment)
    {
        int result = checked(value + increment);
        if (result > MaximumReferenceId)
            throw new InvalidDataException(
                $"Legacy MESH reference counter {result} exceeds the positive signed 16-bit reference-ID range.");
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
