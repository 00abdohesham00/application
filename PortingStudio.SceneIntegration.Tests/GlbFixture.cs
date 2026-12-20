using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace SceneIntegrationTests;

/// <summary>Synthetic skinned GLB builder copied unmodified from SkeletalGlbImport.Tests/Program.cs (CreateGlb), so the real importer can be exercised here.</summary>
internal static class GlbFixture
{
    public static byte[] CreateGlb(bool invalidJoint, bool stepAnimation = false, bool incompleteSecondSet = false, int uvComponentType = 5126, bool invalidByteStride = false, bool normalizedIndices = false, bool interleavedPositions = false, bool invalidMaterialIndex = false, bool omitMaterialIndex = false)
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

    foreach (Vector3 position in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
    {
        WriteFloat(position.X); WriteFloat(position.Y); WriteFloat(position.Z);
        if (interleavedPositions) WriteFloat(1234f);
    }
    for (int i = 0; i < 3; i++)
    {
        WriteU16(invalidJoint ? (ushort)3 : (ushort)0);
        WriteU16(0); WriteU16(0); WriteU16(0);
    }
    for (int i = 0; i < 3; i++)
    {
        WriteFloat(0.75f); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    }
    WriteU16(0); WriteU16(1); WriteU16(2);
    while (binary.Length % 4 != 0) binary.WriteByte(0);
    WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(1); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(0); WriteFloat(1);
    WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(1); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(0); WriteFloat(1);
    WriteFloat(0); WriteFloat(1);
    WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0);
    for (int i = 0; i < 3; i++)
    {
        WriteU16(1); WriteU16(0); WriteU16(0); WriteU16(0);
    }
    for (int i = 0; i < 3; i++)
    {
        WriteFloat(0.25f); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    }
    for (int i = 0; i < 3; i++) { WriteFloat(0); WriteFloat(0); WriteFloat(1); }
    for (int i = 0; i < 3; i++) { WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(1); }
    if (uvComponentType == 5126)
    {
        WriteFloat(0); WriteFloat(0); WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(1);
    }
    else if (uvComponentType == 5123)
    {
        WriteU16(0); WriteU16(0); WriteU16(65535); WriteU16(0); WriteU16(0); WriteU16(65535);
    }
    else if (uvComponentType == 5121)
    {
        binary.WriteByte(0); binary.WriteByte(0);
        binary.WriteByte(255); binary.WriteByte(0);
        binary.WriteByte(0); binary.WriteByte(255);
    }
    else throw new InvalidDataException("Unsupported UV fixture component type.");
    while (binary.Length % 4 != 0) binary.WriteByte(0);
    int imageOffset = checked((int)binary.Position);
    byte[] imagePayload = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j7ZkAAAAASUVORK5CYII=");
    binary.Write(imagePayload);
    byte[] bin = binary.ToArray();

    var attributes = new Dictionary<string, int>
    {
        ["POSITION"] = 0, ["JOINTS_0"] = 1, ["WEIGHTS_0"] = 2,
        ["JOINTS_1"] = 7, ["WEIGHTS_1"] = 8,
        ["NORMAL"] = 9, ["TANGENT"] = 10, ["TEXCOORD_0"] = 11
    };
    if (incompleteSecondSet) attributes.Remove("WEIGHTS_1");

    var primitiveDefinition = new Dictionary<string, object>
    {
        ["attributes"] = attributes,
        ["indices"] = 3
    };
    if (!omitMaterialIndex) primitiveDefinition["material"] = invalidMaterialIndex ? 1 : 0;

    var jsonObject = new
    {
        asset = new { version = "2.0" },
        buffers = new[] { new { byteLength = bin.Length } },
        bufferViews = new object[]
        {
            new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = interleavedPositions ? 48 : 36, ["byteStride"] = invalidByteStride ? 6 : interleavedPositions ? 16 : 12 },
            new { buffer = 0, byteOffset = interleavedPositions ? 48 : 36, byteLength = 24 },
            new { buffer = 0, byteOffset = interleavedPositions ? 72 : 60, byteLength = 48 },
            new { buffer = 0, byteOffset = interleavedPositions ? 120 : 108, byteLength = 6 },
            new { buffer = 0, byteOffset = interleavedPositions ? 128 : 116, byteLength = 128 },
            new { buffer = 0, byteOffset = interleavedPositions ? 256 : 244, byteLength = 8 },
            new { buffer = 0, byteOffset = interleavedPositions ? 264 : 252, byteLength = 24 },
            new { buffer = 0, byteOffset = interleavedPositions ? 288 : 276, byteLength = 24 },
            new { buffer = 0, byteOffset = interleavedPositions ? 312 : 300, byteLength = 48 },
            new { buffer = 0, byteOffset = interleavedPositions ? 360 : 348, byteLength = 36 },
            new { buffer = 0, byteOffset = interleavedPositions ? 396 : 384, byteLength = 48 },
            new { buffer = 0, byteOffset = interleavedPositions ? 444 : 432, byteLength = uvComponentType == 5126 ? 24 : uvComponentType == 5123 ? 12 : 6 },
            new { buffer = 0, byteOffset = imageOffset, byteLength = imagePayload.Length }
        },
        accessors = new object[]
        {
            new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
            new { bufferView = 1, componentType = 5123, count = 3, type = "VEC4" },
            new { bufferView = 2, componentType = 5126, count = 3, type = "VEC4" },
            new Dictionary<string, object> { ["bufferView"] = 3, ["componentType"] = 5123, ["count"] = 3, ["type"] = "SCALAR", ["normalized"] = normalizedIndices },
            new { bufferView = 4, componentType = 5126, count = 2, type = "MAT4" },
            new { bufferView = 5, componentType = 5126, count = 2, type = "SCALAR" },
            new { bufferView = 6, componentType = 5126, count = 2, type = "VEC3" },
            new { bufferView = 7, componentType = 5123, count = 3, type = "VEC4" },
            new { bufferView = 8, componentType = 5126, count = 3, type = "VEC4" },
            new { bufferView = 9, componentType = 5126, count = 3, type = "VEC3" },
            new { bufferView = 10, componentType = 5126, count = 3, type = "VEC4" },
            new { bufferView = 11, componentType = uvComponentType, normalized = uvComponentType != 5126, count = 3, type = "VEC2" }
        },
        meshes = new[]
        {
            new { primitives = new[] { primitiveDefinition } }
        },
        materials = new[] { new { name = "skin-test-material", pbrMetallicRoughness = new { metallicFactor = 0.2, roughnessFactor = 0.8, baseColorTexture = new { index = 0 } } } },
        images = new[] { new { bufferView = 12, mimeType = "image/png" } },
        textures = new[] { new { source = 0 } },
        nodes = new object[]
        {
            new { mesh = 0, skin = 0 },
            new { name = "root", children = new[] { 2 } },
            new { name = "child" }
        },
        skins = new[] { new { joints = new[] { 1, 2 }, inverseBindMatrices = 4 } },
        animations = new[]
        {
            new
            {
                name = "root-motion",
                samplers = new[] { new { input = 5, output = 6, interpolation = stepAnimation ? "STEP" : "LINEAR" } },
                channels = new[]
                {
                    new { sampler = 0, target = new { node = 2, path = "translation" } }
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
}
