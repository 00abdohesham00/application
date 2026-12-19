namespace PortingStudio.Core;

/// <summary>Structural and cross-reference validation of a AssetScene. Never throws on bad data.</summary>
public static class AssetSceneValidator
{
    public const int MaxJoints = 4096;

    public static ValidationReport Validate(AssetScene scene, CancellationToken ct = default)
    {
        var r = new ValidationReport();
        if (scene.Schema != AssetScene.CurrentSchema) r.Error("SCN-SCHEMA", "scene", $"Unsupported schema '{scene.Schema}'.");

        var all = scene.AllIds().ToList();
        foreach (var (kind, id) in all)
            if (string.IsNullOrWhiteSpace(id)) r.Error("SCN-ID-EMPTY", kind, "Asset has an empty id.");
        foreach (var g in all.Where(a => !string.IsNullOrWhiteSpace(a.Id)).GroupBy(a => a.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            r.Error("SCN-ID-DUP", g.Key, "Asset id is used more than once.");

        var textures = scene.Textures.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var materials = scene.Materials.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        // Duplicate ids are reported above. Keep the first entry for reference checks instead of
        // allowing ToDictionary to throw and bypass the validation report.
        var skeletons = scene.Skeletons
            .GroupBy(s => s.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (var t in scene.Textures) { ct.ThrowIfCancellationRequested(); ValidateTexture(t, r); }
        foreach (var m in scene.Materials)
            foreach (var (slot, tid) in m.TextureSlots)
                if (!textures.Contains(tid)) r.Error("MAT-TEX-REF", $"material:{m.Id}", $"Slot '{slot}' references missing texture '{tid}'.");
        foreach (var s in scene.Skeletons) { ct.ThrowIfCancellationRequested(); ValidateSkeleton(s, r); }
        foreach (var m in scene.Meshes)
        {
            ct.ThrowIfCancellationRequested();
            skeletons.TryGetValue(m.SkeletonId ?? "", out var sk);
            if (m.SkeletonId != null && sk == null) r.Error("MSH-SKL-REF", $"mesh:{m.Id}", $"Skeleton '{m.SkeletonId}' not found.");
            ValidateMesh(m, materials, sk, r, ct);
        }
        foreach (var c in scene.Clips)
        {
            ct.ThrowIfCancellationRequested();
            skeletons.TryGetValue(c.SkeletonId, out var sk);
            if (sk == null) r.Error("ANM-SKL-REF", $"clip:{c.Id}", $"Skeleton '{c.SkeletonId}' not found.");
            ValidateClip(c, sk, r);
        }
        return r;
    }

    private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private static void ValidateSkeleton(SkeletonAsset s, ValidationReport r)
    {
        var loc = $"skeleton:{s.Id}";
        var n = s.Joints.Count;
        if (n == 0) { r.Error("SKL-EMPTY", loc, "Skeleton has no joints."); return; }
        if (n > MaxJoints) { r.Error("SKL-COUNT", loc, $"Joint count {n} exceeds limit {MaxJoints}."); return; }
        for (int i = 0; i < n; i++)
        {
            var j = s.Joints[i];
            if (j.ParentIndex < -1 || j.ParentIndex >= n || j.ParentIndex == i) r.Error("SKL-PARENT", loc, $"Joint {i} has invalid parent {j.ParentIndex}.");
            if (j.LocalTranslation.Length != 3 || j.LocalScale.Length != 3 || j.LocalRotationXyzw.Length != 4)
            { r.Error("SKL-TRANSFORM-SHAPE", loc, $"Joint {i} transform arrays have wrong length."); continue; }
            if (!j.LocalTranslation.All(Finite) || !j.LocalScale.All(Finite) || !j.LocalRotationXyzw.All(Finite))
                r.Error("SKL-NONFINITE", loc, $"Joint {i} has non-finite transform values.");
            else
            {
                var q = j.LocalRotationXyzw; var len = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
                if (Math.Abs(len - 1) > 1e-3) r.Error("SKL-QUAT", loc, $"Joint {i} rotation is not normalized (length {len:F4}).");
            }
            if (j.InverseBind4x4 != null && (j.InverseBind4x4.Length != 16 || !j.InverseBind4x4.All(Finite)))
                r.Error("SKL-IBM", loc, $"Joint {i} inverse-bind matrix must be 16 finite floats.");
        }
        // cycle detection (parents may appear after children)
        for (int i = 0; i < n; i++)
        {
            int cur = i, steps = 0;
            while (cur >= 0 && cur < n && steps <= n) { cur = s.Joints[cur].ParentIndex; steps++; }
            if (steps > n) { r.Error("SKL-CYCLE", loc, $"Joint {i} is part of a parent cycle."); break; }
        }
        if (s.Joints.Count(j => j.ParentIndex == -1) == 0) r.Error("SKL-NO-ROOT", loc, "Skeleton has no root joint.");
    }

    private static void ValidateClip(AnimationClip c, SkeletonAsset? sk, ValidationReport r)
    {
        var loc = $"clip:{c.Id}";
        if (!Finite(c.DurationSeconds) || c.DurationSeconds < 0) r.Error("ANM-DURATION", loc, "Duration must be finite and non-negative.");
        for (int i = 0; i < c.Channels.Count; i++)
        {
            var ch = c.Channels[i];
            var cl = $"{loc}/channel{i}";
            if (sk != null && (ch.JointIndex < 0 || ch.JointIndex >= sk.Joints.Count)) r.Error("ANM-JOINT", cl, $"Joint index {ch.JointIndex} out of range.");
            var width = ch.Path == ChannelPath.Rotation ? 4 : 3;
            var perKey = ch.Interpolation == Interpolation.Cubic ? 3 : 1;
            if (ch.Times.Length == 0) { r.Error("ANM-EMPTY", cl, "Channel has no keys."); continue; }
            if ((long)ch.Times.Length * width * perKey != ch.Values.Length) r.Error("ANM-VALUES", cl, "Value count does not match key count.");
            for (int k = 0; k < ch.Times.Length; k++)
            {
                if (!Finite(ch.Times[k]) || ch.Times[k] < 0) { r.Error("ANM-TIME", cl, $"Key {k} time is invalid."); break; }
                if (k > 0 && ch.Times[k] <= ch.Times[k - 1]) { r.Error("ANM-ORDER", cl, "Key times must be strictly increasing."); break; }
            }
            if (!ch.Values.All(Finite)) r.Error("ANM-NONFINITE", cl, "Non-finite key values.");
            if (ch.Times[^1] > c.DurationSeconds + 1e-4f) r.Warn("ANM-DURATION-SHORT", cl, "Last key time exceeds clip duration.");
        }
    }

    private static void ValidateTexture(TextureAsset t, ValidationReport r)
    {
        var loc = $"texture:{t.Id}";
        if (!Enum.IsDefined(t.Kind) || !Enum.IsDefined(t.Format) ||
            !Enum.IsDefined(t.ColorSpace) || !Enum.IsDefined(t.Alpha) || !Enum.IsDefined(t.Layout))
        {
            r.Error("TEX-ENUM", loc, "Texture contains an unsupported kind, format, color-space, alpha or memory-layout value.");
            return;
        }
        if (t.Width <= 0 || t.Height <= 0 || t.Depth <= 0 || t.ArraySize <= 0) { r.Error("TEX-DIM", loc, "Dimensions and array size must be positive."); return; }
        if (t.Width > 16384 || t.Height > 16384 || t.Depth > 2048) { r.Error("TEX-DIM-LIMIT", loc, "Dimensions exceed limits."); return; }
        if (t.Kind == SurfaceKind.Cube && t.ArraySize % 6 != 0) r.Error("TEX-CUBE", loc, "Cube textures need a multiple of six faces.");
        if (t.Kind != SurfaceKind.Volume && t.Depth != 1) r.Error("TEX-DEPTH", loc, "Only volume textures may have depth > 1.");
        if (t.Mips.Count == 0) { r.Error("TEX-MIPS-EMPTY", loc, "At least one mip level required."); return; }
        long end = 0;
        for (int i = 0; i < t.Mips.Count; i++)
        {
            var m = t.Mips[i];
            int ew = Math.Max(1, t.Width >> i), eh = Math.Max(1, t.Height >> i), ed = t.Kind == SurfaceKind.Volume ? Math.Max(1, t.Depth >> i) : 1;
            if (m.Level != i || m.Width != ew || m.Height != eh || m.Depth != ed) { r.Error("TEX-MIP-DIM", loc, $"Mip {i} dimensions are inconsistent."); continue; }
            var expect = TextureMath.MipBytes(t.Format, m.Width, m.Height, m.Depth);
            if (expect < 0 || m.Length != expect) r.Error("TEX-MIP-SIZE", loc, $"Mip {i} length {m.Length} does not match expected {expect}.");
            if (m.Offset < 0 || m.Length < 0 || m.Offset > long.MaxValue - m.Length) { r.Error("TEX-MIP-RANGE", loc, $"Mip {i} range overflows."); continue; }
            if (m.Offset < end && t.Layout == MemoryLayout.Linear) r.Error("TEX-MIP-OVERLAP", loc, $"Mip {i} overlaps previous data.");
            end = Math.Max(end, m.Offset + m.Length);
        }
        if (end > t.Data.Length) r.Error("TEX-DATA-SHORT", loc, $"Mip data ends at {end} but payload is {t.Data.Length} bytes.");
        if (t.Layout != MemoryLayout.Linear) r.Warn("TEX-LAYOUT", loc, $"Layout {t.Layout} is not linear; per-mip checks assume contiguous blocks only.");
    }

    private static void ValidateMesh(MeshAsset m, HashSet<string> materials, SkeletonAsset? sk, ValidationReport r, CancellationToken ct)
    {
        var loc = $"mesh:{m.Id}";
        if (!Enum.IsDefined(m.Indices.Format) || !Enum.IsDefined(m.Indices.Primitive))
        {
            r.Error("MSH-INDEX-ENUM", loc, "Index buffer contains an unsupported index format or primitive type.");
            return;
        }
        if (m.Streams.Count == 0) { r.Error("MSH-NO-STREAM", loc, "Mesh has no vertex streams."); return; }
        int vertexCount = m.Streams[0].VertexCount;
        bool havePos = false;
        foreach (var s in m.Streams)
        {
            var sl = $"{loc}/stream{s.Index}";
            if (s.Stride <= 0 || s.VertexCount < 0) { r.Error("MSH-STRIDE", sl, "Invalid stride or vertex count."); continue; }
            if (s.VertexCount != vertexCount) r.Error("MSH-STREAM-COUNT", sl, "Streams disagree on vertex count.");
            if ((long)s.Stride * s.VertexCount != s.Data.Length) r.Error("MSH-DATA-LEN", sl, $"Data length {s.Data.Length} != stride*count {(long)s.Stride * s.VertexCount}.");
            foreach (var e in s.Elements)
            {
                if (!Enum.IsDefined(e.Semantic) || !Enum.IsDefined(e.Format))
                {
                    r.Error("MSH-ELEMENT-ENUM", sl, "Vertex element contains an unsupported semantic or storage format.");
                    continue;
                }
                bool fits = e.Offset >= 0 && (long)e.Offset + ElementFormats.SizeOf(e.Format) <= s.Stride;
                if (!fits) r.Error("MSH-ELEMENT-RANGE", sl, $"Element {e.Semantic}{e.SemanticIndex} exceeds stride.");
                if (e.Semantic == VertexSemantic.Position) { havePos = true; if (fits) CheckPositions(s, e, sl, r); }
                if (fits && e.Semantic == VertexSemantic.BlendIndices && e.Format == ElementFormat.UByte4 && sk != null)
                    CheckBlendIndices(m, s, e, sk, sl, r, ct);
            }
        }
        if (!havePos) r.Error("MSH-NO-POSITION", loc, "Mesh has no position element.");
        var ib = m.Indices;
        int isz = ib.Format == IndexFormat.UInt16 ? 2 : 4;
        if (ib.Count < 0 || (long)ib.Count * isz != ib.Data.Length) { r.Error("MSH-INDEX-LEN", loc, "Index data length does not match count."); return; }
        if (ib.Primitive == PrimitiveType.TriangleList && ib.Count % 3 != 0) r.Error("MSH-INDEX-TRI", loc, "Triangle-list index count is not a multiple of 3.");
        for (int i = 0; i < ib.Count; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (ib.Read(i) >= (uint)vertexCount && !(ib.Format == IndexFormat.UInt16 && ib.Read(i) == 0xFFFF && ib.Primitive == PrimitiveType.TriangleStrip))
            { r.Error("MSH-INDEX-RANGE", loc, $"Index {i} references vertex {ib.Read(i)} but mesh has {vertexCount}."); break; }
        }
        foreach (var sm in m.SubMeshes)
        {
            var sl = $"{loc}/submesh:{sm.Name}";
            if (sm.FirstIndex < 0 || sm.IndexCount < 0 || (long)sm.FirstIndex + sm.IndexCount > ib.Count) r.Error("MSH-SUBMESH-RANGE", sl, "Submesh index range exceeds the index buffer.");
            if (sm.MaterialId != null && !materials.Contains(sm.MaterialId)) r.Error("MSH-MAT-REF", sl, $"Material '{sm.MaterialId}' not found.");
            if (sm.BaseVertex < 0) r.Error("MSH-BASEVERTEX", sl, "Negative base vertex.");
            if (sm.JointPalette != null && sk != null && sm.JointPalette.Any(j => j < 0 || j >= sk.Joints.Count)) r.Error("MSH-PALETTE", sl, "Joint palette references a joint outside the skeleton.");
        }
        if (m.SubMeshes.Count == 0) r.Warn("MSH-NO-SUBMESH", loc, "Mesh has no submeshes.");
    }

    private static void CheckPositions(VertexStream s, VertexElement e, string loc, ValidationReport r)
    {
        if (e.Format != ElementFormat.Float3 || (long)s.Stride * s.VertexCount != s.Data.Length) return;
        for (int v = 0; v < s.VertexCount; v++)
            for (int c = 0; c < 3; c++)
                if (!Finite(BitConverter.ToSingle(s.Data, v * s.Stride + e.Offset + c * 4))) { r.Error("MSH-NONFINITE", loc, $"Vertex {v} has a non-finite position."); return; }
    }

    private static void CheckBlendIndices(MeshAsset m, VertexStream s, VertexElement e, SkeletonAsset sk, string loc, ValidationReport r, CancellationToken ct)
    {
        if ((long)s.Stride * s.VertexCount != s.Data.Length || e.Offset + 4 > s.Stride) return;
        bool palette = m.SubMeshes.Any(x => x.JointPalette != null);
        if (palette) return; // indices are palette-local; palette range is checked per submesh
        for (int v = 0; v < s.VertexCount; v++)
        {
            if ((v & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            for (int k = 0; k < 4; k++)
                if (s.Data[v * s.Stride + e.Offset + k] >= sk.Joints.Count) { r.Error("MSH-BLEND-RANGE", loc, $"Vertex {v} references joint {s.Data[v * s.Stride + e.Offset + k]} outside the skeleton."); return; }
        }
    }
}
