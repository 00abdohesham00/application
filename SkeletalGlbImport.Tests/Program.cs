using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using PortingStudio.Services;

string temp = Path.Combine(Path.GetTempPath(), "PortingStudio.SkeletalGlb.Tests." + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    string validPath = Path.Combine(temp, "weighted-triangle.glb");
    File.WriteAllBytes(validPath, CreateGlb(invalidJoint: false));
    GlbSkeletalImportResult imported = new GlbSkeletalInterchangeImporter().Import(validPath);
    Assert(imported.Validation.VertexCount == 3, "three positions imported");
    Assert(imported.Validation.TriangleCount == 1, "one triangle imported");
    Assert(imported.Validation.JointCount == 1, "one joint imported");
    Assert(imported.Validation.WeightedVertexCount == 3, "all vertices have weights");
    Assert(imported.Mesh.Joints[0].Name == "root", "joint name retained");
    Assert(imported.Mesh.VertexWeights.All(x => x.Count == 1 && Math.Abs(x[0].Weight - 1f) < 0.0001f),
        "weights are normalized");
    Assert(imported.Mesh.TriangleIndices.SequenceEqual(new[] { 0, 1, 2 }), "indices retained");
    Assert(imported.Animation is not null, "one skeletal animation clip is imported");
    Assert(imported.AnimationValidation?.TrackCount == 1, "one joint animation track is validated");
    Assert(imported.AnimationValidation?.KeyframeCount == 2, "two animation keyframes are imported");
    Assert(Math.Abs(imported.Animation!.Tracks[0].Keyframes[1].Translation.Y - 1f) < 0.0001f,
        "animated translation values are preserved");
    Assert(imported.Warnings.Any(x => x.Contains("not", StringComparison.OrdinalIgnoreCase)),
        "limitations are disclosed");

    string interchangePath = Path.Combine(temp, "animated.psskel.json");
    SkeletalInterchangeFileService interchange = new();
    interchange.Save(interchangePath, imported.Mesh, imported.Animation);
    SkeletalInterchangeLoadResult roundTrip = interchange.Load(interchangePath);
    Assert(roundTrip.Document.Animation?.Tracks[0].Keyframes.Count == 2,
        "animation survives skeletal interchange save/load");

    string invalidPath = Path.Combine(temp, "bad-joint-reference.glb");
    File.WriteAllBytes(invalidPath, CreateGlb(invalidJoint: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(invalidPath),
        "joint references outside the skin are rejected");

    string stepPath = Path.Combine(temp, "unsupported-step.glb");
    File.WriteAllBytes(stepPath, CreateGlb(invalidJoint: false, stepAnimation: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(stepPath),
        "STEP animation interpolation is explicitly rejected");

    string truncatedPath = Path.Combine(temp, "truncated.glb");
    File.WriteAllBytes(truncatedPath, new byte[20]);
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(truncatedPath),
        "invalid GLB header is rejected");

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try
    {
        new GlbSkeletalInterchangeImporter().Import(validPath, cancelled.Token);
        throw new Exception("pre-cancelled import should throw");
    }
    catch (OperationCanceledException) { }

    Console.WriteLine("Skeletal GLB import tests passed; 0 failures.");
}
finally
{
    try { Directory.Delete(temp, true); } catch { }
}

static byte[] CreateGlb(bool invalidJoint, bool stepAnimation = false)
{
    using var binary = new MemoryStream();
    void WriteFloat(float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.SingleToInt32Bits(value));
        binary.Write(bytes);
    }
    void WriteU16(ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        binary.Write(bytes);
    }

    WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(1); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0);
    for (int i = 0; i < 3; i++)
    {
        WriteU16(invalidJoint ? (ushort)2 : (ushort)0);
        WriteU16(0); WriteU16(0); WriteU16(0);
    }
    for (int i = 0; i < 3; i++)
    {
        WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    }
    WriteU16(0); WriteU16(1); WriteU16(2);
    while (binary.Length % 4 != 0) binary.WriteByte(0);
    WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(1); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(0); WriteFloat(1);
    WriteFloat(0); WriteFloat(1);
    WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0);
    byte[] bin = binary.ToArray();

    var jsonObject = new
    {
        asset = new { version = "2.0" },
        buffers = new[] { new { byteLength = bin.Length } },
        bufferViews = new object[]
        {
            new { buffer = 0, byteOffset = 0, byteLength = 36 },
            new { buffer = 0, byteOffset = 36, byteLength = 24 },
            new { buffer = 0, byteOffset = 60, byteLength = 48 },
            new { buffer = 0, byteOffset = 108, byteLength = 6 },
            new { buffer = 0, byteOffset = 116, byteLength = 64 },
            new { buffer = 0, byteOffset = 180, byteLength = 8 },
            new { buffer = 0, byteOffset = 188, byteLength = 24 }
        },
        accessors = new object[]
        {
            new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
            new { bufferView = 1, componentType = 5123, count = 3, type = "VEC4" },
            new { bufferView = 2, componentType = 5126, count = 3, type = "VEC4" },
            new { bufferView = 3, componentType = 5123, count = 3, type = "SCALAR" },
            new { bufferView = 4, componentType = 5126, count = 1, type = "MAT4" },
            new { bufferView = 5, componentType = 5126, count = 2, type = "SCALAR" },
            new { bufferView = 6, componentType = 5126, count = 2, type = "VEC3" }
        },
        meshes = new[]
        {
            new { primitives = new[] { new { attributes = new Dictionary<string, int>
                { ["POSITION"] = 0, ["JOINTS_0"] = 1, ["WEIGHTS_0"] = 2 }, indices = 3 } } }
        },
        nodes = new object[]
        {
            new { mesh = 0, skin = 0 },
            new { name = "root" }
        },
        skins = new[] { new { joints = new[] { 1 }, inverseBindMatrices = 4 } },
        animations = new[]
        {
            new
            {
                name = "root-motion",
                samplers = new[] { new { input = 5, output = 6, interpolation = stepAnimation ? "STEP" : "LINEAR" } },
                channels = new[]
                {
                    new { sampler = 0, target = new { node = 1, path = "translation" } }
                }
            }
        },
        scenes = new[] { new { nodes = new[] { 0, 1 } } },
        scene = 0
    };
    byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(jsonObject));
    int jsonPadding = (4 - json.Length % 4) % 4;
    int binPadding = (4 - bin.Length % 4) % 4;
    int jsonLength = json.Length + jsonPadding;
    int binLength = bin.Length + binPadding;
    byte[] glb = new byte[12 + 8 + jsonLength + 8 + binLength];
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(0, 4), 0x46546C67);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(4, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8, 4), (uint)glb.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(12, 4), (uint)jsonLength);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(16, 4), 0x4E4F534A);
    json.CopyTo(glb, 20);
    glb.AsSpan(20 + json.Length, jsonPadding).Fill(0x20);
    int binHeader = 20 + jsonLength;
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binHeader, 4), (uint)binLength);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binHeader + 4, 4), 0x004E4942);
    bin.CopyTo(glb, binHeader + 8);
    return glb;
}

static void Assert(bool condition, string description)
{
    if (!condition) throw new Exception("Assertion failed: " + description);
}

static void ExpectInvalidData(Action action, string description)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Expected InvalidDataException: " + description);
}
