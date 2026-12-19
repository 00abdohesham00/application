using PortingStudio.Core;\nusing System.Text.Json;

int passed = 0;
int failed = 0;
void Check(string name, Action action)
{
    try { action(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
void ExpectInvalid(SceneModel model, string code)
{
    SceneValidationReport report = SceneValidator.Validate(model);
    if (!report.Issues.Any(x => x.Code == code))
        throw new Exception($"Expected issue {code}; got {string.Join(",", report.Issues.Select(x => x.Code))}");
}

SceneModel Valid() => new()
{
    SourceGame = "LEGO Batman 3",
    SourceAsset = "sample-character",
    Textures = [new() { Id = "tex0", Name = "Albedo", Format = "RGBA8", Width = 4, Height = 4 }],
    Materials = [new() { Id = "mat0", Name = "Default", TextureSlots = new() { ["albedo"] = "tex0" } }],
    Meshes = [new() { Id = "mesh0", Name = "Body", VertexCount = 3, IndexCount = 3, VertexStride = 12,
        VertexOffset = 0, VertexBufferLength = 36, IndexOffset = 0, IndexBufferLength = 12, MaterialId = "mat0" }],
    Skeletons = [new() { Id = "rig0", Bones = [new() { Id = "root", Name = "Root" }, new() { Id = "head", Name = "Head", ParentIndex = 0 }] }],
    Animations = [new() { Id = "idle", SkeletonId = "rig0", DurationSeconds = 1,
        Tracks = [new() { BoneId = "head", KeyTimesSeconds = [0, 0.5, 1] }] }],
    Provenance = [new() { AssetId = "mesh0", SourcePath = "sample.dat", Decoder = "manual-inspection", Confidence = "medium", Evidence = "Synthetic fixture" }]
};

Check("valid linked scene", () => { if (!SceneValidator.Validate(Valid()).IsValid) throw new Exception("Valid scene rejected."); });
Check("stable JSON round trip", () => { string json = SceneJson.Serialize(Valid()); if (SceneJson.Serialize(SceneJson.Deserialize(json)) != json) throw new Exception("JSON changed after round trip."); });
Check("reject unsupported schema", () => ExpectInvalid(Valid() with { SchemaVersion = 2 }, "SCHEMA_VERSION"));
Check("reject duplicate mesh ids", () => ExpectInvalid(Valid() with { Meshes = [Valid().Meshes[0], Valid().Meshes[0]] }, "ID_DUPLICATE"));
Check("reject missing material", () => ExpectInvalid(Valid() with { Meshes = [Valid().Meshes[0] with { MaterialId = "missing" }] }, "MATERIAL_REFERENCE"));
Check("reject vertex buffer overrun", () => ExpectInvalid(Valid() with { Meshes = [Valid().Meshes[0] with { VertexBufferLength = 35 }] }, "VERTEX_RANGE"));
Check("reject index buffer overrun", () => ExpectInvalid(Valid() with { Meshes = [Valid().Meshes[0] with { IndexBufferLength = 11 }] }, "INDEX_RANGE"));
Check("reject missing texture", () => ExpectInvalid(Valid() with { Materials = [new() { Id = "mat0", TextureSlots = new() { ["albedo"] = "missing" } }] }, "TEXTURE_REFERENCE"));
Check("reject bone parent cycle", () => ExpectInvalid(Valid() with { Skeletons = [new() { Id = "rig0", Bones = [new() { Id = "a", ParentIndex = 1 }, new() { Id = "b", ParentIndex = 0 }] }] }, "BONE_CYCLE"));
Check("reject animation key outside duration", () => ExpectInvalid(Valid() with { Animations = [new() { Id = "idle", SkeletonId = "rig0", DurationSeconds = 1, Tracks = [new() { BoneId = "head", KeyTimesSeconds = [0, 2] }] }] }, "ANIMATION_KEY_TIME"));
Check("reject duplicate JSON properties", () => { try { SceneJson.Deserialize("{\"schemaVersion\":1,\"schemaVersion\":1}"); throw new Exception("Duplicate accepted."); } catch (InvalidDataException) { } });
Check("reject unknown JSON fields", () => { try { SceneJson.Deserialize("{\"schemaVersion\":1,\"sourceGame\":\"x\",\"sourceAsset\":\"y\",\"unexpected\":true}"); throw new Exception("Unknown field accepted."); } catch (JsonException) { } });

Console.WriteLine($"PortingStudio.Core.Tests: {passed} passed, {failed} failed");
if (failed != 0) Environment.ExitCode = 1;
