using System.Globalization;
using System.Security.Cryptography;

namespace PortingStudio.Core;

public sealed record AssetToSceneResult(SceneModel? Scene, SceneSidecar? Sidecar, byte[]? Buffers, ConversionReport Report)
{
    public bool Success => Scene != null && Sidecar != null && Buffers != null && !Report.HasErrors;
}

public sealed record SceneToAssetResult(AssetScene? Asset, ConversionReport Report)
{
    /// <summary>True only when an asset was produced and no error diagnostics exist.</summary>
    public bool Complete => Asset != null && !Report.HasErrors;
}

/// <summary>
/// Loss-aware conversion between the rich <see cref="AssetScene"/> and the lightweight reference-oriented <see cref="SceneModel"/>.
/// The SceneModel alone is a lossy view; the sidecar plus buffer set carry everything it cannot express.
/// </summary>
public static class SceneConverter
{
    // ------------------------------------------------------------------ AssetScene -> SceneModel
    public static AssetToSceneResult ToScene(AssetScene a, ConversionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(a);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new ConversionOptions();
        var rep = new ConversionReport();
        var v = AssetSceneValidator.Validate(a, cancellationToken);
        foreach (var f in v.Findings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Add(DiagnosticKind.Invalid, f.Severity, "SRC-" + f.RuleId, f.Location, f.Message);
        }
        if (!v.IsValid) return new AssetToSceneResult(null, null, null, rep);

        var bb = new SceneBufferBuilder();
        var meshSide = new List<MeshSidecar>();
        var pending = new List<(MeshAsset M, SubMesh Sub, string SceneId, string SceneName, StreamSidecar S0, IndexSidecar Idx)>();

        foreach (var m in a.Meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var streams = new List<StreamSidecar>();
            foreach (var s in m.Streams)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var seg = bb.Add(s.Data, cancellationToken);
                streams.Add(new StreamSidecar(s.Index, s.Stride, s.VertexCount, s.Elements, seg.Offset, seg.Length));
            }
            var wide = SceneBuffers.WidenIndices(m.Indices, cancellationToken);
            var iseg = bb.Add(wide, cancellationToken);
            var idx = new IndexSidecar(m.Indices.Format, m.Indices.Primitive, m.Indices.Count, iseg.Offset, iseg.Length);
            if (m.Indices.Format == IndexFormat.UInt16)
                rep.Info(DiagnosticKind.Transformed, "IDX-WIDENED", m.Id, "16-bit indices were widened to 32-bit for the SceneModel view; the original format is recorded in the sidecar.");
            if (m.Indices.Primitive == PrimitiveType.TriangleStrip)
                rep.Warn(DiagnosticKind.Relocated, "PRIM-STRIP", m.Id, "SceneModel cannot express triangle strips; the primitive type is preserved in the sidecar only.");
            if (m.Streams.Count > 1)
                rep.Warn(DiagnosticKind.Relocated, "MSH-EXTRA-STREAMS", m.Id, $"SceneModel references only vertex stream 0; {m.Streams.Count - 1} additional stream(s) are carried in the buffer set and sidecar.");
            rep.Info(DiagnosticKind.Relocated, "MSH-LAYOUT", m.Id, $"Vertex semantics, element formats and offsets ({m.Streams.Sum(s => s.Elements.Count)} elements), coordinate system and joint palettes are preserved in the sidecar only.");

            var subs = m.SubMeshes.ToList();
            bool synthetic = subs.Count == 0;
            if (synthetic)
            {
                subs.Add(new SubMesh(m.Name, null, 0, m.Indices.Count, 0));
                rep.Warn(DiagnosticKind.Missing, "MSH-NO-SUBMESH", m.Id, "Mesh has no submeshes; the whole index buffer is exposed as one unassigned range without a material.");
            }
            var subSide = new List<SubMeshSidecar>();
            for (int k = 0; k < subs.Count; k++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sm = subs[k];
                string sceneId = subs.Count == 1 ? m.Id : $"{m.Id}#sub{k}";
                if (sm.BaseVertex > streams[0].VertexCount)
                { rep.Error(DiagnosticKind.Invalid, "MSH-BASEVERTEX", m.Id, $"Submesh '{sm.Name}' base vertex exceeds the vertex count."); continue; }
                if (sm.BaseVertex != 0)
                    rep.Info(DiagnosticKind.Transformed, "MSH-BASEVERTEX-APPLIED", m.Id, $"Submesh '{sm.Name}' base vertex {sm.BaseVertex} was folded into the SceneModel vertex offset; indices stay relative to it.");
                subSide.Add(new SubMeshSidecar(sceneId, sm, synthetic));
                pending.Add((m, sm, sceneId, subs.Count == 1 ? m.Name : $"{m.Name}/{sm.Name}", streams[0], idx));
            }
            meshSide.Add(new MeshSidecar(m.Id, m.Name, m.Provenance, m.Coordinates, streams, idx, subSide, m.SkeletonId));
        }

        var texSide = new List<TextureSidecar>();
        foreach (var t in a.Textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var seg = bb.Add(t.Data, cancellationToken);
            texSide.Add(new TextureSidecar(t.Id, t.Name, t.Provenance, t.Kind, t.Format, t.ColorSpace, t.Alpha, t.Layout, t.Width, t.Height, t.Depth, t.ArraySize, t.Mips, seg.Offset, seg.Length));
            rep.Info(DiagnosticKind.Relocated, "TEX-ATTRS", t.Id, "Mip chain, colour space, alpha mode, memory layout, surface kind and pixel data are preserved in the sidecar/buffer set only.");
            if (t.Kind != SurfaceKind.Texture2D || t.ArraySize > 1 || t.Depth > 1)
                rep.Warn(DiagnosticKind.Unsupported, "TEX-SURFACE-KIND", t.Id, $"SceneModel describes a single width x height surface; {t.Kind} depth {t.Depth} array {t.ArraySize} is preserved in the sidecar only.");
            if (t.Layout != MemoryLayout.Linear)
                rep.Warn(DiagnosticKind.Relocated, "TEX-LAYOUT", t.Id, $"Pixel data uses the {t.Layout} memory layout; the SceneModel view does not say so.");
        }
        var matSide = new List<MaterialSidecar>();
        foreach (var material in a.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            matSide.Add(new MaterialSidecar(material.Id, material.Name, material.Provenance, material.Alpha, material.TwoSided, material.Parameters, material.SourceFeatures));
        }
        foreach (var x in a.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (x.Parameters.Count > 0 || x.SourceFeatures.Count > 0 || x.Alpha != AlphaMode.None || x.TwoSided)
                rep.Info(DiagnosticKind.Relocated, "MAT-PARAMS", x.Id, "Scalar/vector parameters, source features, alpha mode and two-sided state are preserved in the sidecar only.");
        }
        var sklSide = new List<SkeletonSidecar>();
        foreach (var skeleton in a.Skeletons)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sklSide.Add(new SkeletonSidecar(skeleton.Id, skeleton.Name, skeleton.Provenance, skeleton.Coordinates, skeleton.Joints));
        }
        foreach (var x in a.Skeletons)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Info(DiagnosticKind.Transformed, "SKL-BONEIDS", x.Id, "Bone ids were generated deterministically as '<skeleton>/bone<N>'.");
            rep.Info(DiagnosticKind.Relocated, "SKL-TRANSFORMS", x.Id, "Local transforms and inverse-bind matrices are preserved in the sidecar only.");
        }
        var clipSide = new List<ClipSidecar>();
        foreach (var clip in a.Clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            clipSide.Add(new ClipSidecar(clip.Id, clip.Name, clip.Provenance, clip.DurationSeconds, clip.Channels));
        }

        byte[] blob = bb.Build(cancellationToken);
        long len = blob.Length;
        var meshes = new List<SceneMesh>();
        foreach (var p in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            meshes.Add(new SceneMesh
            {
                Id = p.SceneId, Name = p.SceneName,
                VertexCount = p.S0.VertexCount - p.Sub.BaseVertex,
                VertexStride = p.S0.Stride,
                VertexOffset = p.S0.Offset + (long)p.Sub.BaseVertex * p.S0.Stride,
                VertexBufferLength = len,
                IndexCount = p.Sub.IndexCount,
                IndexOffset = p.Idx.Offset + (long)p.Sub.FirstIndex * 4,
                IndexBufferLength = len,
                MaterialId = p.Sub.MaterialId,
                SkeletonId = p.M.SkeletonId,
            });
        }

        var skeletons = new List<SceneSkeleton>();
        foreach (var skeleton in a.Skeletons)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bones = new List<SceneBone>();
            for (int i = 0; i < skeleton.Joints.Count; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                var joint = skeleton.Joints[i];
                bones.Add(new SceneBone { Id = BoneId(skeleton.Id, i), Name = joint.Name, ParentIndex = joint.ParentIndex });
            }
            skeletons.Add(new SceneSkeleton { Id = skeleton.Id, Bones = bones });
        }
        var animations = new List<SceneAnimation>();
        foreach (var c in a.Clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double maxKey = 0;
            foreach (var channel in c.Channels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (channel.Times.Length > 0)
                    maxKey = Math.Max(maxKey, channel.Times[^1]);
            }
            double dur = Math.Max(c.DurationSeconds, maxKey);
            if (dur > c.DurationSeconds)
                rep.Warn(DiagnosticKind.Transformed, "ANM-DURATION-EXTENDED", c.Id, $"Duration {c.DurationSeconds.ToString(CultureInfo.InvariantCulture)}s was extended to {dur.ToString(CultureInfo.InvariantCulture)}s because keys exceed it; the original is kept in the sidecar.");
            rep.Info(DiagnosticKind.Relocated, "ANM-VALUES", c.Id, "Channel paths (translation/rotation/scale), interpolation modes and key values are preserved in the sidecar only; SceneModel keeps key times per channel.");
            var tracks = new List<SceneAnimationTrack>();
            foreach (var channel in c.Channels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var times = new List<double>(channel.Times.Length);
                for (int i = 0; i < channel.Times.Length; i++)
                {
                    if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                    times.Add(channel.Times[i]);
                }
                tracks.Add(new SceneAnimationTrack
                {
                    BoneId = BoneId(c.SkeletonId, channel.JointIndex),
                    KeyTimesSeconds = times,
                });
            }
            animations.Add(new SceneAnimation
            {
                Id = c.Id, SkeletonId = c.SkeletonId, DurationSeconds = dur, Tracks = tracks,
            });
        }

        string game = options.SourceGame ?? a.GameProfileId ?? "unknown";
        if (options.SourceGame == null && a.GameProfileId == null)
            rep.Warn(DiagnosticKind.Missing, "SCN-GAME-UNKNOWN", a.Name, "AssetScene has no game profile id; SourceGame is recorded as 'unknown'.");
        string asset = options.SourceAsset ?? (string.IsNullOrWhiteSpace(a.Name) ? "unnamed" : a.Name);

        var prov = new List<AssetProvenance>();
        foreach (var (id, p) in a.Meshes.Select(x => (x.Id, x.Provenance)).Concat(a.Materials.Select(x => (x.Id, x.Provenance)))
                     .Concat(a.Textures.Select(x => (x.Id, x.Provenance))).Concat(a.Skeletons.Select(x => (x.Id, x.Provenance))).Concat(a.Clips.Select(x => (x.Id, x.Provenance))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            prov.Add(MapProvenance(id, p, rep));
        }

        var materials = new List<SceneMaterial>();
        foreach (var material in a.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            materials.Add(new SceneMaterial
            {
                Id = material.Id,
                Name = material.Name,
                TextureSlots = new Dictionary<string, string>(material.TextureSlots, StringComparer.Ordinal),
            });
        }

        var textures = new List<SceneTexture>();
        foreach (var texture in a.Textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            textures.Add(new SceneTexture
            {
                Id = texture.Id, Name = texture.Name, Format = texture.Format.ToString(),
                Width = texture.Width, Height = texture.Height,
                SourcePath = texture.Provenance.Source?.LogicalPath,
                ContentSha256 = HashBytes(texture.Data, cancellationToken),
            });
        }

        var scene = new SceneModel
        {
            SourceGame = game, SourceAsset = asset, Meshes = meshes, Skeletons = skeletons,
            Animations = animations, Provenance = prov, Materials = materials, Textures = textures,
        };
        var side = new SceneSidecar
        {
            Name = a.Name, GameProfileId = a.GameProfileId, BufferLength = len, BufferSha256 = HashBytes(blob, cancellationToken),
            Meshes = meshSide, Textures = texSide, Materials = matSide, Skeletons = sklSide, Clips = clipSide,
        };
        foreach (var i in SceneValidator.Validate(scene, cancellationToken).Issues)
            rep.Error(DiagnosticKind.Invalid, "SCN-" + i.Code, i.Path, i.Message);
        return new AssetToSceneResult(scene, side, blob, rep);
    }

    private static byte[] CopyBytes(ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        var copy = GC.AllocateUninitializedArray<byte>(data.Length);
        const int chunkSize = 1024 * 1024;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(chunkSize, data.Length - offset);
            data.Slice(offset, count).CopyTo(copy.AsSpan(offset, count));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return copy;
    }

    private static string HashBytes(ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        const int chunkSize = 1024 * 1024;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(data.Slice(offset, Math.Min(chunkSize, data.Length - offset)));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string BoneId(string skeletonId, int index) => $"{skeletonId}/bone{index}";

    private static AssetProvenance MapProvenance(string id, Provenance p, ConversionReport rep)
    {
        string path = p.Source?.LogicalPath ?? "(none)";
        if (p.Source == null) rep.Warn(DiagnosticKind.Missing, "PRV-SOURCE", id, "Provenance has no source reference; source path is recorded as '(none)'.");
        string decoder = p.Decoder == null ? "unknown" : p.Decoder.Name + " " + p.Decoder.Version;
        if (p.Decoder == null) rep.Warn(DiagnosticKind.Missing, "PRV-DECODER", id, "Provenance has no decoder; recorded as 'unknown'.");
        string conf = p.Decoder == null ? "unknown" : p.Decoder.Confidence switch
        {
            ConfidenceLevel.RuntimeVerified or ConfidenceLevel.MultiSampleVerified => "high",
            ConfidenceLevel.SampleVerified => "medium",
            _ => "low",
        };
        rep.Info(DiagnosticKind.Transformed, "PRV-CONFIDENCE", id, "Five-level confidence was coarsened to high/medium/low; the exact level is in the sidecar and the evidence text.");
        string ev = $"confidence={(p.Decoder?.Confidence.ToString() ?? "none")}; synthetic={p.IsSynthetic}; warnings={p.Warnings.Count}; losses={p.Losses.Count}; steps={p.Steps.Count}";
        return new AssetProvenance { AssetId = id, SourcePath = path, Decoder = decoder, Confidence = conf, Evidence = ev };
    }

    // ------------------------------------------------------------------ SceneModel (+ sidecar) -> AssetScene
    public static SceneToAssetResult FromScene(SceneModel scene, SceneSidecar? sidecar, byte[]? buffers, ConversionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new ConversionOptions();
        var rep = new ConversionReport();
        foreach (var i in SceneValidator.Validate(scene, cancellationToken).Issues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Error(DiagnosticKind.Invalid, "SCN-" + i.Code, i.Path, i.Message);
        }
        if (rep.HasErrors) return new SceneToAssetResult(null, rep);

        if (sidecar != null)
        {
            if (buffers == null) { rep.Error(DiagnosticKind.Missing, "BUF-MISSING", scene.SourceAsset, "A sidecar was supplied without the buffer set."); return new SceneToAssetResult(null, rep); }
            if (sidecar.Schema != SceneSidecar.CurrentSchema) { rep.Error(DiagnosticKind.Invalid, "SC-SCHEMA", scene.SourceAsset, $"Unsupported sidecar schema '{sidecar.Schema}'."); return new SceneToAssetResult(null, rep); }
            if (sidecar.BufferLength != buffers.Length) rep.Error(DiagnosticKind.Invalid, "BUF-LENGTH", scene.SourceAsset, $"Buffer length {buffers.Length} does not match sidecar ({sidecar.BufferLength}).");
            else if (!string.Equals(HashBytes(buffers, cancellationToken), sidecar.BufferSha256, StringComparison.OrdinalIgnoreCase)) rep.Error(DiagnosticKind.Invalid, "BUF-HASH", scene.SourceAsset, "Buffer SHA-256 does not match the sidecar.");
            if (rep.HasErrors) return new SceneToAssetResult(null, rep);
        }
        else if (buffers != null)
            rep.Warn(DiagnosticKind.Discarded, "BUF-UNUSED", scene.SourceAsset, "A buffer set was supplied without a sidecar; its contents cannot be interpreted and were ignored.");

        var provById = scene.Provenance.GroupBy(p => p.AssetId).ToDictionary(g => g.Key, g => g.First());
        Provenance ProvFor(string id, Provenance? fromSidecar)
        {
            if (fromSidecar != null) return fromSidecar;
            if (!provById.TryGetValue(id, out var p))
            { rep.Warn(DiagnosticKind.Missing, "PRV-NONE", id, "No provenance record exists for this asset."); return new Provenance { Warnings = new[] { new AssetWarning("PRV-NONE", "Provenance was not available in the SceneModel.") } }; }
            rep.Info(DiagnosticKind.Approximated, "PRV-REBUILT", id, "Provenance was rebuilt from the lightweight record; the exact confidence level and conversion steps are unknown.");
            var lvl = p.Confidence switch { "high" => ConfidenceLevel.MultiSampleVerified, "medium" => ConfidenceLevel.SampleVerified, _ => ConfidenceLevel.Hypothesis };
            return new Provenance
            {
                Decoder = new DecoderInfo(p.Decoder, "unknown", lvl),
                Warnings = new[] { new AssetWarning("PRV-REBUILT", "Rebuilt from SceneModel provenance: " + p.Evidence) },
            };
        }

        var meshes = new List<MeshAsset>(); var textures = new List<TextureAsset>(); var materials = new List<MaterialAsset>();
        var skeletons = new List<SkeletonAsset>(); var clips = new List<AnimationClip>();
        var sceneMeshes = scene.Meshes.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var sceneTex = scene.Textures.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var sceneMat = scene.Materials.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var sceneSkl = scene.Skeletons.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var sceneAnm = scene.Animations.ToDictionary(m => m.Id, StringComparer.Ordinal);

        // ---- meshes
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ms in sidecar?.Meshes ?? Array.Empty<MeshSidecar>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var x in ms.SubMeshes) { cancellationToken.ThrowIfCancellationRequested(); claimed.Add(x.SceneMeshId); }
            var present = ms.SubMeshes.Where(x => sceneMeshes.ContainsKey(x.SceneMeshId)).ToList();
            if (present.Count == 0) { rep.Info(DiagnosticKind.Discarded, "MSH-REMOVED", ms.Id, "Mesh was removed from the SceneModel and is not part of the result."); continue; }
            var m = RebuildMesh(ms, present, sceneMeshes, buffers!, rep, cancellationToken);
            if (m != null) meshes.Add(m);
        }
        foreach (var sm in scene.Meshes.Where(x => !claimed.Contains(x.Id)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Error(DiagnosticKind.Missing, "MSH-NO-LAYOUT", sm.Id, "SceneModel mesh has no sidecar entry: vertex semantics, element formats and index format are unknown, so the mesh was not converted (it was not guessed).");
        }

        // ---- textures
        var seenTex = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ts in sidecar?.Textures ?? Array.Empty<TextureSidecar>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            seenTex.Add(ts.Id);
            if (!sceneTex.TryGetValue(ts.Id, out var st)) { rep.Info(DiagnosticKind.Discarded, "TEX-REMOVED", ts.Id, "Texture was removed from the SceneModel and is not part of the result."); continue; }
            if (!SceneBuffers.TrySlice(buffers!, ts.Offset, ts.Length, out var data)) { rep.Error(DiagnosticKind.Invalid, "SC-RANGE", ts.Id, "Texture data range lies outside the buffer set."); continue; }
            if (st.Width != ts.Width || st.Height != ts.Height || st.Format != ts.Format.ToString())
            { rep.Error(DiagnosticKind.Invalid, "TEX-SCENE-MISMATCH", ts.Id, "SceneModel texture dimensions/format disagree with the sidecar."); continue; }
            if (!string.IsNullOrEmpty(st.ContentSha256) && !string.Equals(st.ContentSha256, HashBytes(data.Span, cancellationToken), StringComparison.OrdinalIgnoreCase))
            { rep.Error(DiagnosticKind.Invalid, "TEX-HASH", ts.Id, "Texture content hash in the SceneModel does not match the buffer data."); continue; }
            textures.Add(new TextureAsset(ts.Id, st.Name, ProvFor(ts.Id, ts.Provenance), ts.Kind, ts.Format, ts.ColorSpace, ts.Alpha, ts.Layout, ts.Width, ts.Height, ts.Depth, ts.ArraySize, ts.Mips, CopyBytes(data.Span, cancellationToken)));
        }
        foreach (var st in scene.Textures.Where(t => !seenTex.Contains(t.Id)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Error(DiagnosticKind.Missing, "TEX-NO-PIXELS", st.Id, "SceneModel texture has no pixel data (no sidecar entry); it cannot be converted and no pixels were invented.");
        }

        // ---- materials
        var msById = (sidecar?.Materials ?? Array.Empty<MaterialSidecar>()).ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var removed in msById.Keys.Where(k => !sceneMat.ContainsKey(k)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Info(DiagnosticKind.Discarded, "MAT-REMOVED", removed, "Material was removed from the SceneModel and is not part of the result.");
        }
        foreach (var sm in scene.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (msById.TryGetValue(sm.Id, out var side))
                materials.Add(new MaterialAsset(sm.Id, sm.Name, ProvFor(sm.Id, side.Provenance), side.Alpha, side.TwoSided, new Dictionary<string, string>(sm.TextureSlots, StringComparer.Ordinal), side.Parameters, side.SourceFeatures));
            else if (options.AllowApproximation)
            {
                rep.Warn(DiagnosticKind.Approximated, "MAT-DEFAULTS", sm.Id, "No sidecar state: opaque, single-sided, no parameters assumed. Texture bindings are exact.");
                materials.Add(new MaterialAsset(sm.Id, sm.Name, ProvFor(sm.Id, null), AlphaMode.None, false, new Dictionary<string, string>(sm.TextureSlots, StringComparer.Ordinal), new Dictionary<string, float[]>(), Array.Empty<string>()));
            }
            else rep.Error(DiagnosticKind.Missing, "MAT-NO-STATE", sm.Id, "No sidecar entry for this material; alpha mode, two-sidedness and parameters are unknown. Enable AllowApproximation to use documented defaults.");
        }

        // ---- skeletons
        var ssById = (sidecar?.Skeletons ?? Array.Empty<SkeletonSidecar>()).ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var removed in ssById.Keys.Where(k => !sceneSkl.ContainsKey(k)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Info(DiagnosticKind.Discarded, "SKL-REMOVED", removed, "Skeleton was removed from the SceneModel and is not part of the result.");
        }
        foreach (var sk in scene.Skeletons)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ssById.TryGetValue(sk.Id, out var side))
            {
                if (side.Joints.Count != sk.Bones.Count) { rep.Error(DiagnosticKind.Invalid, "SKL-SCENE-MISMATCH", sk.Id, $"SceneModel has {sk.Bones.Count} bones but the sidecar has {side.Joints.Count} joints."); continue; }
                var joints = new List<Joint>();
                for (int i = 0; i < sk.Bones.Count; i++)
                {
                    if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var j = side.Joints[i];
                    if (j.ParentIndex != sk.Bones[i].ParentIndex) rep.Info(DiagnosticKind.Transformed, "SKL-PARENT-EDITED", sk.Id, $"Bone {i} parent was changed in the SceneModel; the SceneModel value is used.");
                    joints.Add(j with { Name = sk.Bones[i].Name, ParentIndex = sk.Bones[i].ParentIndex });
                }
                skeletons.Add(new SkeletonAsset(sk.Id, side.Name, ProvFor(sk.Id, side.Provenance), side.Coordinates, joints));
            }
            else if (options.AllowApproximation)
            {
                rep.Warn(DiagnosticKind.Approximated, "SKL-IDENTITY", sk.Id, "No sidecar transforms: every joint received an identity local transform and no inverse-bind matrix. Hierarchy and names are exact.");
                skeletons.Add(new SkeletonAsset(sk.Id, sk.Id, ProvFor(sk.Id, null), CoordinateSystem.Unknown,
                    sk.Bones.Select(b => new Joint(b.Name, b.ParentIndex, new float[] { 0, 0, 0 }, new float[] { 0, 0, 0, 1 }, new float[] { 1, 1, 1 })).ToList()));
            }
            else rep.Error(DiagnosticKind.Missing, "SKL-NO-TRANSFORMS", sk.Id, "No sidecar entry: joint transforms are unknown. Enable AllowApproximation to use identity transforms.");
        }

        // ---- animations
        var csById = (sidecar?.Clips ?? Array.Empty<ClipSidecar>()).ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var removed in csById.Keys.Where(k => !sceneAnm.ContainsKey(k)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Info(DiagnosticKind.Discarded, "ANM-REMOVED", removed, "Animation was removed from the SceneModel and is not part of the result.");
        }
        foreach (var an in scene.Animations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!csById.TryGetValue(an.Id, out var side)) { rep.Error(DiagnosticKind.Missing, "ANM-NO-KEYS", an.Id, "No sidecar entry: key values are unavailable and cannot be approximated; animation not converted."); continue; }
            if (side.Channels.Count != an.Tracks.Count) { rep.Error(DiagnosticKind.Invalid, "ANM-SCENE-MISMATCH", an.Id, $"SceneModel has {an.Tracks.Count} tracks but the sidecar has {side.Channels.Count} channels."); continue; }
            var bones = sceneSkl[an.SkeletonId].Bones;
            var boneIndices = new Dictionary<string, int>(bones.Count, StringComparer.Ordinal);
            for (int boneIndex = 0; boneIndex < bones.Count; boneIndex++)
            {
                if ((boneIndex & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                boneIndices.Add(bones[boneIndex].Id, boneIndex);
            }
            var channels = new List<AnimationChannel>(); bool ok = true;
            for (int i = 0; i < an.Tracks.Count && ok; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tr = an.Tracks[i]; var ch = side.Channels[i];
                int joint = boneIndices.TryGetValue(tr.BoneId, out int resolvedJoint) ? resolvedJoint : -1;
                bool timesMatch = tr.KeyTimesSeconds.Count == ch.Times.Length;
                for (int key = 0; timesMatch && key < ch.Times.Length; key++)
                {
                    if ((key & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                    if ((float)tr.KeyTimesSeconds[key] != ch.Times[key])
                        timesMatch = false;
                }
                if (!timesMatch)
                { rep.Error(DiagnosticKind.Invalid, "ANM-SCENE-MISMATCH", an.Id, $"Track {i} key times were edited and no longer match the sidecar key values; refusing to guess."); ok = false; break; }
                if (joint < 0)
                { rep.Error(DiagnosticKind.Invalid, "ANM-SCENE-MISMATCH", an.Id, $"Track {i} references a bone that does not exist in the skeleton."); ok = false; break; }
                if (joint != ch.JointIndex) rep.Info(DiagnosticKind.Transformed, "ANM-BONE-EDITED", an.Id, $"Track {i} was re-targeted to bone index {joint}; the SceneModel value is used.");
                channels.Add(ch with { JointIndex = joint });
            }
            if (ok) clips.Add(new AnimationClip(an.Id, side.Name, ProvFor(an.Id, side.Provenance), an.SkeletonId, side.DurationSeconds, channels));
        }

        // ---- repair dangling references caused by skipped assets (never silently)
        var matIds = materials.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var texIds = textures.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var sklIds = skeletons.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < materials.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dead = materials[i].TextureSlots.Where(kv => !texIds.Contains(kv.Value)).Select(kv => kv.Key).ToList();
            if (dead.Count == 0) continue;
            foreach (var slot in dead)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rep.Warn(DiagnosticKind.Discarded, "REF-TEXTURE-DROPPED", materials[i].Id, $"Texture slot '{slot}' was dropped because its texture was not converted.");
            }
            materials[i] = materials[i] with { TextureSlots = materials[i].TextureSlots.Where(kv => texIds.Contains(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal) };
        }
        for (int i = 0; i < meshes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var m = meshes[i];
            var subs = m.SubMeshes.Select(s =>
            {
                if (s.MaterialId != null && !matIds.Contains(s.MaterialId))
                { rep.Warn(DiagnosticKind.Discarded, "REF-MATERIAL-DROPPED", m.Id, $"Submesh '{s.Name}' lost its material reference '{s.MaterialId}' because that material was not converted."); return s with { MaterialId = null }; }
                return s;
            }).ToList();
            string? skl = m.SkeletonId;
            if (skl != null && !sklIds.Contains(skl))
            {
                rep.Warn(DiagnosticKind.Discarded, "REF-SKELETON-DROPPED", m.Id,
                    $"Skeleton reference '{skl}' was dropped because that skeleton was not converted; raw skinning streams remain.");
                skl = null;
            }
            if (skl is null && subs.Any(sub => sub.JointPalette is not null))
            {
                foreach (var sub in subs.Where(sub => sub.JointPalette is not null))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    rep.Warn(DiagnosticKind.Discarded, "REF-PALETTE-DROPPED", m.Id,
                        $"Joint palette for submesh '{sub.Name}' was dropped because its skeleton reference is absent; raw blend-index streams remain unchanged.");
                }
                subs = subs.Select(sub => sub.JointPalette is null ? sub : sub with { JointPalette = null }).ToList();
            }
            meshes[i] = m with { SubMeshes = subs, SkeletonId = skl };
        }
        foreach (var c in clips.Where(c => !sklIds.Contains(c.SkeletonId)).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Warn(DiagnosticKind.Discarded, "REF-CLIP-DROPPED", c.Id, $"Animation was dropped because skeleton '{c.SkeletonId}' was not converted.");
            clips.Remove(c);
        }

        var asset = new AssetScene
        {
            Name = sidecar?.Name ?? scene.SourceAsset,
            GameProfileId = sidecar?.GameProfileId ?? (scene.SourceGame == "unknown" ? null : scene.SourceGame),
            Meshes = meshes, Materials = materials, Textures = textures, Skeletons = skeletons, Clips = clips,
        };
        var v = AssetSceneValidator.Validate(asset, cancellationToken);
        foreach (var f in v.Findings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rep.Add(DiagnosticKind.Invalid, f.Severity, "DST-" + f.RuleId, f.Location, f.Message);
        }
        return new SceneToAssetResult(v.IsValid ? asset : null, rep);
    }

    private static MeshAsset? RebuildMesh(MeshSidecar ms, List<SubMeshSidecar> present, Dictionary<string, SceneMesh> sceneMeshes, byte[] buffers, ConversionReport rep, CancellationToken cancellationToken)
    {
        var streams = new List<VertexStream>();
        foreach (var s in ms.Streams)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SceneBuffers.TrySlice(buffers, s.Offset, s.Length, out var d)) { rep.Error(DiagnosticKind.Invalid, "SC-RANGE", ms.Id, $"Vertex stream {s.Index} lies outside the buffer set."); return null; }
            streams.Add(new VertexStream(s.Index, s.Stride, s.VertexCount, s.Elements, d.ToArray()));
        }
        if (streams.Count == 0) { rep.Error(DiagnosticKind.Invalid, "SC-NO-STREAMS", ms.Id, "Sidecar mesh has no streams."); return null; }
        var ix = ms.Indices;
        if (ix.Length != (long)ix.Count * 4 || !SceneBuffers.TrySlice(buffers, ix.Offset, ix.Length, out var iw)) { rep.Error(DiagnosticKind.Invalid, "SC-RANGE", ms.Id, "Index data range is inconsistent or outside the buffer set."); return null; }
        byte[] ib;
        if (ix.OriginalFormat == IndexFormat.UInt16)
        {
            ib = new byte[ix.Count * 2];
            for (int i = 0; i < ix.Count; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                uint val = BitConverter.ToUInt32(iw.Span.Slice(i * 4, 4));
                if (val > ushort.MaxValue) { rep.Error(DiagnosticKind.Invalid, "IDX-NARROW", ms.Id, $"Index {i} value {val} cannot be narrowed back to 16 bits."); return null; }
                BitConverter.TryWriteBytes(ib.AsSpan(i * 2, 2), (ushort)val);
            }
            rep.Info(DiagnosticKind.Transformed, "IDX-NARROWED", ms.Id, "32-bit indices were narrowed back to the original 16-bit format.");
        }
        else ib = iw.ToArray();

        var s0 = ms.Streams[0];
        var subs = new List<SubMesh>(); string? skl = null; bool sklSet = false;
        foreach (var p in present)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sc = sceneMeshes[p.SceneMeshId];
            long expVOff = s0.Offset + (long)p.SubMesh.BaseVertex * s0.Stride;
            if (sc.VertexOffset != expVOff || sc.VertexCount != s0.VertexCount - p.SubMesh.BaseVertex || sc.VertexStride != s0.Stride
                || sc.IndexOffset != ix.Offset + (long)p.SubMesh.FirstIndex * 4 || sc.IndexCount != p.SubMesh.IndexCount)
            { rep.Error(DiagnosticKind.Invalid, "MSH-SCENE-MISMATCH", ms.Id, $"SceneModel mesh '{sc.Id}' buffer references disagree with the sidecar layout."); return null; }
            if (!sklSet) { skl = sc.SkeletonId; sklSet = true; }
            else if (skl != sc.SkeletonId) { rep.Error(DiagnosticKind.Invalid, "MSH-SKELETON-CONFLICT", ms.Id, "Submeshes of one mesh reference different skeletons."); return null; }
            if (sc.MaterialId != p.SubMesh.MaterialId) rep.Info(DiagnosticKind.Transformed, "MSH-MATERIAL-EDITED", ms.Id, $"Submesh '{p.SubMesh.Name}' material was changed in the SceneModel to '{sc.MaterialId ?? "(none)"}'; the SceneModel value is used.");
            if (!p.Synthetic) subs.Add(p.SubMesh with { MaterialId = sc.MaterialId });
        }
        int removed = ms.SubMeshes.Count - present.Count;
        if (removed > 0) rep.Warn(DiagnosticKind.Discarded, "MSH-SUBMESH-REMOVED", ms.Id, $"{removed} submesh(es) were removed from the SceneModel; their index ranges remain in the buffer but are no longer referenced.");
        string name = present.Count == 1 && ms.SubMeshes.Count == 1 ? sceneMeshes[present[0].SceneMeshId].Name : ms.Name;
        return new MeshAsset(ms.Id, name, ms.Provenance, ms.Coordinates, streams, new IndexBuffer(ix.OriginalFormat, ix.Primitive, ix.Count, ib), subs, skl);
    }
}
