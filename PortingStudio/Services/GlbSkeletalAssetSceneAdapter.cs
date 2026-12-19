using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record GlbSkeletalAssetSceneResult(
    AssetScene Scene,
    GlbSkeletalImportResult Import,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Adapts the existing bounded GLB skeletal importer into the platform-neutral AssetScene model.
/// The adapter preserves decoded vertex attributes, skin weights, indices, primitive material bindings,
/// inverse-bind matrices and imported TRS animation. It does not infer unavailable local bind transforms
/// or decode GLB material/texture payloads.
/// </summary>
public sealed class GlbSkeletalAssetSceneAdapter
{
    public GlbSkeletalAssetSceneResult ImportToAssetScene(
        string glbPath,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(glbPath);
        string fullPath = Path.GetFullPath(glbPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("GLB source was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "GLB asset-scene source");

        long sourceLength = new FileInfo(fullPath).Length;
        string sourceHashBefore = HashFile(fullPath, cancellationToken);
        GlbSkeletalImportResult imported = new GlbSkeletalInterchangeImporter().Import(fullPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        string sourceHashAfter = HashFile(fullPath, cancellationToken);
        if (sourceLength != new FileInfo(fullPath).Length ||
            !string.Equals(sourceHashBefore, sourceHashAfter, StringComparison.Ordinal))
            throw new IOException("GLB source changed during skeletal import; no AssetScene was produced.");

        _ = new SkeletalMeshDataValidator().Validate(imported.Mesh, cancellationToken);
        if (imported.Animation is not null)
            _ = new SkeletalAnimationDataValidator().Validate(imported.Animation, imported.Mesh.Joints.Count, cancellationToken);

        string logicalPath = Path.GetFileName(fullPath);
        var source = new SourceRef("glb:" + sourceHashBefore[..16], logicalPath, 0, sourceLength, sourceHashBefore);
        var importWarnings = imported.Warnings.Select(x => new AssetWarning("GLB-SKELETAL-IMPORT", x)).ToList();
        var conversion = new ConversionStep("glb-skeletal-to-assetscene",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sourceFormat"] = "glb2",
                ["meshNodeIndex"] = imported.MeshNodeIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["skinIndex"] = imported.SkinIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, "1", sourceHashBefore, null);
        Provenance MakeProvenance(IEnumerable<LossRecord>? losses = null, IEnumerable<AssetWarning>? extraWarnings = null) =>
            new()
            {
                Source = source,
                GameProfileId = gameProfileId,
                Decoder = new DecoderInfo(nameof(GlbSkeletalInterchangeImporter), "1", ConfidenceLevel.Hypothesis),
                Steps = new[] { conversion },
                Warnings = importWarnings.Concat(extraWarnings ?? Array.Empty<AssetWarning>()).ToArray(),
                Losses = losses?.ToArray() ?? Array.Empty<LossRecord>()
            };

        cancellationToken.ThrowIfCancellationRequested();
        string meshId = AssetIds.Create("mesh", logicalPath + "#node-" + imported.MeshNodeIndex, sourceHashBefore);
        string skeletonId = AssetIds.Create("skeleton", logicalPath + "#skin-" + imported.SkinIndex, sourceHashBefore);
        var materialIds = new Dictionary<int, string>();
        var bindings = imported.PrimitiveMaterialBindings ?? Array.Empty<GlbSkeletalPrimitiveMaterialBinding>();
        foreach (int materialIndex in bindings.Where(x => x.MaterialIndex.HasValue)
                     .Select(x => x.MaterialIndex!.Value).Distinct().OrderBy(x => x))
            materialIds.Add(materialIndex, AssetIds.Create("material", logicalPath + "#material-" + materialIndex, sourceHashBefore));

        var materials = materialIds.OrderBy(x => x.Key).Select(pair =>
            new MaterialAsset(pair.Value, $"GLB material {pair.Key}",
                MakeProvenance(extraWarnings: new[] { new AssetWarning("GLB-MATERIAL-BINDING-ONLY",
                    "The skeletal importer supplies a primitive material index only; PBR parameters, image references and texture payloads were not decoded.") }),
                AlphaMode.None, false, new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, float[]>(StringComparer.Ordinal),
                new[] { "glb-material-index-binding-only" })).ToArray();

        var streams = BuildVertexStreams(imported.Mesh, cancellationToken);
        var indexData = PackIndices(imported.Mesh.TriangleIndices, cancellationToken);
        var subMeshes = new List<SubMesh>();
        foreach (var binding in bindings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (binding.VertexStart < 0 || binding.VertexCount <= 0 ||
                (long)binding.VertexStart + binding.VertexCount > imported.Mesh.Positions.Count ||
                binding.IndexStart < 0 || binding.IndexCount <= 0 ||
                (long)binding.IndexStart + binding.IndexCount > imported.Mesh.TriangleIndices.Count ||
                binding.IndexCount % 3 != 0)
                throw new InvalidDataException($"GLB primitive binding {binding.PrimitiveIndex} is outside imported geometry.");
            string? materialId = binding.MaterialIndex is int index
                ? materialIds.TryGetValue(index, out string? id) ? id
                    : throw new InvalidDataException($"GLB primitive references unregistered material {index}.")
                : null;
            // The importer has already rebased primitive indices into the combined vertex array.
            subMeshes.Add(new SubMesh($"primitive_{binding.PrimitiveIndex}", materialId,
                binding.IndexStart, binding.IndexCount, 0));
        }
        if (subMeshes.Count == 0)
            subMeshes.Add(new SubMesh("all-primitives", null, 0, imported.Mesh.TriangleIndices.Count, 0));

        var meshAsset = new MeshAsset(meshId, Path.GetFileNameWithoutExtension(fullPath),
            MakeProvenance(), CoordinateSystem.GltfLike, streams,
            new IndexBuffer(IndexFormat.UInt32, PrimitiveType.TriangleList,
                imported.Mesh.TriangleIndices.Count, indexData),
            subMeshes, skeletonId);

        var skeletonLosses = new[]
        {
            new LossRecord("joint.localTransform",
                "The GLB skeletal importer exposes joint names, parent indices and inverse-bind matrices, but not decomposed local bind-pose TRS.",
                "Identity local TRS placeholders are used; inverse-bind matrices are retained. Do not treat placeholders as recovered bind transforms.")
        };
        var skeleton = new SkeletonAsset(skeletonId, $"Skin {imported.SkinIndex}",
            MakeProvenance(skeletonLosses), CoordinateSystem.GltfLike,
            imported.Mesh.Joints.Select(j => new Joint(j.Name, j.ParentIndex,
                new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f, 1f }, new[] { 1f, 1f, 1f },
                MatrixValues(j.InverseBindMatrix))).ToArray());

        var clips = new List<AnimationClip>();
        if (imported.Animation is not null)
        {
            var channels = new List<AnimationChannel>();
            foreach (var track in imported.Animation.Tracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                float[] times = track.Keyframes.Select(k => k.TimeSeconds).ToArray();
                channels.Add(new AnimationChannel(track.JointIndex, ChannelPath.Translation, Interpolation.Linear,
                    times, track.Keyframes.SelectMany(k => new[] { k.Translation.X, k.Translation.Y, k.Translation.Z }).ToArray()));
                channels.Add(new AnimationChannel(track.JointIndex, ChannelPath.Rotation, Interpolation.Linear,
                    times, track.Keyframes.SelectMany(k => new[] { k.Rotation.X, k.Rotation.Y, k.Rotation.Z, k.Rotation.W }).ToArray()));
                channels.Add(new AnimationChannel(track.JointIndex, ChannelPath.Scale, Interpolation.Linear,
                    times, track.Keyframes.SelectMany(k => new[] { k.Scale.X, k.Scale.Y, k.Scale.Z }).ToArray()));
            }
            string clipId = AssetIds.Create("clip", logicalPath + "#animation", sourceHashBefore);
            clips.Add(new AnimationClip(clipId, imported.Animation.Name, MakeProvenance(),
                skeletonId, imported.Animation.DurationSeconds, channels));
        }

        var scene = new AssetScene
        {
            Name = Path.GetFileNameWithoutExtension(fullPath),
            GameProfileId = gameProfileId,
            Meshes = new[] { meshAsset },
            Materials = materials,
            Skeletons = new[] { skeleton },
            Clips = clips
        };
        var validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("GLB AssetScene adapter produced invalid data: " +
                string.Join("; ", validation.Findings.Where(x => x.Severity == Severity.Error)
                    .Select(x => $"{x.RuleId} at {x.Location}: {x.Message}")));

        var warnings = imported.Warnings.Concat(new[]
        {
            "GLB material indices are represented by binding-only placeholder materials; material properties and image/texture payloads require the separate material extraction workflow.",
            "Local joint bind-pose TRS was not exposed by the source importer; identity placeholders are explicitly marked in skeleton provenance. Inverse-bind matrices are retained.",
            "This AssetScene is a validated neutral interchange result, not a PS4 asset decode or Xbox 360-native resource."
        }).ToArray();
        return new GlbSkeletalAssetSceneResult(scene, imported, warnings);
    }

    private static IReadOnlyList<VertexStream> BuildVertexStreams(SkeletalMeshData mesh, CancellationToken ct)
    {
        int count = mesh.Positions.Count;
        var streams = new List<VertexStream>();
        void Add(VertexSemantic semantic, ElementFormat format, int stride, byte[] data, int semanticIndex = 0)
        {
            streams.Add(new VertexStream(streams.Count, stride, count,
                new[] { new VertexElement(semantic, semanticIndex, format, 0) }, data));
        }

        Add(VertexSemantic.Position, ElementFormat.Float3, 12, PackVector3(mesh.Positions, ct));
        if (mesh.Normals is not null) Add(VertexSemantic.Normal, ElementFormat.Float3, 12, PackVector3(mesh.Normals, ct));
        if (mesh.Tangents is not null) Add(VertexSemantic.Tangent, ElementFormat.Float4, 16, PackVector4(mesh.Tangents, ct));
        if (mesh.TextureCoordinates is not null) Add(VertexSemantic.TexCoord, ElementFormat.Float2, 8, PackVector2(mesh.TextureCoordinates, ct));

        int maxInfluences = mesh.VertexWeights.Max(x => x.Count);
        int sets = (maxInfluences + 3) / 4;
        for (int set = 0; set < sets; set++)
        {
            ct.ThrowIfCancellationRequested();
            var jointBytes = new byte[checked(count * 4)];
            var weightBytes = new byte[checked(count * 16)];
            for (int vertex = 0; vertex < count; vertex++)
            {
                if ((vertex & 1023) == 0) ct.ThrowIfCancellationRequested();
                for (int slot = 0; slot < 4; slot++)
                {
                    int influenceIndex = set * 4 + slot;
                    if (influenceIndex >= mesh.VertexWeights[vertex].Count) continue;
                    BoneWeight influence = mesh.VertexWeights[vertex][influenceIndex];
                    jointBytes[vertex * 4 + slot] = checked((byte)influence.JointIndex);
                    WriteFloat(weightBytes, vertex * 16 + slot * 4, influence.Weight);
                }
            }
            Add(VertexSemantic.BlendIndices, ElementFormat.UByte4, 4, jointBytes, set);
            Add(VertexSemantic.BlendWeights, ElementFormat.Float4, 16, weightBytes, set);
        }
        return streams;
    }

    private static byte[] PackVector2(IReadOnlyList<Vector2> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 8)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 8, values[i].X); WriteFloat(data, i * 8 + 4, values[i].Y); }
        return data;
    }

    private static byte[] PackVector3(IReadOnlyList<Vector3> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 12)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 12, values[i].X); WriteFloat(data, i * 12 + 4, values[i].Y); WriteFloat(data, i * 12 + 8, values[i].Z); }
        return data;
    }

    private static byte[] PackVector4(IReadOnlyList<Vector4> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 16)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 16, values[i].X); WriteFloat(data, i * 16 + 4, values[i].Y); WriteFloat(data, i * 16 + 8, values[i].Z); WriteFloat(data, i * 16 + 12, values[i].W); }
        return data;
    }

    private static byte[] PackIndices(IReadOnlyList<int> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 4)];
        for (int i = 0; i < values.Count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            if (values[i] < 0) throw new InvalidDataException("GLB importer returned a negative triangle index.");
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4, 4), checked((uint)values[i]));
        }
        return data;
    }

    private static float[] MatrixValues(Matrix4x4 m) =>
        new[] { m.M11,m.M12,m.M13,m.M14, m.M21,m.M22,m.M23,m.M24,
                m.M31,m.M32,m.M33,m.M34, m.M41,m.M42,m.M43,m.M44 };

    private static void WriteFloat(byte[] destination, int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(destination.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));

    private static string HashFile(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
