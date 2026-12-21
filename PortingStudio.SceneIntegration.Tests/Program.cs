using System.Text;
using System.Text.Json;
using PortingStudio.Core;
using PortingStudio.Services;
using SceneIntegrationTests;

int passed = 0, failed = 0;
void Check(string name, bool ok) { if (ok) { passed++; Console.WriteLine("PASS " + name); } else { failed++; Console.WriteLine("FAIL " + name); } }
bool Throws<T>(Action a) where T : Exception { try { a(); return false; } catch (T) { return true; } }
byte[] Json(AssetScene s) => AssetSceneJson.Serialize(s);
bool Same(AssetScene a, AssetScene b) => Json(a).AsSpan().SequenceEqual(Json(b));
float[] F(params float[] v) => v;

string root = Path.Combine(Path.GetTempPath(), "SceneIntegration_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

// ============================ fixtures ============================
Provenance Prov(string path, ConfidenceLevel? c) => new()
{
    Source = new SourceRef("fixture", path, 0, 123, new string('a', 64)),
    Decoder = c == null ? null : new DecoderInfo("fixture-decoder", "9", c.Value),
    IsSynthetic = true,
    Warnings = new[] { new AssetWarning("FIX", "fixture " + path) },
    Losses = new[] { new LossRecord("x", "y", "z") },
    Steps = new[] { new ConversionStep("op", new Dictionary<string, string> { ["k"] = "v" }, "t1", "in", "out") },
};

AssetScene Rich()
{
    var pos = new byte[6 * 24];
    for (int v = 0; v < 6; v++) { BitConverter.TryWriteBytes(pos.AsSpan(v * 24, 4), v * 1.5f); BitConverter.TryWriteBytes(pos.AsSpan(v * 24 + 4, 4), v + 0.25f); BitConverter.TryWriteBytes(pos.AsSpan(v * 24 + 8, 4), -(float)v); for (int k = 12; k < 24; k++) pos[v * 24 + k] = (byte)(v * 16 + k); }
    var blend = new byte[6 * 8]; for (int i = 0; i < blend.Length; i++) blend[i] = (byte)(i % 2);
    var s0 = new VertexStream(0, 24, 6, new[]
    {
        new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0),
        new VertexElement(VertexSemantic.Normal, 0, ElementFormat.Half4, 12),
        new VertexElement(VertexSemantic.TexCoord, 0, ElementFormat.Half2, 20),
    }, pos);
    var s1 = new VertexStream(1, 8, 6, new[] { new VertexElement(VertexSemantic.BlendIndices, 0, ElementFormat.UByte4, 0), new VertexElement(VertexSemantic.BlendWeights, 0, ElementFormat.UByte4N, 4) }, blend);
    ushort[] idx = { 0, 1, 2, 0, 1, 2, 2, 3, 4 };
    var ib = new byte[idx.Length * 2]; for (int i = 0; i < idx.Length; i++) BitConverter.TryWriteBytes(ib.AsSpan(i * 2, 2), idx[i]);
    var main = new MeshAsset("mesh:main", "main", Prov("main.mdl", ConfidenceLevel.SampleVerified), new CoordinateSystem(Handedness.Left, Axis.PositiveZ, Axis.NegativeY, 0.01),
        new[] { s0, s1 }, new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 9, ib), new[]
        {
            new SubMesh("A", "material:a", 0, 3, 0, new[] { 1, 0 }),
            new SubMesh("B", "material:b", 3, 3, 3),
            new SubMesh("C", null, 6, 3, 0),
        }, "skeleton:s");

    var sp = new byte[4 * 12]; for (int i = 0; i < sp.Length; i++) sp[i] = (byte)(255 - i);
    var si = new byte[4 * 4]; for (int i = 0; i < 4; i++) BitConverter.TryWriteBytes(si.AsSpan(i * 4, 4), (uint)i);
    var strip = new MeshAsset("mesh:strip", "strip", Prov("strip.mdl", ConfidenceLevel.Hypothesis), CoordinateSystem.GltfLike,
        new[] { new VertexStream(0, 12, 4, new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) }, new byte[48]) },
        new IndexBuffer(IndexFormat.UInt32, PrimitiveType.TriangleStrip, 4, si), Array.Empty<SubMesh>());

    var tex1 = new TextureAsset("texture:t1", "t1", Prov("t1.dds", ConfidenceLevel.Hypothesis), SurfaceKind.Texture2D, TextureFormat.Rgba8, ColorSpace.Srgb, AlphaMode.Straight, MemoryLayout.Linear,
        2, 2, 1, 1, new[] { new MipLevel(0, 2, 2, 1, 0, 16), new MipLevel(1, 1, 1, 1, 16, 4) }, Enumerable.Range(0, 32).Select(i => (byte)(i * 7)).ToArray());
    var cube = new TextureAsset("texture:cube", "cube", Prov("cube.dds", ConfidenceLevel.MultiSampleVerified), SurfaceKind.Cube, TextureFormat.Rgba8, ColorSpace.Linear, AlphaMode.None, MemoryLayout.XenosTiled,
        2, 2, 1, 6, new[] { new MipLevel(0, 2, 2, 1, 0, 16) }, new byte[96]);
    var ma = new MaterialAsset("material:a", "mat a", Prov("a.mtl", null), AlphaMode.None, false, new Dictionary<string, string> { ["baseColor"] = "texture:t1", ["env"] = "texture:cube" }, new Dictionary<string, float[]>(), new List<string>());
    var mb = new MaterialAsset("material:b", "mat b", Prov("b.mtl", ConfidenceLevel.RuntimeVerified), AlphaMode.Cutout, true, new Dictionary<string, string>(),
        new Dictionary<string, float[]> { ["roughness"] = F(0.25f), ["tint"] = F(1, 0.5f, 0.25f, 1) }, new[] { "alpha-test" });
    Joint J(string n, int p, float tx) => new(n, p, F(tx, 0, 0), F(0, 0, 0, 1), F(1, 1, 1), new float[16] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -tx, 0, 0, 1 });
    var skel = new SkeletonAsset("skeleton:s", "skel", Prov("s.skl", ConfidenceLevel.MultiSampleVerified), new CoordinateSystem(Handedness.Right, Axis.PositiveY, Axis.PositiveZ, 1), new[] { J("root", -1, 0), J("mid", 0, 1), J("tip", 1, 2) });
    var clip = new AnimationClip("clip:c", "walk", Prov("c.anm", null), "skeleton:s", 1.0f, new[]
    {
        new AnimationChannel(1, ChannelPath.Translation, Interpolation.Linear, F(0, 0.5f, 1), F(0, 0, 0, 0, 1, 0, 0, 2, 0)),
        new AnimationChannel(2, ChannelPath.Rotation, Interpolation.Step, F(0, 1), F(0, 0, 0, 1, 0, 0, 1, 0)),
        new AnimationChannel(0, ChannelPath.Translation, Interpolation.Cubic, F(0, 1), Enumerable.Range(0, 18).Select(i => (float)i).ToArray()),
    });
    return new AssetScene { Name = "rich", GameProfileId = Profiles.Lb3Ps4.Id, Meshes = new[] { main, strip }, Materials = new[] { ma, mb }, Textures = new[] { tex1, cube }, Skeletons = new[] { skel }, Clips = new[] { clip } };
}

AssetScene Triangle() // minimal valid scene
{
    var p = new byte[36]; BitConverter.TryWriteBytes(p.AsSpan(12, 4), 1f); BitConverter.TryWriteBytes(p.AsSpan(28, 4), 1f);
    var i = new byte[6]; BitConverter.TryWriteBytes(i.AsSpan(2, 2), (ushort)1); BitConverter.TryWriteBytes(i.AsSpan(4, 2), (ushort)2);
    return new AssetScene
    {
        Name = "tri", GameProfileId = "g",
        Meshes = new[] { new MeshAsset("m", "m", Prov("m", ConfidenceLevel.SyntheticVerified), CoordinateSystem.GltfLike, new[] { new VertexStream(0, 12, 3, new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) }, p) },
            new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 3, i), new[] { new SubMesh("s", null, 0, 3, 0) }) },
    };
}

try
{
    // ============================ AssetScene -> SceneModel ============================
    var rich = Rich();
    Check("fixture scene is valid", AssetSceneValidator.Validate(rich).IsValid);
    var res = SceneConverter.ToScene(rich);
    Check("ToScene succeeds without error diagnostics", res.Success && !res.Report.HasErrors);
    var sc = res.Scene!; var side = res.Sidecar!; var buf = res.Buffers!;
    Check("SceneModel passes the Codex scene validator", SceneValidator.Validate(sc).IsValid);
    Check("every submesh became one SceneMesh (3 + 1)", sc.Meshes.Count == 4 && sc.Meshes.Select(m => m.Id).SequenceEqual(new[] { "mesh:main#sub0", "mesh:main#sub1", "mesh:main#sub2", "mesh:strip" }));
    Check("material references preserved per submesh", sc.Meshes[0].MaterialId == "material:a" && sc.Meshes[1].MaterialId == "material:b" && sc.Meshes[2].MaterialId == null && sc.Meshes[3].MaterialId == null);
    Check("mesh-to-skeleton relationship preserved", sc.Meshes.Take(3).All(m => m.SkeletonId == "skeleton:s") && sc.Meshes[3].SkeletonId == null);
    var s0 = side.Meshes[0].Streams[0];
    Check("stream 0 stride/offset/count exact", sc.Meshes[0].VertexStride == 24 && sc.Meshes[0].VertexCount == 6 && sc.Meshes[0].VertexOffset == s0.Offset && s0.Length == 144);
    Check("base vertex is folded into offset and count (submesh B: base 3)", sc.Meshes[1].VertexOffset == s0.Offset + 3 * 24 && sc.Meshes[1].VertexCount == 3);
    var ix = side.Meshes[0].Indices;
    Check("index ranges follow FirstIndex in 32-bit units", sc.Meshes[1].IndexOffset == ix.Offset + 12 && sc.Meshes[2].IndexOffset == ix.Offset + 24 && sc.Meshes.Take(3).All(m => m.IndexCount == 3));
    Check("buffer length is the whole shared buffer", sc.Meshes.All(m => m.VertexBufferLength == buf.Length && m.IndexBufferLength == buf.Length) && side.BufferLength == buf.Length);
    Check("all buffer segments are 16-byte aligned and inside the buffer",
        side.Meshes.SelectMany(m => m.Streams.Select(s => (s.Offset, s.Length)).Append((m.Indices.Offset, m.Indices.Length))).Concat(side.Textures.Select(t => (t.Offset, t.Length))).All(x => x.Offset % 16 == 0 && x.Offset + x.Length <= buf.Length));
    Check("vertex bytes in the buffer are identical to the source stream", buf.AsSpan((int)s0.Offset, (int)s0.Length).SequenceEqual(rich.Meshes[0].Streams[0].Data));
    Check("indices were widened to little-endian uint32 (index 8 == 4)", BitConverter.ToUInt32(buf, (int)ix.Offset + 8 * 4) == 4 && ix.Length == 36);
    Check("vertex semantics, formats and offsets survive in the sidecar", side.Meshes[0].Streams[0].Elements.SequenceEqual(rich.Meshes[0].Streams[0].Elements) && side.Meshes[0].Streams[1].Elements.Count == 2);
    Check("texture dimensions, format string and content hash", sc.Textures[0].Width == 2 && sc.Textures[0].Format == "Rgba8" && sc.Textures[0].ContentSha256 == SafeIo.Sha256Hex(rich.Textures[0].Data) && sc.Textures[0].SourcePath == "t1.dds");
    Check("material-to-texture slots preserved", sc.Materials[0].TextureSlots["baseColor"] == "texture:t1" && sc.Materials[0].TextureSlots["env"] == "texture:cube" && sc.Materials[1].TextureSlots.Count == 0);
    Check("bones: deterministic ids, names and parents", sc.Skeletons[0].Bones.Select(b => b.Id).SequenceEqual(new[] { "skeleton:s/bone0", "skeleton:s/bone1", "skeleton:s/bone2" }) && sc.Skeletons[0].Bones.Select(b => b.ParentIndex).SequenceEqual(new[] { -1, 0, 1 }) && sc.Skeletons[0].Bones[2].Name == "tip");
    Check("animation-to-skeleton relationship and per-channel tracks", sc.Animations[0].SkeletonId == "skeleton:s" && sc.Animations[0].Tracks.Select(t => t.BoneId).SequenceEqual(new[] { "skeleton:s/bone1", "skeleton:s/bone2", "skeleton:s/bone0" }) && sc.Animations[0].Tracks[0].KeyTimesSeconds.SequenceEqual(new[] { 0.0, 0.5, 1.0 }));
    Check("provenance is mapped one-to-one with coarse confidence", sc.Provenance.Count == 8 && sc.Provenance.First(p => p.AssetId == "mesh:main").Confidence == "medium" && sc.Provenance.First(p => p.AssetId == "skeleton:s").Confidence == "high" && sc.Provenance.First(p => p.AssetId == "mesh:strip").Confidence == "low" && sc.Provenance.First(p => p.AssetId == "clip:c").Confidence == "unknown" && sc.Provenance.First(p => p.AssetId == "mesh:main").SourcePath == "main.mdl");
    Check("SourceGame/SourceAsset come from the AssetScene", sc.SourceGame == Profiles.Lb3Ps4.Id && sc.SourceAsset == "rich");

    // ---- diagnostics
    var r = res.Report;
    Check("diag: 16-bit widening is reported", r.Has("IDX-WIDENED") && r.For("mesh:main").Any(d => d.Code == "IDX-WIDENED" && d.Kind == DiagnosticKind.Transformed));
    Check("diag: extra streams relocated, with count", r.Items.Any(d => d.Code == "MSH-EXTRA-STREAMS" && d.Kind == DiagnosticKind.Relocated && d.Message.Contains("1 additional")));
    Check("diag: triangle strip not expressible", r.For("mesh:strip").Any(d => d.Code == "PRIM-STRIP"));
    Check("diag: mesh without submeshes is reported as Missing", r.For("mesh:strip").Any(d => d.Code == "MSH-NO-SUBMESH" && d.Kind == DiagnosticKind.Missing));
    Check("diag: base vertex folding reported", r.Has("MSH-BASEVERTEX-APPLIED"));
    Check("diag: unsupported cube surface reported", r.For("texture:cube").Any(d => d.Code == "TEX-SURFACE-KIND" && d.Kind == DiagnosticKind.Unsupported) && r.For("texture:cube").Any(d => d.Code == "TEX-LAYOUT"));
    Check("diag: relocated layout, parameters, transforms, key values", r.Has("MSH-LAYOUT") && r.Has("MAT-PARAMS") && r.Has("SKL-TRANSFORMS") && r.Has("ANM-VALUES") && r.Has("TEX-ATTRS"));
    Check("diag: generated bone ids reported as Transformed", r.Items.Any(d => d.Code == "SKL-BONEIDS" && d.Kind == DiagnosticKind.Transformed));
    Check("diag: missing decoder on clip and material flagged", r.For("clip:c").Any(d => d.Code == "PRV-DECODER") && r.For("material:a").Any(d => d.Code == "PRV-DECODER"));
    Check("diag: provenance confidence coarsening reported", r.Has("PRV-CONFIDENCE"));
    Check("every diagnostic has code, asset and message", r.Items.All(d => d.Code.Length > 0 && d.AssetId.Length > 0 && d.Message.Length > 10));
    var longClip = rich with { Clips = new[] { rich.Clips[0] with { DurationSeconds = 0.5f } } };
    var lc = SceneConverter.ToScene(longClip);
    Check("diag: duration extended when keys exceed it, original kept in sidecar", lc.Success && lc.Report.Has("ANM-DURATION-EXTENDED") && lc.Scene!.Animations[0].DurationSeconds == 1.0 && lc.Sidecar!.Clips[0].DurationSeconds == 0.5f);
    var noGame = SceneConverter.ToScene(rich with { GameProfileId = null });
    Check("diag: missing game profile recorded as unknown (not invented)", noGame.Scene!.SourceGame == "unknown" && noGame.Report.Has("SCN-GAME-UNKNOWN"));
    Check("options override SourceGame/SourceAsset", SceneConverter.ToScene(rich, new ConversionOptions { SourceGame = "x", SourceAsset = "y" }).Scene is { SourceGame: "x", SourceAsset: "y" });
    var noProv = SceneConverter.ToScene(Triangle() with { Meshes = new[] { Triangle().Meshes[0] with { Provenance = new Provenance() } } });
    Check("diag: missing provenance source recorded as (none)", noProv.Report.Has("PRV-SOURCE") && noProv.Scene!.Provenance[0].SourcePath == "(none)");

    // ============================ round trips ============================
    var back = SceneConverter.FromScene(sc, side, buf);
    Check("FromScene (in memory) reproduces the AssetScene byte-for-byte", back.Complete && Same(rich, back.Asset!));
    Check("narrowing back to 16-bit is reported", back.Report.Has("IDX-NARROWED"));

    Check("ToScene honors pre-cancellation", Throws<OperationCanceledException>(() =>
        SceneConverter.ToScene(rich, cancellationToken: new CancellationToken(true))));
    Check("FromScene honors pre-cancellation", Throws<OperationCanceledException>(() =>
        SceneConverter.FromScene(sc, side, buf, cancellationToken: new CancellationToken(true))));
    Check("SceneModel validation honors pre-cancellation", Throws<OperationCanceledException>(() =>
        SceneValidator.Validate(sc, new CancellationToken(true))));

    var cancellableBufferBuilder = new SceneBufferBuilder();
    cancellableBufferBuilder.Add(new byte[] { 1, 2, 3, 4 });
    Check("Scene buffer finalization honors pre-cancellation", Throws<OperationCanceledException>(() =>
        cancellableBufferBuilder.Build(new CancellationToken(true))));

    var sceneText = SceneJson.Serialize(sc);
    var sceneBack = SceneJson.Deserialize(sceneText);
    var sideBytes = SceneSidecarJson.Serialize(side);
    var sideBack = SceneSidecarJson.Deserialize(sideBytes);
    var viaJson = SceneConverter.FromScene(sceneBack, sideBack, (byte[])buf.Clone());
    Check("round trip through scene.json + sidecar.json + buffers", viaJson.Complete && Same(rich, viaJson.Asset!));
    Check("sidecar JSON is deterministic and re-serializes identically", SceneSidecarJson.Serialize(sideBack).AsSpan().SequenceEqual(sideBytes));
    var res2 = SceneConverter.ToScene(Rich());
    Check("conversion is deterministic (scene, sidecar, buffers)", SceneJson.Serialize(res2.Scene!) == sceneText && SceneSidecarJson.Serialize(res2.Sidecar!).AsSpan().SequenceEqual(sideBytes) && res2.Buffers!.AsSpan().SequenceEqual(buf));

    var pkg = Path.Combine(root, "pkg");
    var man = SceneInterchangePackage.Write(pkg, res);
    Check("package writes four files with hashes", Directory.GetFiles(pkg).Length == 4 && man.Files.Count == 3 && man.Files.All(f => f.Sha256.Length == 64));
    var rd = SceneInterchangePackage.Read(pkg);
    var viaDisk = SceneConverter.FromScene(rd.Scene, rd.Sidecar, rd.Buffers);
    Check("round trip through the on-disk package", viaDisk.Complete && Same(rich, viaDisk.Asset!));
    Check("package write honors pre-cancellation without publishing", Throws<OperationCanceledException>(() =>
        SceneInterchangePackage.Write(Path.Combine(root, "pkgcancel"), res, new CancellationToken(true))) &&
        !Directory.Exists(Path.Combine(root, "pkgcancel")));
    Check("package read honors pre-cancellation", Throws<OperationCanceledException>(() =>
        SceneInterchangePackage.Read(pkg, new CancellationToken(true))));
    Check("package refuses to overwrite", Throws<IOException>(() => SceneInterchangePackage.Write(pkg, res)));
    Check("package refuses failed conversion results", Throws<InvalidOperationException>(() => SceneInterchangePackage.Write(Path.Combine(root, "pkgbad"), SceneConverter.ToScene(rich with { Clips = new[] { rich.Clips[0] with { SkeletonId = "nope" } } }))) && !Directory.Exists(Path.Combine(root, "pkgbad")));
    foreach (var (file, mutate, label) in new (string, Func<byte[], byte[]>, string)[] {
        (SceneInterchangePackage.BuffersFile, b => { var c = (byte[])b.Clone(); c[5] ^= 0xFF; return c; }, "buffer byte flipped"),
        (SceneInterchangePackage.SceneFile, b => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(b).Replace("rich", "rick")), "scene text edited"),
        (SceneInterchangePackage.SidecarFile, b => b.Take(b.Length - 5).ToArray(), "sidecar truncated") })
    {
        var d = Path.Combine(root, "tamper_" + file); Directory.CreateDirectory(d);
        foreach (var f in Directory.GetFiles(pkg)) File.Copy(f, Path.Combine(d, Path.GetFileName(f)));
        File.WriteAllBytes(Path.Combine(d, file), mutate(File.ReadAllBytes(Path.Combine(d, file))));
        Check("package read rejects: " + label, Throws<InvalidDataException>(() => SceneInterchangePackage.Read(d)));
    }
    var dx = Path.Combine(root, "extra"); Directory.CreateDirectory(dx); foreach (var f in Directory.GetFiles(pkg)) File.Copy(f, Path.Combine(dx, Path.GetFileName(f)));
    File.WriteAllText(Path.Combine(dx, "extra.txt"), "x");
    Check("package read rejects unexpected files", Throws<InvalidDataException>(() => SceneInterchangePackage.Read(dx)));
    var nested = Path.Combine(root, "nested-package");
    Directory.CreateDirectory(nested);
    foreach (var file in Directory.GetFiles(pkg)) File.Copy(file, Path.Combine(nested, Path.GetFileName(file)));
    Directory.CreateDirectory(Path.Combine(nested, "unexpected-subdirectory"));
    Check("package read rejects nested directories instead of recursively traversing them",
        Throws<InvalidDataException>(() => SceneInterchangePackage.Read(nested)));
    var oversized = Path.Combine(root, "oversized-package");
    Directory.CreateDirectory(oversized);
    foreach (var file in Directory.GetFiles(pkg)) File.Copy(file, Path.Combine(oversized, Path.GetFileName(file)));
    string oversizedManifestPath = Path.Combine(oversized, SceneInterchangePackage.ManifestFile);
    string oversizedManifest = File.ReadAllText(oversizedManifestPath);
    long actualBufferLength = new FileInfo(Path.Combine(oversized, SceneInterchangePackage.BuffersFile)).Length;
    string declaredLength = "\"length\": " + actualBufferLength.ToString(System.Globalization.CultureInfo.InvariantCulture);
    Check("package test fixture locates the declared buffer length", oversizedManifest.Contains(declaredLength, StringComparison.Ordinal));
    File.WriteAllText(oversizedManifestPath, oversizedManifest.Replace(declaredLength, "\"length\": 536870913", StringComparison.Ordinal));
    Check("package read rejects a declared buffer larger than the bounded read limit",
        Throws<InvalidDataException>(() => SceneInterchangePackage.Read(oversized)));
    File.Delete(Path.Combine(dx, "extra.txt")); File.Delete(Path.Combine(dx, SceneInterchangePackage.BuffersFile));
    Check("package read rejects missing files", Throws<InvalidDataException>(() => SceneInterchangePackage.Read(dx)));
    var dd = Path.Combine(root, "dupman"); Directory.CreateDirectory(dd); foreach (var f in Directory.GetFiles(pkg)) File.Copy(f, Path.Combine(dd, Path.GetFileName(f)));
    var mt = File.ReadAllText(Path.Combine(dd, SceneInterchangePackage.ManifestFile)); File.WriteAllText(Path.Combine(dd, SceneInterchangePackage.ManifestFile), mt.Replace("\"schema\"", "\"schema\": \"x\", \"schema\""));
    Check("package read rejects duplicate manifest properties", Throws<InvalidDataException>(() => SceneInterchangePackage.Read(dd)));
    Check("package read of a missing folder fails cleanly", Throws<InvalidDataException>(() => SceneInterchangePackage.Read(Path.Combine(root, "nonexistent"))));

    // ============================ SceneModel edits flow through ============================
    var editMat = sc with { Meshes = sc.Meshes.Select(m => m.Id == "mesh:main#sub0" ? m with { MaterialId = "material:b" } : m).ToList() };
    var em = SceneConverter.FromScene(editMat, side, buf);
    Check("edited material reference wins and is reported", em.Complete && em.Report.Has("MSH-MATERIAL-EDITED") && em.Asset!.Meshes[0].SubMeshes[0].MaterialId == "material:b");
    var rmMesh = sc with { Meshes = sc.Meshes.Where(m => m.Id != "mesh:strip").ToList() };
    var rm = SceneConverter.FromScene(rmMesh, side, buf);
    Check("removed mesh is dropped and reported (Discarded)", rm.Complete && rm.Asset!.Meshes.Count == 1 && rm.Report.Items.Any(d => d.Code == "MSH-REMOVED" && d.Kind == DiagnosticKind.Discarded && d.AssetId == "mesh:strip"));
    var rmSub = sc with { Meshes = sc.Meshes.Where(m => m.Id != "mesh:main#sub1").ToList() };
    var rs = SceneConverter.FromScene(rmSub, side, buf);
    Check("removed submesh is reported and remaining ranges stay valid", rs.Complete && rs.Asset!.Meshes[0].SubMeshes.Count == 2 && rs.Report.Has("MSH-SUBMESH-REMOVED"));
    var rmTex = sc with { Textures = sc.Textures.Where(t => t.Id != "texture:cube").ToList(), Materials = sc.Materials.Select(m => m with { TextureSlots = m.TextureSlots.Where(kv => kv.Value != "texture:cube").ToDictionary(kv => kv.Key, kv => kv.Value) }).ToList() };
    var rt = SceneConverter.FromScene(rmTex, side, buf);
    Check("removed texture is reported", rt.Complete && rt.Asset!.Textures.Count == 1 && rt.Report.Has("TEX-REMOVED"));
    var rmSkl = sc with { Skeletons = new List<SceneSkeleton>(), Meshes = sc.Meshes.Select(m => m with { SkeletonId = null }).ToList(), Animations = new List<SceneAnimation>() };
    var rk = SceneConverter.FromScene(rmSkl, side, buf);
    Check("removed skeleton/animation reported; mesh link and now-unresolvable palettes cleared by the edit",
        rk.Complete && rk.Asset!.Skeletons.Count == 0 && rk.Asset.Clips.Count == 0 &&
        rk.Report.Has("SKL-REMOVED") && rk.Report.Has("ANM-REMOVED") &&
        rk.Report.Has("REF-PALETTE-DROPPED") && rk.Asset.Meshes[0].SkeletonId == null &&
        rk.Asset.Meshes[0].SubMeshes.All(sub => sub.JointPalette is null));

    // tampering the SceneModel so it no longer agrees with the sidecar
    Check("changed vertex offset is rejected (not guessed)", SceneConverter.FromScene(sc with { Meshes = sc.Meshes.Select(m => m.Id == "mesh:main#sub0" ? m with { VertexOffset = m.VertexOffset + 16 } : m).ToList() }, side, buf).Report.Has("MSH-SCENE-MISMATCH"));
    Check("changed index count is rejected", SceneConverter.FromScene(sc with { Meshes = sc.Meshes.Select(m => m.Id == "mesh:main#sub0" ? m with { IndexCount = 0 } : m).ToList() }, side, buf).Report.Has("MSH-SCENE-MISMATCH"));
    Check("conflicting skeletons across submeshes rejected", SceneConverter.FromScene(sc with { Skeletons = sc.Skeletons.Append(new SceneSkeleton { Id = "other", Bones = { new SceneBone { Id = "o0", Name = "o" } } }).ToList(), Meshes = sc.Meshes.Select(m => m.Id == "mesh:main#sub1" ? m with { SkeletonId = "other" } : m).ToList() }, side, buf).Report.Has("MSH-SKELETON-CONFLICT"));
    Check("texture hash mismatch is rejected", SceneConverter.FromScene(sc with { Textures = sc.Textures.Select(t => t.Id == "texture:t1" ? t with { ContentSha256 = new string('0', 64) } : t).ToList() }, side, buf).Report.Has("TEX-HASH"));
    Check("texture dimension edit is rejected", SceneConverter.FromScene(sc with { Textures = sc.Textures.Select(t => t.Id == "texture:t1" ? t with { Width = 4 } : t).ToList() }, side, buf).Report.Has("TEX-SCENE-MISMATCH"));
    Check("edited key times are rejected (values would no longer match)", SceneConverter.FromScene(sc with { Animations = sc.Animations.Select(a => a with { Tracks = a.Tracks.Select((t, i) => i == 0 ? t with { KeyTimesSeconds = new List<double> { 0, 0.25, 1 } } : t).ToList() }).ToList() }, side, buf).Report.Has("ANM-SCENE-MISMATCH"));
    Check("re-targeted animation track is followed and reported", SceneConverter.FromScene(sc with { Animations = sc.Animations.Select(a => a with { Tracks = a.Tracks.Select((t, i) => i == 0 ? t with { BoneId = "skeleton:s/bone2" } : t).ToList() }).ToList() }, side, buf) is { } rr && rr.Report.Has("ANM-BONE-EDITED") && rr.Asset!.Clips[0].Channels[0].JointIndex == 2);
    Check("changed bone count is rejected", SceneConverter.FromScene(sc with { Skeletons = sc.Skeletons.Select(s => s with { Bones = s.Bones.Take(2).ToList() }).ToList(), Animations = new List<SceneAnimation>(), Meshes = sc.Meshes.Select(m => m with { SkeletonId = null }).ToList() }, side, buf).Report.Has("SKL-SCENE-MISMATCH"));
    Check("edited bone parent is applied and reported", SceneConverter.FromScene(sc with { Skeletons = sc.Skeletons.Select(s => s with { Bones = s.Bones.Select((b, i) => i == 2 ? b with { ParentIndex = 0 } : b).ToList() }).ToList() }, side, buf) is { } rp && rp.Complete && rp.Report.Has("SKL-PARENT-EDITED") && rp.Asset!.Skeletons[0].Joints[2].ParentIndex == 0);
    var renamed = sc with { Meshes = sc.Meshes.Select(m => m.Id == "mesh:strip" ? m with { Name = "renamed" } : m).ToList() };
    Check("renaming a single-submesh mesh flows through", SceneConverter.FromScene(renamed, side, buf).Asset!.Meshes[1].Name == "renamed");

    // ============================ without a sidecar: nothing is invented ============================
    var ns = SceneConverter.FromScene(sc, null, null);
    Check("no sidecar: not complete, error diagnostics for every unrecoverable asset", !ns.Complete && ns.Report.Has("MSH-NO-LAYOUT") && ns.Report.Has("TEX-NO-PIXELS") && ns.Report.Has("MAT-NO-STATE") && ns.Report.Has("SKL-NO-TRANSFORMS") && ns.Report.Has("ANM-NO-KEYS"));
    Check("no sidecar: nothing was fabricated", ns.Asset is { } na && na.Meshes.Count == 0 && na.Textures.Count == 0 && na.Materials.Count == 0 && na.Skeletons.Count == 0 && na.Clips.Count == 0);
    Check("no sidecar: one error per skipped mesh", ns.Report.Items.Count(d => d.Code == "MSH-NO-LAYOUT") == 4);
    var ap = SceneConverter.FromScene(sc, null, null, new ConversionOptions { AllowApproximation = true });
    Check("approximation opt-in: materials and skeleton produced and labelled Approximated", ap.Asset is { } a2 && a2.Materials.Count == 2 && a2.Skeletons.Count == 1 && ap.Report.Items.Any(d => d.Code == "MAT-DEFAULTS" && d.Kind == DiagnosticKind.Approximated) && ap.Report.Items.Any(d => d.Code == "SKL-IDENTITY" && d.Kind == DiagnosticKind.Approximated));
    Check("approximation: hierarchy and names are exact, transforms identity", ap.Asset!.Skeletons[0].Joints.Select(j => (j.Name, j.ParentIndex)).SequenceEqual(new[] { ("root", -1), ("mid", 0), ("tip", 1) }) && ap.Asset.Skeletons[0].Joints.All(j => j.LocalTranslation.All(x => x == 0)));
    Check("approximation: texture slots to unconverted textures are dropped and reported per slot (never silently)", ap.Report.Items.Count(d => d.Code == "REF-TEXTURE-DROPPED") == 2 && ap.Report.Items.Any(d => d.Message.Contains("'env'")) && ap.Asset.Materials[0].TextureSlots.Count == 0);
    Check("approximation: still not complete (meshes/animation impossible)", !ap.Complete && ap.Report.Has("ANM-NO-KEYS"));
    Check("approximation: rebuilt provenance is labelled", ap.Asset.Skeletons[0].Provenance.Warnings.Any(w => w.Code == "PRV-REBUILT"));
    Check("buffers without sidecar produce a warning, not silent use", SceneConverter.FromScene(sc, null, buf).Report.Items.Any(d => d.Code == "BUF-UNUSED" && d.Kind == DiagnosticKind.Discarded));

    // ============================ buffer / sidecar boundary and integrity ============================
    Check("sidecar without buffers rejected", SceneConverter.FromScene(sc, side, null).Report.Has("BUF-MISSING"));
    Check("short buffer rejected", SceneConverter.FromScene(sc, side, buf.Take(buf.Length - 16).ToArray()).Report.Has("BUF-LENGTH"));
    var flipped = (byte[])buf.Clone(); flipped[0] ^= 1;
    Check("buffer hash mismatch rejected", SceneConverter.FromScene(sc, side, flipped).Report.Has("BUF-HASH"));
    Check("unknown sidecar schema rejected", SceneConverter.FromScene(sc, side with { Schema = "scenesidecar.v9" }, buf).Report.Has("SC-SCHEMA"));
    var badRange = side with { Meshes = side.Meshes.Select(m => m.Id == "mesh:main" ? m with { Streams = m.Streams.Select(s => s.Index == 0 ? s with { Offset = buf.Length - 8 } : s).ToList() } : m).ToList() };
    Check("sidecar range beyond the buffer rejected", SceneConverter.FromScene(sc, badRange, buf).Report.Has("SC-RANGE"));
    var negRange = side with { Textures = side.Textures.Select(t => t with { Offset = -1 }).ToList() };
    Check("negative sidecar offset rejected", SceneConverter.FromScene(sc, negRange, buf).Report.Has("SC-RANGE"));
    var big = (byte[])buf.Clone(); BitConverter.TryWriteBytes(big.AsSpan((int)ix.Offset, 4), 70000u);
    var bigSide = side with { BufferSha256 = SafeIo.Sha256Hex(big) };
    Check("index too large for the recorded 16-bit format is rejected", SceneConverter.FromScene(sc, bigSide, big).Report.Has("IDX-NARROW"));
    var wrongLen = side with { Meshes = side.Meshes.Select(m => m with { Indices = m.Indices with { Count = 5 } }).ToList() };
    Check("inconsistent index count/length rejected", SceneConverter.FromScene(sc, wrongLen, buf).Report.Has("SC-RANGE"));
    Check("invalid SceneModel is rejected before any conversion", SceneConverter.FromScene(sc with { SourceGame = "" }, side, buf) is { Asset: null } iv && iv.Report.Has("SCN-SOURCE_GAME"));
    Check("dangling mesh reference in SceneModel is rejected", SceneConverter.FromScene(sc with { Meshes = sc.Meshes.Select(m => m with { MaterialId = "ghost" }).ToList() }, side, buf).Report.Has("SCN-MATERIAL_REFERENCE"));

    // ============================ source validation / boundaries ============================
    var badSrc = SceneConverter.ToScene(rich with { Materials = Array.Empty<MaterialAsset>() });
    Check("invalid AssetScene is rejected with source rule ids", !badSrc.Success && badSrc.Scene == null && badSrc.Report.Has("SRC-MSH-MAT-REF"));
    var empty = SceneConverter.ToScene(new AssetScene { Name = "e" });
    Check("empty scene converts, round trips and warns about the unknown game", empty.Success && SceneConverter.FromScene(empty.Scene!, empty.Sidecar!, empty.Buffers!).Complete && empty.Report.Has("SCN-GAME-UNKNOWN"));
    Check("unnamed scene gets a defined name", SceneConverter.ToScene(new AssetScene()).Scene!.SourceAsset == "unnamed");
    var tri = SceneConverter.ToScene(Triangle());
    Check("minimal triangle round trips", tri.Success && Same(Triangle(), SceneConverter.FromScene(tri.Scene!, tri.Sidecar!, tri.Buffers!).Asset!));
    // boundary: 65 535 vertices with the largest legal 16-bit index
    var bigVerts = new byte[65535 * 12]; var bi = new byte[6]; BitConverter.TryWriteBytes(bi.AsSpan(0, 2), (ushort)65534); BitConverter.TryWriteBytes(bi.AsSpan(2, 2), (ushort)0); BitConverter.TryWriteBytes(bi.AsSpan(4, 2), (ushort)1);
    var edge = new AssetScene { Name = "edge", GameProfileId = "g", Meshes = new[] { new MeshAsset("e", "e", Prov("e", ConfidenceLevel.Hypothesis), CoordinateSystem.GltfLike, new[] { new VertexStream(0, 12, 65535, new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) }, bigVerts) }, new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 3, bi), new[] { new SubMesh("s", null, 0, 3, 0) }) } };
    var er = SceneConverter.ToScene(edge);
    Check("boundary: 65 535 vertices and index 65 534 round trip", er.Success && Same(edge, SceneConverter.FromScene(er.Scene!, er.Sidecar!, er.Buffers!).Asset!));
    var zeroIdx = Triangle() with { Meshes = new[] { Triangle().Meshes[0] with { Indices = new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 0, Array.Empty<byte>()), SubMeshes = new[] { new SubMesh("s", null, 0, 0, 0) } } } };
    var zr = SceneConverter.ToScene(zeroIdx);
    Check("boundary: zero indices convert and round trip", zr.Success && SceneConverter.FromScene(zr.Scene!, zr.Sidecar!, zr.Buffers!).Complete);
    var badBase = Triangle() with { Meshes = new[] { Triangle().Meshes[0] with { SubMeshes = new[] { new SubMesh("s", null, 0, 3, 9) } } } };
    var badBaseReport = SceneConverter.ToScene(badBase).Report;
    Check("base vertex beyond vertex count is an error",
        badBaseReport.Has("MSH-BASEVERTEX") || badBaseReport.Has("SRC-MSH-BASEVERTEX") ||
        badBaseReport.Has("SRC-MSH-SUBMESH-RANGE"));
    var dupIds = rich with { Meshes = new[] { rich.Meshes[0], rich.Meshes[0] } };
    Check("duplicate ids in the AssetScene are rejected", !SceneConverter.ToScene(dupIds).Success);
    Check("null arguments throw", Throws<ArgumentNullException>(() => SceneConverter.ToScene(null!)) && Throws<ArgumentNullException>(() => SceneConverter.FromScene(null!, null, null)));

    // ============================ malformed sidecar JSON ============================
    var st = Encoding.UTF8.GetString(sideBytes);
    Check("sidecar: empty rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(ReadOnlySpan<byte>.Empty)));
    Check("sidecar: oversize rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(sideBytes, 10)));
    Check("sidecar: truncated rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(sideBytes.AsSpan(0, sideBytes.Length / 2))));
    Check("sidecar: duplicate property rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(Encoding.UTF8.GetBytes(st.Replace("\"name\":\"rich\"", "\"name\":\"a\",\"name\":\"b\"")))));
    Check("sidecar: unknown field rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(Encoding.UTF8.GetBytes(st.Replace("\"name\":\"rich\"", "\"name\":\"a\",\"surprise\":1")))));
    Check("sidecar: wrong schema rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(Encoding.UTF8.GetBytes(st.Replace("scenesidecar.v1", "scenesidecar.v7")))));
    Check("sidecar: null collection rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(Encoding.UTF8.GetBytes(st.Replace("\"meshes\":[", "\"meshes\":null,\"z\":[")))));
    Check("sidecar: integer enum rejected", Throws<AssetSceneFormatException>(() => SceneSidecarJson.Deserialize(Encoding.UTF8.GetBytes(st.Replace("\"primitive\":\"triangleList\"", "\"primitive\":0")))));

    // ============================ mutation fuzz of the converter ============================
    var rng = new Random(2026);
    // type-preserving mutation: digits stay digits, letters stay letters, so many mutants remain syntactically valid JSON
    byte[] Mutate(byte[] src, int edits)
    {
        var m = (byte[])src.Clone();
        for (int e = 0; e < edits; e++)
        {
            int at = rng.Next(m.Length); char c = (char)m[at];
            m[at] = char.IsDigit(c) ? (byte)('0' + rng.Next(10)) : char.IsLetter(c) ? (byte)(char.IsUpper(c) ? 'A' + rng.Next(26) : 'a' + rng.Next(26)) : (rng.Next(4) == 0 ? (byte)rng.Next(32, 127) : m[at]);
        }
        return m;
    }
    int escaped = 0; int reached = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
    for (int i = 0; i < 1500; i++)
    {
        var sb = Mutate(sideBytes, 1 + rng.Next(3));
        if (rng.Next(12) == 0) sb = sb.AsSpan(0, rng.Next(sb.Length)).ToArray();
        try { var mutated = SceneSidecarJson.Deserialize(sb); reached++; SceneConverter.FromScene(sc, mutated, buf); }
        catch (AssetSceneFormatException) { }
        catch (Exception ex) { escaped++; if (escaped < 4) Console.WriteLine("  sidecar fuzz escaped: " + ex.GetType().Name + " " + ex.Message); }
        var tb = Mutate(Encoding.UTF8.GetBytes(sceneText), 1 + rng.Next(3));
        SceneModel? mutatedScene = null;
        try { mutatedScene = SceneJson.Deserialize(Encoding.UTF8.GetString(tb)); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or FormatException or InvalidOperationException) { }
        if (mutatedScene != null)
        {
            reached++;
            try { SceneConverter.FromScene(mutatedScene, side, buf); SceneConverter.FromScene(mutatedScene, null, null, new ConversionOptions { AllowApproximation = true }); }
            catch (Exception ex) { escaped++; if (escaped < 4) Console.WriteLine("  scene fuzz escaped: " + ex.GetType().Name + " " + ex.Message); }
        }
    }
    Check($"mutation fuzz: converter never throws on mutated sidecars/scenes ({reached} reached it, {sw.ElapsedMilliseconds} ms)", escaped == 0 && reached > 200 && sw.Elapsed.TotalSeconds < 120);

    // ============================ PSMB bridge (real reader) ============================
    byte[] Psmb(ushort version, params (string Mat, int Verts, ushort[] Idx)[] parts)
    {
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        w.Write("PSMB"u8.ToArray()); w.Write(version); w.Write((ushort)0); w.Write(parts.Length);
        int seed = 0;
        foreach (var (mat, verts, idx) in parts)
        {
            w.Write(mat); w.Write(verts); w.Write(idx.Length); w.Write((byte)2); w.Write((byte)0); w.Write((ushort)0);
            for (int v = 0; v < verts; v++)
            {
                w.Write(seed + v * 1.0f); w.Write(seed + v * 2.0f); w.Write(seed + v * 3.0f); // position
                w.Write(0f); w.Write(0f); w.Write(1f);                                         // normal
                w.Write(v * 0.25f); w.Write(1f - v * 0.25f);                                   // uv
                if (version >= 2) { w.Write(1f); w.Write(0f); w.Write(0f); w.Write(-1f); }       // tangent + handedness
            }
            foreach (var i in idx) w.Write(i);
            seed += 100;
        }
        return ms.ToArray();
    }
    var p2 = Path.Combine(root, "mesh_v2.psmb");
    File.WriteAllBytes(p2, Psmb(2, ("matA", 4, new ushort[] { 0, 1, 2, 1, 2, 3 }), ("matB", 3, new ushort[] { 0, 1, 2 }), ("matA", 3, new ushort[] { 2, 1, 0 })));
    var ps = SceneAssetBridge.FromPsmbFile(p2);
    var p2Document = new IndexedMeshBufferReader().Read(p2);
    Check("PSMB reader fingerprints the exact parsed byte stream and source length",
        p2Document.SourceSha256 == SafeIo.Sha256HexOfFile(p2) &&
        p2Document.SourceLength == new FileInfo(p2).Length);
    var pm = ps.Meshes[0];
    Check("PSMB v2 -> AssetScene is valid", AssetSceneValidator.Validate(ps).IsValid);
    Check("PSMB: 10 vertices, stride 48 with tangent element", pm.Streams[0].VertexCount == 10 && pm.Streams[0].Stride == 48 && pm.Streams[0].Elements.Any(e => e.Semantic == VertexSemantic.Tangent && e.Offset == 32));
    Check("PSMB: submesh ranges and base vertices", pm.SubMeshes.Select(s => (s.FirstIndex, s.IndexCount, s.BaseVertex)).SequenceEqual(new[] { (0, 6, 0), (6, 3, 4), (9, 3, 7) }));
    Check("PSMB: vertex payload (position of vertex 5 = submesh B vertex 1: 101,102,103)", BitConverter.ToSingle(pm.Streams[0].Data, 5 * 48) == 101f && BitConverter.ToSingle(pm.Streams[0].Data, 5 * 48 + 4) == 102f && BitConverter.ToSingle(pm.Streams[0].Data, 5 * 48 + 8) == 103f);
    Check("PSMB: tangent preserved (handedness -1)", BitConverter.ToSingle(pm.Streams[0].Data, 5 * 48 + 44) == -1f && BitConverter.ToSingle(pm.Streams[0].Data, 5 * 48 + 32) == 1f);
    Check("PSMB: uv preserved", BitConverter.ToSingle(pm.Streams[0].Data, 3 * 48 + 24) == 0.75f && BitConverter.ToSingle(pm.Streams[0].Data, 3 * 48 + 28) == 0.25f);
    Check("PSMB: indices preserved little-endian uint16", BitConverter.ToUInt16(pm.Indices.Data, 8) == 2 && pm.Indices.Count == 12 && pm.Indices.Format == IndexFormat.UInt16);
    Check("PSMB: duplicate material names deduplicate to two materials; both submeshes reference one", ps.Materials.Count == 2 && pm.SubMeshes[0].MaterialId == pm.SubMeshes[2].MaterialId && pm.SubMeshes[0].MaterialId != pm.SubMeshes[1].MaterialId && ps.Materials.All(m => m.Provenance.Warnings.Any(w => w.Code == "PSMB-MATERIAL-NAME-ONLY")));
    Check("PSMB: provenance carries file name, SHA-256 and length", pm.Provenance.Source!.Sha256 == SafeIo.Sha256HexOfFile(p2) && pm.Provenance.Source.Length == new FileInfo(p2).Length && pm.Provenance.Losses.Any(l => l.Attribute == "coordinate-system"));
    var pc = SceneConverter.ToScene(ps);
    Check("PSMB: converts to SceneModel and back without loss", pc.Success && Same(ps, SceneConverter.FromScene(pc.Scene!, pc.Sidecar!, pc.Buffers!).Asset!));
    Check("PSMB: SceneModel has three meshes with correct vertex windows", pc.Scene!.Meshes.Count == 3 && pc.Scene.Meshes.Select(m => m.VertexCount).SequenceEqual(new[] { 10, 6, 3 }));

    var p1 = Path.Combine(root, "mesh_v1.psmb");
    File.WriteAllBytes(p1, Psmb(1, ("only", 3, new ushort[] { 0, 1, 2 })));
    var ps1 = SceneAssetBridge.FromPsmbFile(p1);
    Check("PSMB v1: stride 32, no tangent element", ps1.Meshes[0].Streams[0].Stride == 32 && ps1.Meshes[0].Streams[0].Elements.All(e => e.Semantic != VertexSemantic.Tangent) && AssetSceneValidator.Validate(ps1).IsValid);
    var pe = Path.Combine(root, "empty_name.psmb"); File.WriteAllBytes(pe, Psmb(1, ("", 3, new ushort[] { 0, 1, 2 })));
    var pse = SceneAssetBridge.FromPsmbFile(pe);
    Check("PSMB: empty material name -> no material, recorded as a loss", pse.Materials.Count == 0 && pse.Meshes[0].SubMeshes[0].MaterialId == null && pse.Meshes[0].Provenance.Losses.Any(l => l.Attribute == "material"));
    var bytesV2 = File.ReadAllBytes(p2);
    foreach (var (label, data) in new (string, byte[])[] {
        ("truncated", bytesV2.Take(bytesV2.Length - 3).ToArray()), ("bad magic", new byte[] { 1, 2, 3, 4 }.Concat(bytesV2.Skip(4)).ToArray()),
        ("trailing data", bytesV2.Concat(new byte[] { 0 }).ToArray()), ("index out of range", Psmb(1, ("m", 3, new ushort[] { 0, 1, 9 }))), ("unsupported version", Psmb(7, ("m", 3, new ushort[] { 0, 1, 2 }))) })
    {
        var bp = Path.Combine(root, "bad_" + label.Replace(' ', '_') + ".psmb"); File.WriteAllBytes(bp, data);
        Check("PSMB bridge propagates reader rejection: " + label, Throws<InvalidDataException>(() => SceneAssetBridge.FromPsmbFile(bp)));
    }
    Check("PSMB bridge: missing file", Throws<FileNotFoundException>(() => SceneAssetBridge.FromPsmbFile(Path.Combine(root, "nope.psmb"))));
    Check("PSMB bridge: empty document rejected", Throws<InvalidDataException>(() => SceneAssetBridge.FromPsmb(new IndexedMeshBufferDocument(1, Array.Empty<IndexedMeshSubmesh>(), 0, 0), "x.psmb", new string('0', 64), 0)));

    // ============================ GLB skeletal bridge (real importer) ============================
    var gp = Path.Combine(root, "weighted.glb"); File.WriteAllBytes(gp, GlbFixture.CreateGlb(invalidJoint: false));
    var imp = new GlbSkeletalInterchangeImporter().Import(gp);
    var gs = SceneAssetBridge.FromGlbSkeletal(imp, "weighted.glb", SafeIo.Sha256HexOfFile(gp), new FileInfo(gp).Length);
    Check("GLB -> AssetScene is valid", AssetSceneValidator.Validate(gs).IsValid);
    var gm = gs.Meshes[0]; var gk = gs.Skeletons[0];
    Check("GLB: vertex count, joint count and triangle count preserved", gm.Streams[0].VertexCount == imp.Mesh.Positions.Count && gk.Joints.Count == imp.Mesh.Joints.Count && gm.Indices.Count == imp.Mesh.TriangleIndices.Count);
    Check("GLB: positions are byte-exact", Enumerable.Range(0, imp.Mesh.Positions.Count).All(v => BitConverter.ToSingle(gm.Streams[0].Data, v * gm.Streams[0].Stride) == imp.Mesh.Positions[v].X && BitConverter.ToSingle(gm.Streams[0].Data, v * gm.Streams[0].Stride + 8) == imp.Mesh.Positions[v].Z));
    Check("GLB: semantics present exactly when the importer provided them", gm.Streams[0].Elements.Any(e => e.Semantic == VertexSemantic.Normal) == (imp.Mesh.Normals != null) && gm.Streams[0].Elements.Any(e => e.Semantic == VertexSemantic.TexCoord) == (imp.Mesh.TextureCoordinates != null));
    var sk1 = gm.Streams[1];
    Check("GLB: blend weights sum to 1 and indices match the importer for weighted vertices", Enumerable.Range(0, sk1.VertexCount).All(v =>
    {
        var ws = imp.Mesh.VertexWeights[v].Where(w => w.Weight > 0).OrderByDescending(w => w.Weight).ThenBy(w => w.JointIndex).Take(4).ToList();
        if (ws.Count == 0) return true;
        float sum = 0; for (int k = 0; k < 4; k++) sum += BitConverter.ToSingle(sk1.Data, v * 20 + 4 + k * 4);
        return Math.Abs(sum - 1f) < 1e-5 && sk1.Data[v * 20] == ws[0].JointIndex;
    }));
    // independent check of the derived local transforms: world(chain of locals) must equal inverse(inverse-bind)
    bool worldOk = true;
    var world = new System.Numerics.Matrix4x4[gk.Joints.Count];
    for (int i = 0; i < gk.Joints.Count; i++)
    {
        var j = gk.Joints[i];
        var local = System.Numerics.Matrix4x4.CreateScale(j.LocalScale[0], j.LocalScale[1], j.LocalScale[2]) * System.Numerics.Matrix4x4.CreateFromQuaternion(new System.Numerics.Quaternion(j.LocalRotationXyzw[0], j.LocalRotationXyzw[1], j.LocalRotationXyzw[2], j.LocalRotationXyzw[3])) * System.Numerics.Matrix4x4.CreateTranslation(j.LocalTranslation[0], j.LocalTranslation[1], j.LocalTranslation[2]);
        world[i] = j.ParentIndex >= 0 ? local * world[j.ParentIndex] : local;
        System.Numerics.Matrix4x4.Invert(imp.Mesh.Joints[i].InverseBindMatrix, out var expect);
        foreach (var (x, y) in new[] { (world[i].M11, expect.M11), (world[i].M22, expect.M22), (world[i].M33, expect.M33), (world[i].M41, expect.M41), (world[i].M42, expect.M42), (world[i].M43, expect.M43), (world[i].M12, expect.M12), (world[i].M21, expect.M21) })
            if (Math.Abs(x - y) > 1e-4) worldOk = false;
    }
    Check("GLB: derived local joint transforms reproduce the inverse-bind world poses", worldOk && gk.Joints.All(j => j.InverseBind4x4!.Length == 16) && gk.Provenance.Warnings.Any(w => w.Code == "SKL-LOCAL-DERIVED"));
    Check("GLB: mesh references the skeleton; animation referenced to the skeleton", gm.SkeletonId == gk.Id && (imp.Animation == null || (gs.Clips.Count == 1 && gs.Clips[0].SkeletonId == gk.Id)));
    if (imp.Animation != null)
    {
        var clip = gs.Clips[0];
        Check("GLB: animation has three channels per track with the importer's key times", clip.Channels.Count == imp.Animation.Tracks.Count * 3 && clip.Channels[0].Times.SequenceEqual(imp.Animation.Tracks[0].Keyframes.Select(k => k.TimeSeconds)) && clip.DurationSeconds == imp.Animation.DurationSeconds);
        Check("GLB: assumed interpolation is declared in provenance", clip.Provenance.Warnings.Any(w => w.Code == "ANM-INTERPOLATION-ASSUMED"));
    }
    Check("GLB: material binding indices are not silently lost", imp.PrimitiveMaterialBindings == null || gm.Provenance.Losses.Count(l => l.Attribute == "material") == imp.PrimitiveMaterialBindings.Count(b => b.MaterialIndex != null));
    var gc = SceneConverter.ToScene(gs);
    Check("GLB: converts to SceneModel (bones, animation tracks, skeleton ref)", gc.Success && gc.Scene!.Skeletons[0].Bones.Count == gk.Joints.Count && gc.Scene.Meshes[0].SkeletonId == gk.Id && gc.Scene.Animations.Count == gs.Clips.Count);
    Check("GLB: full round trip through the interchange package is lossless", Same(gs, SceneConverter.FromScene(gc.Scene!, gc.Sidecar!, gc.Buffers!).Asset!));
    var gpkg = Path.Combine(root, "glbpkg"); SceneInterchangePackage.Write(gpkg, gc);
    var gr = SceneInterchangePackage.Read(gpkg);
    Check("GLB: package read-back round trip", Same(gs, SceneConverter.FromScene(gr.Scene, gr.Sidecar, gr.Buffers).Asset!));
    Check("GLB: importer rejection still propagates (invalid joint)", Throws<InvalidDataException>(() => { var bad = Path.Combine(root, "bad.glb"); File.WriteAllBytes(bad, GlbFixture.CreateGlb(invalidJoint: true)); new GlbSkeletalInterchangeImporter().Import(bad); }));
}
finally { try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

Console.WriteLine($"\nPortingStudio.SceneIntegration.Tests: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
