using System.Text;
using System.Text.Json;
using PortingStudio.Core;

int passed = 0, failed = 0;
void Check(string name, bool ok) { if (ok) { passed++; Console.WriteLine("PASS " + name); } else { failed++; Console.WriteLine("FAIL " + name); } }
bool Throws<T>(Action a) where T : Exception { try { a(); return false; } catch (T) { return true; } }
bool Has(ValidationReport r, string rule) => r.Has(rule);

string root = Path.Combine(Path.GetTempPath(), "CoreTests_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

// ---------- fixture: a tiny, fully valid synthetic scene ----------
AssetScene BuildScene()
{
    var prov = Provenance.Synthetic("unit-test fixture");
    var pos = new byte[3 * 12];
    float[] p = { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
    Buffer.BlockCopy(p, 0, pos, 0, pos.Length);
    var blend = new byte[3 * 4]; // all joint 0
    var stream0 = new VertexStream(0, 12, 3, new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) }, pos);
    var stream1 = new VertexStream(1, 4, 3, new[] { new VertexElement(VertexSemantic.BlendIndices, 0, ElementFormat.UByte4, 0) }, blend);
    var idx = new byte[6]; BitConverter.GetBytes((ushort)0).CopyTo(idx, 0); BitConverter.GetBytes((ushort)1).CopyTo(idx, 2); BitConverter.GetBytes((ushort)2).CopyTo(idx, 4);
    var mesh = new MeshAsset("mesh:a", "tri", prov, CoordinateSystem.GltfLike, new[] { stream0, stream1 },
        new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 3, idx),
        new[] { new SubMesh("main", "material:m", 0, 3, 0) }, "skeleton:s");
    var tex = new TextureAsset("texture:t", "t", prov, SurfaceKind.Texture2D, TextureFormat.Rgba8, ColorSpace.Srgb, AlphaMode.None, MemoryLayout.Linear,
        2, 2, 1, 1, new[] { new MipLevel(0, 2, 2, 1, 0, 16), new MipLevel(1, 1, 1, 1, 16, 4) }, new byte[20]);
    var mat = new MaterialAsset("material:m", "m", prov, AlphaMode.None, false,
        new Dictionary<string, string> { ["baseColor"] = "texture:t" }, new Dictionary<string, float[]> { ["roughness"] = new[] { 0.5f } }, new[] { "pbr" });
    var skel = new SkeletonAsset("skeleton:s", "s", prov, CoordinateSystem.GltfLike, new[]
    {
        new Joint("root", -1, new float[]{0,0,0}, new float[]{0,0,0,1}, new float[]{1,1,1}, new float[16]),
        new Joint("child", 0, new float[]{0,1,0}, new float[]{0,0,0,1}, new float[]{1,1,1}),
    });
    var clip = new AnimationClip("clip:c", "c", prov, "skeleton:s", 1f, new[]
    {
        new AnimationChannel(1, ChannelPath.Translation, Interpolation.Linear, new[]{0f, 1f}, new[]{0f,0f,0f, 0f,1f,0f}),
    });
    return new AssetScene { Name = "fixture", GameProfileId = Profiles.Lb3Ps4.Id, Meshes = new[] { mesh }, Materials = new[] { mat }, Textures = new[] { tex }, Skeletons = new[] { skel }, Clips = new[] { clip } };
}

try
{
    // ================= versioned game-profile catalog =================
    string profileDirectory = Path.Combine(root, "game-profiles");
    Directory.CreateDirectory(profileDirectory);
    const string customProfileJson = """
    {
      "schema": "gameprofile.v1",
      "profile": {
        "id": "custom.tfa.candidate",
        "title": "Custom TFA candidate",
        "platform": "ps4",
        "engineFamily": "TT Games",
        "engineVariant": "TFA (unverified candidate)",
        "endianness": "unknown",
        "confidence": "hypothesis",
        "notes": ["Candidate only; validate against a real retail sample."],
        "assetFamilies": []
      }
    }
    """;
    File.WriteAllText(Path.Combine(profileDirectory, "custom-tfa.json"), customProfileJson);
    var profileCatalog = GameProfileCatalog.LoadDirectory(profileDirectory);
    Check("profile catalog merges external profiles with built-ins",
        profileCatalog.Find("custom.tfa.candidate")?.Confidence == ConfidenceLevel.Hypothesis &&
        profileCatalog.Find(Profiles.Lb3Ps4.Id) is not null);
    Check("profile catalog ordering is deterministic",
        profileCatalog.Profiles.Select(p => p.Id).SequenceEqual(profileCatalog.Profiles.Select(p => p.Id)
            .OrderBy(id => profileCatalog.Profiles.First(p => p.Id == id).Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(id => profileCatalog.Profiles.First(p => p.Id == id).Platform, StringComparer.OrdinalIgnoreCase)
            .ThenBy(id => id, StringComparer.OrdinalIgnoreCase)));
    Check("profile catalog preserves hypothesis confidence instead of promoting it",
        profileCatalog.Find("custom.tfa.candidate")!.Confidence == ConfidenceLevel.Hypothesis);
    Check("profile catalog rejects built-in id collisions", Throws<InvalidDataException>(() =>
    {
        File.WriteAllText(Path.Combine(profileDirectory, "collision.json"),
            customProfileJson.Replace("custom.tfa.candidate", Profiles.Lb3Ps4.Id, StringComparison.Ordinal));
        _ = GameProfileCatalog.LoadDirectory(profileDirectory);
    }));
    File.Delete(Path.Combine(profileDirectory, "collision.json"));
    Check("profile catalog rejects unsupported schema", Throws<InvalidDataException>(() =>
    {
        File.WriteAllText(Path.Combine(profileDirectory, "bad-schema.json"), customProfileJson.Replace("gameprofile.v1", "gameprofile.v99", StringComparison.Ordinal));
        _ = GameProfileCatalog.LoadDirectory(profileDirectory);
    }));
    File.Delete(Path.Combine(profileDirectory, "bad-schema.json"));
    Check("profile catalog rejects unknown JSON fields", Throws<InvalidDataException>(() =>
    {
        File.WriteAllText(Path.Combine(profileDirectory, "unknown-field.json"), customProfileJson.Replace("\"assetFamilies\": []", "\"assetFamilies\": [], \"decoderEnabled\": true", StringComparison.Ordinal));
        _ = GameProfileCatalog.LoadDirectory(profileDirectory);
    }));
    File.Delete(Path.Combine(profileDirectory, "unknown-field.json"));
    Check("profile catalog rejects duplicate JSON properties", Throws<InvalidDataException>(() =>
    {
        File.WriteAllText(Path.Combine(profileDirectory, "duplicate-property.json"), customProfileJson.Replace("\"platform\": \"ps4\"", "\"platform\": \"ps4\", \"platform\": \"xbox360\"", StringComparison.Ordinal));
        _ = GameProfileCatalog.LoadDirectory(profileDirectory);
    }));
    File.Delete(Path.Combine(profileDirectory, "duplicate-property.json"));
    Check("profile catalog rejects invalid endianness", Throws<InvalidDataException>(() =>
    {
        File.WriteAllText(Path.Combine(profileDirectory, "bad-endian.json"), customProfileJson.Replace("\"endianness\": \"unknown\"", "\"endianness\": \"native-ish\"", StringComparison.Ordinal));
        _ = GameProfileCatalog.LoadDirectory(profileDirectory);
    }));
    File.Delete(Path.Combine(profileDirectory, "bad-endian.json"));
    Check("profile catalog rejects duplicate asset-family kinds", Throws<InvalidDataException>(() =>
    {
        const string duplicateFamily = """
        {"schema":"gameprofile.v1","profile":{"id":"duplicate.family","title":"Duplicate family","platform":"ps4","engineFamily":"TT Games","engineVariant":"unknown","endianness":"unknown","confidence":"hypothesis","notes":["test"],"assetFamilies":[{"assetKind":"mesh","formatFamily":"A","endianness":"unknown","confidence":"hypothesis","evidence":"test"},{"assetKind":"mesh","formatFamily":"B","endianness":"unknown","confidence":"hypothesis","evidence":"test"}]}}
        """;
        File.WriteAllText(Path.Combine(profileDirectory, "duplicate-family.json"), duplicateFamily);
        _ = GameProfileCatalog.LoadDirectory(profileDirectory);
    }));
    File.Delete(Path.Combine(profileDirectory, "duplicate-family.json"));
    Check("profile catalog rejects oversized profile files", Throws<InvalidDataException>(() =>
    {
        File.WriteAllText(Path.Combine(profileDirectory, "oversized.json"), new string(' ', GameProfileCatalog.MaximumProfileBytes + 1));
        _ = GameProfileCatalog.LoadDirectory(profileDirectory);
    }));
    File.Delete(Path.Combine(profileDirectory, "oversized.json"));

    // ================= validator =================
    var good = BuildScene();
    var vr = AssetSceneValidator.Validate(good);
    Check("valid synthetic scene passes", vr.IsValid && vr.ErrorCount == 0);
    Check("dependency list resolves mesh->material/skeleton, material->texture, clip->skeleton", good.Dependencies().Count == 4);
    var dependencyGraph = AssetSceneDependencyGraphBuilder.Build(good);
    Check("typed dependency graph resolves all four material/texture/mesh/skeleton/animation edges", dependencyGraph.IsDependencyClosed && dependencyGraph.Edges.Count == 4 && dependencyGraph.Edges.Count(edge => edge.Resolved) == 4);
    Check("typed dependency graph distinguishes animation-to-skeleton edges", dependencyGraph.Edges.Any(edge => edge.SourceKind == "clip" && edge.Relationship == "animation-skeleton" && edge.TargetKind == "skeleton"));
    var missingTextureScene = good with { Materials = new[] { good.Materials[0] with { TextureSlots = new Dictionary<string, string> { ["baseColor"] = "texture:missing" } } } };
    var missingTextureGraph = AssetSceneDependencyGraphBuilder.Build(missingTextureScene);
    Check("typed dependency graph reports a missing texture", !missingTextureGraph.IsDependencyClosed && missingTextureGraph.UnresolvedReferenceCount == 1 && !missingTextureGraph.Edges.Single(edge => edge.Relationship == "texture:baseColor").Resolved);
    Check("typed dependency graph reports both missing skeleton consumers", AssetSceneDependencyGraphBuilder.Build(good with { Skeletons = Array.Empty<SkeletonAsset>() }).UnresolvedReferenceCount == 2);
    var wrongKindTarget = good with
    {
        Materials = Array.Empty<MaterialAsset>(),
        Textures = new[] { good.Textures[0] with { Id = "material:m" } }
    };
    Check("typed dependency graph does not resolve material references against a texture with the same id",
        !AssetSceneDependencyGraphBuilder.Build(wrongKindTarget).Edges.Single(edge => edge.Relationship == "submesh-material").Resolved);
    var ambiguousMaterialTarget = good with { Materials = good.Materials.Concat(good.Materials).ToArray() };
    Check("typed dependency graph leaves duplicate material identities unresolved",
        !AssetSceneDependencyGraphBuilder.Build(ambiguousMaterialTarget).Edges.Single(edge => edge.Relationship == "submesh-material").Resolved);


    var s1 = good with { Schema = "assetscene.v9" };
    Check("unknown schema rejected", Has(AssetSceneValidator.Validate(s1), "SCN-SCHEMA"));

    var dup = good with { Textures = good.Textures.Concat(good.Textures).ToList() };
    Check("duplicate ids rejected", Has(AssetSceneValidator.Validate(dup), "SCN-ID-DUP"));
    var duplicateSkeleton = good with { Skeletons = good.Skeletons.Concat(good.Skeletons).ToList() };
    Check("duplicate skeleton ids are reported without throwing", Has(AssetSceneValidator.Validate(duplicateSkeleton), "SCN-ID-DUP"));
    var invalidElementFormat = good with { Meshes = new[] { good.Meshes[0] with { Streams = new[] { good.Meshes[0].Streams[0] with { Elements = new[] { new VertexElement(VertexSemantic.Position, 0, (ElementFormat)999, 0) } }, good.Meshes[0].Streams[1] } } } };
    Check("unsupported vertex element enum is reported without throwing", Has(AssetSceneValidator.Validate(invalidElementFormat), "MSH-ELEMENT-ENUM"));
    Check("unsupported texture enum is reported without throwing", Has(AssetSceneValidator.Validate(good with { Textures = new[] { good.Textures[0] with { Format = (TextureFormat)999 } } }), "TEX-ENUM"));
    Check("unsupported index enum is reported without reading malformed index data", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { good.Meshes[0] with { Indices = good.Meshes[0].Indices with { Format = (IndexFormat)999 } } } }), "MSH-INDEX-ENUM"));
    Check("null scene returns a validation finding instead of throwing", Has(AssetSceneValidator.Validate(null), "SCN-NULL"));
    Check("null required collection returns a validation finding instead of throwing", Has(AssetSceneValidator.Validate(good with { Materials = null! }), "SCN-COLLECTION-NULL"));
    Check("null mesh entry is reported instead of throwing", Has(AssetSceneValidator.Validate(good with { Meshes = new MeshAsset[] { null! } }), "SCN-ASSET-NULL"));
    Check("null texture payload is reported instead of throwing", Has(AssetSceneValidator.Validate(good with { Textures = new[] { good.Textures[0] with { Data = null! } } }), "TEX-NULL"));
    Check("null mip descriptor is reported instead of throwing", Has(AssetSceneValidator.Validate(good with { Textures = new[] { good.Textures[0] with { Mips = new MipLevel[] { null! } } } }), "TEX-MIP-NULL"));
    var nullElementListScene = good with
    {
        Meshes = new[]
        {
            good.Meshes[0] with
            {
                Streams = new[]
                {
                    good.Meshes[0].Streams[0] with { Elements = null! },
                    good.Meshes[0].Streams[1]
                }
            }
        }
    };
    Check("null vertex element list is reported instead of throwing",
        Has(AssetSceneValidator.Validate(nullElementListScene), "MSH-STREAM-NULL"));
    Check("null animation channel payload is reported instead of throwing", Has(AssetSceneValidator.Validate(good with { Clips = new[] { good.Clips[0] with { Channels = new[] { good.Clips[0].Channels[0] with { Times = null! } } } } }), "ANM-CHANNEL-NULL"));
    Check("non-finite material parameter is rejected", Has(AssetSceneValidator.Validate(good with { Materials = new[] { good.Materials[0] with { Parameters = new Dictionary<string, float[]> { ["roughness"] = new[] { float.NaN } } } } }), "MAT-PARAM"));
    Check("invalid coordinate scale is rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { good.Meshes[0] with { Coordinates = good.Meshes[0].Coordinates with { UnitScaleMeters = 0 } } } }), "COORD-METADATA"));
    Check("unknown coordinate convention is distinct from glTF-like and remains valid",
        CoordinateSystem.Unknown != CoordinateSystem.GltfLike &&
        AssetSceneValidator.Validate(good with { Meshes = new[] { good.Meshes[0] with { Coordinates = CoordinateSystem.Unknown } } }).IsValid);
    Check("partially unknown coordinate convention is rejected",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { good.Meshes[0] with { Coordinates = new CoordinateSystem(Handedness.Right, Axis.Unknown, Axis.PositiveZ, 1.0) } } }), "COORD-METADATA"));
    var unknownCoordinateScene = good with
    {
        Meshes = new[] { good.Meshes[0] with { Coordinates = CoordinateSystem.Unknown } }
    };
    Check("unknown coordinate convention survives strict AssetScene JSON round trip",
        AssetSceneJson.Deserialize(AssetSceneJson.Serialize(unknownCoordinateScene)).Meshes[0].Coordinates == CoordinateSystem.Unknown);




    var noTex = good with { Textures = Array.Empty<TextureAsset>() };
    Check("dangling material->texture reference rejected", Has(AssetSceneValidator.Validate(noTex), "MAT-TEX-REF"));

    var noMat = good with { Materials = Array.Empty<MaterialAsset>() };
    Check("dangling submesh->material reference rejected", Has(AssetSceneValidator.Validate(noMat), "MSH-MAT-REF"));

    var noSkel = good with { Skeletons = Array.Empty<SkeletonAsset>() };
    var nsr = AssetSceneValidator.Validate(noSkel);
    Check("dangling mesh and clip skeleton references rejected", Has(nsr, "MSH-SKL-REF") && Has(nsr, "ANM-SKL-REF"));

    // mesh faults
    var m0 = good.Meshes[0];
    var badIdx = BitConverter.GetBytes((ushort)9);
    var idxBytes = (byte[])m0.Indices.Data.Clone(); badIdx.CopyTo(idxBytes, 4);
    Check("index out of range rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Indices = m0.Indices with { Data = idxBytes } } } }), "MSH-INDEX-RANGE"));
    Check("index data length mismatch rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Indices = m0.Indices with { Count = 6 } } } }), "MSH-INDEX-LEN"));
    Check("triangle list not multiple of 3 rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Indices = new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 2, new byte[4]) } } }), "MSH-INDEX-TRI"));
    Check("submesh range beyond index buffer rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { SubMeshes = new[] { new SubMesh("x", "material:m", 0, 9, 0) } } } }), "MSH-SUBMESH-RANGE"));
    Check("base-vertex-adjusted submesh index outside vertex stream rejected",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { SubMeshes = new[] { new SubMesh("base-overflow", "material:m", 0, 3, 1) } } } }),
            "MSH-SUBMESH-INDEX-RANGE"));
    var baseValidIndices = (byte[])m0.Indices.Data.Clone();
    BitConverter.GetBytes((ushort)0).CopyTo(baseValidIndices, 4);
    Check("positive base-vertex offset with valid effective indices accepted",
        AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            Indices = m0.Indices with { Data = baseValidIndices },
            SubMeshes = new[] { new SubMesh("base-valid", "material:m", 0, 3, 1) }
        } } }).IsValid);
    var paletteStream = m0.Streams[1];
    var paletteBadBytes = (byte[])paletteStream.Data.Clone();
    paletteBadBytes[0] = 1; // local joint 1, but the submesh palette contains only one entry
    Check("palette-local blend index outside its submesh palette is rejected",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            Streams = new[] { m0.Streams[0], paletteStream with { Data = paletteBadBytes } },
            SubMeshes = new[] { new SubMesh("palette-bad", "material:m", 0, 3, 0, new[] { 1 }) }
        } } }), "MSH-BLEND-RANGE"));
    Check("palette-local blend index is accepted when inside its submesh palette",
        AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            SubMeshes = new[] { new SubMesh("palette-good", "material:m", 0, 3, 0, new[] { 1 }) }
        } } }).IsValid);
    var mixedPosition = new byte[6 * 12];
    var mixedBlend = new byte[6 * 4];
    mixedBlend[3 * 4] = 2; // vertex 3 is used only by the non-palette submesh
    var mixedIndices = new byte[6 * 2];
    for (ushort i = 0; i < 6; i++) BitConverter.GetBytes(i).CopyTo(mixedIndices, i * 2);
    var mixedMesh = m0 with
    {
        Streams = new[]
        {
            m0.Streams[0] with { VertexCount = 6, Data = mixedPosition },
            paletteStream with { VertexCount = 6, Data = mixedBlend }
        },
        Indices = new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 6, mixedIndices),
        SubMeshes = new[]
        {
            new SubMesh("palette", "material:m", 0, 3, 0, new[] { 1 }),
            new SubMesh("global", "material:m", 3, 3, 0)
        }
    };
    Check("a palette on one submesh does not suppress skeleton checks on another",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { mixedMesh } }), "MSH-BLEND-RANGE"));
    Check("empty declared joint palette is rejected",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            SubMeshes = new[] { new SubMesh("palette-empty", "material:m", 0, 3, 0, Array.Empty<int>()) }
        } } }), "MSH-PALETTE-EMPTY"));
    Check("joint palette without a mesh skeleton reference is rejected",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            SkeletonId = null,
            SubMeshes = new[] { new SubMesh("palette-no-skeleton", "material:m", 0, 3, 0, new[] { 0 }) }
        } } }), "MSH-PALETTE-SKL-REF"));
    var ushortBlendBytes = new byte[3 * 8];
    var ushortBlend = new VertexStream(1, 8, 3,
        new[] { new VertexElement(VertexSemantic.BlendIndices, 0, ElementFormat.UShort4, 0) }, ushortBlendBytes);
    Check("ushort4 blend indices are accepted when inside the skeleton",
        AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            Streams = new[] { m0.Streams[0], ushortBlend }
        } } }).IsValid);
    BitConverter.GetBytes((ushort)2).CopyTo(ushortBlendBytes, 0);
    Check("ushort4 blend indices outside the skeleton are rejected",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            Streams = new[] { m0.Streams[0], ushortBlend with { Data = ushortBlendBytes } }
        } } }), "MSH-BLEND-RANGE"));
    Check("base vertex beyond vertex stream reports established diagnostic",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with
        {
            SubMeshes = new[] { new SubMesh("base-too-large", "material:m", 0, 3, 9) }
        } } }), "MSH-BASEVERTEX"));
    Check("triangle-list submesh with partial triangle rejected",
        Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { SubMeshes = new[] { new SubMesh("partial", "material:m", 0, 2, 0) } } } }),
            "MSH-SUBMESH-TRI"));
    Check("stream data length mismatch rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Streams = new[] { m0.Streams[0] with { Data = new byte[5] }, m0.Streams[1] } } } }), "MSH-DATA-LEN"));
    Check("element past stride rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Streams = new[] { m0.Streams[0] with { Stride = 8, VertexCount = 3, Data = new byte[24] }, m0.Streams[1] } } } }), "MSH-ELEMENT-RANGE"));
    AssetScene WithStreams(params VertexStream[] streams) =>
        good with { Meshes = new[] { m0 with { Streams = streams } } };
    Check("negative vertex stream index rejected",
        Has(AssetSceneValidator.Validate(WithStreams(m0.Streams[0] with { Index = -1 }, m0.Streams[1])), "MSH-STREAM-INDEX"));
    Check("duplicate vertex stream indices rejected",
        Has(AssetSceneValidator.Validate(WithStreams(m0.Streams[0], m0.Streams[1] with { Index = 0 })), "MSH-STREAM-DUP"));
    Check("negative vertex semantic index rejected",
        Has(AssetSceneValidator.Validate(WithStreams(
            m0.Streams[0] with { Elements = new[] { m0.Streams[0].Elements[0] with { SemanticIndex = -1 } } },
            m0.Streams[1])), "MSH-SEMANTIC-INDEX"));
    Check("duplicate vertex semantic/index across streams rejected",
        Has(AssetSceneValidator.Validate(WithStreams(m0.Streams[0],
            m0.Streams[1] with { Elements = new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) } })),
            "MSH-SEMANTIC-DUP"));
    Check("distinct texture-coordinate semantic sets remain valid",
        AssetSceneValidator.Validate(WithStreams(m0.Streams[0], m0.Streams[1],
            new VertexStream(2, 8, 3, new[] { new VertexElement(VertexSemantic.TexCoord, 1, ElementFormat.Float2, 0) }, new byte[24]))).IsValid);
    Check("mesh without position rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Streams = new[] { m0.Streams[1] }, SkeletonId = null } }, Clips = Array.Empty<AnimationClip>() }), "MSH-NO-POSITION"));
    var nan = (byte[])m0.Streams[0].Data.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(nan, 0);
    Check("non-finite position rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Streams = new[] { m0.Streams[0] with { Data = nan }, m0.Streams[1] } } } }), "MSH-NONFINITE"));
    var bi = (byte[])m0.Streams[1].Data.Clone(); bi[0] = 7;
    Check("blend index outside skeleton rejected", Has(AssetSceneValidator.Validate(good with { Meshes = new[] { m0 with { Streams = new[] { m0.Streams[0], m0.Streams[1] with { Data = bi } } } } }), "MSH-BLEND-RANGE"));

    // skeleton faults
    var sk = good.Skeletons[0];
    Joint J(int parent) => new("j", parent, new float[] { 0, 0, 0 }, new float[] { 0, 0, 0, 1 }, new float[] { 1, 1, 1 });
    AssetScene WithJoints(params Joint[] js) => good with { Skeletons = new[] { sk with { Joints = js } }, Meshes = Array.Empty<MeshAsset>(), Clips = Array.Empty<AnimationClip>() };
    Check("skeleton parent cycle rejected", Has(AssetSceneValidator.Validate(WithJoints(J(-1), J(2), J(1))), "SKL-CYCLE"));
    Check("skeleton invalid parent index rejected", Has(AssetSceneValidator.Validate(WithJoints(J(-1), J(5))), "SKL-PARENT"));
    Check("skeleton without root rejected", Has(AssetSceneValidator.Validate(WithJoints(J(1), J(0))), "SKL-NO-ROOT"));
    Check("self-parent rejected", Has(AssetSceneValidator.Validate(WithJoints(J(-1), J(1))), "SKL-PARENT"));
    Check("empty skeleton rejected", Has(AssetSceneValidator.Validate(WithJoints()), "SKL-EMPTY"));
    var badQ = new Joint("q", -1, new float[] { 0, 0, 0 }, new float[] { 0, 0, 0, 2 }, new float[] { 1, 1, 1 });
    Check("non-normalized quaternion rejected", Has(AssetSceneValidator.Validate(WithJoints(badQ)), "SKL-QUAT"));
    Check("parent after child is allowed", AssetSceneValidator.Validate(WithJoints(J(1), J(-1))).IsValid);

    // A malformed skeleton must produce diagnostics, not escape the validator as a null dereference.
    var nullJointSkeleton = sk with { Joints = null! };
    var malformedSkeletonScene = good with
    {
        Skeletons = new[] { nullJointSkeleton },
        Meshes = new[] { m0 with
        {
            SubMeshes = new[] { new SubMesh("palette-null-skeleton", "material:m", 0, 3, 0, new[] { 0 }) }
        } }
    };
    ValidationReport nullJointReport = AssetSceneValidator.Validate(malformedSkeletonScene);
    Check("null skeleton joints report validation errors without throwing through mesh palettes or animation channels",
        Has(nullJointReport, "SKL-NULL") && nullJointReport.ErrorCount > 0);

    // clip faults
    var cl = good.Clips[0]; var ch = cl.Channels[0];
    AssetScene WithChannel(AnimationChannel c) => good with { Clips = new[] { cl with { Channels = new[] { c } } } };
    Check("non-increasing key times rejected", Has(AssetSceneValidator.Validate(WithChannel(ch with { Times = new[] { 1f, 0f } })), "ANM-ORDER"));
    Check("value count mismatch rejected", Has(AssetSceneValidator.Validate(WithChannel(ch with { Values = new float[5] })), "ANM-VALUES"));
    Check("animation joint index out of range rejected", Has(AssetSceneValidator.Validate(WithChannel(ch with { JointIndex = 9 })), "ANM-JOINT"));
    Check("rotation channel needs 4 floats per key", Has(AssetSceneValidator.Validate(WithChannel(ch with { Path = ChannelPath.Rotation })), "ANM-VALUES"));
    Check("clip shorter than keys is a warning", AssetSceneValidator.Validate(good with { Clips = new[] { cl with { DurationSeconds = 0.5f } } }).Has("ANM-DURATION-SHORT"));

    // texture faults
    var t0 = good.Textures[0];
    AssetScene WithTex(TextureAsset t) => good with { Textures = new[] { t } };
    Check("short texture payload rejected", Has(AssetSceneValidator.Validate(WithTex(t0 with { Data = new byte[10] })), "TEX-DATA-SHORT"));
    Check("wrong mip length rejected", Has(AssetSceneValidator.Validate(WithTex(t0 with { Mips = new[] { t0.Mips[0] with { Length = 15 }, t0.Mips[1] } })), "TEX-MIP-SIZE"));
    Check("wrong mip dimensions rejected", Has(AssetSceneValidator.Validate(WithTex(t0 with { Mips = new[] { t0.Mips[0], t0.Mips[1] with { Width = 2 } } })), "TEX-MIP-DIM"));
    Check("mip chain longer than the texture dimensions permit is rejected",
        Has(AssetSceneValidator.Validate(WithTex(t0 with
        {
            Mips = t0.Mips.Concat(new[] { new MipLevel(2, 1, 1, 1, 20, 4) }).ToArray(),
            Data = new byte[24]
        })), "TEX-MIPS-COUNT"));
    Check("cube with 4 faces rejected", Has(AssetSceneValidator.Validate(WithTex(t0 with { Kind = SurfaceKind.Cube, ArraySize = 4 })), "TEX-CUBE"));
    var cubeArray = t0 with
    {
        Kind = SurfaceKind.Cube,
        ArraySize = 6,
        Mips = new[] { new MipLevel(0, 2, 2, 1, 0, 16) },
        Data = new byte[96]
    };
    Check("six-face cube mip validates against all face payloads",
        AssetSceneValidator.Validate(WithTex(cubeArray)).IsValid);
    Check("short cube array payload rejected using all six faces",
        Has(AssetSceneValidator.Validate(WithTex(cubeArray with { Data = new byte[95] })), "TEX-DATA-SHORT"));
    Check("array mip overlap accounts for every slice",
        Has(AssetSceneValidator.Validate(WithTex(t0 with
        {
            ArraySize = 2,
            Mips = new[] { t0.Mips[0], t0.Mips[1] with { Offset = 20 } },
            Data = new byte[40]
        })), "TEX-MIP-OVERLAP"));
    Check("zero dimension rejected", Has(AssetSceneValidator.Validate(WithTex(t0 with { Width = 0 })), "TEX-DIM"));
    Check("overlapping mips rejected", Has(AssetSceneValidator.Validate(WithTex(t0 with { Mips = new[] { t0.Mips[0], t0.Mips[1] with { Offset = 8 } } })), "TEX-MIP-OVERLAP"));
    Check("BC1 4x4 block math", TextureMath.MipBytes(TextureFormat.Bc1, 4, 4, 1) == 8 && TextureMath.MipBytes(TextureFormat.Bc3, 5, 5, 1) == 64);
    Check("all declared texture formats have explicit block sizing",
        TextureMath.MipBytes(TextureFormat.R8, 4, 4, 1) == 16 &&
        TextureMath.MipBytes(TextureFormat.Rg8, 4, 4, 1) == 32 &&
        TextureMath.MipBytes(TextureFormat.Rgba8, 4, 4, 1) == 64 &&
        TextureMath.MipBytes(TextureFormat.Bgra8, 4, 4, 1) == 64 &&
        TextureMath.MipBytes(TextureFormat.Bc1, 4, 4, 1) == 8 &&
        TextureMath.MipBytes(TextureFormat.Bc2, 4, 4, 1) == 16 &&
        TextureMath.MipBytes(TextureFormat.Bc3, 4, 4, 1) == 16 &&
        TextureMath.MipBytes(TextureFormat.Bc4, 4, 4, 1) == 8 &&
        TextureMath.MipBytes(TextureFormat.Bc5, 4, 4, 1) == 16 &&
        TextureMath.MipBytes(TextureFormat.Bc6h, 4, 4, 1) == 16 &&
        TextureMath.MipBytes(TextureFormat.Bc7, 4, 4, 1) == 16);
    Check("validator accepts declared BC2, BC5, BC6H and BC7 texture formats",
        new[] { TextureFormat.Bc2, TextureFormat.Bc5, TextureFormat.Bc6h, TextureFormat.Bc7 }.All(format =>
        {
            var texture = t0 with
            {
                Format = format,
                Mips = new[] { new MipLevel(0, 2, 2, 1, 0, 16) },
                Data = new byte[16]
            };
            return AssetSceneValidator.Validate(WithTex(texture)).IsValid;
        }));
    Check("texture mip sizing rejects zero and negative dimensions",
        TextureMath.MipBytes(TextureFormat.Rgba8, 0, 4, 1) == -1 &&
        TextureMath.MipBytes(TextureFormat.Rgba8, 4, -1, 1) == -1 &&
        TextureMath.MipBytes(TextureFormat.Rgba8, 4, 4, 0) == -1 &&
        TextureMath.MipBytes(TextureFormat.Rgba8, 4, 4, -1) == -1);
    Check("texture mip sizing handles maximum dimensions without signed addition overflow",
        TextureMath.MipBytes(TextureFormat.Bc1, int.MaxValue, 1, 1) == 4_294_967_296L);
    Check("texture mip sizing reports long overflow for extreme volume dimensions",
        TextureMath.MipBytes(TextureFormat.Bc7, int.MaxValue, int.MaxValue, int.MaxValue) == -1);
    Check("unknown texture formats are rejected instead of defaulting to a 16-byte block",
        Throws<ArgumentOutOfRangeException>(() => TextureMath.MipBytes((TextureFormat)999, 4, 4, 1)));
    Check("non-linear layout produces a warning, not an error", AssetSceneValidator.Validate(WithTex(t0 with { Layout = MemoryLayout.XenosTiled })).Has("TEX-LAYOUT"));
    Check("pre-cancelled validation throws", Throws<OperationCanceledException>(() => AssetSceneValidator.Validate(good, new CancellationToken(true))));

    // ================= JSON =================
    var bytes = AssetSceneJson.Serialize(good);
    var back = AssetSceneJson.Deserialize(bytes);
    Check("assetscene.v1 round trip is byte-identical", AssetSceneJson.Serialize(back).AsSpan().SequenceEqual(bytes));
    Check("round-tripped scene still validates", AssetSceneValidator.Validate(back).IsValid);
    Check("round trip preserves binary payloads", back.Textures[0].Data.Length == 20 && back.Meshes[0].Streams[0].Data.AsSpan().SequenceEqual(good.Meshes[0].Streams[0].Data));
    Check("serialization is deterministic", AssetSceneJson.Serialize(good).AsSpan().SequenceEqual(AssetSceneJson.Serialize(BuildScene())));

    var text = Encoding.UTF8.GetString(bytes);
    Check("empty document rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(ReadOnlySpan<byte>.Empty)));
    Check("oversized document rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(bytes, maxBytes: 100)));
    Check("truncated document rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(bytes.AsSpan(0, bytes.Length / 2))));
    Check("garbage rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes("not json"))));
    Check("duplicate property rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(text.Replace("\"name\":\"fixture\"", "\"name\":\"a\",\"name\":\"b\"")))));
    Check("case-variant duplicate rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(text.Replace("\"name\":\"fixture\"", "\"name\":\"a\",\"NAME\":\"b\"")))));
    Check("unknown top-level field rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(text.Replace("\"name\":\"fixture\"", "\"name\":\"a\",\"extra\":1")))));
    Check("wrong schema string rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(text.Replace("assetscene.v1", "assetscene.v2")))));
    Check("integer enum value rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(text.Replace("\"kind\":\"texture2D\"", "\"kind\":0")))));
    Check("null collection rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(text.Replace("\"meshes\":[", "\"meshes\":null,\"zz\":[")))));
    Check("invalid base64 payload rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(text.Replace("\"data\":\"", "\"data\":\"!!")))));
    Check("deeply nested JSON rejected", Throws<AssetSceneFormatException>(() => AssetSceneJson.Deserialize(Encoding.UTF8.GetBytes(new string('[', 500) + new string(']', 500)))));

    // mutation fuzz: only AssetSceneFormatException (or success) is acceptable
    var rng = new Random(12345); int bad = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
    for (int i = 0; i < 3000; i++)
    {
        var m = (byte[])bytes.Clone();
        int edits = 1 + rng.Next(4);
        for (int e = 0; e < edits; e++) m[rng.Next(m.Length)] = (byte)rng.Next(256);
        if (rng.Next(5) == 0) m = m.AsSpan(0, rng.Next(m.Length)).ToArray();
        try { var sc = AssetSceneJson.Deserialize(m); AssetSceneValidator.Validate(sc); }
        catch (AssetSceneFormatException) { }
        catch (Exception ex) { bad++; if (bad < 4) Console.WriteLine("  fuzz escaped: " + ex.GetType().Name + " " + ex.Message); }
    }
    Check($"mutation fuzz (3000 cases) leaks no unexpected exception ({sw.ElapsedMilliseconds} ms)", bad == 0 && sw.Elapsed.TotalSeconds < 60);

    var scenePath = Path.Combine(root, "scene.json"); File.WriteAllBytes(scenePath, bytes);
    Check("file read works and rejects oversize", AssetSceneJson.Read(scenePath).Name == "fixture" && Throws<AssetSceneFormatException>(() => AssetSceneJson.Read(scenePath, 10)));

    // ================= path guard / hashing =================
    foreach (var (p, ok) in new (string, bool)[] { ("a/b.txt", true), ("a\\b.txt", true), ("../x", false), ("/abs", false), ("C:/x", false), ("a/CON", false), ("a/nul.txt", false),
        ("a/b.", false), ("a/ b ", false), ("a//b", false), ("a/b:ads", false), ("", false), ("a/COM1.dat", false), ("a/COM10.dat", true), ("a/<b>", false) })
        Check($"PathGuard '{p}' -> {ok}", PathGuard.IsSafeRelative(p, out _) == ok);
    Check("ToSafeFileName always yields a safe segment", new[] { "", "..", "CON", "a/b", "na me?.dds" }.All(n => PathGuard.IsSafeRelative(PathGuard.ToSafeFileName(n), out _)));
    Check("SHA-256 known answer", SafeIo.Sha256Hex(Encoding.ASCII.GetBytes("abc")) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    Check("AssetIds are stable and kind-prefixed", AssetIds.Create("mesh", "a\\b.mdl", "00") == AssetIds.Create("mesh", "a/b.mdl", "00") && AssetIds.Create("mesh", "x", "1").StartsWith("mesh:"));

    // ================= profiles =================
    var cmp = Profiles.Compare(Profiles.Lb3Ps4, Profiles.Lb3X360);
    Check("Batman 3 profiles distinguish DX11 PS4 models from NXG Xbox 360 models",
        Profiles.Lb3Ps4.AssetFamilies.Single(family => family.AssetKind == "model").FormatFamily == "DX11 GHG/GSC" &&
        Profiles.Lb3X360.AssetFamilies.Single(family => family.AssetKind == "model").FormatFamily == "NXG GHG/GSC");
    Check("Batman 3 profiles preserve the shared NXG animation family across platforms",
        Profiles.Lb3Ps4.AssetFamilies.Single(family => family.AssetKind == "animation").FormatFamily ==
        Profiles.Lb3X360.AssetFamilies.Single(family => family.AssetKind == "animation").FormatFamily);
    Check("Batman 3 PS4 DX11 model byte order remains unknown and comparison avoids an unsupported byte-swap claim",
        Profiles.Lb3Ps4.AssetFamilies.Single(family => family.AssetKind == "model").Endianness == "unknown" &&
        cmp.Count == 3 && cmp.Any(message => message.Contains("Cinema DX11")) &&
        cmp.Any(message => message.Contains("DX11 GHG/GSC -> NXG GHG/GSC")) &&
        !cmp.Any(message => message.Contains("model byte order differs")) &&
        !cmp.Any(message => message.Contains("animation byte order differs")) &&
        cmp.Any(message => message.Contains("not yet sample-verified")));
    Check("Batman 3 NXG model profile records the community big-endian payload hypothesis",
        Profiles.Lb3X360.Endianness == "big" &&
        Profiles.Lb3X360.AssetFamilies.Single(family => family.AssetKind == "model").Endianness == "big" &&
        Profiles.Lb3X360.AssetFamilies.Single(family => family.AssetKind == "model").Evidence.Contains("vertex float/half scalars", StringComparison.OrdinalIgnoreCase) &&
        Profiles.Lb3X360.AssetFamilies.Single(family => family.AssetKind == "model").Evidence.Contains("16-bit indices", StringComparison.OrdinalIgnoreCase));
    var ps4WithoutAnimationProfile = Profiles.Lb3Ps4 with
    {
        AssetFamilies = Profiles.Lb3Ps4.AssetFamilies
            .Where(family => family.AssetKind != "animation").ToArray()
    };
    Check("profile comparison warns when a target asset family has no source profile",
        Profiles.Compare(ps4WithoutAnimationProfile, Profiles.Lb3X360)
            .Any(message => message.Contains("No source asset-family profile exists for target animation")));
    Check("profile lookup is case-insensitive; unknown returns null", Profiles.Find("LEGOBATMAN3.PS4") != null && Profiles.Find("nope") == null);
    Check("generic target profile carries evidence for every limit and no title-specific limits",
        Profiles.Xbox360Generic.Limits.Values.All(l => l.Evidence.Length > 10) && !Profiles.Xbox360Generic.Limits.Keys.Any(k => k.Contains("lego")));

    // ================= containers / registry =================
    var src = Path.Combine(root, "src"); Directory.CreateDirectory(Path.Combine(src, "sub"));
    void W(string rel, byte[] b) => File.WriteAllBytes(Path.Combine(src, rel), b);
    byte[] Dds(int pad) => Encoding.ASCII.GetBytes("DDS ").Concat(new byte[pad]).ToArray();
    byte[] Png(int pad) => new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 }.Concat(new byte[pad]).ToArray();
    W("a.dds", Dds(100)); W("b.dds", Dds(10)); W("sub/c.dds", Dds(50)); W("sub/d.png", Png(30)); W("sub/e.bin", new byte[40]); W("misnamed.png", Dds(5));
    var folder = new LooseFolderContainer(src);
    var entries = folder.Enumerate(CancellationToken.None);
    Check("loose folder lists every file in ordinal order", entries.Count == 6 && entries.Select(e => e.LogicalPath).SequenceEqual(entries.Select(e => e.LogicalPath).OrderBy(x => x, StringComparer.Ordinal)));
    Check("signature comes from content, not extension", entries.First(e => e.LogicalPath == "misnamed.png").Signature == "dds" && entries.First(e => e.LogicalPath == "sub/e.bin").Signature == "unknown");
    Check("container id is stable", folder.Id == new LooseFolderContainer(src).Id && folder.Id.StartsWith("folder:"));
    Check("open rejects traversal", Throws<IOException>(() => folder.Open(new ContainerEntry("../x", 0, 1, "unknown"))));
    using (var s = folder.Open(entries[0])) Check("open returns exact bytes", s.Length == entries[0].Length);
    Check("pre-cancelled enumerate throws", Throws<OperationCanceledException>(() => folder.Enumerate(new CancellationToken(true))));

    try
    {
        var link = Path.Combine(src, "link"); Directory.CreateSymbolicLink(link, Path.Combine(src, "sub"));
        Check("symlinked directories are skipped, not followed", folder.Enumerate(CancellationToken.None).Count == 6);
        Check("symlink root rejected", Throws<IOException>(() => new LooseFolderContainer(link)));
        Directory.Delete(link);
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { Console.WriteLine("SKIP symlink checks (cannot create links here)"); }

    var reg = new ResourceRegistry();
    reg.Register(new FakeDecoder("dds", ConfidenceLevel.SyntheticVerified));
    Check("duplicate decoder registration rejected", Throws<InvalidOperationException>(() => reg.Register(new FakeDecoder("DDS", ConfidenceLevel.Hypothesis))));
    var rep = reg.Report(entries);
    Check("registry reports supported and unsupported types honestly",
        rep.First(x => x.Signature == "dds").Level == SupportLevel.SyntheticOnly && rep.First(x => x.Signature == "dds").Count == 4
        && rep.First(x => x.Signature == "unknown").Level == SupportLevel.Unsupported && rep.First(x => x.Signature == "png").Decoder == "none");

    // ================= sample kit =================
    var kitDir = Path.Combine(root, "kit");
    File.WriteAllBytes(Path.Combine(root, "big.dat"), new byte[5000]);
    var opt = new SampleKitOptions { PerSignatureCount = 2, Label = "test", HeadSlices = new[] { new HeadSliceRequest(Path.Combine(root, "big.dat"), 1000), new HeadSliceRequest(Path.Combine(root, "missing.dat"), 10) } };
    var man = SampleKitExporter.Export(folder, kitDir, opt);
    var dds = man.Files.Where(f => f.Signature == "dds").ToList();
    Check("kit takes the smallest N per signature", dds.Count == 2 && dds.All(f => f.Length <= 9 + 5) && man.Files.Count(f => f.Signature == "unknown") == 1);
    Check("kit records skipped entries with reasons", man.Skipped.Any(s => s.Reason.Contains("per-signature")) && man.Skipped.Any(s => s.Reason.Contains("not found")));
    Check("kit includes a head slice with exact length", man.Files.Any(f => f.Kind == "head-slice" && f.Length == 1000));
    Check("kit verifies clean", SampleKitVerifier.Verify(kitDir).Ok);
    Check("kit refuses to overwrite", Throws<IOException>(() => SampleKitExporter.Export(folder, kitDir, opt)));
    var victim = Directory.EnumerateFiles(kitDir, "*.raw", SearchOption.AllDirectories).First();
    var orig = File.ReadAllBytes(victim); var tam = (byte[])orig.Clone(); tam[^1] ^= 0xFF; File.WriteAllBytes(victim, tam);
    var vt = SampleKitVerifier.Verify(kitDir);
    Check("tampered kit file detected", !vt.Ok && vt.Problems.Any(p => p.StartsWith("hash mismatch")));
    File.WriteAllBytes(victim, orig);
    File.WriteAllText(Path.Combine(kitDir, "extra.txt"), "x");
    Check("unexpected file in kit detected", SampleKitVerifier.Verify(kitDir).Problems.Any(p => p.Contains("unexpected file")));
    File.Delete(Path.Combine(kitDir, "extra.txt"));
    var mp = Path.Combine(kitDir, "kit-manifest.json"); var mt = File.ReadAllText(mp);
    File.WriteAllText(mp, mt.Replace("\"label\": \"test\"", "\"label\": \"test\", \"label\": \"dup\""));
    Check("duplicate property in kit manifest detected", !SampleKitVerifier.Verify(kitDir).Ok);
    File.WriteAllText(mp, mt.Replace("records/dds/", "records/../dds/"));
    Check("traversal path in kit manifest detected", SampleKitVerifier.Verify(kitDir).Problems.Any(p => p.StartsWith("unsafe path")));
    File.WriteAllText(mp, mt); Check("restored kit verifies again", SampleKitVerifier.Verify(kitDir).Ok);

    var capDir = Path.Combine(root, "kit-cap");
    var capMan = SampleKitExporter.Export(folder, capDir, new SampleKitOptions { PerSignatureCount = 10, MaxTotalBytes = 100 });
    Check("total size cap enforced", capMan.TotalBytes <= 100 && capMan.Skipped.Any(s => s.Reason.Contains("total size cap")));
    var entCap = SampleKitExporter.Export(folder, Path.Combine(root, "kit-entry"), new SampleKitOptions { MaxEntryBytes = 20 });
    Check("per-entry cap enforced", entCap.Files.All(f => f.Length <= 20));
    var enc = new FakeContainer(new[] { new ContainerEntry("locked.bin", 0, 4, "unknown", true) });
    var encMan = SampleKitExporter.Export(enc, Path.Combine(root, "kit-enc"), new SampleKitOptions());
    Check("encrypted entries are listed but never copied", encMan.Files.Count == 0 && encMan.Skipped.Single().Reason.Contains("encrypted"));
    Check("cancelled export leaves nothing behind", Throws<OperationCanceledException>(() => SampleKitExporter.Export(folder, Path.Combine(root, "kit-cancel"), new SampleKitOptions(), new CancellationToken(true)))
        && !Directory.Exists(Path.Combine(root, "kit-cancel")) && !Directory.EnumerateDirectories(root, "kit-cancel*").Any());
    Check("short source is detected and cleaned", Throws<IOException>(() => SampleKitExporter.Export(new FakeContainer(new[] { new ContainerEntry("x", 0, 10, "unknown") }, 3), Path.Combine(root, "kit-short"), new SampleKitOptions()))
        && !Directory.EnumerateDirectories(root, "kit-short*").Any());

    // ================= pipeline =================
    var okPipe = new PipelineRunner(new IPipelineStage[] { new LambdaStage("build", c => { c.Scene = BuildScene(); return StageOutcome.Ok(); }), new ValidateSceneStage(), new WriteSceneStage() });
    var outA = Path.Combine(root, "outA"); var outB = Path.Combine(root, "outB");
    var progress = new List<string>(); var res = okPipe.Run(outA, new Dictionary<string, string> { ["k"] = "v" }, new Progress<PipelineProgress>(p => progress.Add(p.Stage)));
    Check("pipeline publishes atomically and records stages", res.Success && Directory.Exists(outA) && File.Exists(Path.Combine(outA, "assetscene.v1.json")) && File.Exists(Path.Combine(outA, "run-record.json")) && res.Stages.Count == 3);
    string dependencyManifestPath = Path.Combine(outA, "assetscene.dependencies.v1.json");
    var dependencyManifest = JsonDocument.Parse(File.ReadAllBytes(dependencyManifestPath));
    Check("pipeline emits typed dependency manifest linked to exact AssetScene hash",
        dependencyManifest.RootElement.GetProperty("schema").GetString() == "assetscene.dependencies.v1" &&
        dependencyManifest.RootElement.GetProperty("graph").GetProperty("isDependencyClosed").GetBoolean() &&
        dependencyManifest.RootElement.GetProperty("assetSceneSha256").GetString() == res.Record!.OutputHashes["assetscene.v1.json"] &&
        res.Record.OutputHashes.ContainsKey("assetscene.dependencies.v1.json"));

    Check("no staging folders left after success", !Directory.EnumerateDirectories(root, "outA.staging-*").Any());
    var resB = okPipe.Run(outB);
    Check("same inputs produce identical scene hash (reproducible)", res.Record!.OutputHashes["assetscene.v1.json"] == resB.Record!.OutputHashes["assetscene.v1.json"]);
    Check("same inputs produce byte-identical dependency manifests",
        File.ReadAllBytes(dependencyManifestPath).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(outB, "assetscene.dependencies.v1.json"))) &&
        res.Record!.OutputHashes["assetscene.dependencies.v1.json"] == resB.Record!.OutputHashes["assetscene.dependencies.v1.json"]);
    Check("pipeline refuses to overwrite existing output", Throws<IOException>(() => okPipe.Run(outA)));

    var failPipe = new PipelineRunner(new IPipelineStage[] { new LambdaStage("a", c => { File.WriteAllText(Path.Combine(c.StagingDirectory, "x"), "x"); return StageOutcome.Ok(); }), new LambdaStage("boom", _ => throw new InvalidOperationException("kaput")), new LambdaStage("never", _ => throw new Exception("must not run")) });
    var fr = failPipe.Run(Path.Combine(root, "outF"));
    Check("failing stage stops the run, reports the error and cleans staging", !fr.Success && fr.Stages.Count == 2 && fr.Stages[1].Message.Contains("kaput") && !Directory.Exists(Path.Combine(root, "outF")) && !Directory.EnumerateDirectories(root, "outF.staging-*").Any());

    using var cts = new CancellationTokenSource();
    var cancelPipe = new PipelineRunner(new IPipelineStage[] { new LambdaStage("c1", c => { cts.Cancel(); return StageOutcome.Ok(); }), new LambdaStage("c2", _ => StageOutcome.Ok()) });
    var cr = cancelPipe.Run(Path.Combine(root, "outC"), ct: cts.Token);
    Check("cancellation is reported and leaves no output", cr.Cancelled && !cr.Success && !Directory.Exists(Path.Combine(root, "outC")) && !Directory.EnumerateDirectories(root, "outC.staging-*").Any());

    var invalidPipe = new PipelineRunner(new IPipelineStage[] { new LambdaStage("build", c => { c.Scene = BuildScene() with { Textures = Array.Empty<TextureAsset>() }; return StageOutcome.Ok(); }), new ValidateSceneStage() });
    var ir = invalidPipe.Run(Path.Combine(root, "outI"));
    Check("invalid scene fails the pipeline with rule ids", !ir.Success && ir.Stages[1].Message.Contains("MAT-TEX-REF") && !Directory.Exists(Path.Combine(root, "outI")));
    var rr = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(outA, "run-record.json")));
    Check("run record contains tool version and settings", rr.RootElement.GetProperty("toolVersion").GetString() == PipelineRunner.ToolVersion && rr.RootElement.GetProperty("settings").GetProperty("k").GetString() == "v");
    Check("progress events were emitted for each stage", progress.Contains("validate-scene"));
}
finally
{
    try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
}

Console.WriteLine($"\nPortingStudio.CoreAssetModel.Tests: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class FakeDecoder : IResourceDecoder
{
    public FakeDecoder(string t, ConfidenceLevel c) { ResourceType = t; Info = new DecoderInfo("fake-" + t, "1", c); }
    public string ResourceType { get; }
    public DecoderInfo Info { get; }
    public DecodeResult Decode(ReadOnlyMemory<byte> data, ContainerEntry entry, CancellationToken ct) => new(null, Array.Empty<AssetWarning>(), Array.Empty<LossRecord>(), new Dictionary<string, byte[]>());
}

sealed class FakeContainer : ISourceContainer
{
    private readonly IReadOnlyList<ContainerEntry> _e; private readonly int _actual;
    public FakeContainer(IReadOnlyList<ContainerEntry> e, int actual = 4) { _e = e; _actual = actual; }
    public string Id => "fake";
    public IReadOnlyList<ContainerEntry> Enumerate(CancellationToken ct) => _e;
    public Stream Open(ContainerEntry entry) => new MemoryStream(new byte[_actual]);
}

sealed class LambdaStage : IPipelineStage
{
    private readonly Func<PipelineContext, StageOutcome> _f;
    public LambdaStage(string n, Func<PipelineContext, StageOutcome> f) { Name = n; _f = f; }
    public string Name { get; }
    public StageOutcome Run(PipelineContext ctx, CancellationToken ct) => _f(ctx);
}
