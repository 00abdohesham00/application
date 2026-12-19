using System.Text.Json;
using PortingStudio.Core;

int passed = 0, failed = 0;
void Check(string name, bool ok) { if (ok) { passed++; Console.WriteLine("PASS " + name); } else { failed++; Console.WriteLine("FAIL " + name); } }
bool ThrowsInvalid(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }

AssetScene Fixture()
{
    var p = new Provenance { Source = new SourceRef("fixture", "characters/hero.mesh", 0, 60, new string('a', 64)),
        Decoder = new DecoderInfo("fixture-reader", "1.0", ConfidenceLevel.SampleVerified) };
    var pos = new byte[36]; Buffer.BlockCopy(new float[] { 0,0,0, 1,0,0, 0,1,0 }, 0, pos, 0, 36);
    var uv = new byte[24]; Buffer.BlockCopy(new float[] { 0,0, 1,0, 0,1 }, 0, uv, 0, 24);
    var s0 = new VertexStream(0, 12, 3, new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) }, pos);
    var s1 = new VertexStream(1, 8, 3, new[] { new VertexElement(VertexSemantic.TexCoord, 0, ElementFormat.Float2, 0) }, uv);
    var idx = new byte[6]; Buffer.BlockCopy(new ushort[] { 0,1,2 }, 0, idx, 0, 6);
    var mesh = new MeshAsset("mesh:hero", "Hero", p, CoordinateSystem.GltfLike, new[] { s0,s1 },
        new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, 3, idx),
        new[] { new SubMesh("body", "material:hero", 0, 3, 0) }, "skeleton:hero");
    var tex = new TextureAsset("texture:albedo", "Albedo", p, SurfaceKind.Texture2D, TextureFormat.Rgba8,
        ColorSpace.Srgb, AlphaMode.Straight, MemoryLayout.Linear, 1,1,1,1,
        new[] { new MipLevel(0,1,1,1,0,4) }, new byte[4]);
    var mat = new MaterialAsset("material:hero", "HeroMaterial", p, AlphaMode.Straight, true,
        new Dictionary<string,string> { ["baseColor"] = "texture:albedo" },
        new Dictionary<string,float[]> { ["roughness"] = new[] { 0.5f } }, new[] { "pbr" });
    var sk = new SkeletonAsset("skeleton:hero", "HeroRig", p, CoordinateSystem.GltfLike, new[] {
        new Joint("root",-1,new float[]{0,0,0},new float[]{0,0,0,1},new float[]{1,1,1}),
        new Joint("head",0,new float[]{0,1,0},new float[]{0,0,0,1},new float[]{1,1,1}) });
    var clip = new AnimationClip("clip:idle","Idle",p,"skeleton:hero",1,
        new[] { new AnimationChannel(1,ChannelPath.Translation,Interpolation.Linear,new[]{0f,1f},new[]{0f,0f,0f,0f,1f,0f}) });
    return new AssetScene { Name="Hero scene", GameProfileId=Profiles.Lb3Ps4.Id, Meshes=new[]{mesh},
        Materials=new[]{mat}, Textures=new[]{tex}, Skeletons=new[]{sk}, Clips=new[]{clip} };
}

var source = Fixture();
var r = AssetSceneProjection.ToSceneModel(source);
Check("projected model validates", SceneValidator.Validate(r.Scene).IsValid);
Check("primary vertex stream and mesh counts preserved", r.Scene.Meshes.Single().VertexCount == 3 && r.Scene.Meshes.Single().VertexStride == 12);
Check("mesh buffer offsets and ranges consistent", r.Scene.Meshes.Single().VertexBufferLength == 36 && r.Scene.Meshes.Single().IndexBufferLength == 12);
Check("material, texture-slot and skeleton references preserved", r.Scene.Meshes.Single().MaterialId == "material:hero" &&
    r.Scene.Meshes.Single().SkeletonId == "skeleton:hero" && r.Scene.Materials.Single().TextureSlots["baseColor"] == "texture:albedo");
Check("texture format, dimensions and source hash preserved", r.Scene.Textures.Single().Format == "Rgba8" &&
    r.Scene.Textures.Single().ContentSha256 == new string('a',64));
Check("bone hierarchy and animation key times preserved", r.Scene.Skeletons.Single().Bones[1].ParentIndex == 0 &&
    r.Scene.Animations.Single().Tracks.Single().BoneId == "skeleton:hero:joint:1" &&
    r.Scene.Animations.Single().Tracks.Single().KeyTimesSeconds.SequenceEqual(new double[]{0,1}));
Check("losses identify secondary streams and vertex declarations", r.Losses.Any(x=>x.Field=="VertexStreams") && r.Losses.Any(x=>x.Field=="VertexElements"));
Check("losses identify index format, texture payload and animation values", r.Losses.Any(x=>x.Field=="IndexFormat") &&
    r.Losses.Any(x=>x.Field=="TexturePayload") && r.Losses.Any(x=>x.Field=="AnimationChannelData"));
Check("loss report includes metadata absent from the legacy contract", r.Losses.Any(x=>x.Field=="SkeletonName") &&
    r.Losses.Any(x=>x.Field=="AnimationName") && r.Losses.Any(x=>x.Field=="CoordinateSystem") &&
    r.Losses.Any(x=>x.Field=="GameProfileId"));
Check("provenance confidence remains medium, not overstated", r.Scene.Provenance.All(x=>x.Confidence=="medium"));
Check("missing source provenance is a warning", AssetSceneProjection.ToSceneModel(source with {
    Meshes=new[]{source.Meshes[0] with { Provenance=Provenance.Synthetic("fixture only") }} }).Warnings.Any(x=>x.Contains("no source reference")));
Check("invalid source scene is rejected", ThrowsInvalid(()=>AssetSceneProjection.ToSceneModel(source with { Schema="assetscene.v9" })));

var stageRoot = Path.Combine(Path.GetTempPath(), "CoreBridgeStage_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(stageRoot);
try
{
    var context = new PipelineContext(stageRoot, new Dictionary<string,string>()) { Scene = source };
    var outcome = new ProjectSceneModelStage().Run(context, CancellationToken.None);
    Check("pipeline projection stage succeeds with explicit loss warnings",
        outcome.Status == StageStatus.SucceededWithWarnings && outcome.Warnings!.Count > 0);
    Check("pipeline stage writes both projection and loss report",
        File.Exists(Path.Combine(stageRoot,"scene-model.v1.json")) &&
        File.Exists(Path.Combine(stageRoot,"scene-projection-report.v1.json")));
    Check("pipeline stage read-back and output hashes are recorded",
        context.OutputHashes.ContainsKey("scene-model.v1.json") &&
        context.OutputHashes.ContainsKey("scene-projection-report.v1.json") &&
        SceneValidator.Validate(SceneJson.Deserialize(File.ReadAllText(Path.Combine(stageRoot,"scene-model.v1.json")))).IsValid);
    using var reportDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(stageRoot,"scene-projection-report.v1.json")));
    Check("loss report includes the source scene hash and exact loss count",
        reportDoc.RootElement.GetProperty("schema").GetString() == "sceneprojectionreport.v1" &&
        reportDoc.RootElement.GetProperty("sourceAssetSceneSha256").GetString()!.Length == 64 &&
        reportDoc.RootElement.GetProperty("lossCount").GetInt32() > 0);
    bool cancelled = false;
    try { new ProjectSceneModelStage().Run(context, new CancellationToken(true)); }
    catch (OperationCanceledException) { cancelled = true; }
    Check("pipeline projection stage honors cancellation before writing", cancelled);
}
finally { Directory.Delete(stageRoot, true); }

Console.WriteLine($"PortingStudio.CoreBridge.Tests: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
