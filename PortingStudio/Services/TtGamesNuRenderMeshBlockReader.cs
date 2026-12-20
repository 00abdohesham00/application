using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record TtGamesNuVertexAttribute(
    byte Semantic, byte Type, byte Offset, int SizeBytes);

public sealed record TtGamesNuVertexBufferSummary(
    int Index, uint DeclaredSize, uint Flags, uint VertexCount,
    uint DescriptorVersion, int Stride, long DataOffset, long DataLength, uint ByteOffset,
    IReadOnlyList<TtGamesNuVertexAttribute> Attributes);

public sealed record TtGamesNuIndexBufferSummary(
    int Index, uint DeclaredSize, uint Flags, uint IndexCount,
    uint DeclaredElementSize, long DataOffset, long DataLength);

public sealed record TtGamesNuRenderMeshBlockSummary(
    long MarkerOffset, uint Version, uint OuterBlockSize, uint InnerRenderMeshSize,
    IReadOnlyList<TtGamesNuVertexBufferSummary> VertexBuffers,
    IReadOnlyList<TtGamesNuIndexBufferSummary> IndexBuffers,
    uint UnknownWordBeforeIndexBuffers,
    uint IndexBufferOffset, uint IndexBufferCount, uint IndexBufferBase,
    uint UnknownDrawWord, ushort PrimitiveType, uint VertexBufferUsedCount,
    uint VertexBufferInstanceBits, uint SkinMatrixMapValue,
    float[] CentreExtents0, float[] CentreExtents1, uint DefunctOptionFlags,
    long ParsedEndOffset, long TrailingBytes, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<TtGamesNuIndexInterpretation> IndexInterpretations { get; init; } =
        Array.Empty<TtGamesNuIndexInterpretation>();
}

/// <summary>
/// Bounded structural reader for the newer NuRenderMesh-style MESH layout (version >= 0xAD).
/// It records raw vertex/index payload extents but deliberately does not decode their values.
/// </summary>
public sealed class TtGamesNuRenderMeshBlockReader
{
    public const int MaximumBufferCount = 4096;
    public const int MaximumVertexCount = 10_000_000;
    public const int MaximumIndexCount = 100_000_000;
    public const int MaximumAttributeCount = 64;
    public const long MaximumBlockBytes = 512L * 1024 * 1024;

    private static readonly int[] AttributeWidths = [0, 4, 8, 12, 16, 4, 8, 4, 4, 4, 4, 2];

    public TtGamesNuRenderMeshBlockSummary Read(
        ReadOnlySpan<byte> source, long markerOffset,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (markerOffset < 4 || markerOffset > source.Length - 8 || markerOffset > int.MaxValue)
            throw new InvalidDataException("MESH marker offset is outside the source or has no preceding size field.");

        int marker = checked((int)markerOffset);
        if (!source.Slice(marker, 4).SequenceEqual("HSEM"u8))
            throw new InvalidDataException($"No HSEM marker exists at 0x{markerOffset:X}.");

        uint outerSize = BinaryPrimitives.ReadUInt32BigEndian(source.Slice(marker - 4, 4));
        if (outerSize < 12 || outerSize > MaximumBlockBytes)
            throw new InvalidDataException($"MESH outer block size {outerSize:N0} is outside the supported 12-byte to 512-MiB range.");
        long blockEndLong = checked(markerOffset + outerSize);
        if (blockEndLong > source.Length || blockEndLong > int.MaxValue)
            throw new InvalidDataException("MESH outer block extends beyond the source file.");
        int blockEnd = checked((int)blockEndLong);

        var cursor = new BoundedCursor(source, marker, blockEnd);
        cursor.ExpectFourCc("HSEM", "MESH marker");
        uint version = cursor.ReadUInt32("MESH version");
        if (version < 0xAD)
            throw new NotSupportedException($"MESH version 0x{version:X} does not use the inspected NuRenderMesh-style >=0xAD layout.");

        uint innerSize = cursor.ReadUInt32("NuRenderMesh inner size");
        uint indexBufferCount = cursor.ReadUInt32("index-buffer array count");
        uint vertexBufferCount = cursor.ReadUInt32("vertex-buffer array count");
        ValidateCount(indexBufferCount, MaximumBufferCount, "index-buffer array");
        ValidateCount(vertexBufferCount, MaximumBufferCount, "vertex-buffer array");

        var vertexBuffers = new List<TtGamesNuVertexBufferSummary>(checked((int)vertexBufferCount));
        for (int i = 0; i < vertexBufferCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint declaredSize = cursor.ReadUInt32($"vertex buffer {i} size");
            uint flags = 0;
            uint vertexCount = 0;
            uint descriptorVersion = 0;
            int stride = 0;
            long payloadOffset = cursor.Position;
            long payloadLength = 0;
            IReadOnlyList<TtGamesNuVertexAttribute> attributes = Array.Empty<TtGamesNuVertexAttribute>();

            if (declaredSize != 0)
            {
                flags = cursor.ReadUInt32($"vertex buffer {i} flags");
                vertexCount = cursor.ReadUInt32($"vertex buffer {i} vertex count");
                ValidateCount(vertexCount, MaximumVertexCount, $"vertex buffer {i} vertex count");
                cursor.ExpectFourCc("DXTV", $"vertex buffer {i} descriptor marker");
                descriptorVersion = cursor.ReadUInt32($"vertex buffer {i} descriptor version");

                var parsedAttributes = new List<TtGamesNuVertexAttribute>();
                if (descriptorVersion <= 0x2D)
                {
                    for (byte semantic = 0; semantic < 16; semantic++)
                    {
                        byte type = cursor.ReadByte($"vertex buffer {i} attribute {semantic} type");
                        byte offset = cursor.ReadByte($"vertex buffer {i} attribute {semantic} offset");
                        parsedAttributes.Add(CreateAttribute(semantic, type, offset));
                    }
                }
                else
                {
                    uint attributeCount = cursor.ReadUInt32($"vertex buffer {i} attribute count");
                    ValidateCount(attributeCount, MaximumAttributeCount, $"vertex buffer {i} attribute count");
                    for (int attributeIndex = 0; attributeIndex < attributeCount; attributeIndex++)
                    {
                        byte semantic = cursor.ReadByte($"vertex buffer {i} attribute {attributeIndex} semantic");
                        byte type = cursor.ReadByte($"vertex buffer {i} attribute {attributeIndex} type");
                        byte offset = cursor.ReadByte($"vertex buffer {i} attribute {attributeIndex} offset");
                        parsedAttributes.Add(CreateAttribute(semantic, type, offset));
                    }
                }

                cursor.Skip(6, $"vertex buffer {i} descriptor trailer");
                foreach (TtGamesNuVertexAttribute attribute in parsedAttributes)
                {
                    if (attribute.SizeBytes == 0)
                        continue;
                    if (attribute.Offset != stride)
                        throw new InvalidDataException(
                            $"Vertex buffer {i} attribute {attribute.Semantic} starts at offset {attribute.Offset}, but the inspected sequential layout expects offset {stride}; its vertex stride cannot be inferred safely.");
                    stride = checked(stride + attribute.SizeBytes);
                }
                if (vertexCount > 0 && stride <= 0)
                    throw new InvalidDataException($"Vertex buffer {i} has vertices but no non-empty attributes.");

                payloadLength = checked((long)vertexCount * stride);
                payloadOffset = cursor.Position;
                cursor.Skip(payloadLength, $"vertex buffer {i} payload");
                attributes = parsedAttributes.AsReadOnly();
            }

            // NuRenderMeshVbArrayItem stores this field after every vertex buffer,
            // including a zero-sized/empty buffer.
            uint byteOffset = cursor.ReadUInt32($"vertex buffer {i} array-item byte offset");
            vertexBuffers.Add(new(i, declaredSize, flags, vertexCount, descriptorVersion,
                stride, payloadOffset, payloadLength, byteOffset, attributes));
        }
        uint unknownBeforeIndices = cursor.ReadUInt32("word before index-buffer array");
        var indexBuffers = new List<TtGamesNuIndexBufferSummary>(checked((int)indexBufferCount));
        for (int i = 0; i < indexBufferCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint declaredSize = cursor.ReadUInt32($"index buffer {i} size");
            if (declaredSize == 0)
            {
                indexBuffers.Add(new(i, 0, 0, 0, 0, cursor.Position, 0));
                continue;
            }

            uint flags = cursor.ReadUInt32($"index buffer {i} flags");
            uint count = cursor.ReadUInt32($"index buffer {i} index count");
            uint declaredElementSize = cursor.ReadUInt32($"index buffer {i} declared element-size field");
            ValidateCount(count, MaximumIndexCount, $"index buffer {i} index count");
            // Preserve the declared field verbatim. Independent readers disagree
            // about whether it is an element width, and neither interpretation has
            // been validated against a retail sample. Keep the established two-byte
            // cursor extent for now, but warn below that subsequent draw fields may
            // be misaligned when a non-2 declared value represents a byte width.
            const uint effectiveElementSize = 2;
            long payloadLength = checked((long)count * effectiveElementSize);
            long payloadOffset = cursor.Position;
            cursor.Skip(payloadLength,
                $"index buffer {i} raw payload ({effectiveElementSize}-byte cursor extent; declared size preserved)");
            indexBuffers.Add(new(i, declaredSize, flags, count, declaredElementSize,
                payloadOffset, payloadLength));
        }

        uint indexOffset = cursor.ReadUInt32("draw index-buffer offset");
        uint drawIndexCount = cursor.ReadUInt32("draw index count");
        uint indexBase = cursor.ReadUInt32("draw index base");
        uint unknownDrawWord = cursor.ReadUInt32("draw unknown word");
        ushort primitiveType = cursor.ReadUInt16("draw primitive type");
        uint vertexBufferUsedCount = cursor.ReadUInt32("draw vertex-buffer used count");
        uint vertexBufferInstanceBits = cursor.ReadUInt32("draw vertex-buffer instance bits");
        uint skinMatrixMapValue = cursor.ReadUInt32("draw skin-matrix map value");
        cursor.Skip(16, "draw unknown 16-byte region");

        float[] centreExtents0 = ReadVector3(ref cursor, "draw centre/extents 0");
        float[] centreExtents1 = ReadVector3(ref cursor, "draw centre/extents 1");
        uint defunctOptionFlags = cursor.ReadUInt32("draw defunct option flags");

        long trailingBytes = cursor.Remaining;
        var warnings = new List<string>
        {
            "Layout is inferred from the MIT TTGames Explorer Rebirth NuRenderMesh reader; it has not been validated against a retail LEGO Batman 3 sample.",
            "Vertex and index payload bytes are preserved by offset/length only. Their byte order and index decoding remain unresolved.",
            "Index semantics and byte order remain unresolved. The declared index-size field is preserved, but this reader falls back to the established provisional two-byte cursor extent for all values; if another layout uses four-byte elements, the resulting unconsumed bytes remain visible as trailing data rather than being silently reinterpreted.",
            "The meaning of the inner size, unknown draw fields, skin-matrix map value and trailing bytes is not established.",
            "The preceding word is treated as the outer MESH block byte extent by this experimental reader; that boundary convention is not confirmed against a retail sample.",
            "Vertex payload extents are computed only for packed sequential descriptors whose offsets match the inferred stride; interleaved/padded layouts are rejected rather than guessed.",
            "Descriptor types 10 and 11 use 4-byte and 2-byte widths from a separate community HSEM parser solely for stride accounting; their value encodings and semantics remain opaque.",
            "Each vertex-buffer array item includes a following byte-offset word, including for empty buffers; the word is preserved but its reference/relocation semantics are unresolved."
        };
        foreach (TtGamesNuIndexBufferSummary indexBuffer in indexBuffers)
        {
            if (indexBuffer.DeclaredSize == 0 || indexBuffer.DeclaredElementSize is 0 or 2)
                continue;

            warnings.Add(
                $"Index buffer {indexBuffer.Index} declares element-size field {indexBuffer.DeclaredElementSize}, " +
                "but this parser consumed two bytes per index. If that field is a byte width, the following draw fields " +
                "were read from the wrong offset and must be treated as untrusted; export the full candidate HSEM block for re-analysis.");
        }

        if (trailingBytes > 0)
            warnings.Add($"The parsed NuRenderMesh fields leave {trailingBytes:N0} trailing byte(s) inside the declared outer MESH block; this count may also be affected by unresolved index-buffer cursor width.");

        var summary = new TtGamesNuRenderMeshBlockSummary(
            markerOffset, version, outerSize, innerSize,
            vertexBuffers.AsReadOnly(), indexBuffers.AsReadOnly(),
            unknownBeforeIndices, indexOffset, drawIndexCount, indexBase,
            unknownDrawWord, primitiveType, vertexBufferUsedCount,
            vertexBufferInstanceBits, skinMatrixMapValue,
            centreExtents0, centreExtents1, defunctOptionFlags,
            cursor.Position, trailingBytes, warnings.AsReadOnly());
        IReadOnlyList<TtGamesNuIndexInterpretation> interpretations =
            TtGamesNuRenderMeshIndexDiagnostics.Analyze(source, summary, cancellationToken);
        int nonEmptyIndexCount = indexBuffers.Count(item => item.DeclaredSize != 0 && item.IndexCount != 0);
        int nonEmptyVertexCount = vertexBuffers.Count(item => item.DeclaredSize != 0 && item.VertexCount != 0);
        uint diagnosticVertexCount = nonEmptyVertexCount == 1
            ? vertexBuffers.First(item => item.DeclaredSize != 0 && item.VertexCount != 0).VertexCount
            : 0;
        foreach (TtGamesNuIndexInterpretation candidate in interpretations)
        {
            warnings.Add(
                $"Index diagnostic only: buffer {candidate.BufferIndex}, {candidate.ElementSize}-byte {candidate.ByteOrder}, " +
                $"{candidate.InRangeCount:N0}/{candidate.DecodedCount:N0} values are below the sole vertex-buffer count " +
                $"({diagnosticVertexCount:N0}); candidate range {(candidate.FitsDeclaredOuterBlock ? "fits" : "exceeds")} " +
                "the provisional outer block" +
                (candidate.ReadsBeyondProvisionalExtent ? " and reads beyond the current two-byte payload extent" : "") +
                (candidate.DecodedCount == 0 ? $". {candidate.Caveat}" : "") +
                " No index interpretation is selected.");
        }
        if (nonEmptyIndexCount > 0 && nonEmptyVertexCount > 0 &&
            (nonEmptyIndexCount != 1 || nonEmptyVertexCount != 1))
            warnings.Add("Index width diagnostics were skipped because this block has multiple non-empty vertex/index buffers; buffer association and per-buffer cursor shifts are unresolved.");
        return summary with { Warnings = warnings.AsReadOnly(), IndexInterpretations = interpretations };
    }

    private static TtGamesNuVertexAttribute CreateAttribute(byte semantic, byte type, byte offset)
    {
        if (semantic > 15)
            throw new InvalidDataException($"Vertex attribute semantic {semantic} is outside the known 0-15 range.");
        if (type >= AttributeWidths.Length)
            throw new InvalidDataException($"Vertex attribute type {type} is not recognized.");
        return new(semantic, type, offset, AttributeWidths[type]);
    }

    private static float[] ReadVector3(ref BoundedCursor cursor, string label)
    {
        float[] values =
        [
            BitConverter.Int32BitsToSingle(unchecked((int)cursor.ReadUInt32(label + " X"))),
            BitConverter.Int32BitsToSingle(unchecked((int)cursor.ReadUInt32(label + " Y"))),
            BitConverter.Int32BitsToSingle(unchecked((int)cursor.ReadUInt32(label + " Z")))
        ];
        if (values.Any(value => !float.IsFinite(value)))
            throw new InvalidDataException($"{label} contains a non-finite component.");
        return values;
    }

    private static void ValidateCount(uint value, int maximum, string label)
    {
        if (value > maximum)
            throw new InvalidDataException($"{label} {value:N0} exceeds the {maximum:N0} safety limit.");
    }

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
        public long Remaining => _end - _position;

        public byte ReadByte(string label) => ReadSpan(1, label)[0];

        public ushort ReadUInt16(string label) =>
            BinaryPrimitives.ReadUInt16BigEndian(ReadSpan(2, label));

        public uint ReadUInt32(string label) =>
            BinaryPrimitives.ReadUInt32BigEndian(ReadSpan(4, label));

        public void ExpectFourCc(string expected, string label)
        {
            if (!ReadSpan(4, label).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(expected)))
                throw new InvalidDataException($"{label} does not match '{expected}'.");
        }

        public void Skip(long count, string label)
        {
            if (count < 0 || count > int.MaxValue)
                throw new InvalidDataException($"{label} has an invalid byte length {count}.");
            _ = ReadSpan((int)count, label);
        }

        private ReadOnlySpan<byte> ReadSpan(int count, string label)
        {
            if (count < 0 || _position > _end - count)
                throw new InvalidDataException($"{label} is truncated at offset 0x{_position:X}.");
            ReadOnlySpan<byte> result = _data.Slice(_position, count);
            _position = checked(_position + count);
            return result;
        }
    }
}
