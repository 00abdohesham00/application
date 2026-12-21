namespace PortingStudio.Core;

/// <summary>Structural and cross-reference validation of a AssetScene. Never throws on bad data.</summary>
public static class AssetSceneValidator
{
    public const int MaxJoints = 4096;

    public static ValidationReport Validate(AssetScene? scene, CancellationToken ct = default)
    {
        var r = new ValidationReport();
        if (scene is null)
        {
            r.Error("SCN-NULL", "scene", "AssetScene is null.");
            return r;
        }
        if (scene.Schema != AssetScene.CurrentSchema) r.Error("SCN-SCHEMA", "scene", $"Unsupported schema '{scene.Schema}'.");
        if (scene.Meshes is null || scene.Materials is null || scene.Textures is null ||
            scene.Skeletons is null || scene.Clips is null)
        {
            r.Error("SCN-COLLECTION-NULL", "scene", "One or more required asset collections are null.");
            return r;
        }

        var meshes = scene.Meshes.Where(x => x is not null).ToArray();
        var materialsList = scene.Materials.Where(x => x is not null).ToArray();
        var texturesList = scene.Textures.Where(x => x is not null).ToArray();
        var skeletonList = scene.Skeletons.Where(x => x is not null).ToArray();
        var clips = scene.Clips.Where(x => x is not null).ToArray();
        int nullAssets = scene.Meshes.Count(x => x is null) + scene.Materials.Count(x => x is null) +
            scene.Textures.Count(x => x is null) + scene.Skeletons.Count(x => x is null) +
            scene.Clips.Count(x => x is null);
        if (nullAssets > 0) r.Error("SCN-ASSET-NULL", "scene", $"{nullAssets} asset collection entry/entries are null.");

        var all = meshes.Select(x => ("mesh", x.Id))
            .Concat(materialsList.Select(x => ("material", x.Id)))
            .Concat(texturesList.Select(x => ("texture", x.Id)))
            .Concat(skeletonList.Select(x => ("skeleton", x.Id)))
            .Concat(clips.Select(x => ("clip", x.Id))).ToList();
        foreach (var (kind, id) in all)
            if (string.IsNullOrWhiteSpace(id)) r.Error("SCN-ID-EMPTY", kind, "Asset has an empty id.");
        foreach (var g in all.Where(a => !string.IsNullOrWhiteSpace(a.Id)).GroupBy(a => a.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            r.Error("SCN-ID-DUP", g.Key, "Asset id is used more than once.");

        var textures = texturesList.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var materials = materialsList.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        // Duplicate ids are reported above. Keep the first entry for reference checks instead of
        // allowing ToDictionary to throw and bypass the validation report.
        var skeletons = skeletonList
            .GroupBy(s => s.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (var t in texturesList) { ct.ThrowIfCancellationRequested(); ValidateTexture(t, r); }
        foreach (var m in materialsList)
        {
            if (m.TextureSlots is null || m.Parameters is null || m.SourceFeatures is null)
            {
                r.Error("MAT-NULL", $"material:{m.Id}", "Material texture slots, parameters and source features are required.");
                continue;
            }
            foreach (var (slot, tid) in m.TextureSlots)
                if (string.IsNullOrWhiteSpace(tid) || !textures.Contains(tid))
                    r.Error("MAT-TEX-REF", $"material:{m.Id}", $"Slot '{slot}' references missing or empty texture '{tid}'.");
            foreach (var (name, values) in m.Parameters)
                if (values is null || !values.All(Finite))
                    r.Error("MAT-PARAM", $"material:{m.Id}", $"Parameter '{name}' contains null or non-finite values.");
            if (!Enum.IsDefined(m.Alpha)) r.Error("MAT-ALPHA", $"material:{m.Id}", "Material alpha mode is unsupported.");
        }
        foreach (var s in skeletonList) { ct.ThrowIfCancellationRequested(); ValidateSkeleton(s, r); }
        foreach (var m in meshes)
        {
            ct.ThrowIfCancellationRequested();
            skeletons.TryGetValue(m.SkeletonId ?? "", out var sk);
            if (m.SkeletonId != null && sk == null) r.Error("MSH-SKL-REF", $"mesh:{m.Id}", $"Skeleton '{m.SkeletonId}' not found.");
            ValidateMesh(m, materials, sk, r, ct);
        }
        foreach (var c in clips)
        {
            ct.ThrowIfCancellationRequested();
            skeletons.TryGetValue(c.SkeletonId ?? "", out var sk);
            if (sk == null) r.Error("ANM-SKL-REF", $"clip:{c.Id}", $"Skeleton '{c.SkeletonId}' not found.");
            ValidateClip(c, sk, r);
        }
        return r;
    }

    private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private static void ValidateCoordinates(CoordinateSystem coordinates, string loc, ValidationReport r)
    {
        bool allUnknown = coordinates.Handedness == Handedness.Unknown &&
            coordinates.Up == Axis.Unknown && coordinates.Forward == Axis.Unknown;
        bool partiallyUnknown = coordinates.Handedness == Handedness.Unknown ||
            coordinates.Up == Axis.Unknown || coordinates.Forward == Axis.Unknown;
        if (!double.IsFinite(coordinates.UnitScaleMeters) || coordinates.UnitScaleMeters <= 0 ||
            !Enum.IsDefined(coordinates.Handedness) || !Enum.IsDefined(coordinates.Up) ||
            !Enum.IsDefined(coordinates.Forward) || (partiallyUnknown && !allUnknown))
            r.Error("COORD-METADATA", loc, "Coordinate convention contains unsupported or partially unknown axes/handedness, or a non-positive/non-finite unit scale.");
        else if (!allUnknown &&
                 (Math.Abs((int)coordinates.Up - (int)coordinates.Forward) == 0 ||
                  (int)coordinates.Up / 2 == (int)coordinates.Forward / 2))
            r.Error("COORD-AXIS", loc, "Up and forward axes must be distinct and non-collinear.");
    }

    private static void ValidateSkeleton(SkeletonAsset s, ValidationReport r)
    {
        var loc = $"skeleton:{s.Id}";
        if (s.Joints is null || s.Coordinates is null)
        {
            r.Error("SKL-NULL", loc, "Skeleton joints and coordinate metadata are required.");
            return;
        }
        ValidateCoordinates(s.Coordinates, loc, r);
        if (s.Joints.Any(j => j is null))
        {
            r.Error("SKL-JOINT-NULL", loc, "Skeleton contains a null joint.");
            return;
        }
        var n = s.Joints.Count;
        if (n == 0) { r.Error("SKL-EMPTY", loc, "Skeleton has no joints."); return; }
        if (n > MaxJoints) { r.Error("SKL-COUNT", loc, $"Joint count {n} exceeds limit {MaxJoints}."); return; }
        for (int i = 0; i < n; i++)
        {
            var j = s.Joints[i];
            if (j.Name is null || j.LocalTranslation is null || j.LocalRotationXyzw is null || j.LocalScale is null)
            {
                r.Error("SKL-JOINT-NULL", loc, $"Joint {i} has a null required field.");
                continue;
            }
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
        if (c.Channels is null)
        {
            r.Error("ANM-CHANNELS-NULL", loc, "Animation channels collection is null.");
            return;
        }
        if (c.Channels.Any(ch => ch is null))
        {
            r.Error("ANM-CHANNEL-NULL", loc, "Animation contains a null channel.");
            return;
        }
        if (!Finite(c.DurationSeconds) || c.DurationSeconds < 0) r.Error("ANM-DURATION", loc, "Duration must be finite and non-negative.");
        for (int i = 0; i < c.Channels.Count; i++)
        {
            var ch = c.Channels[i];
            var cl = $"{loc}/channel{i}";
            if (ch.Times is null || ch.Values is null)
            {
                r.Error("ANM-CHANNEL-NULL", cl, "Animation channel times and values are required.");
                continue;
            }
            if (!Enum.IsDefined(ch.Path) || !Enum.IsDefined(ch.Interpolation))
            {
                r.Error("ANM-CHANNEL-ENUM", cl, "Animation channel path or interpolation is unsupported.");
                continue;
            }
            if (sk?.Joints is { } skeletonJoints &&
                (ch.JointIndex < 0 || ch.JointIndex >= skeletonJoints.Count))
                r.Error("ANM-JOINT", cl, $"Joint index {ch.JointIndex} out of range.");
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
        if (t.Mips is null || t.Data is null)
        {
            r.Error("TEX-NULL", loc, "Texture mip metadata and payload are required.");
            return;
        }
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
        int largestMipDimension = t.Kind == SurfaceKind.Volume
            ? Math.Max(t.Width, Math.Max(t.Height, t.Depth))
            : Math.Max(t.Width, t.Height);
        int maximumMipLevels = 1;
        while (largestMipDimension > 1)
        {
            largestMipDimension >>= 1;
            maximumMipLevels++;
        }
        if (t.Mips.Count > maximumMipLevels)
        {
            r.Error("TEX-MIPS-COUNT", loc,
                $"Texture declares {t.Mips.Count} mip levels, but its dimensions allow at most {maximumMipLevels}.");
            return;
        }
        if (t.Mips.Any(mip => mip is null))
        {
            r.Error("TEX-MIP-NULL", loc, "Texture contains a null mip descriptor.");
            return;
        }
        long end = 0;
        for (int i = 0; i < t.Mips.Count; i++)
        {
            var m = t.Mips[i];
            int ew = Math.Max(1, t.Width >> i), eh = Math.Max(1, t.Height >> i), ed = t.Kind == SurfaceKind.Volume ? Math.Max(1, t.Depth >> i) : 1;
            if (m.Level != i || m.Width != ew || m.Height != eh || m.Depth != ed) { r.Error("TEX-MIP-DIM", loc, $"Mip {i} dimensions are inconsistent."); continue; }
            var expect = TextureMath.MipBytes(t.Format, m.Width, m.Height, m.Depth);
            if (expect < 0 || m.Length != expect) r.Error("TEX-MIP-SIZE", loc, $"Mip {i} length {m.Length} does not match expected {expect}.");
            // MipLevel.Length describes one 2D surface (or one volume mip).
            // Array/cube slices are stored consecutively within each mip range.
            long mipStorageLength = (long)m.Length * t.ArraySize;
            if (m.Offset < 0 || m.Length < 0 || mipStorageLength < 0 ||
                m.Offset > long.MaxValue - mipStorageLength)
            {
                r.Error("TEX-MIP-RANGE", loc, $"Mip {i} array/surface range overflows.");
                continue;
            }
            if (m.Offset < end && t.Layout == MemoryLayout.Linear)
                r.Error("TEX-MIP-OVERLAP", loc, $"Mip {i} overlaps previous array/surface data.");
            end = Math.Max(end, m.Offset + mipStorageLength);
        }
        if (end > t.Data.Length) r.Error("TEX-DATA-SHORT", loc, $"Mip data ends at {end} but payload is {t.Data.Length} bytes.");
        if (t.Layout != MemoryLayout.Linear) r.Warn("TEX-LAYOUT", loc, $"Layout {t.Layout} is not linear; per-mip checks assume contiguous blocks only.");
    }

    private static void ValidateMesh(MeshAsset m, HashSet<string> materials, SkeletonAsset? sk, ValidationReport r, CancellationToken ct)
    {
        var loc = $"mesh:{m.Id}";
        if (m.Streams is null || m.SubMeshes is null || m.Indices is null || m.Indices.Data is null || m.Coordinates is null)
        {
            r.Error("MSH-NULL", loc, "Mesh streams, submeshes, index payload and coordinate metadata are required.");
            return;
        }
        ValidateCoordinates(m.Coordinates, loc, r);
        if (m.Streams.Any(stream => stream is null))
        {
            r.Error("MSH-STREAM-NULL", loc, "Mesh contains a null vertex stream.");
            return;
        }
        if (m.SubMeshes.Any(subMesh => subMesh is null))
        {
            r.Error("MSH-SUBMESH-NULL", loc, "Mesh contains a null submesh.");
            return;
        }
        if (!Enum.IsDefined(m.Indices.Format) || !Enum.IsDefined(m.Indices.Primitive))
        {
            r.Error("MSH-INDEX-ENUM", loc, "Index buffer contains an unsupported index format or primitive type.");
            return;
        }
        if (m.Streams.Count == 0) { r.Error("MSH-NO-STREAM", loc, "Mesh has no vertex streams."); return; }
        int vertexCount = m.Streams[0].VertexCount;
        bool havePos = false;
        var streamIndices = new HashSet<int>();
        var semanticIndices = new HashSet<(VertexSemantic Semantic, int Index)>();
        foreach (var s in m.Streams)
        {
            if (s.Index < 0)
                r.Error("MSH-STREAM-INDEX", $"{loc}/stream{s.Index}", "Vertex stream index must be non-negative.");
            else if (!streamIndices.Add(s.Index))
                r.Error("MSH-STREAM-DUP", $"{loc}/stream{s.Index}", $"Vertex stream index {s.Index} is declared more than once.");
            var sl = $"{loc}/stream{s.Index}";
            if (s.Data is null || s.Elements is null)
            {
                r.Error("MSH-STREAM-NULL", sl, "Vertex stream data and element metadata are required.");
                continue;
            }
            if (s.Elements.Any(element => element is null))
            {
                r.Error("MSH-ELEMENT-NULL", sl, "Vertex stream contains a null element.");
                continue;
            }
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
                if (e.SemanticIndex < 0)
                    r.Error("MSH-SEMANTIC-INDEX", sl, $"Vertex semantic {e.Semantic} has a negative semantic index.");
                else if (!semanticIndices.Add((e.Semantic, e.SemanticIndex)))
                    r.Error("MSH-SEMANTIC-DUP", sl, $"Vertex semantic {e.Semantic}{e.SemanticIndex} is declared more than once across the mesh streams.");
                bool fits = e.Offset >= 0 && (long)e.Offset + ElementFormats.SizeOf(e.Format) <= s.Stride;
                if (!fits) r.Error("MSH-ELEMENT-RANGE", sl, $"Element {e.Semantic}{e.SemanticIndex} exceeds stride.");
                if (e.Semantic == VertexSemantic.Position) { havePos = true; if (fits) CheckPositions(s, e, sl, r); }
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
            ct.ThrowIfCancellationRequested();
            var sl = $"{loc}/submesh:{sm.Name}";
            bool validIndexRange = sm.FirstIndex >= 0 && sm.IndexCount >= 0 &&
                (long)sm.FirstIndex + sm.IndexCount <= ib.Count;
            if (!validIndexRange)
                r.Error("MSH-SUBMESH-RANGE", sl, "Submesh index range exceeds the index buffer.");
            if (sm.MaterialId != null && !materials.Contains(sm.MaterialId))
                r.Error("MSH-MAT-REF", sl, $"Material '{sm.MaterialId}' not found.");
            if (sm.BaseVertex < 0)
                r.Error("MSH-BASEVERTEX", sl, "Negative base vertex.");
            else if (sm.BaseVertex > vertexCount)
                r.Error("MSH-BASEVERTEX", sl, $"Base vertex {sm.BaseVertex} exceeds the mesh vertex count {vertexCount}.");
            if (ib.Primitive == PrimitiveType.TriangleList && sm.IndexCount % 3 != 0)
                r.Error("MSH-SUBMESH-TRI", sl, "Triangle-list submesh index count must be a multiple of three.");

            // A valid raw index can still become invalid after the submesh's base-vertex
            // adjustment. Check the effective vertex address before any adapter/exporter
            // applies that offset. UInt16 0xFFFF remains the supported strip restart marker.
            if (validIndexRange && sm.BaseVertex >= 0)
            {
                for (int i = 0; i < sm.IndexCount; i++)
                {
                    if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                    uint raw = ib.Read(sm.FirstIndex + i);
                    if (ib.Primitive == PrimitiveType.TriangleStrip &&
                        ib.Format == IndexFormat.UInt16 && raw == ushort.MaxValue)
                        continue;
                    long effectiveVertex = (long)raw + sm.BaseVertex;
                    if (effectiveVertex < 0 || effectiveVertex >= vertexCount)
                    {
                        r.Error("MSH-SUBMESH-INDEX-RANGE", sl,
                            $"Submesh index {i} resolves to vertex {effectiveVertex}, but the mesh has {vertexCount} vertices.");
                        break;
                    }
                }
            }
            if (sm.JointPalette != null)
            {
                if (sm.JointPalette.Count == 0)
                    r.Error("MSH-PALETTE-EMPTY", sl, "A declared joint palette must contain at least one skeleton joint.");
                if (m.SkeletonId is null)
                    r.Error("MSH-PALETTE-SKL-REF", sl, "A joint palette requires the mesh to reference a skeleton.");
                if (sk?.Joints is { } skeletonJoints &&
                    sm.JointPalette.Any(j => j < 0 || j >= skeletonJoints.Count))
                    r.Error("MSH-PALETTE", sl, "Joint palette references a joint outside the skeleton.");
            }

            // Blend indices are palette-local when a submesh declares a palette. Validate the
            // vertices actually referenced by that submesh; a palette on one submesh must not
            // disable skeleton-range checks for the other submeshes in the same mesh.
            if (validIndexRange && sm.BaseVertex >= 0)
                foreach (var stream in m.Streams)
                    foreach (var element in stream.Elements?.Where(e => e is not null && e.Semantic == VertexSemantic.BlendIndices)
                                 ?? Enumerable.Empty<VertexElement>())
                        CheckBlendIndicesForSubMesh(m, sm, stream, element, sk, sl, r, ct, vertexCount);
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

    private static void CheckBlendIndicesForSubMesh(
        MeshAsset mesh, SubMesh subMesh, VertexStream stream, VertexElement element,
        SkeletonAsset? skeleton, string location, ValidationReport report,
        CancellationToken ct, int vertexCount)
    {
        if (stream.Data is null || stream.Stride <= 0 ||
            (long)stream.Stride * stream.VertexCount != stream.Data.Length ||
            element.Offset < 0)
            return;

        int componentSize = element.Format switch
        {
            ElementFormat.UByte4 => 1,
            ElementFormat.UShort4 => 2,
            _ => 0
        };
        if (componentSize == 0)
        {
            report.Error("MSH-BLEND-FORMAT", location,
                $"Blend-index format {element.Format} is unsupported; use UByte4 or UShort4.");
            return;
        }
        if ((long)element.Offset + componentSize * 4 > stream.Stride)
            return; // MSH-ELEMENT-RANGE is already reported by the stream validator.

        int targetCount = subMesh.JointPalette?.Count ?? skeleton?.Joints?.Count ?? 0;
        if (targetCount == 0)
            return; // Missing skeleton references and empty palettes have their own diagnostics.

        for (int i = 0; i < subMesh.IndexCount; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            uint rawVertex = mesh.Indices.Read(subMesh.FirstIndex + i);
            if (mesh.Indices.Primitive == PrimitiveType.TriangleStrip &&
                mesh.Indices.Format == IndexFormat.UInt16 && rawVertex == ushort.MaxValue)
                continue;
            long effectiveVertex = (long)rawVertex + subMesh.BaseVertex;
            if (effectiveVertex < 0 || effectiveVertex >= vertexCount ||
                effectiveVertex >= stream.VertexCount)
                continue; // The effective index range has already been diagnosed.

            int vertexOffset = checked((int)effectiveVertex * stream.Stride + element.Offset);
            for (int influence = 0; influence < 4; influence++)
            {
                int joint = componentSize == 1
                    ? stream.Data[vertexOffset + influence]
                    : BitConverter.ToUInt16(stream.Data, vertexOffset + influence * 2);
                if (joint >= targetCount)
                {
                    string addressSpace = subMesh.JointPalette is null ? "skeleton" : "joint palette";
                    report.Error("MSH-BLEND-RANGE", location,
                        $"Vertex {effectiveVertex} blend index {joint} is outside the {addressSpace} range [0, {targetCount}).");
                    return;
                }
            }
        }
    }
}
