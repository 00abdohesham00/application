using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbSkeletalPrimitiveMaterialBinding(
    int PrimitiveIndex,
    int? MaterialIndex,
    int VertexStart,
    int VertexCount,
    int IndexStart,
    int IndexCount);

public sealed record GlbSkeletalImportResult(
    SkeletalMeshData Mesh,
    SkeletalMeshValidationReport Validation,
    string SourceFileName,
    int MeshNodeIndex,
    int SkinIndex,
    SkeletalAnimationClip? Animation,
    SkeletalAnimationValidationReport? AnimationValidation,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<GlbSkeletalPrimitiveMaterialBinding>? PrimitiveMaterialBindings = null);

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
        JsonElement materialDefinitions = root.TryGetProperty("materials", out JsonElement materialArray)
            ? materialArray : default;
        if (materialDefinitions.ValueKind is not (JsonValueKind.Array or JsonValueKind.Undefined) ||
            (materialDefinitions.ValueKind == JsonValueKind.Array && materialDefinitions.GetArrayLength() > 16384))
            throw new InvalidDataException("GLB materials must be an array containing no more than 16384 entries.");
        int materialCount = materialDefinitions.ValueKind == JsonValueKind.Array
            ? materialDefinitions.GetArrayLength() : 0;
        var primitiveMaterialBindings = new List<GlbSkeletalPrimitiveMaterialBinding>();
        var positions = new List<Vector3>();
        var weights = new List<IReadOnlyList<BoneWeight>>();
        var normals = new List<Vector3>();
        var tangents = new List<Vector4>();
        var textureCoordinates = new List<Vector2>();
        bool? hasNormals = null, hasTangents = null, hasTextureCoordinates = null;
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
            Vector3[]? primitiveNormals = ReadOptionalVector3("NORMAL", attributes, vertexCount, accessors, views, binary);
            Vector4[]? primitiveTangents = ReadOptionalVector4("TANGENT", attributes, vertexCount, accessors, views, binary);
            Vector2[]? primitiveTextureCoordinates = ReadOptionalVector2("TEXCOORD_0", attributes, vertexCount, accessors, views, binary);
            hasNormals = CheckAttributeConsistency(hasNormals, primitiveNormals is not null, "NORMAL");
            hasTangents = CheckAttributeConsistency(hasTangents, primitiveTangents is not null, "TANGENT");
            hasTextureCoordinates = CheckAttributeConsistency(hasTextureCoordinates, primitiveTextureCoordinates is not null, "TEXCOORD_0");
            if (primitiveNormals is not null) normals.AddRange(primitiveNormals);
            if (primitiveTangents is not null) tangents.AddRange(primitiveTangents);
            if (primitiveTextureCoordinates is not null) textureCoordinates.AddRange(primitiveTextureCoordinates);
            if (positions.Count + vertexCount > MaximumVertices)
                throw new InvalidDataException("Skinned GLB exceeds the 2-million-vertex safety limit.");
            int[][] jointValues = ReadUnsignedVector4(jointsAccessor, vertexCount, accessors, views, binary);
            float[][] weightValues = ReadWeightVector4(weightsAccessor, vertexCount, accessors, views, binary);
            int[][]? jointValues1 = null;
            float[][]? weightValues1 = null;
            bool hasJoints1 = attributes.TryGetProperty("JOINTS_1", out JsonElement joints1Element);
            bool hasWeights1 = attributes.TryGetProperty("WEIGHTS_1", out JsonElement weights1Element);
            if (hasJoints1 != hasWeights1)
                throw new InvalidDataException("JOINTS_1 and WEIGHTS_1 must either both be present or both be absent.");
            if (hasJoints1)
            {
                if (!joints1Element.TryGetInt32(out int joints1Accessor) ||
                    !weights1Element.TryGetInt32(out int weights1Accessor))
                    throw new InvalidDataException("JOINTS_1 and WEIGHTS_1 must reference valid accessors.");
                jointValues1 = ReadUnsignedVector4(joints1Accessor, vertexCount, accessors, views, binary);
                weightValues1 = ReadWeightVector4(weights1Accessor, vertexCount, accessors, views, binary);
            }
            int vertexBase = positions.Count;
            int indexBase = indices.Count;
            int? materialIndex = null;
            if (primitive.TryGetProperty("material", out JsonElement materialElement))
            {
                if (!materialElement.TryGetInt32(out int parsedMaterial) ||
                    parsedMaterial < 0 || parsedMaterial >= materialCount)
                    throw new InvalidDataException($"Skinned primitive {primitiveCount} references an invalid material index.");
                materialIndex = parsedMaterial;
            }
            for (int v = 0; v < vertexCount; v++)
            {
                positions.Add(primitivePositions[v]);
                var combined = new Dictionary<int, float>();
                float sum = 0;
                for (int set = 0; set < (hasJoints1 ? 2 : 1); set++)
                {
                    int[] setJoints = set == 0 ? jointValues[v] : jointValues1![v];
                    float[] setWeights = set == 0 ? weightValues[v] : weightValues1![v];
                    for (int k = 0; k < 4; k++)
                    {
                        int joint = setJoints[k];
                        float weight = setWeights[k];
                        if (joint < 0 || joint >= jointCount)
                            throw new InvalidDataException($"Skinned primitive vertex {v} references joint {joint} outside the selected skin.");
                        if (weight < 0 || !float.IsFinite(weight))
                            throw new InvalidDataException($"Skinned primitive vertex {v} has an invalid weight.");
                        if (weight <= 0) continue;
                        sum += weight;
                        combined[joint] = combined.TryGetValue(joint, out float previous)
                            ? previous + weight : weight;
                    }
                }
                if (!float.IsFinite(sum) || sum <= 1e-8f)
                    throw new InvalidDataException($"Skinned primitive vertex {v} has zero or invalid total bone weight.");
                weights.Add(combined.OrderBy(pair => pair.Key)
                    .Select(pair => new BoneWeight(pair.Key, pair.Value / sum)).ToArray());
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
            primitiveMaterialBindings.Add(new GlbSkeletalPrimitiveMaterialBinding(
                primitiveCount, materialIndex, vertexBase, vertexCount, indexBase, primitiveIndices.Length));
            primitiveCount++;
        }
        if (primitiveCount == 0)
            throw new InvalidDataException("Selected skinned GLB mesh has no primitives.");

        var skeletalMesh = new SkeletalMeshData(
            positions, joints, weights, indices,
            hasNormals == true ? normals : null,
            hasTangents == true ? tangents : null,
            hasTextureCoordinates == true ? textureCoordinates : null);
        SkeletalMeshValidationReport validation = new SkeletalMeshDataValidator().Validate(skeletalMesh);
        (SkeletalAnimationClip? animation, SkeletalAnimationValidationReport? animationValidation) =
            ImportAnimation(root, nodes, nodeToJoint, accessors, views, binary, cancellationToken);
        var warnings = new List<string>
        {
            "Imported one embedded GLB skinned mesh node and its JOINTS_0/WEIGHTS_0 skin data into the neutral skeletal interchange model.",
            "Only one skinned mesh node, one skin, triangle-list primitives, up to JOINTS_0/WEIGHTS_0 and JOINTS_1/WEIGHTS_1, and embedded GLB buffer data are supported.",
            "Node transforms on the mesh object, morph targets and retargeting are not imported. Per-primitive material indices are preserved in the companion skeletal material-binding sidecar.",
            "Optional NORMAL and TANGENT are imported from FLOAT accessors; TEXCOORD_0 supports FLOAT or normalized unsigned-byte/unsigned-short VEC2 accessors. Each semantic must be present consistently across every primitive; other UV sets are not imported.",
            "Animation import supports one clip with LINEAR translation, rotation and scale channels targeting joints in the selected skin. STEP, CUBICSPLINE, morph-weight and non-joint channels are rejected.",
            "This is a neutral interchange import only; it does not decode encrypted PS4 game assets or generate Xbox 360-native skinning or animation resources."
        };
        if (animation is null)
            warnings.Add("The source GLB contains no skeletal animation clip.");
        return new GlbSkeletalImportResult(
            skeletalMesh, validation, Path.GetFileName(fullPath), selected.Node, selected.Skin,
            animation, animationValidation, warnings, primitiveMaterialBindings.AsReadOnly());
    }

    private sealed record AnimationChannelData(float[] Times, float[] Values, int Components);
    private sealed class AnimationTrackBuilder
    {
        public Vector3 Translation;
        public Quaternion Rotation;
        public Vector3 Scale;
        public AnimationChannelData? TranslationChannel;
        public AnimationChannelData? RotationChannel;
        public AnimationChannelData? ScaleChannel;
    }

    private static (SkeletalAnimationClip? Clip, SkeletalAnimationValidationReport? Validation) ImportAnimation(
        JsonElement root, JsonElement nodes, IReadOnlyDictionary<int, int> nodeToJoint,
        JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary,
        CancellationToken cancellationToken)
    {
        if (!root.TryGetProperty("animations", out JsonElement animations))
            return (null, null);
        if (animations.ValueKind != JsonValueKind.Array || animations.GetArrayLength() != 1)
            throw new InvalidDataException("Skinned GLB import supports exactly one animation clip when animations are present.");
        JsonElement animation = animations[0];
        JsonElement samplers = RequiredArray(animation, "samplers");
        JsonElement channels = RequiredArray(animation, "channels");
        if (samplers.GetArrayLength() is < 1 or > 4096 ||
            channels.GetArrayLength() is < 1 or > 4096)
            throw new InvalidDataException("GLB animation sampler/channel count is outside the supported 1–4096 range.");

        var tracks = new Dictionary<int, AnimationTrackBuilder>();
        var samplerUse = new HashSet<int>();
        for (int channelIndex = 0; channelIndex < channels.GetArrayLength(); channelIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonElement channel = channels[channelIndex];
            if (!channel.TryGetProperty("sampler", out JsonElement samplerElement) ||
                !samplerElement.TryGetInt32(out int samplerIndex) ||
                samplerIndex < 0 || samplerIndex >= samplers.GetArrayLength())
                throw new InvalidDataException($"GLB animation channel {channelIndex} references an invalid sampler.");
            if (!channel.TryGetProperty("target", out JsonElement target) ||
                !target.TryGetProperty("node", out JsonElement nodeElement) ||
                !nodeElement.TryGetInt32(out int nodeIndex) ||
                !nodeToJoint.TryGetValue(nodeIndex, out int jointIndex))
                throw new InvalidDataException($"GLB animation channel {channelIndex} must target a joint in the selected skin.");
            if (!target.TryGetProperty("path", out JsonElement pathElement))
                throw new InvalidDataException($"GLB animation channel {channelIndex} has no target path.");
            string path = pathElement.GetString() ?? string.Empty;
            if (path is not ("translation" or "rotation" or "scale"))
                throw new InvalidDataException($"GLB animation target path '{path}' is not a supported joint TRS path.");
            if (!samplerUse.Add(samplerIndex))
                throw new InvalidDataException("GLB animation sampler reuse is not supported; each channel must own its sampler.");
            JsonElement sampler = samplers[samplerIndex];
            string interpolation = sampler.TryGetProperty("interpolation", out JsonElement interpolationElement)
                ? interpolationElement.GetString() ?? "LINEAR" : "LINEAR";
            if (interpolation != "LINEAR")
                throw new InvalidDataException($"GLB animation interpolation '{interpolation}' is unsupported; only LINEAR is imported.");
            if (!sampler.TryGetProperty("input", out JsonElement inputElement) ||
                !inputElement.TryGetInt32(out int inputAccessor) ||
                !sampler.TryGetProperty("output", out JsonElement outputElement) ||
                !outputElement.TryGetInt32(out int outputAccessor))
                throw new InvalidDataException($"GLB animation sampler {samplerIndex} is missing input/output accessors.");

            float[] times = ReadFloatAccessor(inputAccessor, "SCALAR", 1, 1_000_000, accessors, views, binary);
            int components = path == "rotation" ? 4 : 3;
            float[] values = ReadFloatAccessor(outputAccessor, components == 4 ? "VEC4" : "VEC3",
                components, 1_000_000, accessors, views, binary);
            if (times.Length < 2 || values.Length != times.Length * components)
                throw new InvalidDataException($"GLB animation sampler {samplerIndex} must have matching input/output samples and at least two timestamps.");
            for (int i = 0; i < times.Length; i++)
                if (times[i] < 0 || (i > 0 && times[i] <= times[i - 1]))
                    throw new InvalidDataException($"GLB animation sampler {samplerIndex} input times must be non-negative and strictly increasing.");

            if (!tracks.TryGetValue(jointIndex, out AnimationTrackBuilder? builder))
            {
                JsonElement node = nodes[nodeIndex];
                if (node.TryGetProperty("matrix", out _))
                    throw new InvalidDataException($"Animated GLB joint node {nodeIndex} uses matrix instead of TRS properties.");
                builder = new AnimationTrackBuilder
                {
                    Translation = ReadNodeVector3(node, "translation", Vector3.Zero),
                    Rotation = ReadNodeQuaternion(node),
                    Scale = ReadNodeVector3(node, "scale", Vector3.One)
                };
                tracks.Add(jointIndex, builder);
            }

            var data = new AnimationChannelData(times, values, components);
            switch (path)
            {
                case "translation":
                    if (builder.TranslationChannel is not null) throw new InvalidDataException("Duplicate translation animation channel for one joint.");
                    builder.TranslationChannel = data;
                    break;
                case "rotation":
                    if (builder.RotationChannel is not null) throw new InvalidDataException("Duplicate rotation animation channel for one joint.");
                    builder.RotationChannel = data;
                    break;
                case "scale":
                    if (builder.ScaleChannel is not null) throw new InvalidDataException("Duplicate scale animation channel for one joint.");
                    builder.ScaleChannel = data;
                    break;
            }
        }

        if (tracks.Count == 0)
            throw new InvalidDataException("GLB animation contains no supported joint channels.");
        var outputTracks = new List<JointAnimationTrack>(tracks.Count);
        float duration = 0;
        foreach ((int jointIndex, AnimationTrackBuilder builder) in tracks.OrderBy(pair => pair.Key))
        {
            AnimationChannelData[] active = new[]
                { builder.TranslationChannel, builder.RotationChannel, builder.ScaleChannel }
                .Where(value => value is not null).Cast<AnimationChannelData>().ToArray();
            float[] sampleTimes = active.SelectMany(value => value.Times)
                .Distinct().OrderBy(value => value).ToArray();
            if (sampleTimes.Length is < 2 or > 1_000_000)
                throw new InvalidDataException("Merged animation track has an invalid sample count.");
            duration = Math.Max(duration, sampleTimes[^1]);
            var keyframes = new List<JointTransformKeyframe>(sampleTimes.Length);
            foreach (float time in sampleTimes)
            {
                Vector3 translation = builder.TranslationChannel is null
                    ? builder.Translation : SampleVector3(builder.TranslationChannel, time);
                Vector3 scale = builder.ScaleChannel is null
                    ? builder.Scale : SampleVector3(builder.ScaleChannel, time);
                Quaternion rotation = builder.RotationChannel is null
                    ? builder.Rotation : SampleQuaternion(builder.RotationChannel, time);
                keyframes.Add(new JointTransformKeyframe(time, translation, rotation, scale));
            }
            outputTracks.Add(new JointAnimationTrack(jointIndex, keyframes));
        }
        if (!float.IsFinite(duration) || duration <= 0)
            throw new InvalidDataException("GLB animation duration must be greater than zero.");
        string name = animation.TryGetProperty("name", out JsonElement nameElement)
            ? nameElement.GetString() ?? "animation_0" : "animation_0";
        var clip = new SkeletalAnimationClip(name, duration, outputTracks);
        SkeletalAnimationValidationReport report =
            new SkeletalAnimationDataValidator().Validate(clip, nodeToJoint.Count);
        return (clip, report);
    }

    private static Vector3 ReadNodeVector3(JsonElement node, string property, Vector3 fallback)
    {
        if (!node.TryGetProperty(property, out JsonElement value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3)
            throw new InvalidDataException($"GLB node {property} must contain exactly three numbers.");
        return new Vector3(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
    }

    private static Quaternion ReadNodeQuaternion(JsonElement node)
    {
        if (!node.TryGetProperty("rotation", out JsonElement value))
            return Quaternion.Identity;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4)
            throw new InvalidDataException("GLB node rotation must contain exactly four numbers.");
        Quaternion rotation = new(value[0].GetSingle(), value[1].GetSingle(),
            value[2].GetSingle(), value[3].GetSingle());
        if (!float.IsFinite(rotation.Length()) || rotation.LengthSquared() < 1e-12f)
            throw new InvalidDataException("GLB node rotation is invalid.");
        return Quaternion.Normalize(rotation);
    }

    private static Vector3 SampleVector3(AnimationChannelData channel, float time)
    {
        float[] value = Sample(channel, time);
        return new Vector3(value[0], value[1], value[2]);
    }

    private static Quaternion SampleQuaternion(AnimationChannelData channel, float time)
    {
        int upper = Array.BinarySearch(channel.Times, time);
        if (upper < 0) upper = ~upper;
        if (upper <= 0) return ReadAnimationQuaternion(channel, 0);
        if (upper >= channel.Times.Length) return ReadAnimationQuaternion(channel, channel.Times.Length - 1);
        if (channel.Times[upper] == time) return ReadAnimationQuaternion(channel, upper);
        int lower = upper - 1;
        float amount = (time - channel.Times[lower]) /
            (channel.Times[upper] - channel.Times[lower]);
        Quaternion first = ReadAnimationQuaternion(channel, lower);
        Quaternion second = ReadAnimationQuaternion(channel, upper);
        return NormalizeAnimationQuaternion(Quaternion.Slerp(first, second, amount));
    }

    private static Quaternion ReadAnimationQuaternion(AnimationChannelData channel, int index)
    {
        int at = index * 4;
        return NormalizeAnimationQuaternion(new Quaternion(
            channel.Values[at], channel.Values[at + 1],
            channel.Values[at + 2], channel.Values[at + 3]));
    }

    private static Quaternion NormalizeAnimationQuaternion(Quaternion value)
    {
        if (!float.IsFinite(value.Length()) || value.LengthSquared() < 1e-12f)
            throw new InvalidDataException("GLB animation contains a zero or invalid rotation quaternion.");
        return Quaternion.Normalize(value);
    }

    private static float[] Sample(AnimationChannelData channel, float time)
    {
        int upper = Array.BinarySearch(channel.Times, time);
        if (upper >= 0)
            return channel.Values.AsSpan(upper * channel.Components, channel.Components).ToArray();
        upper = ~upper;
        if (upper == 0)
            return channel.Values.AsSpan(0, channel.Components).ToArray();
        if (upper >= channel.Times.Length)
            return channel.Values.AsSpan((channel.Times.Length - 1) * channel.Components, channel.Components).ToArray();
        int lower = upper - 1;
        float amount = (time - channel.Times[lower]) / (channel.Times[upper] - channel.Times[lower]);
        var result = new float[channel.Components];
        for (int component = 0; component < channel.Components; component++)
        {
            float a = channel.Values[lower * channel.Components + component];
            float b = channel.Values[upper * channel.Components + component];
            result[component] = a + (b - a) * amount;
        }
        return result;
    }

    private static JsonElement RequiredArray(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"GLB requires a valid {name} array.");
        return value;
    }

    private static bool? CheckAttributeConsistency(bool? previous, bool present, string semantic)
    {
        if (previous.HasValue && previous.Value != present)
            throw new InvalidDataException($"Skinned GLB {semantic} must be present on every primitive or none.");
        return present;
    }

    private static Vector3[]? ReadOptionalVector3(string semantic, JsonElement attributes, int count,
        JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        if (!attributes.TryGetProperty(semantic, out JsonElement accessorElement)) return null;
        if (!accessorElement.TryGetInt32(out int accessor))
            throw new InvalidDataException($"GLB {semantic} must reference a valid accessor.");
        Vector3[] values = ReadVector3(accessor, accessors, views, binary);
        if (values.Length != count)
            throw new InvalidDataException($"GLB {semantic} accessor count must match POSITION.");
        return values;
    }

    private static Vector4[]? ReadOptionalVector4(string semantic, JsonElement attributes, int count,
        JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        if (!attributes.TryGetProperty(semantic, out JsonElement accessorElement)) return null;
        if (!accessorElement.TryGetInt32(out int accessor))
            throw new InvalidDataException($"GLB {semantic} must reference a valid accessor.");
        float[] values = ReadFloatAccessor(accessor, "VEC4", 4, MaximumVertices, accessors, views, binary);
        if (values.Length / 4 != count)
            throw new InvalidDataException($"GLB {semantic} accessor count must match POSITION.");
        var result = new Vector4[count];
        for (int i = 0; i < count; i++)
        {
            float handedness = values[i * 4 + 3];
            if (Math.Abs(Math.Abs(handedness) - 1f) > 0.001f)
                throw new InvalidDataException($"GLB {semantic} vertex {i} tangent handedness must be -1 or 1.");
            result[i] = new Vector4(values[i * 4], values[i * 4 + 1], values[i * 4 + 2], handedness);
        }
        return result;
    }

    private static Vector2[]? ReadOptionalVector2(string semantic, JsonElement attributes, int count,
        JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary)
    {
        if (!attributes.TryGetProperty(semantic, out JsonElement accessorElement)) return null;
        if (!accessorElement.TryGetInt32(out int accessor))
            throw new InvalidDataException($"GLB {semantic} must reference a valid accessor.");
        JsonElement uvAccessor = GetAccessor(accessor, accessors);
        if (uvAccessor.GetProperty("type").GetString() != "VEC2")
            throw new InvalidDataException($"GLB {semantic} must use a VEC2 accessor.");
        int componentType = uvAccessor.GetProperty("componentType").GetInt32();
        bool normalized = uvAccessor.TryGetProperty("normalized", out JsonElement normalizedElement) &&
            normalizedElement.GetBoolean();
        int componentWidth = componentType switch
        {
            5126 => 4,
            5121 => 1,
            5123 => 2,
            _ => throw new InvalidDataException($"GLB {semantic} must use FLOAT, unsigned byte or unsigned short components.")
        };
        if ((componentType == 5126 && normalized) ||
            (componentType != 5126 && !normalized))
            throw new InvalidDataException($"GLB {semantic} integer components must be normalized and FLOAT components must not be normalized.");
        int accessorCount = GetCount(uvAccessor, MaximumVertices);
        if (accessorCount != count)
            throw new InvalidDataException($"GLB {semantic} accessor count must match POSITION.");
        ReadOnlySpan<byte> data = GetAccessorBytes(uvAccessor, views, binary, 2 * componentWidth, out int stride);
        int offset = GetOffset(uvAccessor);
        var result = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            float x = ReadNormalizedUvComponent(data, offset + i * stride, componentType);
            float y = ReadNormalizedUvComponent(data, offset + i * stride + componentWidth, componentType);
            result[i] = new Vector2(x, y);
        }
        return result;
    }

    private static float ReadNormalizedUvComponent(ReadOnlySpan<byte> data, int offset, int componentType) =>
        componentType switch
        {
            5126 => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4))),
            5121 => data[offset] / 255f,
            5123 => BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)) / 65535f,
            _ => throw new InvalidDataException("Unsupported texture-coordinate component type.")
        };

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
        if (accessor.TryGetProperty("normalized", out JsonElement normalizedElement) &&
            normalizedElement.ValueKind == JsonValueKind.True)
            throw new InvalidDataException("Mesh index accessors must not be normalized.");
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
        bool hasExplicitStride = view.TryGetProperty("byteStride", out JsonElement strideElement);
        stride = hasExplicitStride ? strideElement.GetInt32() : elementBytes;
        int accessorOffset = GetOffset(accessor);
        int count = GetCount(accessor, MaximumIndices);
        int componentType = accessor.GetProperty("componentType").GetInt32();
        int componentWidth = componentType switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5125 or 5126 => 4,
            _ => throw new InvalidDataException("GLB accessor component type is unsupported.")
        };
        long end = (long)accessorOffset + (long)(count - 1) * stride + elementBytes;
        if (viewOffset < 0 || viewLength < 0 ||
            (hasExplicitStride && (stride is < 4 or > 252 || stride % 4 != 0)) ||
            stride < elementBytes || stride % componentWidth != 0 ||
            ((long)viewOffset + accessorOffset) % componentWidth != 0 ||
            end > viewLength || (long)viewOffset + viewLength > binary.Length)
            throw new InvalidDataException("GLB accessor alignment, byteStride or range is invalid for its embedded bufferView.");
        return binary.Span.Slice(viewOffset, viewLength);
    }
}
