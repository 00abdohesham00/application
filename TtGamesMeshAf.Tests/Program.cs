using System.Buffers.Binary;
using System.IO;
using PortingStudio.Services;

int passed = 0;
int failed = 0;

void Check(string name, Action test)
{
    try
    {
        test();
        passed++;
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}");
    }
}

void Expect<TException>(Action action) where TException : Exception
{
    try { action(); }
    catch (TException) { return; }
    throw new Exception($"Expected {typeof(TException).Name}.");
}

byte[] MakeSource(bool bigEndian, out TtGamesDx11MeshAfSummary dxSummary,
    out TtGamesNxgMeshAfSummary nxgSummary)
{
    const int vertexOffset = 4;
    const int indexOffset = 40;
    const int stride = 16;
    var source = new byte[64];

    WriteFloat(source.AsSpan(vertexOffset + 4, 4), 1.25f, bigEndian);
    WriteFloat(source.AsSpan(vertexOffset + 8, 4), -2.5f, bigEndian);
    WriteFloat(source.AsSpan(vertexOffset + 12, 4), 3.75f, bigEndian);
    WriteFloat(source.AsSpan(vertexOffset + stride + 4, 4), 4.5f, bigEndian);
    WriteFloat(source.AsSpan(vertexOffset + stride + 8, 4), 5.5f, bigEndian);
    WriteFloat(source.AsSpan(vertexOffset + stride + 12, 4), 6.5f, bigEndian);

    ushort[] values = [7, 0xFFFF, 1, 9];
    for (int i = 0; i < values.Length; i++)
    {
        if (bigEndian)
            BinaryPrimitives.WriteUInt16BigEndian(source.AsSpan(indexOffset + i * 2, 2), values[i]);
        else
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(indexOffset + i * 2, 2), values[i]);
    }

    var attributes = new[] { new TtGamesMeshAfVertexAttribute(0, 3, 4, 12) };
    var dxVertex = new TtGamesDx11MeshAfVertexList(10, 2, stride, vertexOffset, 2 * stride, attributes);
    var dxIndex = new TtGamesDx11MeshAfIndexList(20, 4, indexOffset, 8);
    var dxPart = new TtGamesDx11MeshAfPart(0, 0, new[] { 10 }, 20, 1, 2, 0, 2, 0, 0, 0, 0, 0);
    dxSummary = new TtGamesDx11MeshAfSummary(0, 0xAF, 1,
        new[] { dxVertex }, new[] { dxIndex }, new[] { dxPart }, 5, 5, 64, Array.Empty<string>());

    var nxVertex = new TtGamesNxgMeshAfVertexList(10, 2, stride, vertexOffset, 2 * stride, attributes);
    var nxIndex = new TtGamesNxgMeshAfIndexList(20, 4, indexOffset, 8);
    var nxReference = new TtGamesNxgMeshAfVertexListReference(10, 0, 0);
    var nxPart = new TtGamesNxgMeshAfPart(0, 0, new[] { nxReference }, 20, 1, 2, 0, 2, 0, 0, 0, 0, 0);
    nxgSummary = new TtGamesNxgMeshAfSummary(0, 0xAF, 1,
        new[] { nxVertex }, new[] { nxIndex }, new[] { nxPart }, 5, 5, 64, Array.Empty<string>());
    return source;
}

void WriteFloat(Span<byte> destination, float value, bool bigEndian)
{
    int bits = BitConverter.SingleToInt32Bits(value);
    if (bigEndian) BinaryPrimitives.WriteInt32BigEndian(destination, bits);
    else BinaryPrimitives.WriteInt32LittleEndian(destination, bits);
}

byte[] little = MakeSource(false, out var dx, out var unusedNx);
byte[] big = MakeSource(true, out var unusedDx, out var nx);

Check("DX11 position decoder honors little-endian vec3float and descriptor byte offset", () =>
{
    var decoded = TtGamesMeshAfPositionDecoder.DecodeDx11(little, dx.VertexLists[0]);
    if (decoded.Positions.Count != 2 ||
        decoded.Positions[0] != new System.Numerics.Vector3(1.25f, -2.5f, 3.75f) ||
        decoded.Positions[1] != new System.Numerics.Vector3(4.5f, 5.5f, 6.5f))
        throw new Exception("Decoded DX11 positions did not match the fixture.");
});

Check("NXG position decoder honors big-endian vec3float", () =>
{
    var decoded = TtGamesMeshAfPositionDecoder.DecodeNxg(big, nx.VertexLists[0]);
    if (decoded.Positions[0] != new System.Numerics.Vector3(1.25f, -2.5f, 3.75f))
        throw new Exception("Decoded NXG position did not match the fixture.");
});

Check("DX11 part candidate preserves the declared raw index window", () =>
{
    var candidate = TtGamesMeshAfPartDataCandidateBuilder.BuildDx11(little, dx, dx.Parts[0]);
    if (!candidate.RawIndices.SequenceEqual(new ushort[] { 0xFFFF, 1 }) ||
        candidate.FirstIndex != 1 || candidate.IndexBaseConvention != "unresolved" ||
        candidate.PrimitiveTopology != "unresolved")
        throw new Exception("DX11 candidate changed index values or invented geometry semantics.");
});

Check("NXG part candidate preserves big-endian raw index values", () =>
{
    var candidate = TtGamesMeshAfPartDataCandidateBuilder.BuildNxg(big, nx, nx.Parts[0]);
    if (!candidate.RawIndices.SequenceEqual(new ushort[] { 0xFFFF, 1 }) ||
        candidate.ByteOrder != "big" || candidate.IndexBaseConvention != "unresolved")
        throw new Exception("NXG candidate did not preserve its raw index window.");
});

Check("position decoder rejects payload length inconsistent with vertex count and stride", () =>
{
    var invalid = dx.VertexLists[0] with { DataLength = 31 };
    Expect<InvalidDataException>(() => TtGamesMeshAfPositionDecoder.DecodeDx11(little, invalid));
});

Check("position decoder rejects a part window outside its vertex list", () =>
    Expect<InvalidDataException>(() =>
        TtGamesMeshAfPositionDecoder.DecodeDx11PartWindow(
            little, dx.VertexLists[0], 0, 1, 2)));

Check("position decoder rejects non-finite coordinates", () =>
{
    byte[] invalid = (byte[])little.Clone();
    BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(8, 4), BitConverter.SingleToInt32Bits(float.NaN));
    Expect<InvalidDataException>(() => TtGamesMeshAfPositionDecoder.DecodeDx11(invalid, dx.VertexLists[0]));
});

Check("position decoder honors pre-cancellation", () =>
    Expect<OperationCanceledException>(() =>
        TtGamesMeshAfPositionDecoder.DecodeDx11(little, dx.VertexLists[0], new CancellationToken(true))));

Check("index decoder rejects a part window beyond the referenced list", () =>
{
    var invalidPart = dx.Parts[0] with { IndexOffset = 3, IndexCount = 2 };
    Expect<InvalidDataException>(() =>
        TtGamesMeshAfIndexDecoder.DecodeDx11PartWindow(little, dx, invalidPart));
});

Check("index decoder rejects a truncated payload", () =>
{
    var invalid = dx.IndexLists[0] with { DataLength = 7 };
    Expect<InvalidDataException>(() => TtGamesMeshAfIndexDecoder.DecodeDx11(little, invalid));
});

Check("candidate builder rejects multiple position streams instead of guessing", () =>
{
    var duplicated = dx.VertexLists[0] with
    {
        Attributes = new[]
        {
            new TtGamesMeshAfVertexAttribute(0, 3, 4, 12),
            new TtGamesMeshAfVertexAttribute(0, 3, 4, 12)
        }
    };
    var summary = dx with { VertexLists = new[] { duplicated } };
    Expect<InvalidDataException>(() =>
        TtGamesMeshAfPartDataCandidateBuilder.BuildDx11(little, summary, summary.Parts[0]));
});

Console.WriteLine($"TT Games MESH 0xAF focused checks: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
