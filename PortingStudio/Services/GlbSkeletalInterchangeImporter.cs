using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbSkeletalImportResult(
    SkeletalMeshData Mesh,
    SkeletalMeshValidationReport Validation,
    string SourceFileName,
    int MeshNodeIndex,
    int SkinIndex,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Imports one embedded, skinned glTF 2.0 binary asset into the engine-neutral
/// skeletal interchange model. This is not a proprietary PS4 decoder or an
/// Xbox 360-native skinning/animation exporter.
/// </summary>
public sealed class GlbSkeletalInterchangeImporter
{
    private const uint GlbMagic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinChunk = 0x004E4942;
    private const int MaximumFileBytes = 256 * 1024 * 1024;
    private const int MaximumVertices = 2_000_000;
    private const int MaximumIndices = 6_000_000;
    private const int MaximumJoints = 256;

    public GlbSkeletalImportResult Import(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The GLB source file was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "GLB skeletal source");
        var info = new FileInfo(fullPath);
        if (info.Length is < 20 or > MaximumFileBytes)
            throw new InvalidDataException("GLB file size is outside the supported 20-byte to 256-MiB range.");

        byte[] file = File.ReadAllBytes(fullPath);
        cancellationToken.ThrowIfCancellationRequested();
        if (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0, 4)) != GlbMagic ||
            BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4, 4)) != 2 ||
            BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8, 4)) != file.Length)
            throw new InvalidDataException("The source is not a valid GLB 2.0 binary container.");

        int cursor = 12;
        byte[]? jsonBytes = null;
        ReadOnlyMemory<byte> binary = ReadOnlyMemory<byte>.Empty;
        while (cursor < file.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Length - cursor < 8)
                throw new InvalidDataException("GLB chunk header is truncated.");
            int length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(cursor, 4)));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(cursor + 4, 4));
            cursor += 8;
            if (length < 0 || length > file.Length - cursor)
                throw new InvalidDataException("GLB chunk length exceeds the file boundary.");
            if (type == JsonChunk)
            {
                if (jsonBytes is not null)
                    throw new InvalidDataException("GLB contains more than one JSON chunk.");
                jsonBytes = file.AsSpan(cursor, length).ToArray();
            }
            else if (type == BinChunk)
            {
                if (!binary.IsEmpty)
                    throw new InvalidDataException("GLB contains more than one embedded BIN chunk.");
                binary = file.AsMemory(cursor, length);
            }
            cursor = checked(cursor + length);
        }
        if (jsonBytes is null)
            throw new InvalidDataException("GLB JSON chunk is missing.");

        using JsonDocument document = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { MaxDepth = 64 });
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("asset", out JsonElement asset) ||
            asset.GetProperty("version").GetString() != "2.0")
            throw new InvalidDataException("Only glTF 2.0 assets are supported.");
        JsonElement nodes = RequiredArray(root, "nodes");
        JsonElement meshes = RequiredArray(root, "meshes");
        JsonElement skins = RequiredArray(root, "skins");
        JsonElement accessors = RequiredArray(root, "accessors");
        JsonElement views = RequiredArray(root, "bufferViews");

        var candidates = new List<(int Node, int Mesh, int Skin)>();
        for (int i = 0; i < nodes.GetArrayLength(); i++)
        {
            JsonElement node = nodes[i];
            if (node.TryGetProperty("mesh", out JsonElement meshElement) &&
                node.TryGetProperty("skin", out JsonElement skinElement) &&
                meshElement.TryGetInt32(out int meshIndex) &&
                skinElement.TryGetInt32(out int skinIndex))
                candidates.Add((i, meshIndex, skinIndex));
        }
        if (candidates.Count != 1)
            throw new InvalidDataException($"GLB must contain exactly one node that references both a mesh and a skin; found {candidates.Count}.");
        var selected = candidates[0];
        if (selected.Mesh < 0 || selected.Mesh >= meshes.GetArrayLength() ||
            selected.Skin < 0 || selected.Skin >= skins.GetArrayLength())
            throw new InvalidDataException("Skinned mesh node references an invalid mesh or skin.");

        JsonElement skin = skins[selected.Skin];
        JsonElement jointNodes = RequiredArray(skin, "joints");
        int jointCount = jointNodes.GetArrayLength();
        if (jointCount is < 1 or > MaximumJoints)
            throw new InvalidDataException($"GLB skin joint count must be between 1 and {MaximumJoints}.");
        int[] jointNodeIndices = new int[jointCount];
        var nodeToJoint = new Dictionary<int, int>();
        for (int i = 0; i < jointCount; i++)
        {
            if (!jointNodes[i].TryGetInt32(out int nodeIndex) ||
                nodeIndex < 0 || nodeIndex >= nodes.GetArrayLength() ||
                !nodeToJoint.TryAdd(nodeIndex, i))
                throw new InvalidDataException($"GLB skin joint {i} has an invalid or duplicate node reference.");
            jointNodeIndices[i] = nodeIndex;
        }

        int[] parentNodes = Enumerable.Repeat(-1, nodes.GetArrayLength()).ToArray();
        for (int parent = 0; parent < nodes.GetArrayLength(); parent++)
        {
            if (!nodes[parent].TryGetProperty("children", out JsonElement children))
                continue;
            if (children.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"GLB node {parent} children must be an array.");
            foreach (JsonElement childElement in children.EnumerateArray())
            {
                if (!childElement.TryGetInt32(out int child) || child < 0 || child >= nodes.GetArrayLength())
                    throw new InvalidDataException($"GLB node {parent} contains an invalid child reference.");
                if (parentNodes[child] != -1)
                    throw new InvalidDataException($"GLB node {child} has more than one parent.");
                parentNodes[child] = parent;
            }
        }

        if (!root.TryGetProperty("buffers", out JsonElement buffers) ||
            buffers.ValueKind != JsonValueKind.Array || buffers.GetArrayLength() != 1 ||
            buffers[0].TryGetProperty("uri", out _))
            throw new InvalidDataException("GLB must contain exactly one embedded buffer without an external URI.");
        int declaredLength = buffers[0].GetProperty("byteLength").GetInt32();
        if (declaredLength <= 0 || declaredLength > binary.Length || binary.Length - declaredLength > 3)
            throw new InvalidDataException("GLB embedded buffer byteLength does not match the BIN chunk.");

        Matrix4x4[] inverseBind = Enumerable.Repeat(Matrix4x4.Identity, jointCount).ToArray();
        if (skin.TryGetProperty("inverseBindMatrices", out JsonElement inverseAccessor))
        {
            if (!inverseAccessor.TryGetInt32(out int inverseIndex))
                throw new InvalidDataException("GLB inverseBindMatrices must reference an accessor.");
            float[] values = ReadFloatAccessor(inverseIndex, "MAT4", 16, jointCount, accessors, views, binary);
            if (values.Length != checked(jointCount * 16))
                throw new InvalidDataException("GLB inverseBindMatrices accessor count must match the skin joint count.");
            for (int i = 0; i < jointCount; i++)
            {
                int at = i * 16;
                inverseBind[i] = new Matrix4x4(
                    values[at], values[at + 4], values[at + 8], values[at + 12],
                    values[at + 1], values[at + 5], values[at + 9], values[at + 13],
                    values[at + 2], values[at + 6], values[at + 10], values[at + 14],
                    values[at + 3], values[at + 7], values[at + 11], values[at + 15]);
            }
        }

        var joints = new SkeletonJoint[jointCount];
        for (int i = 0; i < jointCount; i++)
        {
            int nodeIndex = jointNodeIndices[i];
            int parentNode = parentNodes[nodeIndex];
            var visitedAncestors = new HashSet<int> { nodeIndex };
            while (parentNode >= 0 && !nodeToJoint.ContainsKey(parentNode))
            {
                if (!visitedAncestors.Add(parentNode))
                    throw new InvalidDataException("GLB node hierarchy contains a parent cycle.");
                parentNode = parentNodes[parentNode];
            }
            int parentJoint = parentNode >= 0 ? nodeToJoint[parentNode] : -1;
            string name = nodes[nodeIndex].TryGetProperty("name", out JsonElement nameElement)
                ? nameElement.GetString() ?? $"joint_{i}" : $"joint_{i}";
            joints[i] = new SkeletonJoint(name, parentJoint, inverseBind[i]);
        }

        JsonElement mesh = meshes[selected.Mesh];
        JsonElement primitives = RequiredArray(mesh, "primitives");
        var positions = new List<Vector3>();
        var weights = new List<IReadOnlyList<BoneWeight>>();
        var indices = new List<int>();
        int primitiveCount = 0;
        foreach (JsonElement primitive in primitives.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (primitive.TryGetProperty("mode", out JsonElement mode) &&
                (!mode.TryGetInt32(out int modeValue) || modeValue != 4))
                throw new InvalidDataException("Skinned GLB import currently supports triangle-list primitives only.");
            if (!primitive.TryGetProperty("attributes", out JsonElement attributes) ||
                !attributes.TryGetProperty("POSITION", out JsonElement positionElement) ||
                !positionElement.TryGetInt32(out int positionAccessor) ||
                !attributes.TryGetProperty("JOINTS_0", out JsonElement jointsElement) ||
                !jointsElement.TryGetInt32(out int jointsAccessor) ||
                !attributes.TryGetProperty("WEIGHTS_0", out JsonElement weightsElement) ||
                !weightsElement.TryGetInt32(out int weightsAccessor))
                throw new InvalidDataException("Every skinned primitive must provide POSITION, JOINTS_0 and WEIGHTS_0 accessors.");

            Vector3[] primitivePositions = ReadVector3(positionAccessor, accessors, views, binary);
            int vertexCount = primitivePositions.Length;
            if (positions.Count + vertexCount > MaximumVertices)
                throw new InvalidDataException("Skinned GLB exceeds the 2-million-vertex safety limit.");
            int[][] jointValues = ReadUnsignedVector4(jointsAccessor, vertexCount, accessors, views, binary);
            float[][] weightValues = ReadWeightVector4(weightsAccessor, vertexCount, accessors, views, binary);
            int vertexBase = positions.Count;
            for (int v = 0; v < vertexCount; v++)
            {
                positions.Add(primitivePositions[v]);
                float sum = weightValues[v].Sum();
                if (!float.IsFinite(sum) || sum <= 1e-8f)
                    throw new InvalidDataException($"Skinned primitive vertex {v} has zero or invalid total bone weight.");
                var influences = new List<BoneWeight>(4);
                for (int k = 0; k < 4; k++)
                {
                    int joint = jointValues[v][k];
                    float weight = weightValues[v][k];
                    if (joint < 0 || joint >= jointCount)
                        throw new InvalidDataException($"Skinned primitive vertex {v} references joint {joint} outside the selected skin.");
                    if (weight < 0 || !float.IsFinite(weight))
                        throw new InvalidDataException($"Skinned primitive vertex {v} has an invalid weight.");
                    if (weight > 0)
                        influences.Add(new BoneWeight(joint, weight / sum));
                }
                weights.Add(influences);
            }

            int[] primitiveIndices = primitive.TryGetProperty("indices", out JsonElement indexElement)
                ? ReadIndices(indexElement.GetInt32(), accessors, views, binary, vertexCount)
                : Enumerable.Range(0, vertexCount).ToArray();
            if (primitiveIndices.Length == 0 || primitiveIndices.Length % 3 != 0)
                throw new InvalidDataException("Skinned primitive indices must form a non-empty triangle list.");
            if (indices.Count + primitiveIndices.Length > MaximumIndices)
                throw new InvalidDataException("Skinned GLB exceeds the 6-million-index safety limit.");
            foreach (int index in primitiveIndices)
                indices.Add(checked(vertexBase + index));
            primitiveCount++;
        }
        if (primitiveCount == 0)
            throw new InvalidDataException("Selected skinned GLB mesh has no primitives.");

        var skeletalMesh = new SkeletalMeshData(positions, joints, weights, indices);
        SkeletalMeshValidationReport validation = new SkeletalMeshDataValidator().Validate(skeletalMesh);
        return new GlbSkeletalImportResult(
            skeletalMesh, validation, Path.GetFileName(fullPath), selected.Node, selected.Skin,
            new[]
            {
                "Imported one embedded GLB skinned mesh node and its JOINTS_0/WEIGHTS_0 skin data into the neutral skeletal interchange model.",
                "Only one skinned mesh node, one skin, triangle-list primitives, JOINTS_0/WEIGHTS_0, and embedded GLB buffer data are supported.",
                "GLB node transforms, multiple skin-weight sets, morph targets, vertex normals/tangents/UVs, material bindings, animation clips and retargeting are not imported.",
                "This is a neutral interchange import only; it does not decode encrypted PS4 game assets or generate Xbox 360-native skinning resources."
            });
    }

    private static JsonElement RequiredArray(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"GLB requires a valid {name} array.");
        return value;
    }

    private static Vector3[] ReadVector3(int index, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        float[] values = ReadFloatAccessor(index, "VEC3", 3, MaximumVertices, accessors, views, binary);
        var result = new Vector3[values.Length / 3];
        for (int i = 0; i < result.Length; i++)
            result[i] = new Vector3(values[i * 3], values[i * 3 + 1], values[i * 3 + 2]);
        return result;
    }

    private static float[] ReadFloatAccessor(int index, string type, int components, int maximum,
        JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        JsonElement accessor = GetAccessor(index, accessors);
        if (accessor.GetProperty("type").GetString() != type ||
            accessor.GetProperty("componentType").GetInt32() != 5126)
            throw new InvalidDataException($"GLB accessor {index} must be FLOAT {type}.");
        int count = GetCount(accessor, maximum);
        ReadOnlySpan<byte> data = GetAccessorBytes(accessor, views, binary, components * 4, out int stride);
        int offset = GetOffset(accessor);
        var values = new float[checked(count * components)];
        for (int i = 0; i < count; i++)
            for (int c = 0; c < components; c++)
            {
                float value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + i * stride + c * 4, 4)));
                if (!float.IsFinite(value))
                    throw new InvalidDataException($"GLB accessor {index} contains a non-finite value.");
                values[i * components + c] = value;
            }
        return values;
    }

    private static int[][] ReadUnsignedVector4(int index, int expectedCount, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        JsonElement accessor = GetAccessor(index, accessors);
        if (accessor.GetProperty("type").GetString() != "VEC4")
            throw new InvalidDataException("JOINTS_0 must use a VEC4 accessor.");
        int component = accessor.GetProperty("componentType").GetInt32();
        int width = component switch { 5121 => 1, 5123 => 2, _ => throw new InvalidDataException("JOINTS_0 must use unsigned byte or unsigned short components.") };
        int count = GetCount(accessor, MaximumVertices);
        if (count != expectedCount || accessor.TryGetProperty("normalized", out JsonElement norm) && norm.GetBoolean())
            throw new InvalidDataException("JOINTS_0 count must match POSITION and must not be normalized.");
        ReadOnlySpan<byte> data = GetAccessorBytes(accessor, views, binary, 4 * width, out int stride);
        int offset = GetOffset(accessor);
        var result = new int[count][];
        for (int i = 0; i < count; i++)
        {
            result[i] = new int[4];
            for (int c = 0; c < 4; c++)
                result[i][c] = width == 1 ? data[offset + i * stride + c] :
                    BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + i * stride + c * 2, 2));
        }
        return result;
    }

    private static float[][] ReadWeightVector4(int index, int expectedCount, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        JsonElement accessor = GetAccessor(index, accessors);
        if (accessor.GetProperty("type").GetString() != "VEC4")
            throw new InvalidDataException("WEIGHTS_0 must use a VEC4 accessor.");
        int component = accessor.GetProperty("componentType").GetInt32();
        bool normalized = accessor.TryGetProperty("normalized", out JsonElement normalizedElement) && normalizedElement.GetBoolean();
        int width = component switch { 5126 => 4, 5121 => 1, 5123 => 2, _ => throw new InvalidDataException("WEIGHTS_0 must use FLOAT, unsigned byte or unsigned short components.") };
        if (component == 5126 && normalized)
            throw new InvalidDataException("FLOAT WEIGHTS_0 accessors must not be marked normalized.");
        if (component != 5126 && !normalized)
            throw new InvalidDataException("Integer WEIGHTS_0 accessors must set normalized=true.");
        int count = GetCount(accessor, MaximumVertices);
        if (count != expectedCount)
            throw new InvalidDataException("WEIGHTS_0 count must match POSITION.");
        ReadOnlySpan<byte> data = GetAccessorBytes(accessor, views, binary, 4 * width, out int stride);
        int offset = GetOffset(accessor);
        var result = new float[count][];
        for (int i = 0; i < count; i++)
        {
            result[i] = new float[4];
            for (int c = 0; c < 4; c++)
            {
                int at = offset + i * stride + c * width;
                result[i][c] = component switch
                {
                    5126 => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(at, 4))),
                    5121 => data[at] / 255f,
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(at, 2)) / 65535f,
                    _ => 0
                };
            }
        }
        return result;
    }

    private static int[] ReadIndices(int index, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary, int vertexCount)
    {
        JsonElement accessor = GetAccessor(index, accessors);
        if (accessor.GetProperty("type").GetString() != "SCALAR")
            throw new InvalidDataException("Skinned mesh indices must use SCALAR accessors.");
        int component = accessor.GetProperty("componentType").GetInt32();
        int width = component switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException("Mesh indices must use unsigned byte, short or int components.") };
        int count = GetCount(accessor, MaximumIndices);
        ReadOnlySpan<byte> data = GetAccessorBytes(accessor, views, binary, width, out int stride);
        int offset = GetOffset(accessor);
        var result = new int[count];
        for (int i = 0; i < count; i++)
        {
            uint value = width switch
            {
                1 => data[offset + i * stride],
                2 => BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset + i * stride, 2)),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + i * stride, 4))
            };
            if (value >= vertexCount)
                throw new InvalidDataException($"Skinned mesh index {i} references a vertex outside the primitive.");
            result[i] = checked((int)value);
        }
        return result;
    }

    private static JsonElement GetAccessor(int index, JsonElement accessors)
    {
        if (index < 0 || index >= accessors.GetArrayLength())
            throw new InvalidDataException("GLB primitive references an invalid accessor.");
        return accessors[index];
    }

    private static int GetCount(JsonElement accessor, int maximum)
    {
        if (!accessor.TryGetProperty("count", out JsonElement value) ||
            !value.TryGetInt32(out int count) || count < 1 || count > maximum)
            throw new InvalidDataException("GLB accessor count is outside the supported limit.");
        return count;
    }

    private static int GetOffset(JsonElement accessor)
    {
        int offset = accessor.TryGetProperty("byteOffset", out JsonElement value) ? value.GetInt32() : 0;
        if (offset < 0) throw new InvalidDataException("GLB accessor byteOffset cannot be negative.");
        return offset;
    }

    private static ReadOnlySpan<byte> GetAccessorBytes(JsonElement accessor, JsonElement views,
        ReadOnlyMemory<byte> binary, int elementBytes, out int stride)
    {
        if (accessor.TryGetProperty("sparse", out _))
            throw new InvalidDataException("Sparse GLB accessors are not supported by the skinned-mesh importer.");
        if (!accessor.TryGetProperty("bufferView", out JsonElement viewElement) ||
            !viewElement.TryGetInt32(out int viewIndex) || viewIndex < 0 || viewIndex >= views.GetArrayLength())
            throw new InvalidDataException("GLB accessor must reference an embedded bufferView.");
        JsonElement view = views[viewIndex];
        if (view.TryGetProperty("buffer", out JsonElement bufferElement) &&
            (!bufferElement.TryGetInt32(out int bufferIndex) || bufferIndex != 0))
            throw new InvalidDataException("Only the first embedded GLB buffer is supported.");
        int viewOffset = view.TryGetProperty("byteOffset", out JsonElement viewOffsetElement) ? viewOffsetElement.GetInt32() : 0;
        int viewLength = view.GetProperty("byteLength").GetInt32();
        stride = view.TryGetProperty("byteStride", out JsonElement strideElement) ? strideElement.GetInt32() : elementBytes;
        int accessorOffset = GetOffset(accessor);
        int count = GetCount(accessor, MaximumIndices);
        long end = (long)accessorOffset + (long)(count - 1) * stride + elementBytes;
        if (viewOffset < 0 || viewLength < 0 || stride < elementBytes || end > viewLength ||
            (long)viewOffset + viewLength > binary.Length)
            throw new InvalidDataException("GLB accessor exceeds its embedded bufferView or binary chunk.");
        return binary.Span.Slice(viewOffset, viewLength);
    }
}
