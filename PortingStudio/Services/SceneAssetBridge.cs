using System.Numerics;
using C = PortingStudio.Core;

namespace PortingStudio.Services;

/// <summary>
/// Bridges the existing PSMB reader and GLB skeletal importer into the rich <see cref="C.AssetScene"/> model.
/// Nothing here decodes proprietary PS4 data: it re-expresses engine-neutral intermediate data in the unified model.
/// Everything that cannot be carried over is written to the asset provenance (losses/warnings) instead of being dropped.
/// </summary>
public static class SceneAssetBridge
{
    private static C.SourceRef SourceOf(string logicalPath, long length, string sha256) => new("file", logicalPath, 0, length, sha256);

    // ------------------------------------------------------------------ PSMB
    /// <summary>Reads a PSMB v1/v2 file with the existing validating reader and converts it.</summary>
    public static C.AssetScene FromPsmbFile(string path, CancellationToken ct = default)
    {
        string full = Path.GetFullPath(path);
        var doc = new IndexedMeshBufferReader().Read(full, ct);
        return FromPsmb(doc, Path.GetFileName(full), C.SafeIo.Sha256HexOfFile(full, ct), new FileInfo(full).Length);
    }

    public static C.AssetScene FromPsmb(IndexedMeshBufferDocument doc, string logicalPath, string sourceSha256, long sourceLength)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Submeshes.Count == 0) throw new InvalidDataException("PSMB document has no submeshes.");
        bool tangents = doc.Submeshes.All(s => s.Tangents is { Count: > 0 });
        var losses = new List<C.LossRecord>();
        if (!tangents && doc.Submeshes.Any(s => s.Tangents is { Count: > 0 }))
            losses.Add(new C.LossRecord("tangents", "present on some PSMB submeshes but not all", "tangent element omitted from the combined vertex stream"));
        losses.Add(new C.LossRecord("coordinate-system", "PSMB does not record handedness, up axis or units", "recorded as unknown (right-handed, +Y up, 1 m)"));

        int stride = 32 + (tangents ? 16 : 0);
        long totalVerts = doc.Submeshes.Sum(s => (long)s.Vertices.Count);
        long totalIdx = doc.Submeshes.Sum(s => (long)s.Indices.Count);
        if (totalVerts > int.MaxValue / stride || totalIdx > int.MaxValue / 2) throw new InvalidDataException("PSMB document is too large to convert.");

        var vb = new byte[checked((int)totalVerts * stride)];
        var ib = new byte[checked((int)totalIdx * 2)];
        var subs = new List<C.SubMesh>(); var materials = new Dictionary<string, C.MaterialAsset>(StringComparer.Ordinal);
        int vBase = 0, iBase = 0, o = 0;
        string shaTag = sourceSha256;
        foreach (var s in doc.Submeshes)
        {
            for (int v = 0; v < s.Vertices.Count; v++)
            {
                var x = s.Vertices[v]; int at = (vBase + v) * stride;
                Put(vb, at, x.PositionX, x.PositionY, x.PositionZ, x.NormalX, x.NormalY, x.NormalZ, x.TextureU, x.TextureV);
                if (tangents) { var t = s.Tangents![v]; Put(vb, at + 32, t.X, t.Y, t.Z, t.Handedness); }
            }
            for (int i = 0; i < s.Indices.Count; i++) BitConverter.TryWriteBytes(ib.AsSpan((iBase + i) * 2, 2), s.Indices[i]);
            string? matId = null;
            if (!string.IsNullOrWhiteSpace(s.MaterialName))
            {
                matId = C.AssetIds.Create("material", s.MaterialName, shaTag);
                if (!materials.ContainsKey(matId))
                    materials[matId] = new C.MaterialAsset(matId, s.MaterialName, new C.Provenance
                    {
                        Source = SourceOf(logicalPath, sourceLength, sourceSha256), GameProfileId = null,
                        Decoder = new C.DecoderInfo("IndexedMeshBufferReader", "psmb-v" + doc.Version, C.ConfidenceLevel.SyntheticVerified),
                        Warnings = new[] { new C.AssetWarning("PSMB-MATERIAL-NAME-ONLY", "PSMB carries only the material name; textures, alpha mode and parameters are unknown.") },
                    }, C.AlphaMode.None, false, new Dictionary<string, string>(), new Dictionary<string, float[]>(), new[] { "name-only" });
            }
            else losses.Add(new C.LossRecord("material", "PSMB submesh has an empty material name", "submesh has no material reference"));
            subs.Add(new C.SubMesh("part" + o++, matId, iBase, s.Indices.Count, vBase));
            vBase += s.Vertices.Count; iBase += s.Indices.Count;
        }

        var elems = new List<C.VertexElement>
        {
            new(C.VertexSemantic.Position, 0, C.ElementFormat.Float3, 0),
            new(C.VertexSemantic.Normal, 0, C.ElementFormat.Float3, 12),
            new(C.VertexSemantic.TexCoord, 0, C.ElementFormat.Float2, 24),
        };
        if (tangents) elems.Add(new(C.VertexSemantic.Tangent, 0, C.ElementFormat.Float4, 32));
        var prov = new C.Provenance
        {
            Source = SourceOf(logicalPath, sourceLength, sourceSha256),
            Decoder = new C.DecoderInfo("IndexedMeshBufferReader", "psmb-v" + doc.Version, C.ConfidenceLevel.SyntheticVerified),
            Steps = new[] { new C.ConversionStep("psmb-to-assetscene", new Dictionary<string, string> { ["submeshes"] = doc.Submeshes.Count.ToString(), ["tangents"] = tangents.ToString() }, C.PipelineRunner.ToolVersion, sourceSha256, null) },
            Losses = losses,
        };
        string meshId = C.AssetIds.Create("mesh", logicalPath, sourceSha256);
        var mesh = new C.MeshAsset(meshId, Path.GetFileNameWithoutExtension(logicalPath), prov, C.CoordinateSystem.Unknown,
            new[] { new C.VertexStream(0, stride, (int)totalVerts, elems, vb) },
            new C.IndexBuffer(C.IndexFormat.UInt16, C.PrimitiveType.TriangleList, (int)totalIdx, ib), subs);
        return new C.AssetScene { Name = Path.GetFileNameWithoutExtension(logicalPath), Meshes = new[] { mesh }, Materials = materials.Values.OrderBy(m => m.Id, StringComparer.Ordinal).ToList() };
    }

    private static void Put(byte[] b, int at, params float[] v) { for (int i = 0; i < v.Length; i++) BitConverter.TryWriteBytes(b.AsSpan(at + i * 4, 4), v[i]); }

    // ------------------------------------------------------------------ GLB skeletal
    /// <summary>Converts the result of the existing GLB skeletal importer (mesh, skin, optional animation).</summary>
    public static C.AssetScene FromGlbSkeletal(GlbSkeletalImportResult r, string logicalPath, string sourceSha256, long sourceLength)
    {
        ArgumentNullException.ThrowIfNull(r);
        var m = r.Mesh;
        int vc = m.Positions.Count;
        var losses = new List<C.LossRecord>();
        var warnings = r.Warnings.Select(w => new C.AssetWarning("GLB-IMPORT", w)).ToList();

        var elems = new List<C.VertexElement> { new(C.VertexSemantic.Position, 0, C.ElementFormat.Float3, 0) };
        int stride = 12;
        if (m.Normals != null) { elems.Add(new(C.VertexSemantic.Normal, 0, C.ElementFormat.Float3, stride)); stride += 12; }
        if (m.Tangents != null) { elems.Add(new(C.VertexSemantic.Tangent, 0, C.ElementFormat.Float4, stride)); stride += 16; }
        if (m.TextureCoordinates != null) { elems.Add(new(C.VertexSemantic.TexCoord, 0, C.ElementFormat.Float2, stride)); stride += 8; }
        var vb = new byte[checked(vc * stride)];
        for (int v = 0; v < vc; v++)
        {
            int at = v * stride; var p = m.Positions[v];
            Put(vb, at, p.X, p.Y, p.Z); at += 12;
            if (m.Normals != null) { var n = m.Normals[v]; Put(vb, at, n.X, n.Y, n.Z); at += 12; }
            if (m.Tangents != null) { var t = m.Tangents[v]; Put(vb, at, t.X, t.Y, t.Z, t.W); at += 16; }
            if (m.TextureCoordinates != null) { var uv = m.TextureCoordinates[v]; Put(vb, at, uv.X, uv.Y); }
        }

        // skin: at most four influences per vertex (UByte4 + Float4)
        var sb = new byte[checked(vc * 20)];
        int pruned = 0, unweighted = 0;
        for (int v = 0; v < vc; v++)
        {
            var ws = m.VertexWeights[v].Where(w => w.Weight > 0).OrderByDescending(w => w.Weight).ThenBy(w => w.JointIndex).ToList();
            if (ws.Count == 0) { unweighted++; continue; }
            var keep = ws.Take(4).ToList();
            if (ws.Count > 4) pruned++;
            float sum = keep.Sum(w => w.Weight);
            for (int k = 0; k < keep.Count; k++)
            {
                if (keep[k].JointIndex is < 0 or > 255) throw new InvalidDataException("Joint index does not fit the 8-bit blend index element.");
                sb[v * 20 + k] = (byte)keep[k].JointIndex;
                BitConverter.TryWriteBytes(sb.AsSpan(v * 20 + 4 + k * 4, 4), keep[k].Weight / sum);
            }
        }
        if (pruned > 0) losses.Add(new C.LossRecord("skin-weights", $"{pruned} vertices had more than 4 influences", "kept the 4 largest and renormalized"));
        if (unweighted > 0) losses.Add(new C.LossRecord("skin-weights", $"{unweighted} vertices have no joint influence", "left with zero weights (not assigned to a joint)"));

        int ic = m.TriangleIndices.Count;
        bool wide = vc > ushort.MaxValue + 1;
        var ib = new byte[ic * (wide ? 4 : 2)];
        for (int i = 0; i < ic; i++)
        {
            int idx = m.TriangleIndices[i];
            if (wide) BitConverter.TryWriteBytes(ib.AsSpan(i * 4, 4), (uint)idx); else BitConverter.TryWriteBytes(ib.AsSpan(i * 2, 2), checked((ushort)idx));
        }

        var subs = new List<C.SubMesh>();
        if (r.PrimitiveMaterialBindings is { Count: > 0 })
        {
            foreach (var b in r.PrimitiveMaterialBindings)
            {
                subs.Add(new C.SubMesh($"primitive{b.PrimitiveIndex}" + (b.MaterialIndex is int mi ? $"/gltf-material{mi}" : ""), null, b.IndexStart, b.IndexCount, 0));
                if (b.MaterialIndex is int mi2)
                    losses.Add(new C.LossRecord("material", $"primitive {b.PrimitiveIndex} uses glTF material {mi2}, but this import path carries no material data", "submesh has no material reference; the index is kept in the submesh name"));
            }
        }
        else subs.Add(new C.SubMesh("all", null, 0, ic, 0));

        var prov = new C.Provenance
        {
            Source = SourceOf(logicalPath, sourceLength, sourceSha256),
            Decoder = new C.DecoderInfo("GlbSkeletalInterchangeImporter", "glb2", C.ConfidenceLevel.SyntheticVerified),
            Steps = new[] { new C.ConversionStep("glb-skeletal-to-assetscene", new Dictionary<string, string>(), C.PipelineRunner.ToolVersion, sourceSha256, null) },
            Warnings = warnings, Losses = losses,
        };
        string baseName = Path.GetFileNameWithoutExtension(logicalPath);
        string sklId = C.AssetIds.Create("skeleton", logicalPath, sourceSha256), meshId = C.AssetIds.Create("mesh", logicalPath, sourceSha256);

        var skeleton = new C.SkeletonAsset(sklId, baseName + " skeleton", new C.Provenance
        {
            Source = prov.Source, Decoder = prov.Decoder,
            Warnings = new[] { new C.AssetWarning("SKL-LOCAL-DERIVED", "Local joint transforms were derived from inverse-bind matrices (local = world * inverse(parent world)); the importer does not carry node TRS.") },
        }, C.CoordinateSystem.GltfLike, DeriveJoints(m.Joints));
        var mesh = new C.MeshAsset(meshId, baseName, prov, C.CoordinateSystem.GltfLike, new[]
        {
            new C.VertexStream(0, stride, vc, elems, vb),
            new C.VertexStream(1, 20, vc, new[] { new C.VertexElement(C.VertexSemantic.BlendIndices, 0, C.ElementFormat.UByte4, 0), new C.VertexElement(C.VertexSemantic.BlendWeights, 0, C.ElementFormat.Float4, 4) }, sb),
        }, new C.IndexBuffer(wide ? C.IndexFormat.UInt32 : C.IndexFormat.UInt16, C.PrimitiveType.TriangleList, ic, ib), subs, sklId);

        var clips = new List<C.AnimationClip>();
        if (r.Animation is { } a)
        {
            var channels = new List<C.AnimationChannel>();
            foreach (var t in a.Tracks)
            {
                float[] times = t.Keyframes.Select(k => k.TimeSeconds).ToArray();
                channels.Add(new C.AnimationChannel(t.JointIndex, C.ChannelPath.Translation, C.Interpolation.Linear, times, t.Keyframes.SelectMany(k => new[] { k.Translation.X, k.Translation.Y, k.Translation.Z }).ToArray()));
                channels.Add(new C.AnimationChannel(t.JointIndex, C.ChannelPath.Rotation, C.Interpolation.Linear, times, t.Keyframes.SelectMany(k => new[] { k.Rotation.X, k.Rotation.Y, k.Rotation.Z, k.Rotation.W }).ToArray()));
                channels.Add(new C.AnimationChannel(t.JointIndex, C.ChannelPath.Scale, C.Interpolation.Linear, times, t.Keyframes.SelectMany(k => new[] { k.Scale.X, k.Scale.Y, k.Scale.Z }).ToArray()));
            }
            clips.Add(new C.AnimationClip(C.AssetIds.Create("clip", logicalPath + "#" + a.Name, sourceSha256), a.Name, new C.Provenance
            {
                Source = prov.Source, Decoder = prov.Decoder,
                Warnings = new[] { new C.AssetWarning("ANM-INTERPOLATION-ASSUMED", "SkeletalAnimationClip carries no interpolation mode; Linear is recorded.") },
            }, sklId, a.DurationSeconds, channels));
        }
        return new C.AssetScene { Name = baseName, Meshes = new[] { mesh }, Skeletons = new[] { skeleton }, Clips = clips };
    }

    private static List<C.Joint> DeriveJoints(IReadOnlyList<SkeletonJoint> joints)
    {
        var world = new Matrix4x4[joints.Count];
        for (int i = 0; i < joints.Count; i++)
            if (!Matrix4x4.Invert(joints[i].InverseBindMatrix, out world[i])) throw new InvalidDataException($"Joint {i} inverse-bind matrix is not invertible.");
        var result = new List<C.Joint>();
        for (int i = 0; i < joints.Count; i++)
        {
            var j = joints[i]; Matrix4x4 local = world[i];
            if (j.ParentIndex >= 0)
            {
                if (!Matrix4x4.Invert(world[j.ParentIndex], out var pinv)) throw new InvalidDataException($"Joint {j.ParentIndex} world matrix is not invertible.");
                local = world[i] * pinv;
            }
            if (!Matrix4x4.Decompose(local, out var s, out var q, out var t)) throw new InvalidDataException($"Joint {i} local transform cannot be decomposed into translation/rotation/scale.");
            var ibm = j.InverseBindMatrix;
            result.Add(new C.Joint(j.Name, j.ParentIndex, new[] { t.X, t.Y, t.Z }, new[] { q.X, q.Y, q.Z, q.W }, new[] { s.X, s.Y, s.Z },
                new[] { ibm.M11, ibm.M12, ibm.M13, ibm.M14, ibm.M21, ibm.M22, ibm.M23, ibm.M24, ibm.M31, ibm.M32, ibm.M33, ibm.M34, ibm.M41, ibm.M42, ibm.M43, ibm.M44 }));
        }
        return result;
    }
}
