using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbGeometryImportResult(
    string SourcePath,
    string OutputObjPath,
    int MeshesImported,
    int PrimitivesImported,
    int VerticesWritten,
    int TrianglesWritten,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Extracts bounded triangle POSITION geometry and optional NORMAL/TEXCOORD_0
/// attributes from embedded-buffer GLB 2.0 files into a portable OBJ intermediate.
/// Active-scene node transforms and mesh instances are applied; materials, skins, morph targets and animation are not decoded.
/// </summary>
public sealed class GlbGeometryImporter
{
    private const long MaximumFileBytes = 512L * 1024 * 1024;
    private const int MaximumJsonBytes = 32 * 1024 * 1024;
    private const int MaximumVertices = 2_000_000;
    private const int MaximumTriangles = 10_000_000;
    private const int MaximumNodeHierarchyDepth = 256;

    public GlbGeometryImportResult ExportObj(
        string glbPath,
        string outputObjPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(glbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputObjPath);

        string source = Path.GetFullPath(glbPath);
        string output = Path.GetFullPath(outputObjPath);
        if (string.Equals(source, output, PathComparison()))
            throw new IOException("GLB geometry export cannot overwrite its source.");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("GLB geometry export output already exists.");
        FileSystemPathSafety.RejectReparsePoints(source, "GLB geometry source");
        FileSystemPathSafety.RejectReparsePoints(output, "GLB geometry output path");

        // Hold one read-only handle across structural inspection and geometry
        // extraction. This prevents a source replacement between the two passes
        // and allows cancellation while the bounded GLB buffer is read.
        using var sourceStream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        long sourceLength = sourceStream.Length;
        if (sourceLength is < 20 or > MaximumFileBytes)
            throw new InvalidDataException("GLB source is outside the supported 20-byte to 512-MiB range.");

        _ = new GlbStructuralInspector().Inspect(source, cancellationToken);
        byte[] file = new byte[checked((int)sourceLength)];
        int totalRead = 0;
        while (totalRead < file.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = sourceStream.Read(file, totalRead,
                Math.Min(128 * 1024, file.Length - totalRead));
            if (read == 0)
                throw new EndOfStreamException("GLB source ended before its original length.");
            totalRead += read;
        }
        if (sourceStream.Length != sourceLength)
            throw new IOException("GLB source length changed while it was being read.");
        ReadContainer(file, out ReadOnlyMemory<byte> jsonBytes, out ReadOnlyMemory<byte> binary);
        using JsonDocument document = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { MaxDepth = 64 });
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("meshes", out JsonElement meshes) || meshes.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB contains no mesh array to import.");
        JsonElement materials = root.TryGetProperty("materials", out JsonElement materialArray)
            ? materialArray : default;
        if (materials.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array) ||
            (materials.ValueKind == JsonValueKind.Array && materials.GetArrayLength() > 16_384))
            throw new InvalidDataException("GLB materials must be an array containing no more than 16384 entries.");
        if (!root.TryGetProperty("bufferViews", out JsonElement views) || views.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("accessors", out JsonElement accessors) || accessors.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB geometry requires bufferViews and accessors.");

        List<MeshInstance> meshInstances = ResolveMeshInstances(root, meshes, cancellationToken);

        string? directory = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("The output directory could not be determined.");
        // Validate existing ancestors before creating anything, then recheck the
        // resulting directory to avoid traversing a linked parent path.
        FileSystemPathSafety.RejectReparsePoints(directory, "GLB geometry output directory");
        Directory.CreateDirectory(directory);
        FileSystemPathSafety.RejectReparsePoints(directory, "GLB geometry output directory");
        string temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var warnings = new List<string>
        {
            "GLB primitive material indices are preserved as stable usemtl labels; run GLB material extraction to generate the matching materials.mtl and image assets. Material properties are not embedded in the PSMB mesh payload.",
            "COLOR_0 vertex colors, TANGENT frames, TEXCOORD_1 and higher UV sets, and custom vertex attributes are not exported by the OBJ intermediate.",
            "POSITION supports FLOAT VEC3; NORMAL supports FLOAT or normalized signed BYTE/SHORT VEC3; TEXCOORD_0 supports FLOAT or normalized unsigned BYTE/SHORT VEC2. Only embedded buffer data is read."
        };
        int verticesWritten = 0;
        int textureCoordinatesWritten = 0;
        int normalsWritten = 0;
        int trianglesWritten = 0;
        int primitivesWritten = 0;
        int primitivesWithoutMaterial = 0;
        int triangleStripsConverted = 0;
        int triangleFansConverted = 0;

        try
        {
            using (var writer = new StreamWriter(temporary, false, new UTF8Encoding(false)))
            {
                writer.WriteLine("# Porting Studio GLB geometry extraction");
                writer.WriteLine("# Active-scene node transforms are applied to mesh instances.");
                for (int instanceIndex = 0; instanceIndex < meshInstances.Count; instanceIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    MeshInstance instance = meshInstances[instanceIndex];
                    int meshIndex = instance.MeshIndex;
                    JsonElement mesh = meshes[meshIndex];
                    if (!mesh.TryGetProperty("primitives", out JsonElement primitives) ||
                        primitives.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException($"GLB mesh {meshIndex} has no valid primitives array.");

                    for (int primitiveIndex = 0; primitiveIndex < primitives.GetArrayLength(); primitiveIndex++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        JsonElement primitive = primitives[primitiveIndex];
                        int mode = 4;
                        if (primitive.TryGetProperty("mode", out JsonElement modeElement) &&
                            !modeElement.TryGetInt32(out mode))
                            throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} has an invalid mode.");
                        if (mode is not (4 or 5 or 6))
                            throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} uses unsupported topology mode {mode}; triangle lists (4), strips (5) and fans (6) are supported.");
                        int? materialIndex = null;
                        if (primitive.TryGetProperty("material", out JsonElement materialElement))
                        {
                            if (!materialElement.TryGetInt32(out int parsedMaterial) ||
                                materials.ValueKind != JsonValueKind.Array ||
                                parsedMaterial < 0 || parsedMaterial >= materials.GetArrayLength())
                                throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} references an invalid material index.");
                            materialIndex = parsedMaterial;
                        }
                        if (!primitive.TryGetProperty("attributes", out JsonElement attributes) ||
                            attributes.ValueKind != JsonValueKind.Object ||
                            !attributes.TryGetProperty("POSITION", out JsonElement positionElement) ||
                            !positionElement.TryGetInt32(out int positionAccessor))
                            throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} has no POSITION accessor.");

                        double[] positions = ReadFloat3Accessor(
                            positionAccessor, accessors, views, binary, cancellationToken);
                        int vertexCount = positions.Length / 3;
                        ApplyPositionTransform(positions, instance.WorldTransform, cancellationToken);
                        if (vertexCount < 3 || verticesWritten > MaximumVertices - vertexCount)
                            throw new InvalidDataException("GLB geometry exceeds the 2-million-vertex import limit.");

                        double[]? normals = null;
                        if (attributes.TryGetProperty("NORMAL", out JsonElement normalElement))
                        {
                            if (!normalElement.TryGetInt32(out int normalAccessor))
                                throw new InvalidDataException("GLB NORMAL must reference an accessor.");
                            normals = ReadFloat3Accessor(normalAccessor, accessors, views, binary, cancellationToken, "NORMAL");
                            if (normals.Length != positions.Length)
                                throw new InvalidDataException("GLB NORMAL count must match POSITION count.");
                            ApplyNormalTransform(normals, instance.WorldTransform, cancellationToken);
                        }

                        double[]? textureCoordinates = null;
                        if (attributes.TryGetProperty("TEXCOORD_0", out JsonElement uvElement))
                        {
                            if (!uvElement.TryGetInt32(out int uvAccessor))
                                throw new InvalidDataException("GLB TEXCOORD_0 must reference an accessor.");
                            textureCoordinates = ReadFloat2Accessor(uvAccessor, accessors, views, binary, cancellationToken);
                            if (textureCoordinates.Length != vertexCount * 2)
                                throw new InvalidDataException("GLB TEXCOORD_0 count must match POSITION count.");
                        }

                        int[] indices;
                        if (primitive.TryGetProperty("indices", out JsonElement indexElement))
                        {
                            if (!indexElement.TryGetInt32(out int indexAccessor))
                                throw new InvalidDataException("GLB primitive indices must reference an accessor.");
                            indices = ReadIndexAccessor(indexAccessor, accessors, views, binary, cancellationToken);
                        }
                        else
                        {
                            indices = Enumerable.Range(0, vertexCount).ToArray();
                        }

                        if (indices.Length < 3)
                            throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} has fewer than three indices.");
                        if (mode == 4 && indices.Length % 3 != 0)
                            throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} has an invalid triangle-list index count.");
                        if (mode is 5 or 6)
                        {
                            long generatedTriangles = (long)indices.Length - 2;
                            if (generatedTriangles <= 0 || generatedTriangles > MaximumTriangles ||
                                trianglesWritten > MaximumTriangles - generatedTriangles)
                                throw new InvalidDataException("GLB geometry exceeds the 10-million-triangle import limit.");
                            indices = TriangulateStripOrFan(indices, mode, cancellationToken);
                            if (mode == 5) triangleStripsConverted++;
                            else triangleFansConverted++;
                        }
                        if (indices.Length == 0 || indices.Length % 3 != 0)
                            throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} could not be converted into a valid triangle list.");
                        if (trianglesWritten > MaximumTriangles - indices.Length / 3)
                            throw new InvalidDataException("GLB geometry exceeds the 10-million-triangle import limit.");
                        for (int i = 0; i < indices.Length; i++)
                        {
                            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                            if ((uint)indices[i] >= (uint)vertexCount)
                                throw new InvalidDataException($"GLB mesh {meshIndex} primitive {primitiveIndex} index {i} is outside its POSITION accessor.");
                        }

                        writer.WriteLine();
                        writer.WriteLine($"o glb_node_{instance.NodeIndex}_mesh_{meshIndex}_primitive_{primitiveIndex}");
                        if (materialIndex.HasValue)
                            writer.WriteLine($"usemtl glb_material_{materialIndex.Value:D4}");
                        else
                            primitivesWithoutMaterial++;
                        int firstObjIndex = checked(verticesWritten + 1);
                        int firstObjUvIndex = checked(textureCoordinatesWritten + 1);
                        int firstObjNormalIndex = checked(normalsWritten + 1);
                        for (int i = 0; i < vertexCount; i++)
                        {
                            if ((i & 2047) == 0) cancellationToken.ThrowIfCancellationRequested();
                            writer.Write("v ");
                            writer.Write(positions[i * 3].ToString("R", CultureInfo.InvariantCulture));
                            writer.Write(' ');
                            writer.Write(positions[i * 3 + 1].ToString("R", CultureInfo.InvariantCulture));
                            writer.Write(' ');
                            writer.WriteLine(positions[i * 3 + 2].ToString("R", CultureInfo.InvariantCulture));
                        }
                        if (textureCoordinates is not null)
                        {
                            for (int i = 0; i < vertexCount; i++)
                            {
                                if ((i & 2047) == 0) cancellationToken.ThrowIfCancellationRequested();
                                writer.Write("vt ");
                                writer.Write(textureCoordinates[i * 2].ToString("R", CultureInfo.InvariantCulture));
                                writer.Write(' ');
                                writer.WriteLine(textureCoordinates[i * 2 + 1].ToString("R", CultureInfo.InvariantCulture));
                            }
                        }
                        if (normals is not null)
                        {
                            for (int i = 0; i < vertexCount; i++)
                            {
                                if ((i & 2047) == 0) cancellationToken.ThrowIfCancellationRequested();
                                writer.Write("vn ");
                                writer.Write(normals[i * 3].ToString("R", CultureInfo.InvariantCulture));
                                writer.Write(' ');
                                writer.Write(normals[i * 3 + 1].ToString("R", CultureInfo.InvariantCulture));
                                writer.Write(' ');
                                writer.WriteLine(normals[i * 3 + 2].ToString("R", CultureInfo.InvariantCulture));
                            }
                        }
                        bool reverseWinding = instance.WorldTransform.GetDeterminant() < 0;
                        for (int i = 0; i < indices.Length; i += 3)
                        {
                            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                            writer.Write("f ");
                            WriteObjFaceCorner(writer, firstObjIndex, firstObjUvIndex, firstObjNormalIndex, indices[i], textureCoordinates is not null, normals is not null);
                            writer.Write(' ');
                            WriteObjFaceCorner(writer, firstObjIndex, firstObjUvIndex, firstObjNormalIndex, indices[reverseWinding ? i + 2 : i + 1], textureCoordinates is not null, normals is not null);
                            writer.Write(' ');
                            WriteObjFaceCorner(writer, firstObjIndex, firstObjUvIndex, firstObjNormalIndex, indices[reverseWinding ? i + 1 : i + 2], textureCoordinates is not null, normals is not null);
                            writer.WriteLine();
                        }

                        verticesWritten = checked(verticesWritten + vertexCount);
                        if (textureCoordinates is not null)
                            textureCoordinatesWritten = checked(textureCoordinatesWritten + vertexCount);
                        if (normals is not null)
                            normalsWritten = checked(normalsWritten + vertexCount);
                        trianglesWritten = checked(trianglesWritten + indices.Length / 3);
                        primitivesWritten++;
                    }
                }
                if (primitivesWithoutMaterial > 0)
                    warnings.Add($"{primitivesWithoutMaterial:N0} GLB primitive(s) have no explicit material and will use the downstream default material.");
                if (triangleStripsConverted > 0)
                    warnings.Add($"{triangleStripsConverted:N0} triangle-strip primitive(s) were expanded into triangle-list faces for the OBJ intermediate.");
                if (triangleFansConverted > 0)
                    warnings.Add($"{triangleFansConverted:N0} triangle-fan primitive(s) were expanded into triangle-list faces for the OBJ intermediate.");
                writer.Flush();
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, output);
        }
        catch
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
            throw;
        }

        return new GlbGeometryImportResult(
            source, output, meshInstances.Count, primitivesWritten,
            verticesWritten, trianglesWritten, warnings.AsReadOnly());
    }


    private static int[] TriangulateStripOrFan(
        int[] sourceIndices, int mode, CancellationToken cancellationToken)
    {
        if (mode is not (5 or 6))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (sourceIndices.Length < 3)
            throw new InvalidDataException("A GLB triangle strip or fan requires at least three indices.");

        int triangleCount = checked(sourceIndices.Length - 2);
        var result = new int[checked(triangleCount * 3)];
        int destination = 0;
        for (int i = 2; i < sourceIndices.Length; i++)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (mode == 5)
            {
                // Triangle-strip winding alternates for each successive face.
                if ((i & 1) == 0)
                {
                    result[destination++] = sourceIndices[i - 2];
                    result[destination++] = sourceIndices[i - 1];
                }
                else
                {
                    result[destination++] = sourceIndices[i - 1];
                    result[destination++] = sourceIndices[i - 2];
                }
                result[destination++] = sourceIndices[i];
            }
            else
            {
                // A triangle fan keeps the first index as its shared center.
                result[destination++] = sourceIndices[0];
                result[destination++] = sourceIndices[i - 1];
                result[destination++] = sourceIndices[i];
            }
        }
        return result;
    }

    private sealed record MeshInstance(int NodeIndex, int MeshIndex, Matrix4x4 WorldTransform);

    private static List<MeshInstance> ResolveMeshInstances(JsonElement root, JsonElement meshes, CancellationToken cancellationToken)
    {
        var result = new List<MeshInstance>();
        bool hasNodes = root.TryGetProperty("nodes", out JsonElement nodes);
        if (hasNodes && nodes.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB nodes must be an array.");
        bool hasScenes = root.TryGetProperty("scenes", out JsonElement scenes);
        if (hasScenes && scenes.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB scenes must be an array.");
        int sceneIndex = 0;
        if (hasScenes && scenes.GetArrayLength() > 0 &&
            root.TryGetProperty("scene", out JsonElement defaultScene) &&
            (!defaultScene.TryGetInt32(out sceneIndex) || sceneIndex < 0 || sceneIndex >= scenes.GetArrayLength()))
            throw new InvalidDataException("GLB default scene index is outside the scenes array.");
        if (!hasNodes || nodes.GetArrayLength() == 0)
        {
            if (hasScenes && scenes.GetArrayLength() > 0 &&
                scenes[sceneIndex].TryGetProperty("nodes", out JsonElement declaredRoots) &&
                declaredRoots.ValueKind == JsonValueKind.Array && declaredRoots.GetArrayLength() > 0)
                throw new InvalidDataException("GLB active scene references nodes but the nodes array is missing or empty.");
            for (int i = 0; i < meshes.GetArrayLength(); i++) result.Add(new MeshInstance(-1, i, Matrix4x4.Identity));
            return result;
        }
        if (!hasScenes || scenes.GetArrayLength() == 0)
            throw new InvalidDataException("GLB contains nodes but no active scene; scene-less node graphs are not imported.");
        JsonElement scene = scenes[sceneIndex];
        if (!scene.TryGetProperty("nodes", out JsonElement roots) || roots.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB active scene has no valid root-node array.");

        var parentCounts = new int[nodes.GetArrayLength()];
        for (int i = 0; i < nodes.GetArrayLength(); i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonElement node = nodes[i];
            if (node.TryGetProperty("children", out JsonElement children))
            {
                if (children.ValueKind != JsonValueKind.Array) throw new InvalidDataException($"GLB node {i} children must be an array.");
                foreach (JsonElement childElement in children.EnumerateArray())
                {
                    if (!childElement.TryGetInt32(out int child) || child < 0 || child >= nodes.GetArrayLength())
                        throw new InvalidDataException($"GLB node {i} references an out-of-range child node.");
                    if (++parentCounts[child] > 1) throw new InvalidDataException($"GLB node {child} has multiple parents.");
                }
            }
            if (node.TryGetProperty("mesh", out JsonElement meshElement) &&
                (!meshElement.TryGetInt32(out int meshIndex) || meshIndex < 0 || meshIndex >= meshes.GetArrayLength()))
                throw new InvalidDataException($"GLB node {i} references an out-of-range mesh.");
        }

        var state = new byte[nodes.GetArrayLength()];
        void Visit(int nodeIndex, Matrix4x4 parentWorld, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > MaximumNodeHierarchyDepth)
                throw new InvalidDataException($"GLB active scene node hierarchy exceeds the supported depth limit of {MaximumNodeHierarchyDepth}.");
            if (nodeIndex < 0 || nodeIndex >= nodes.GetArrayLength()) throw new InvalidDataException("GLB scene references an out-of-range root node.");
            if (state[nodeIndex] == 1) throw new InvalidDataException($"GLB node hierarchy contains a cycle at node {nodeIndex}.");
            if (state[nodeIndex] == 2) throw new InvalidDataException($"GLB node {nodeIndex} is reachable more than once in the active scene.");
            state[nodeIndex] = 1;
            JsonElement node = nodes[nodeIndex];
            Matrix4x4 world = ReadNodeTransform(node, nodeIndex) * parentWorld;
            if (!IsFinite(world)) throw new InvalidDataException($"GLB node {nodeIndex} produces a non-finite world transform.");
            if (node.TryGetProperty("mesh", out JsonElement meshElement)) result.Add(new MeshInstance(nodeIndex, meshElement.GetInt32(), world));
            if (node.TryGetProperty("children", out JsonElement children))
                foreach (JsonElement child in children.EnumerateArray()) Visit(child.GetInt32(), world, depth + 1);
            state[nodeIndex] = 2;
        }
        foreach (JsonElement rootNode in roots.EnumerateArray())
        {
            if (!rootNode.TryGetInt32(out int rootIndex)) throw new InvalidDataException("GLB scene root node indices must be integers.");
            if (rootIndex < 0 || rootIndex >= nodes.GetArrayLength()) throw new InvalidDataException("GLB scene references an out-of-range root node.");
            if (parentCounts[rootIndex] != 0) throw new InvalidDataException($"GLB scene root node {rootIndex} is also a child.");
            Visit(rootIndex, Matrix4x4.Identity, 1);
        }
        if (result.Count == 0) throw new InvalidDataException("The active GLB scene contains no mesh instances.");
        return result;
    }

    private static Matrix4x4 ReadNodeTransform(JsonElement node, int nodeIndex)
    {
        bool hasMatrix = node.TryGetProperty("matrix", out JsonElement matrixElement);
        bool hasTrs = node.TryGetProperty("translation", out _) || node.TryGetProperty("rotation", out _) || node.TryGetProperty("scale", out _);
        if (hasMatrix && hasTrs) throw new InvalidDataException($"GLB node {nodeIndex} cannot define both matrix and TRS transforms.");
        if (hasMatrix)
        {
            if (matrixElement.ValueKind != JsonValueKind.Array || matrixElement.GetArrayLength() != 16)
                throw new InvalidDataException($"GLB node {nodeIndex} matrix must contain 16 numbers.");
            float[] m = matrixElement.EnumerateArray().Select(ReadFiniteSingle).ToArray();
            if (MathF.Abs(m[3]) > 1e-6f || MathF.Abs(m[7]) > 1e-6f ||
                MathF.Abs(m[11]) > 1e-6f || MathF.Abs(m[15] - 1f) > 1e-6f)
                throw new InvalidDataException($"GLB node {nodeIndex} matrix must be affine.");
            return new Matrix4x4(m[0],m[1],m[2],m[3], m[4],m[5],m[6],m[7], m[8],m[9],m[10],m[11], m[12],m[13],m[14],m[15]);
        }
        Vector3 translation = node.TryGetProperty("translation", out JsonElement t) ? ReadVector3(t, $"GLB node {nodeIndex} translation") : Vector3.Zero;
        Vector3 scale = node.TryGetProperty("scale", out JsonElement sc) ? ReadVector3(sc, $"GLB node {nodeIndex} scale") : Vector3.One;
        Quaternion rotation = Quaternion.Identity;
        if (node.TryGetProperty("rotation", out JsonElement r))
        {
            if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() != 4) throw new InvalidDataException($"GLB node {nodeIndex} rotation must contain four numbers.");
            float[] q = r.EnumerateArray().Select(ReadFiniteSingle).ToArray();
            rotation = new Quaternion(q[0],q[1],q[2],q[3]);
            if (!float.IsFinite(rotation.LengthSquared()) || MathF.Abs(rotation.LengthSquared() - 1f) > 0.001f)
                throw new InvalidDataException($"GLB node {nodeIndex} rotation quaternion must be normalized.");
        }
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    private static Vector3 ReadVector3(JsonElement value, string label)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3) throw new InvalidDataException($"{label} must contain three numbers.");
        float[] v = value.EnumerateArray().Select(ReadFiniteSingle).ToArray();
        return new Vector3(v[0],v[1],v[2]);
    }
    private static float ReadFiniteSingle(JsonElement value)
    {
        if (!value.TryGetSingle(out float number) || !float.IsFinite(number)) throw new InvalidDataException("GLB node transforms must contain finite 32-bit numbers.");
        return number;
    }
    private static bool IsFinite(Matrix4x4 m) =>
        float.IsFinite(m.M11)&&float.IsFinite(m.M12)&&float.IsFinite(m.M13)&&float.IsFinite(m.M14)&&
        float.IsFinite(m.M21)&&float.IsFinite(m.M22)&&float.IsFinite(m.M23)&&float.IsFinite(m.M24)&&
        float.IsFinite(m.M31)&&float.IsFinite(m.M32)&&float.IsFinite(m.M33)&&float.IsFinite(m.M34)&&
        float.IsFinite(m.M41)&&float.IsFinite(m.M42)&&float.IsFinite(m.M43)&&float.IsFinite(m.M44);

    private static void ApplyPositionTransform(double[] values, Matrix4x4 transform, CancellationToken token)
    {
        for (int i=0;i<values.Length;i+=3)
        {
            if ((i&6143)==0) token.ThrowIfCancellationRequested();
            Vector3 p=Vector3.Transform(new Vector3((float)values[i],(float)values[i+1],(float)values[i+2]),transform);
            if (!float.IsFinite(p.X)||!float.IsFinite(p.Y)||!float.IsFinite(p.Z)) throw new InvalidDataException("GLB transformed POSITION contains a non-finite component.");
            values[i]=p.X; values[i+1]=p.Y; values[i+2]=p.Z;
        }
    }
    private static void ApplyNormalTransform(double[] values, Matrix4x4 transform, CancellationToken token)
    {
        if (!Matrix4x4.Invert(transform,out Matrix4x4 inverse)) throw new InvalidDataException("GLB node transform is singular and cannot transform NORMAL attributes.");
        Matrix4x4 normalMatrix=Matrix4x4.Transpose(inverse);
        for (int i=0;i<values.Length;i+=3)
        {
            if ((i&6143)==0) token.ThrowIfCancellationRequested();
            Vector3 n=Vector3.TransformNormal(new Vector3((float)values[i],(float)values[i+1],(float)values[i+2]),normalMatrix);
            float lengthSquared=n.LengthSquared();
            if (!float.IsFinite(lengthSquared)||lengthSquared<=1e-20f) throw new InvalidDataException("GLB transformed NORMAL is zero-length or non-finite.");
            n/=MathF.Sqrt(lengthSquared); values[i]=n.X; values[i+1]=n.Y; values[i+2]=n.Z;
        }
    }

    private static double[] ReadFloat3Accessor(
        int accessorIndex, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary,
        CancellationToken cancellationToken, string semantic = "POSITION") =>
        ReadFloatAccessor(accessorIndex, accessors, views, binary, cancellationToken, 3, semantic);

    private static double[] ReadFloat2Accessor(
        int accessorIndex, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary,
        CancellationToken cancellationToken) =>
        ReadFloatAccessor(accessorIndex, accessors, views, binary, cancellationToken, 2, "TEXCOORD_0");

    private static double[] ReadFloatAccessor(
        int accessorIndex, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary,
        CancellationToken cancellationToken, int components, string semantic)
    {
        JsonElement accessor = GetAccessor(accessorIndex, accessors);
        if (accessor.GetProperty("type").GetString() != (components == 3 ? "VEC3" : "VEC2"))
            throw new InvalidDataException($"GLB {semantic} must use a {(components == 3 ? "VEC3" : "VEC2")} accessor.");
        int componentType = accessor.GetProperty("componentType").GetInt32();
        bool normalized = false;
        if (accessor.TryGetProperty("normalized", out JsonElement normalizedElement))
        {
            if (normalizedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException($"GLB {semantic} normalized metadata must be boolean.");
            normalized = normalizedElement.GetBoolean();
        }
        int componentBytes = componentType switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5126 => 4,
            _ => throw new InvalidDataException($"GLB {semantic} uses an unsupported component type.")
        };
        bool validEncoding =
            (componentType == 5126 && !normalized) ||
            (semantic == "NORMAL" && normalized && (componentType == 5120 || componentType == 5122)) ||
            (semantic == "TEXCOORD_0" && normalized && (componentType == 5121 || componentType == 5123));
        if (semantic == "POSITION" && (componentType != 5126 || normalized))
            validEncoding = false;
        if (!validEncoding)
            throw new InvalidDataException($"GLB {semantic} uses an unsupported componentType/normalized combination.");
        int count = BoundedCount(accessor, MaximumVertices, semantic);
        int elementBytes = checked(components * componentBytes);
        var result = new double[checked(count * components)];

        if (accessor.TryGetProperty("bufferView", out _))
        {
            ReadOnlySpan<byte> data = GetAccessorData(accessor, views, binary, elementBytes, out int stride);
            int start = checked((int)(accessor.TryGetProperty("byteOffset", out JsonElement offset) ? offset.GetInt64() : 0));
            for (int i = 0; i < count; i++)
            {
                if ((i & 2047) == 0) cancellationToken.ThrowIfCancellationRequested();
                int at = checked(start + i * stride);
                for (int component = 0; component < components; component++)
                    result[i * components + component] = ReadAttributeComponent(
                        data, at + component * componentBytes, componentType, normalized, semantic, accessorIndex);
            }
        }
        else if (!accessor.TryGetProperty("sparse", out _))
        {
            throw new InvalidDataException($"GLB {semantic} accessor {accessorIndex} has neither a base bufferView nor sparse values.");
        }

        if (accessor.TryGetProperty("sparse", out JsonElement sparse))
        {
            int sparseCount = sparse.GetProperty("count").GetInt32();
            if (sparseCount < 1 || sparseCount > count)
                throw new InvalidDataException($"GLB {semantic} sparse count must be between one and the accessor count.");
            JsonElement sparseIndices = sparse.GetProperty("indices");
            int indexComponentType = sparseIndices.GetProperty("componentType").GetInt32();
            int indexWidth = indexComponentType switch
            {
                5121 => 1, 5123 => 2, 5125 => 4,
                _ => throw new InvalidDataException("GLB sparse accessor indices must use unsigned integer components.")
            };
            ReadOnlySpan<byte> indexData = GetSparsePayload(sparseIndices, views, binary, indexWidth, sparseCount, "indices");
            ReadOnlySpan<byte> valueData = GetSparsePayload(sparse.GetProperty("values"), views, binary, elementBytes, sparseCount, "values");
            long indexOffset = sparseIndices.TryGetProperty("byteOffset", out JsonElement indexOffsetElement) ? indexOffsetElement.GetInt64() : 0;
            long valueOffset = sparse.GetProperty("values").TryGetProperty("byteOffset", out JsonElement valueOffsetElement) ? valueOffsetElement.GetInt64() : 0;
            int previousIndex = -1;
            for (int i = 0; i < sparseCount; i++)
            {
                if ((i & 2047) == 0) cancellationToken.ThrowIfCancellationRequested();
                int indexAt = checked((int)(indexOffset + (long)i * indexWidth));
                uint rawIndex = indexWidth switch
                {
                    1 => indexData[indexAt],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(indexData.Slice(indexAt, 2)),
                    _ => BinaryPrimitives.ReadUInt32LittleEndian(indexData.Slice(indexAt, 4))
                };
                if (rawIndex >= count || rawIndex <= previousIndex)
                    throw new InvalidDataException($"GLB {semantic} sparse indices must be unique, increasing and within the accessor count.");
                int targetIndex = checked((int)rawIndex);
                int valueAt = checked((int)(valueOffset + (long)i * elementBytes));
                for (int component = 0; component < components; component++)
                    result[targetIndex * components + component] = ReadAttributeComponent(
                        valueData, valueAt + component * componentBytes, componentType, normalized, semantic, accessorIndex);
                previousIndex = targetIndex;
            }
        }
        return result;
    }

    private static double ReadAttributeComponent(
        ReadOnlySpan<byte> data, int offset, int componentType, bool normalized, string semantic, int accessorIndex)
    {
        double value = componentType switch
        {
            5120 => normalized ? Math.Max(unchecked((sbyte)data[offset]) / 127d, -1d) : unchecked((sbyte)data[offset]),
            5121 => normalized ? data[offset] / 255d : data[offset],
            5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, 2)) / 32767d, -1d) :
                BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, 2)),
            5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)) / 65535d :
                BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)),
            5126 => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4))),
            _ => throw new InvalidDataException($"GLB {semantic} accessor {accessorIndex} has an unsupported component type.")
        };
        if (!double.IsFinite(value))
            throw new InvalidDataException($"GLB {semantic} accessor {accessorIndex} contains a non-finite component.");
        return value;
    }

    private static void WriteObjFaceCorner(
        StreamWriter writer, int firstPosition, int firstUv, int firstNormal,
        int localIndex, bool hasUv, bool hasNormal)
    {
        writer.Write((firstPosition + localIndex).ToString(CultureInfo.InvariantCulture));
        if (hasUv)
        {
            writer.Write('/');
            writer.Write((firstUv + localIndex).ToString(CultureInfo.InvariantCulture));
            if (hasNormal)
            {
                writer.Write('/');
                writer.Write((firstNormal + localIndex).ToString(CultureInfo.InvariantCulture));
            }
        }
        else if (hasNormal)
        {
            writer.Write("//");
            writer.Write((firstNormal + localIndex).ToString(CultureInfo.InvariantCulture));
        }
    }

    private static int[] ReadIndexAccessor(
        int accessorIndex, JsonElement accessors, JsonElement views, ReadOnlyMemory<byte> binary,
        CancellationToken cancellationToken)
    {
        JsonElement accessor = GetAccessor(accessorIndex, accessors);
        if (accessor.GetProperty("type").GetString() != "SCALAR")
            throw new InvalidDataException("Triangle indices must use a SCALAR accessor.");
        int componentType = accessor.GetProperty("componentType").GetInt32();
        int width = componentType switch
        {
            5121 => 1, 5123 => 2, 5125 => 4,
            _ => throw new InvalidDataException("Triangle indices must use unsigned byte, unsigned short or unsigned int components.")
        };
        int count = BoundedCount(accessor, MaximumTriangles * 3, "index");
        var result = new int[count];

        if (accessor.TryGetProperty("bufferView", out JsonElement indexViewElement))
        {
            if (!indexViewElement.TryGetInt32(out int indexViewIndex) ||
                indexViewIndex < 0 || indexViewIndex >= views.GetArrayLength())
                throw new InvalidDataException("GLB triangle index accessor references an invalid bufferView.");
            if (views[indexViewIndex].TryGetProperty("byteStride", out _))
                throw new InvalidDataException("GLB triangle index bufferViews cannot define byteStride; index elements must be tightly packed.");
            ReadOnlySpan<byte> data = GetAccessorData(accessor, views, binary, width, out int stride);
            int start = checked((int)(accessor.TryGetProperty("byteOffset", out JsonElement offset) ? offset.GetInt64() : 0));
            for (int i = 0; i < count; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                uint value = ReadUnsigned(data, checked(start + i * stride), width);
                if (value > int.MaxValue)
                    throw new InvalidDataException("A GLB index exceeds the supported signed 32-bit range.");
                result[i] = (int)value;
            }
        }
        else if (!accessor.TryGetProperty("sparse", out _))
        {
            throw new InvalidDataException("GLB index accessor has neither a base bufferView nor sparse values.");
        }

        if (accessor.TryGetProperty("sparse", out JsonElement sparse))
        {
            int sparseCount = sparse.GetProperty("count").GetInt32();
            if (sparseCount < 1 || sparseCount > count)
                throw new InvalidDataException("GLB sparse index count must be between one and the accessor count.");
            JsonElement sparseIndices = sparse.GetProperty("indices");
            int sparseIndexWidth = sparseIndices.GetProperty("componentType").GetInt32() switch
            {
                5121 => 1, 5123 => 2, 5125 => 4,
                _ => throw new InvalidDataException("GLB sparse accessor indices must use unsigned integer components.")
            };
            ReadOnlySpan<byte> indexData = GetSparsePayload(
                sparseIndices, views, binary, sparseIndexWidth, sparseCount, "indices");
            ReadOnlySpan<byte> valueData = GetSparsePayload(
                sparse.GetProperty("values"), views, binary, width, sparseCount, "values");
            long indexOffset = sparseIndices.TryGetProperty("byteOffset", out JsonElement indexOffsetElement)
                ? indexOffsetElement.GetInt64() : 0;
            long valueOffset = sparse.GetProperty("values").TryGetProperty("byteOffset", out JsonElement valueOffsetElement)
                ? valueOffsetElement.GetInt64() : 0;
            int previousIndex = -1;
            for (int i = 0; i < sparseCount; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                uint rawIndex = ReadUnsigned(indexData, checked((int)(indexOffset + (long)i * sparseIndexWidth)), sparseIndexWidth);
                if (rawIndex >= count || rawIndex <= previousIndex)
                    throw new InvalidDataException("GLB sparse index positions must be unique, increasing and within the accessor count.");
                uint value = ReadUnsigned(valueData, checked((int)(valueOffset + (long)i * width)), width);
                if (value > int.MaxValue)
                    throw new InvalidDataException("A GLB sparse triangle index exceeds the supported signed 32-bit range.");
                result[checked((int)rawIndex)] = (int)value;
                previousIndex = checked((int)rawIndex);
            }
        }

        return result;
    }

    private static uint ReadUnsigned(ReadOnlySpan<byte> data, int offset, int width) => width switch
    {
        1 => data[offset],
        2 => BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4)),
        _ => throw new ArgumentOutOfRangeException(nameof(width))
    };

    private static ReadOnlySpan<byte> GetSparsePayload(
        JsonElement sparsePart, JsonElement views, ReadOnlyMemory<byte> binary,
        int elementBytes, int count, string label)
    {
        if (!sparsePart.TryGetProperty("bufferView", out JsonElement viewElement) ||
            !viewElement.TryGetInt32(out int viewIndex) ||
            viewIndex < 0 || viewIndex >= views.GetArrayLength())
            throw new InvalidDataException($"GLB sparse {label} references an invalid bufferView.");
        JsonElement view = views[viewIndex];
        if (view.TryGetProperty("byteStride", out _))
            throw new InvalidDataException($"GLB sparse {label} bufferViews cannot define byteStride.");
        long viewOffset = view.TryGetProperty("byteOffset", out JsonElement viewOffsetElement)
            ? viewOffsetElement.GetInt64() : 0;
        long viewLength = view.GetProperty("byteLength").GetInt64();
        long payloadOffset = sparsePart.TryGetProperty("byteOffset", out JsonElement payloadOffsetElement)
            ? payloadOffsetElement.GetInt64() : 0;
        long required = checked(payloadOffset + (long)count * elementBytes);
        if (viewOffset < 0 || viewLength < 0 || payloadOffset < 0 ||
            required > viewLength || viewOffset + viewLength > binary.Length)
            throw new InvalidDataException($"GLB sparse {label} payload exceeds its embedded bufferView.");
        return binary.Span.Slice(checked((int)viewOffset), checked((int)viewLength));
    }

    private static JsonElement GetAccessor(int index, JsonElement accessors)
    {
        if (index < 0 || index >= accessors.GetArrayLength())
            throw new InvalidDataException("A GLB primitive references an invalid accessor.");
        return accessors[index];
    }

    private static int BoundedCount(JsonElement accessor, int maximum, string label)
    {
        if (!accessor.GetProperty("count").TryGetInt32(out int count) || count < 1 || count > maximum)
            throw new InvalidDataException($"GLB {label} accessor count is outside the supported limit.");
        return count;
    }

    private static ReadOnlySpan<byte> GetAccessorData(
        JsonElement accessor, JsonElement views, ReadOnlyMemory<byte> binary, int elementBytes, out int stride)
    {
        if (!accessor.TryGetProperty("bufferView", out JsonElement viewElement) ||
            !viewElement.TryGetInt32(out int viewIndex) || viewIndex < 0 || viewIndex >= views.GetArrayLength())
            throw new InvalidDataException("GLB geometry accessor has no supported base bufferView.");
        JsonElement view = views[viewIndex];
        long viewOffset = view.TryGetProperty("byteOffset", out JsonElement offsetElement) ? offsetElement.GetInt64() : 0;
        long viewLength = view.GetProperty("byteLength").GetInt64();
        long accessorOffset = accessor.TryGetProperty("byteOffset", out JsonElement accessorOffsetElement)
            ? accessorOffsetElement.GetInt64() : 0;
        stride = view.TryGetProperty("byteStride", out JsonElement strideElement)
            ? strideElement.GetInt32() : elementBytes;
        long count = accessor.GetProperty("count").GetInt64();
        long required = checked(accessorOffset + checked((count - 1) * stride) + elementBytes);
        if (stride < elementBytes || accessorOffset < 0 || required > viewLength ||
            viewOffset < 0 || viewOffset + viewLength > binary.Length)
            throw new InvalidDataException("GLB geometry accessor exceeds its embedded bufferView.");
        return binary.Span.Slice(checked((int)viewOffset), checked((int)viewLength));
    }

    private static void ReadContainer(byte[] file, out ReadOnlyMemory<byte> json, out ReadOnlyMemory<byte> binary)
    {
        json = ReadOnlyMemory<byte>.Empty;
        binary = ReadOnlyMemory<byte>.Empty;
        int position = 12;
        while (position <= file.Length - 8)
        {
            int length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(position, 4)));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(position + 4, 4));
            position += 8;
            if (length < 0 || length > file.Length - position)
                throw new InvalidDataException("GLB chunk range is invalid.");
            if (type == 0x4E4F534A) json = file.AsMemory(position, length);
            else if (type == 0x004E4942) binary = file.AsMemory(position, length);
            position += length;
        }
        if (json.Length == 0)
            throw new InvalidDataException("GLB JSON chunk is missing.");
        while (json.Length > 0 && json.Span[^1] == 0x20)
            json = json[..^1];
    }

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
