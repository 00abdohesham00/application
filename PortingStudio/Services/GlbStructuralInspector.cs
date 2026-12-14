using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbStructuralInspectionReport(
    string SourcePath,
    long FileLength,
    int JsonChunkLength,
    long? BinaryChunkLength,
    IReadOnlyList<string> ChunkTypes,
    int MeshCount,
    int NodeCount,
    int MaterialCount,
    int BufferCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Bounded, read-only structural validation for GLB 2.0 containers.
/// It validates the container and JSON metadata only; it does not decode meshes,
/// images, animations, or establish target-console compatibility.
/// </summary>
public sealed class GlbStructuralInspector
{
    private const uint Magic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;
    private const long MaximumFileBytes = 512L * 1024 * 1024;
    private const int MaximumJsonBytes = 32 * 1024 * 1024;
    private const int MaximumChunks = 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public GlbStructuralInspectionReport Inspect(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        string path = Path.GetFullPath(filePath);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("GLB file was not found.", path);

        FileSystemPathSafety.RejectReparsePoints(path, "GLB source");
        if (info.Length < 20 || info.Length > MaximumFileBytes)
            throw new InvalidDataException(
                $"GLB size must be between 20 bytes and {MaximumFileBytes / (1024 * 1024)} MiB.");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 20 || stream.Length > MaximumFileBytes)
            throw new InvalidDataException("GLB size changed or exceeds the supported inspection range.");

        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
            throw new InvalidDataException("GLB magic is invalid; expected 'glTF'.");

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (version != 2)
            throw new InvalidDataException($"Only GLB version 2 is supported; found version {version}.");

        uint declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (declaredLength != stream.Length)
            throw new InvalidDataException(
                $"GLB declared length ({declaredLength}) does not match actual file length ({stream.Length}).");

        byte[]? jsonBytes = null;
        long? binaryLength = null;
        var chunkTypes = new List<string>();
        var warnings = new List<string>();
        bool seenJson = false;
        bool seenBinary = false;
        int chunkCount = 0;
        Span<byte> chunkHeader = stackalloc byte[8];

        while (stream.Position < stream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++chunkCount > MaximumChunks)
                throw new InvalidDataException($"GLB exceeds the {MaximumChunks} chunk safety limit.");

            long remaining = stream.Length - stream.Position;
            if (remaining < 8)
                throw new InvalidDataException("GLB ends with a truncated chunk header.");

            stream.ReadExactly(chunkHeader);
            uint chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader);
            uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..]);

            if ((chunkLength & 3) != 0)
                throw new InvalidDataException("GLB chunk length must be aligned to four bytes.");
            if (chunkLength > stream.Length - stream.Position)
                throw new InvalidDataException("GLB chunk extends beyond the declared container length.");

            string typeName = ChunkTypeName(chunkType);
            chunkTypes.Add(typeName);

            if (!seenJson)
            {
                if (chunkType != JsonChunk)
                    throw new InvalidDataException("The first GLB chunk must be the JSON chunk.");
                if (chunkLength == 0 || chunkLength > MaximumJsonBytes)
                    throw new InvalidDataException(
                        $"GLB JSON chunk must be between 1 byte and {MaximumJsonBytes / (1024 * 1024)} MiB.");

                jsonBytes = new byte[checked((int)chunkLength)];
                stream.ReadExactly(jsonBytes);
                seenJson = true;
            }
            else if (chunkType == JsonChunk)
            {
                throw new InvalidDataException("GLB must contain exactly one JSON chunk.");
            }
            else if (chunkType == BinaryChunk)
            {
                if (seenBinary)
                    throw new InvalidDataException("GLB must contain at most one BIN chunk.");
                if (chunkCount != 2)
                    throw new InvalidDataException("The GLB BIN chunk, when present, must immediately follow JSON.");
                seenBinary = true;
                binaryLength = chunkLength;
                stream.Seek(chunkLength, SeekOrigin.Current);
            }
            else
            {
                warnings.Add($"Unrecognized GLB chunk type {typeName} was skipped without interpretation.");
                stream.Seek(chunkLength, SeekOrigin.Current);
            }
        }

        if (jsonBytes is null)
            throw new InvalidDataException("GLB does not contain a JSON chunk.");

        cancellationToken.ThrowIfCancellationRequested();
        string json;
        try
        {
            int jsonLength = jsonBytes.Length;
            while (jsonLength > 0 && jsonBytes[jsonLength - 1] == 0x20)
                jsonLength--;
            json = StrictUtf8.GetString(jsonBytes, 0, jsonLength);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("GLB JSON chunk is not valid UTF-8.", ex);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 64
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("GLB JSON chunk is not valid JSON.", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("GLB JSON root must be an object.");

            if (!root.TryGetProperty("asset", out JsonElement asset) ||
                asset.ValueKind != JsonValueKind.Object ||
                !asset.TryGetProperty("version", out JsonElement assetVersion) ||
                assetVersion.ValueKind != JsonValueKind.String ||
                assetVersion.GetString() != "2.0")
                throw new InvalidDataException("GLB JSON must declare asset.version as '2.0'.");

            int meshCount = CountArray(root, "meshes");
            int nodeCount = CountArray(root, "nodes");
            int materialCount = CountArray(root, "materials");
            int bufferCount = ValidateBuffers(root, binaryLength, warnings);
            long? embeddedBufferLength = ReadEmbeddedBufferLength(root);
            ValidateBufferViewsAndAccessors(root, embeddedBufferLength, cancellationToken);
            ValidateNodeMeshReferences(root);

            return new GlbStructuralInspectionReport(
                path,
                stream.Length,
                jsonBytes.Length,
                binaryLength,
                chunkTypes.AsReadOnly(),
                meshCount,
                nodeCount,
                materialCount,
                bufferCount,
                warnings.AsReadOnly());
        }
    }

    private static int CountArray(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out JsonElement value))
            return 0;
        if (value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"GLB JSON property '{property}' must be an array.");
        return value.GetArrayLength();
    }

    private static int ValidateBuffers(
        JsonElement root,
        long? binaryLength,
        List<string> warnings)
    {
        if (!root.TryGetProperty("buffers", out JsonElement buffers))
        {
            if (binaryLength.HasValue)
                warnings.Add("A BIN chunk exists but the JSON document declares no buffers.");
            return 0;
        }

        if (buffers.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB JSON property 'buffers' must be an array.");
        if (buffers.GetArrayLength() > 1)
            throw new InvalidDataException("A GLB 2.0 container may declare at most one embedded buffer.");

        if (buffers.GetArrayLength() == 0)
        {
            if (binaryLength.HasValue)
                warnings.Add("A BIN chunk exists but the JSON buffer array is empty.");
            return 0;
        }

        JsonElement buffer = buffers[0];
        if (buffer.ValueKind != JsonValueKind.Object ||
            !buffer.TryGetProperty("byteLength", out JsonElement byteLengthElement) ||
            !byteLengthElement.TryGetInt64(out long byteLength) ||
            byteLength < 0)
            throw new InvalidDataException("GLB embedded buffer must declare a non-negative integer byteLength.");

        if (buffer.TryGetProperty("uri", out _))
            throw new InvalidDataException("GLB embedded buffer must not declare an external URI.");

        if (!binaryLength.HasValue)
            throw new InvalidDataException("GLB declares an embedded buffer but has no BIN chunk.");

        if (byteLength > binaryLength.Value || binaryLength.Value - byteLength > 3)
            throw new InvalidDataException(
                "GLB BIN chunk length must cover buffer.byteLength with no more than three padding bytes.");

        return 1;
    }


    private static long? ReadEmbeddedBufferLength(JsonElement root)
    {
        if (!root.TryGetProperty("buffers", out JsonElement buffers) ||
            buffers.ValueKind != JsonValueKind.Array || buffers.GetArrayLength() == 0)
            return null;
        return buffers[0].GetProperty("byteLength").GetInt64();
    }

    private static void ValidateBufferViewsAndAccessors(JsonElement root, long? bufferLength, CancellationToken cancellationToken)
    {
        JsonElement views = default;
        bool hasViews = root.TryGetProperty("bufferViews", out views);
        if (hasViews && views.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB bufferViews must be an array.");
        if (hasViews)
        {
            for (int i = 0; i < views.GetArrayLength(); i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonElement view = views[i];
                if (view.ValueKind != JsonValueKind.Object || !TryNonNegativeInt64(view, "byteLength", out long length) || length == 0)
                    throw new InvalidDataException($"GLB bufferView {i} must declare a positive byteLength.");
                long offset = view.TryGetProperty("byteOffset", out _) ? RequiredNonNegativeInt64(view, "byteOffset", i) : 0;
                if ((offset & 3) != 0)
                    throw new InvalidDataException($"GLB bufferView {i} byteOffset must be four-byte aligned.");
                if (!view.TryGetProperty("buffer", out JsonElement bufferElement) ||
                    !bufferElement.TryGetInt32(out int bufferIndex) || bufferIndex != 0 || !bufferLength.HasValue)
                    throw new InvalidDataException($"GLB bufferView {i} must reference embedded buffer 0.");
                if (offset > bufferLength.Value || length > bufferLength.Value - offset)
                    throw new InvalidDataException($"GLB bufferView {i} extends beyond the embedded buffer.");
                if (view.TryGetProperty("byteStride", out JsonElement strideElement) &&
                    (!strideElement.TryGetInt32(out int stride) || stride < 4 || stride > 252 || (stride & 3) != 0))
                    throw new InvalidDataException($"GLB bufferView {i} has an invalid byteStride.");
                if (view.TryGetProperty("target", out JsonElement targetElement) &&
                    (!targetElement.TryGetInt32(out int target) || (target != 34962 && target != 34963)))
                    throw new InvalidDataException($"GLB bufferView {i} has an invalid target.");
            }
        }

        if (!root.TryGetProperty("accessors", out JsonElement accessors))
            return;
        if (accessors.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB accessors must be an array.");
        for (int i = 0; i < accessors.GetArrayLength(); i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonElement accessor = accessors[i];
            if (accessor.ValueKind != JsonValueKind.Object ||
                !TryNonNegativeInt64(accessor, "count", out long count) || count == 0 ||
                !accessor.TryGetProperty("componentType", out JsonElement componentElement) ||
                !componentElement.TryGetInt32(out int componentType) ||
                !accessor.TryGetProperty("type", out JsonElement typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"GLB accessor {i} has invalid required metadata.");
            int componentBytes = componentType switch
            {
                5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4,
                _ => throw new InvalidDataException($"GLB accessor {i} has an unsupported componentType.")
            };
            (int columns, int rows) = typeElement.GetString() switch
            {
                "SCALAR" => (1, 1), "VEC2" => (1, 2), "VEC3" => (1, 3), "VEC4" => (1, 4),
                "MAT2" => (2, 2), "MAT3" => (3, 3), "MAT4" => (4, 4),
                _ => throw new InvalidDataException($"GLB accessor {i} has an unsupported type.")
            };
            long columnBytes = (long)rows * componentBytes;
            if (columns > 1 && componentBytes < 4) columnBytes = (columnBytes + 3) / 4 * 4;
            long elementBytes = checked(columnBytes * columns);
            long accessorOffset = accessor.TryGetProperty("byteOffset", out _) ? RequiredNonNegativeInt64(accessor, "byteOffset", i) : 0;
            if (accessorOffset % componentBytes != 0)
                throw new InvalidDataException($"GLB accessor {i} byteOffset is misaligned.");

            if (accessor.TryGetProperty("bufferView", out JsonElement viewElement))
            {
                if (!viewElement.TryGetInt32(out int viewIndex) || !hasViews || viewIndex < 0 || viewIndex >= views.GetArrayLength())
                    throw new InvalidDataException($"GLB accessor {i} references an invalid bufferView.");
                JsonElement view = views[viewIndex];
                long viewLength = view.GetProperty("byteLength").GetInt64();
                long stride = view.TryGetProperty("byteStride", out JsonElement strideElement) ? strideElement.GetInt64() : elementBytes;
                if (stride < elementBytes || stride % componentBytes != 0 || accessorOffset > viewLength ||
                    checked(accessorOffset + checked((count - 1) * stride) + elementBytes) > viewLength)
                    throw new InvalidDataException($"GLB accessor {i} exceeds its bufferView bounds or alignment.");
            }
            else if (accessorOffset != 0)
            {
                throw new InvalidDataException($"GLB accessor {i} without a bufferView cannot declare byteOffset.");
            }
            else if (!accessor.TryGetProperty("sparse", out _))
            {
                throw new InvalidDataException($"GLB accessor {i} has no bufferView or sparse data.");
            }

            if (accessor.TryGetProperty("sparse", out JsonElement sparse))
                ValidateSparseAccessor(sparse, i, count, componentBytes, elementBytes, views, hasViews);
        }
    }

    private static void ValidateSparseAccessor(
        JsonElement sparse, int accessorIndex, long accessorCount, int componentBytes,
        long elementBytes, JsonElement views, bool hasViews)
    {
        if (sparse.ValueKind != JsonValueKind.Object ||
            !TryNonNegativeInt64(sparse, "count", out long sparseCount) ||
            sparseCount == 0 || sparseCount > accessorCount ||
            !sparse.TryGetProperty("indices", out JsonElement indices) ||
            indices.ValueKind != JsonValueKind.Object ||
            !indices.TryGetProperty("bufferView", out JsonElement indexViewElement) ||
            !indexViewElement.TryGetInt32(out int indexViewIndex) ||
            !sparse.TryGetProperty("values", out JsonElement values) ||
            values.ValueKind != JsonValueKind.Object ||
            !values.TryGetProperty("bufferView", out JsonElement valueViewElement) ||
            !valueViewElement.TryGetInt32(out int valueViewIndex))
            throw new InvalidDataException($"GLB accessor {accessorIndex} has invalid sparse metadata.");

        int indexComponentBytes = indices.TryGetProperty("componentType", out JsonElement indexType) &&
            indexType.TryGetInt32(out int indexComponentType)
            ? indexComponentType switch
            {
                5121 => 1, 5123 => 2, 5125 => 4,
                _ => throw new InvalidDataException($"GLB accessor {accessorIndex} has an invalid sparse index componentType.")
            }
            : throw new InvalidDataException($"GLB accessor {accessorIndex} has no valid sparse index componentType.");

        if (!hasViews || indexViewIndex < 0 || indexViewIndex >= views.GetArrayLength() ||
            valueViewIndex < 0 || valueViewIndex >= views.GetArrayLength())
            throw new InvalidDataException($"GLB accessor {accessorIndex} sparse data references an invalid bufferView.");

        JsonElement indexView = views[indexViewIndex];
        JsonElement valueView = views[valueViewIndex];
        if (indexView.TryGetProperty("byteStride", out _) || valueView.TryGetProperty("byteStride", out _))
            throw new InvalidDataException($"GLB accessor {accessorIndex} sparse bufferViews must not define byteStride.");

        long indexOffset = indices.TryGetProperty("byteOffset", out _)
            ? RequiredNonNegativeInt64(indices, "byteOffset", accessorIndex) : 0;
        long valueOffset = values.TryGetProperty("byteOffset", out _)
            ? RequiredNonNegativeInt64(values, "byteOffset", accessorIndex) : 0;
        if (indexOffset % indexComponentBytes != 0 || valueOffset % componentBytes != 0)
            throw new InvalidDataException($"GLB accessor {accessorIndex} sparse data is misaligned.");

        long indexBytes = checked(sparseCount * indexComponentBytes);
        long valueBytes = checked(sparseCount * elementBytes);
        long indexLength = indexView.GetProperty("byteLength").GetInt64();
        long valueLength = valueView.GetProperty("byteLength").GetInt64();
        if (indexOffset > indexLength || indexBytes > indexLength - indexOffset ||
            valueOffset > valueLength || valueBytes > valueLength - valueOffset)
            throw new InvalidDataException($"GLB accessor {accessorIndex} sparse data exceeds its bufferView bounds.");
    }

    private static long RequiredNonNegativeInt64(JsonElement element, string property, int index)
    {
        if (!TryNonNegativeInt64(element, property, out long value))
            throw new InvalidDataException($"GLB element {index} has an invalid {property}.");
        return value;
    }

    private static bool TryNonNegativeInt64(JsonElement element, string property, out long value)
    {
        value = 0;
        return element.TryGetProperty(property, out JsonElement number) && number.TryGetInt64(out value) && value >= 0;
    }

    private static void ValidateNodeMeshReferences(JsonElement root)
    {
        if (!root.TryGetProperty("nodes", out JsonElement nodes)) return;
        if (nodes.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB nodes must be an array.");
        int meshCount = root.TryGetProperty("meshes", out JsonElement meshes) && meshes.ValueKind == JsonValueKind.Array
            ? meshes.GetArrayLength() : 0;
        for (int i = 0; i < nodes.GetArrayLength(); i++)
        {
            JsonElement node = nodes[i];
            if (node.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"GLB node {i} must be an object.");
            if (node.TryGetProperty("mesh", out JsonElement mesh) &&
                (!mesh.TryGetInt32(out int meshIndex) || meshIndex < 0 || meshIndex >= meshCount))
                throw new InvalidDataException($"GLB node {i} references an invalid mesh.");
        }
    }

    private static string ChunkTypeName(uint type)
    {
        if (type == JsonChunk) return "JSON";
        if (type == BinaryChunk) return "BIN";
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, type);
        bool printable = bytes.ToArray().All(value => value is >= 0x20 and <= 0x7E);
        return printable ? Encoding.ASCII.GetString(bytes) : $"0x{type:X8}";
    }
}
