using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using PortingStudio.Core;
using PortingStudio.Services;
using System.Text.Json;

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


void WriteU32BigEndian(Stream stream, uint value)
{
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    stream.Write(bytes);
}

void WriteU16BigEndian(Stream stream, ushort value)
{
    Span<byte> bytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
    stream.Write(bytes);
}

byte[] MakeDx11ReaderFixture(out int reservedFieldOffset, out long vertexPayloadOffset, out long indexPayloadOffset)
{
    using var stream = new MemoryStream();
    stream.Write("HSEM"u8);
    WriteU32BigEndian(stream, 0xAF);
    WriteU32BigEndian(stream, 1); // one part
    WriteU32BigEndian(stream, 0); // unknown leading word
    WriteU32BigEndian(stream, 1); // one vertex-list slot
    stream.Write(new byte[8]);    // new vertex-list preamble
    WriteU32BigEndian(stream, 2); // vertex count
    stream.Write(new byte[12]);   // vertex-list body prefix
    WriteU32BigEndian(stream, 1); // one attribute
    stream.WriteByte(0);          // position semantic
    stream.WriteByte(3);          // vec3float type
    stream.WriteByte(0);          // packed offset
    stream.Write(new byte[6]);    // descriptor trailer
    vertexPayloadOffset = stream.Position;
    stream.Write(new byte[24]);   // two packed vec3float vertices
    stream.Write(new byte[4]);    // new vertex-list trailer
    WriteU32BigEndian(stream, 0); // unknown before index-list slot
    WriteU32BigEndian(stream, 0); // index-list unknown word 0
    WriteU32BigEndian(stream, 0); // index-list unknown word 1
    WriteU32BigEndian(stream, 2); // index count
    WriteU32BigEndian(stream, 0); // index payload preamble
    indexPayloadOffset = stream.Position;
    stream.Write(new byte[] { 0, 0, 1, 0 }); // raw index bytes
    WriteU32BigEndian(stream, 0); // first index
    WriteU32BigEndian(stream, 2); // draw index count
    WriteU32BigEndian(stream, 0); // first vertex
    reservedFieldOffset = checked((int)stream.Position);
    WriteU16BigEndian(stream, 0); // required zero
    WriteU32BigEndian(stream, 2); // draw vertex count
    WriteU32BigEndian(stream, 0); // unknown before byte region
    WriteU32BigEndian(stream, 0); // byte-region length
    WriteU32BigEndian(stream, 0); // no relative-position region
    WriteU32BigEndian(stream, 0); // absent relative-position trailer
    stream.Write(new byte[36]);   // fixed trailing region
    return stream.ToArray();
}


byte[] MakeNxgReaderFixture(out int reservedFieldOffset, out long vertexPayloadOffset, out long indexPayloadOffset)
{
    using var stream = new MemoryStream();
    stream.Write("HSEM"u8);
    WriteU32BigEndian(stream, 0xAF);
    WriteU32BigEndian(stream, 1);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 1);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 2);
    WriteU32BigEndian(stream, 1);
    stream.WriteByte(0);
    stream.WriteByte(3);
    stream.WriteByte(0);
    vertexPayloadOffset = stream.Position;
    stream.Write(new byte[24]);
    WriteU32BigEndian(stream, 12);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 2);
    WriteU32BigEndian(stream, 0);
    indexPayloadOffset = stream.Position;
    stream.Write(new byte[] { 0, 0, 0, 1 });
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 2);
    WriteU32BigEndian(stream, 0);
    reservedFieldOffset = checked((int)stream.Position);
    WriteU16BigEndian(stream, 0);
    WriteU32BigEndian(stream, 1);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0);
    stream.Write(new byte[36]);
    return stream.ToArray();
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

byte[] dxReaderFixture = MakeDx11ReaderFixture(
    out int dxReservedOffset, out long dxVertexPayloadOffset, out long dxIndexPayloadOffset);

Check("DX11 MESH 0xAF structural reader parses a bounded one-part fixture", () =>
{
    var summary = new TtGamesDx11MeshAfReader().Read(dxReaderFixture, 0);
    if (summary.Version != 0xAF || summary.PartCount != 1 ||
        summary.VertexLists.Count != 1 || summary.IndexLists.Count != 1 ||
        summary.Parts.Count != 1 ||
        summary.VertexLists[0].Id != 5 || summary.VertexLists[0].VertexCount != 2 ||
        summary.VertexLists[0].Stride != 12 ||
        summary.VertexLists[0].DataOffset != dxVertexPayloadOffset ||
        summary.VertexLists[0].DataLength != 24 ||
        summary.IndexLists[0].Id != 6 || summary.IndexLists[0].IndexCount != 2 ||
        summary.IndexLists[0].DataOffset != dxIndexPayloadOffset ||
        summary.Parts[0].IndexListId != 6 || summary.Parts[0].IndexCount != 2 ||
        summary.Parts[0].VertexCount != 2 || summary.ParsedEndOffset != dxReaderFixture.Length)
        throw new Exception("DX11 MESH 0xAF parsed summary did not match the bounded fixture.");
});

Check("DX11 MESH 0xAF reader rejects an unsupported version", () =>
{
    byte[] invalid = (byte[])dxReaderFixture.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(4, 4), 0xAE);
    Expect<NotSupportedException>(() => new TtGamesDx11MeshAfReader().Read(invalid, 0));
});

Check("DX11 MESH 0xAF reader rejects a truncated trailing record", () =>
{
    byte[] truncated = dxReaderFixture[..^1];
    Expect<InvalidDataException>(() => new TtGamesDx11MeshAfReader().Read(truncated, 0));
});

Check("DX11 MESH 0xAF reader rejects a nonzero reserved part field", () =>
{
    byte[] invalid = (byte[])dxReaderFixture.Clone();
    BinaryPrimitives.WriteUInt16BigEndian(invalid.AsSpan(dxReservedOffset, 2), 1);
    Expect<InvalidDataException>(() => new TtGamesDx11MeshAfReader().Read(invalid, 0));
});


byte[] nxgReaderFixture = MakeNxgReaderFixture(
    out int nxgReservedOffset, out long nxgVertexPayloadOffset, out long nxgIndexPayloadOffset);

Check("NXG MESH 0xAF structural reader parses bounded layout and per-stream byte offset", () =>
{
    var summary = new TtGamesNxgMeshAfReader().Read(nxgReaderFixture, 0);
    TtGamesNxgMeshAfVertexListReference reference = summary.Parts[0].VertexLists[0];
    if (summary.Version != 0xAF || summary.PartCount != 1 ||
        summary.VertexLists.Count != 1 || summary.IndexLists.Count != 1 ||
        summary.VertexLists[0].Id != 5 || summary.VertexLists[0].VertexCount != 2 ||
        summary.VertexLists[0].Stride != 12 ||
        summary.VertexLists[0].DataOffset != nxgVertexPayloadOffset ||
        summary.IndexLists[0].Id != 6 || summary.IndexLists[0].IndexCount != 2 ||
        summary.IndexLists[0].DataOffset != nxgIndexPayloadOffset ||
        reference.Id != 5 || reference.RawByteOffset != 12 ||
        reference.EffectiveVertexOffset != 1 ||
        summary.Parts[0].VertexCount != 1 ||
        summary.ParsedEndOffset != nxgReaderFixture.Length)
        throw new Exception("NXG MESH 0xAF parsed summary did not preserve the per-stream byte offset.");
});

Check("NXG MESH 0xAF reader rejects a truncated trailing record", () =>
{
    byte[] truncated = nxgReaderFixture[..^1];
    Expect<InvalidDataException>(() => new TtGamesNxgMeshAfReader().Read(truncated, 0));
});

Check("NXG MESH 0xAF reader rejects a nonzero reserved part field", () =>
{
    byte[] invalid = (byte[])nxgReaderFixture.Clone();
    BinaryPrimitives.WriteUInt16BigEndian(invalid.AsSpan(nxgReservedOffset, 2), 1);
    Expect<InvalidDataException>(() => new TtGamesNxgMeshAfReader().Read(invalid, 0));
});

Check("NXG MESH 0xAF reader honors pre-cancellation", () =>
    Expect<OperationCanceledException>(() =>
        new TtGamesNxgMeshAfReader().Read(nxgReaderFixture, 0,
            cancellationToken: new CancellationToken(true))));

Check("DX11 MESH 0xAF reader honors pre-cancellation", () =>
    Expect<OperationCanceledException>(() =>
        new TtGamesDx11MeshAfReader().Read(dxReaderFixture, 0,
            cancellationToken: new CancellationToken(true))));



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

Check("MESH index stream decoder preserves DX11 little-endian and NXG big-endian part windows", () =>
{
    using var littleStream = new MemoryStream(little, writable: false);
    using var bigStream = new MemoryStream(big, writable: false);
    var dxWindow = TtGamesMeshAfIndexDecoder.DecodeDx11PartWindow(
        littleStream, little.Length, dx, dx.Parts[0]);
    var nxWindow = TtGamesMeshAfIndexDecoder.DecodeNxgPartWindow(
        bigStream, big.Length, nx, nx.Parts[0]);
    if (!dxWindow.RawIndices.SequenceEqual(new ushort[] { 0xFFFF, 1 }) ||
        !nxWindow.RawIndices.SequenceEqual(new ushort[] { 0xFFFF, 1 }) ||
        dxWindow.ByteOrder != "little" || nxWindow.ByteOrder != "big")
        throw new Exception("Stream index decoder did not preserve the DX11/NXG part-window values.");
});

Check("MESH index stream decoder honors cancellation", () =>
{
    using var stream = new MemoryStream(little, writable: false);
    Expect<OperationCanceledException>(() =>
        TtGamesMeshAfIndexDecoder.DecodeDx11PartWindow(
            stream, little.Length, dx, dx.Parts[0], new CancellationToken(true)));
});

Check("triangle candidate OBJ exporter preserves both index-base hypotheses as separate objects", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "triangle-candidate.ghg");
        string outputPath = Path.Combine(directory, "triangle-candidate.obj");
        byte[] sourceBytes = new byte[128];
        float[][] positions =
        [
            [0, 0, 0], [1, 0, 0], [0, 1, 0], [1, 1, 0], [2, 1, 0]
        ];
        for (int vertex = 0; vertex < positions.Length; vertex++)
        {
            for (int component = 0; component < 3; component++)
                WriteFloat(sourceBytes.AsSpan(8 + vertex * 12 + component * 4, 4),
                    positions[vertex][component], bigEndian: false);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(sourceBytes.AsSpan(80, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(sourceBytes.AsSpan(82, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(sourceBytes.AsSpan(84, 2), 3);
        File.WriteAllBytes(sourcePath, sourceBytes);

        var attributes = new[] { new TtGamesMeshAfVertexAttribute(0, 3, 0, 12) };
        var vertexList = new TtGamesDx11MeshAfVertexList(1, 5, 12, 8, 60, attributes);
        var indexList = new TtGamesDx11MeshAfIndexList(2, 3, 80, 6);
        var part = new TtGamesDx11MeshAfPart(
            0, 0, new[] { 1 }, 2, 0, 3, 1, 4, 0, 0, 0, 0, 0);
        var summary = new TtGamesDx11MeshAfSummary(
            0, 0xAF, 1, new[] { vertexList }, new[] { indexList },
            new[] { part }, 5, 5, sourceBytes.Length, Array.Empty<string>());
        var inventory = MakeInventory(sourcePath, sourceBytes, summary);

        var result = TtGamesMeshAfTriangleCandidateObjExporter.Export(
            sourcePath, inventory, outputPath);
        string obj = File.ReadAllText(outputPath);
        bool sourceHashMatches = result.SourceSha256.Equals(
            inventory.SourceSha256, StringComparison.OrdinalIgnoreCase);
        bool sourceHashComment = obj.Contains(
            "# Source SHA-256: " + inventory.SourceSha256, StringComparison.Ordinal);
        bool hasSourcePosition = obj.Contains("v 1 0 0", StringComparison.Ordinal);
        bool hasNormals = obj.Split((char)10).Any(
            line => line.StartsWith("vn ", StringComparison.Ordinal));
        bool hasTexCoords = obj.Split((char)10).Any(
            line => line.StartsWith("vt ", StringComparison.Ordinal));
        bool hasPartLocal = obj.Contains("IndexBaseHypothesis=part-local", StringComparison.Ordinal);
        bool hasSourceWindow = obj.Contains("IndexBaseHypothesis=source-vertex-window", StringComparison.Ordinal);
        bool hasLocalFace = obj.Contains("f 2 3 4", StringComparison.Ordinal);
        bool hasSourceWindowFace = obj.Contains("f 5 6 7", StringComparison.Ordinal);
        bool hasTriangleAssumption = obj.Contains("TopologyAssumption=triangle-list-assumption", StringComparison.Ordinal);
        string[] vertexLines = obj.Split((char)10).Where(line =>
            line.StartsWith("v ", StringComparison.Ordinal)).ToArray();
        string[] faceLines = obj.Split((char)10).Where(line =>
            line.StartsWith("f ", StringComparison.Ordinal)).ToArray();
        bool validVertexRecords = vertexLines.Length == 8 && vertexLines.All(line =>
            line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == 4);
        bool validFaceRecords = faceLines.Length == 2 && faceLines.All(line =>
        {
            string[] values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return values.Length == 4 &&
                values.Skip(1).All(value =>
                    int.TryParse(value.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index) &&
                    index >= 1 && index <= vertexLines.Length);
        });
        if (result.CandidatePartCount != 1 || result.InterpretationCount != 2 ||
            result.VertexCount != 8 || result.TriangleCount != 2 ||
            !sourceHashMatches || !sourceHashComment || !hasSourcePosition ||
            hasNormals || hasTexCoords || !hasPartLocal || !hasSourceWindow ||
            !hasLocalFace || !hasSourceWindowFace || !hasTriangleAssumption ||
            !validVertexRecords || !validFaceRecords)
            throw new Exception(
                $"Triangle candidate OBJ assertions failed: sourceHashMatches={sourceHashMatches}, " +
                $"sourceHashComment={sourceHashComment}, hasSourcePosition={hasSourcePosition}, " +
                $"hasNormals={hasNormals}, hasTexCoords={hasTexCoords}, hasPartLocal={hasPartLocal}, " +
                $"hasSourceWindow={hasSourceWindow}, hasLocalFace={hasLocalFace}, " +
                $"hasSourceWindowFace={hasSourceWindowFace}, hasTriangleAssumption={hasTriangleAssumption}, " +
                $"validVertexRecords={validVertexRecords}, validFaceRecords={validFaceRecords}, " +
                $"parts={result.CandidatePartCount}, interpretations={result.InterpretationCount}, " +
                $"vertices={result.VertexCount}, triangles={result.TriangleCount}.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("triangle candidate OBJ exporter preserves NXG big-endian indices and per-stream vertex offset", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nxg-triangle-candidate.gsc");
        string outputPath = Path.Combine(directory, "nxg-triangle-candidate.obj");
        byte[] sourceBytes = new byte[128];
        float[][] positions =
        [
            [0, 0, 0], [1, 0, 0], [0, 1, 0], [1, 1, 0], [2, 1, 0]
        ];
        for (int vertex = 0; vertex < positions.Length; vertex++)
        {
            for (int component = 0; component < 3; component++)
                WriteFloat(sourceBytes.AsSpan(8 + vertex * 12 + component * 4, 4),
                    positions[vertex][component], bigEndian: true);
        }
        BinaryPrimitives.WriteUInt16BigEndian(sourceBytes.AsSpan(80, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(sourceBytes.AsSpan(82, 2), 2);
        BinaryPrimitives.WriteUInt16BigEndian(sourceBytes.AsSpan(84, 2), 3);
        File.WriteAllBytes(sourcePath, sourceBytes);

        var attributes = new[] { new TtGamesMeshAfVertexAttribute(0, 3, 0, 12) };
        var vertexList = new TtGamesNxgMeshAfVertexList(1, 5, 12, 8, 60, attributes);
        var vertexReference = new TtGamesNxgMeshAfVertexListReference(1, 12, 1);
        var indexList = new TtGamesNxgMeshAfIndexList(2, 3, 80, 6);
        var part = new TtGamesNxgMeshAfPart(
            0, 0, new[] { vertexReference }, 2, 0, 3, 1, 4, 0, 0, 0, 0, 0);
        var summary = new TtGamesNxgMeshAfSummary(
            0, 0xAF, 1, new[] { vertexList }, new[] { indexList },
            new[] { part }, 5, 5, sourceBytes.Length, Array.Empty<string>());
        var inventory = MakeInventory(sourcePath, sourceBytes, nxSummary: summary);

        var result = TtGamesMeshAfTriangleCandidateObjExporter.Export(
            sourcePath, inventory, outputPath);
        string obj = File.ReadAllText(outputPath);
        if (result.CandidatePartCount != 1 || result.InterpretationCount != 2 ||
            result.VertexCount != 8 || result.TriangleCount != 2 ||
            !obj.Contains("o NXGMESHAF_0_part_00000_part-local", StringComparison.Ordinal) ||
            !obj.Contains("IndexBaseHypothesis=source-vertex-window", StringComparison.Ordinal) ||
            !obj.Contains("f 2 3 4", StringComparison.Ordinal) ||
            !obj.Contains("f 5 6 7", StringComparison.Ordinal))
            throw new Exception("NXG triangle candidate export did not preserve big-endian indices and its per-stream vertex window.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("triangle candidate OBJ exporter withholds restart-containing faces without publishing output", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "restart-candidate.ghg");
        string outputPath = Path.Combine(directory, "restart-candidate.obj");
        byte[] sourceBytes = new byte[128];
        BinaryPrimitives.WriteUInt16LittleEndian(sourceBytes.AsSpan(80, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(sourceBytes.AsSpan(82, 2), 0xFFFF);
        BinaryPrimitives.WriteUInt16LittleEndian(sourceBytes.AsSpan(84, 2), 3);
        File.WriteAllBytes(sourcePath, sourceBytes);
        var attributes = new[] { new TtGamesMeshAfVertexAttribute(0, 3, 0, 12) };
        var vertexList = new TtGamesDx11MeshAfVertexList(1, 5, 12, 8, 60, attributes);
        var indexList = new TtGamesDx11MeshAfIndexList(2, 3, 80, 6);
        var part = new TtGamesDx11MeshAfPart(
            0, 0, new[] { 1 }, 2, 0, 3, 1, 4, 0, 0, 0, 0, 0);
        var summary = new TtGamesDx11MeshAfSummary(
            0, 0xAF, 1, new[] { vertexList }, new[] { indexList },
            new[] { part }, 5, 5, sourceBytes.Length, Array.Empty<string>());
        var inventory = MakeInventory(sourcePath, sourceBytes, summary);
        Expect<InvalidOperationException>(() =>
            TtGamesMeshAfTriangleCandidateObjExporter.Export(
                sourcePath, inventory, outputPath));
        if (File.Exists(outputPath) || Directory.GetFiles(directory, "*.tmp").Length != 0)
            throw new Exception("Restart-containing candidate published a partial OBJ or left a temporary file.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("triangle candidate OBJ exporter honors pre-cancellation", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "cancel-candidate.ghg");
        byte[] sourceBytes = new byte[128];
        File.WriteAllBytes(sourcePath, sourceBytes);
        var inventory = MakeInventory(sourcePath, sourceBytes, dx);
        Expect<OperationCanceledException>(() =>
            TtGamesMeshAfTriangleCandidateObjExporter.Export(
                sourcePath, inventory, Path.Combine(directory, "cancel.obj"),
                new CancellationToken(true)));
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("triangle candidate builder preserves competing part-local and source-window mappings", () =>
{
    var candidate = new TtGamesMeshAfPartDataCandidate(
        "fixture", 7, 10, 20, 1, 4,
        new[]
        {
            new System.Numerics.Vector3(0, 0, 0),
            new System.Numerics.Vector3(1, 0, 0),
            new System.Numerics.Vector3(0, 1, 0),
            new System.Numerics.Vector3(1, 1, 0)
        },
        0, 3, new ushort[] { 1, 2, 3 }, "little",
        "unresolved", "unresolved", "unknown", Array.Empty<string>());
    var result = TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(candidate);
    if (result.TopologyAssumption != "triangle-list-assumption" ||
        result.TriangleCount != 1 || result.Interpretations.Count != 2 ||
        result.Interpretations[0].IndexBaseConvention != "part-local" ||
        !result.Interpretations[0].LocalVertexIndices.SequenceEqual(new[] { 1, 2, 3 }) ||
        result.Interpretations[1].IndexBaseConvention != "source-vertex-window" ||
        !result.Interpretations[1].LocalVertexIndices.SequenceEqual(new[] { 0, 1, 2 }))
        throw new Exception("Competing triangle index-base mappings were not kept separate.");
});

Check("triangle candidate builder reports part-local-only mapping", () =>
{
    var candidate = new TtGamesMeshAfPartDataCandidate(
        "fixture", 0, 1, 2, 10, 3,
        new[]
        {
            new System.Numerics.Vector3(0, 0, 0),
            new System.Numerics.Vector3(1, 0, 0),
            new System.Numerics.Vector3(0, 1, 0)
        },
        0, 3, new ushort[] { 0, 1, 2 }, "little",
        "unresolved", "unresolved", "unknown", Array.Empty<string>());
    var result = TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(candidate);
    if (result.Interpretations.Count != 1 ||
        result.Interpretations[0].IndexBaseConvention != "part-local" ||
        !result.Interpretations[0].LocalVertexIndices.SequenceEqual(new[] { 0, 1, 2 }))
        throw new Exception("Part-local-only triangle mapping was not retained.");
});

Check("triangle candidate builder reports source-window-only mapping", () =>
{
    var candidate = new TtGamesMeshAfPartDataCandidate(
        "fixture", 0, 1, 2, 10, 3,
        new[]
        {
            new System.Numerics.Vector3(0, 0, 0),
            new System.Numerics.Vector3(1, 0, 0),
            new System.Numerics.Vector3(0, 1, 0)
        },
        0, 3, new ushort[] { 10, 11, 12 }, "little",
        "unresolved", "unresolved", "unknown", Array.Empty<string>());
    var result = TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(candidate);
    if (result.Interpretations.Count != 1 ||
        result.Interpretations[0].IndexBaseConvention != "source-vertex-window" ||
        !result.Interpretations[0].LocalVertexIndices.SequenceEqual(new[] { 0, 1, 2 }))
        throw new Exception("Source-window-only triangle mapping was not retained.");
});

Check("triangle candidate builder withholds restart and non-triangle index windows", () =>
{
    var positions = new[]
    {
        new System.Numerics.Vector3(0, 0, 0),
        new System.Numerics.Vector3(1, 0, 0),
        new System.Numerics.Vector3(0, 1, 0)
    };
    TtGamesMeshAfPartDataCandidate MakeCandidate(ushort[] indices) =>
        new("fixture", 0, 1, 2, 0, 3, positions, 0,
            checked((uint)indices.Length), indices, "little",
            "unresolved", "unresolved", "unknown", Array.Empty<string>());

    var restart = TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(
        MakeCandidate(new ushort[] { 0, 1, 0xFFFF }));
    var nonTriangle = TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(
        MakeCandidate(new ushort[] { 0, 1, 2, 0 }));
    if (restart.Interpretations.Count != 0 ||
        !restart.Warnings.Any(warning => warning.Contains("0xFFFF", StringComparison.Ordinal)) ||
        nonTriangle.Interpretations.Count != 0 ||
        !nonTriangle.Warnings.Any(warning => warning.Contains("divisible by three", StringComparison.Ordinal)))
        throw new Exception("Unsafe restart or non-triangle index windows produced triangle candidates.");
});

Check("triangle candidate builder deduplicates equivalent zero-base mappings", () =>
{
    var candidate = new TtGamesMeshAfPartDataCandidate(
        "fixture", 0, 1, 2, 0, 3,
        new[]
        {
            new System.Numerics.Vector3(0, 0, 0),
            new System.Numerics.Vector3(1, 0, 0),
            new System.Numerics.Vector3(0, 1, 0)
        },
        0, 3, new ushort[] { 0, 1, 2 }, "little",
        "unresolved", "unresolved", "unknown", Array.Empty<string>());
    var result = TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(candidate);
    if (result.Interpretations.Count != 1 ||
        result.Interpretations[0].IndexBaseConvention != "equivalent-part-local-and-source-window" ||
        !result.Interpretations[0].LocalVertexIndices.SequenceEqual(new[] { 0, 1, 2 }))
        throw new Exception("Equivalent zero-base interpretations were not deduplicated.");
});

Check("triangle candidate builder withholds indices outside both vertex windows", () =>
{
    var candidate = new TtGamesMeshAfPartDataCandidate(
        "fixture", 0, 1, 2, 10, 3,
        new[]
        {
            new System.Numerics.Vector3(0, 0, 0),
            new System.Numerics.Vector3(1, 0, 0),
            new System.Numerics.Vector3(0, 1, 0)
        },
        0, 3, new ushort[] { 5, 6, 7 }, "little",
        "unresolved", "unresolved", "unknown", Array.Empty<string>());
    var result = TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(candidate);
    if (result.Interpretations.Count != 0 || result.Warnings.Count == 0)
        throw new Exception("Indices outside both candidate vertex windows were accepted.");
});

Check("triangle candidate builder honors pre-cancellation", () =>
{
    var candidate = new TtGamesMeshAfPartDataCandidate(
        "fixture", 0, 1, 2, 0, 3,
        new[]
        {
            new System.Numerics.Vector3(0, 0, 0),
            new System.Numerics.Vector3(1, 0, 0),
            new System.Numerics.Vector3(0, 1, 0)
        },
        0, 3, new ushort[] { 0, 1, 2 }, "little",
        "unresolved", "unresolved", "unknown", Array.Empty<string>());
    Expect<OperationCanceledException>(() =>
        TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(
            candidate, new CancellationToken(true)));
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


string MakeTempDirectory()
{
    string directory = Path.Combine(Path.GetTempPath(), "TtGamesMeshAf.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    return directory;
}

TtGamesGhGChunkInventory MakeInventory(string sourcePath, byte[] sourceBytes,
    TtGamesDx11MeshAfSummary? dxSummary = null, TtGamesNxgMeshAfSummary? nxSummary = null)
{
    return new TtGamesGhGChunkInventory(
        Path.GetFileName(sourcePath), sourceBytes.Length,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sourceBytes)),
        Array.Empty<long>(), Array.Empty<uint>(), Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
        Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<string>())
    {
        LegacyDx11MeshAfBlocks = dxSummary is null
            ? Array.Empty<TtGamesLegacyDx11MeshAfObservation>()
            : new[] { new TtGamesLegacyDx11MeshAfObservation(0, dxSummary, null) },
        NxgMeshAfBlocks = nxSummary is null
            ? Array.Empty<TtGamesNxgMeshAfObservation>()
            : new[] { new TtGamesNxgMeshAfObservation(0, nxSummary, null) }
    };
}

Check("index diagnostic report exports source-fingerprinted DX11 range evidence without asserting topology", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "fixture-index-diagnostics.json");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx);
        var result = TtGamesMeshAfIndexDiagnosticReportExporter.Export(
            sourcePath, inventory, outputPath);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(outputPath));
        JsonElement root = document.RootElement;
        JsonElement part = root.GetProperty("Parts")[0];
        JsonElement diagnostics = part.GetProperty("Diagnostics");
        if (result.PartCount != 1 || result.IndexValuesAnalyzed != 2 ||
            root.GetProperty("Schema").GetString() != "ttgames-mesh-index-diagnostics.v5" ||
            root.GetProperty("SourceSha256").GetString() != inventory.SourceSha256 ||
            part.GetProperty("Parser").GetString() != "LegacyDX11MESHAF" ||
            part.GetProperty("IndexPayloadOffset").GetInt64() != 42 ||
            part.GetProperty("SampleValues").GetArrayLength() != 2 ||
            part.GetProperty("SampleValues")[0].GetUInt16() != ushort.MaxValue ||
            part.GetProperty("SampleValues")[1].GetUInt16() != 1 ||
            diagnostics.GetProperty("PotentialRestartValueCount").GetUInt32() != 1 ||
            diagnostics.GetProperty("ValuesWithinPartLocalRange").GetUInt32() != 1 ||
            diagnostics.GetProperty("Interpretation").GetString() != "both-local-and-source-window-candidates" ||
            !root.GetProperty("Scope").GetString()!.Contains("Neither family establishes topology", StringComparison.Ordinal))
            throw new Exception("Index diagnostic JSON did not preserve the source fingerprint and bounded range evidence.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("index diagnostic report preserves NXG big-endian part-window evidence", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nxg-fixture.gsc");
        string outputPath = Path.Combine(directory, "nxg-index-diagnostics.json");
        File.WriteAllBytes(sourcePath, big);
        var inventory = MakeInventory(sourcePath, big, nxSummary: nx);
        var result = TtGamesMeshAfIndexDiagnosticReportExporter.Export(
            sourcePath, inventory, outputPath);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(outputPath));
        JsonElement part = document.RootElement.GetProperty("Parts")[0];
        if (result.PartCount != 1 || result.IndexValuesAnalyzed != 2 ||
            part.GetProperty("Parser").GetString() != "NXGMESHAF" ||
            part.GetProperty("ByteOrder").GetString() != "big" ||
            part.GetProperty("FirstVertex").GetUInt32() != 0 ||
            part.GetProperty("IndexPayloadOffset").GetInt64() != 42 ||
            part.GetProperty("Diagnostics").GetProperty("PotentialRestartValueCount").GetUInt32() != 1)
            throw new Exception("NXG index report did not preserve the big-endian part-window evidence.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("index diagnostic report includes NuRenderMesh width and byte-order hypotheses", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-report-fixture.ghg");
        string outputPath = Path.Combine(directory, "nure-index-diagnostics.json");
        byte[] reportFixture = MakeNuRenderMeshFixture(
            out _, out _, out long vertexPayloadOffset, out long indexPayloadOffset);
        File.WriteAllBytes(sourcePath, reportFixture);
        TtGamesNuRenderMeshBlockSummary block =
            new TtGamesNuRenderMeshBlockReader().Read(reportFixture, 4);
        var inventory = MakeInventory(sourcePath, reportFixture) with
        {
            NuRenderMeshBlocks = new[] { block }
        };
        var result = TtGamesMeshAfIndexDiagnosticReportExporter.Export(
            sourcePath, inventory, outputPath);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(outputPath));
        JsonElement root = document.RootElement;
        JsonElement meshBlock = root.GetProperty("NuRenderMeshBlocks")[0];
        JsonElement hypotheses = meshBlock.GetProperty("IndexInterpretations");
        JsonElement drawState = meshBlock.GetProperty("DrawState");
        JsonElement bigEndian16 = hypotheses.EnumerateArray().First(item =>
            item.GetProperty("ElementSize").GetInt32() == 2 &&
            item.GetProperty("ByteOrder").GetString() == "big-endian");
        JsonElement littleEndian16 = hypotheses.EnumerateArray().First(item =>
            item.GetProperty("ElementSize").GetInt32() == 2 &&
            item.GetProperty("ByteOrder").GetString() == "little-endian");
        JsonElement bigEndianSamples = bigEndian16.GetProperty("SampleValues");
        JsonElement littleEndianSamples = littleEndian16.GetProperty("SampleValues");
        if (bigEndianSamples.GetArrayLength() != 3 ||
            bigEndianSamples[0].GetUInt32() != 0 ||
            bigEndianSamples[1].GetUInt32() != 1 ||
            bigEndianSamples[2].GetUInt32() != 2 ||
            littleEndianSamples.GetArrayLength() != 3 ||
            littleEndianSamples[0].GetUInt32() != 0 ||
            littleEndianSamples[1].GetUInt32() != 256 ||
            littleEndianSamples[2].GetUInt32() != 512)
            throw new Exception("NuRenderMesh sample previews did not preserve the candidate byte-order distinction.");

        if (result.PartCount != 0 || result.IndexValuesAnalyzed != 0 ||
            result.NuRenderMeshHypothesisCount != 4 ||
            root.GetProperty("Schema").GetString() != "ttgames-mesh-index-diagnostics.v5" ||
            meshBlock.GetProperty("MarkerOffset").GetInt64() != 4 ||
            meshBlock.GetProperty("NonEmptyVertexBufferCount").GetInt32() != 1 ||
            meshBlock.GetProperty("NonEmptyIndexBufferCount").GetInt32() != 1 ||
            meshBlock.GetProperty("VertexBuffers").GetArrayLength() != 1 ||
            meshBlock.GetProperty("VertexBuffers")[0].GetProperty("DataOffset").GetInt64() != vertexPayloadOffset ||
            meshBlock.GetProperty("VertexBuffers")[0].GetProperty("Stride").GetInt32() != 12 ||
            meshBlock.GetProperty("IndexBuffers").GetArrayLength() != 1 ||
            meshBlock.GetProperty("IndexBuffers")[0].GetProperty("DataOffset").GetInt64() != indexPayloadOffset ||
            meshBlock.GetProperty("IndexBuffers")[0].GetProperty("DeclaredElementSize").GetUInt32() != 2 ||
            drawState.GetProperty("PrimitiveType").GetUInt16() != 4 ||
            drawState.GetProperty("IndexBufferCount").GetUInt32() != 3 ||
            drawState.GetProperty("VertexBufferUsedCount").GetUInt32() != 1 ||
            drawState.GetProperty("CentreExtents0").GetArrayLength() != 3 ||
            drawState.GetProperty("CentreExtents0")[0].GetSingle() != 0 ||
            drawState.GetProperty("CentreExtents1").GetArrayLength() != 3 ||
            drawState.GetProperty("CentreExtents1")[0].GetSingle() != 1 ||
            drawState.GetProperty("ParsedEndOffset").GetInt64() != block.ParsedEndOffset ||
            drawState.GetProperty("TrailingBytes").GetInt64() != block.TrailingBytes ||
            hypotheses.GetArrayLength() != 4 ||
            !hypotheses.EnumerateArray().Any(item =>
                item.GetProperty("ElementSize").GetInt32() == 2 &&
                item.GetProperty("ByteOrder").GetString() == "big-endian") ||
            !hypotheses.EnumerateArray().Any(item =>
                item.GetProperty("ElementSize").GetInt32() == 4 &&
                item.GetProperty("ByteOrder").GetString() == "little-endian") ||
            hypotheses.EnumerateArray().Where(item =>
                item.GetProperty("DecodedCount").GetUInt32() > 0).Any(item =>
                item.GetProperty("SampleValues").GetArrayLength() != 3))
            throw new Exception("NuRenderMesh index report did not preserve all four width/byte-order hypotheses.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("index diagnostic report preserves multi-buffer association warnings without inventing hypotheses", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        byte[] fixture = MakeNuRenderMeshFixture(
            out _, out _, out _, out long indexPayloadOffset);
        const int markerOffset = 4;
        int vertexArrayStart = markerOffset + 20;
        int endOfVertexArray = checked((int)indexPayloadOffset - 20);
        int vertexRecordLength = endOfVertexArray - vertexArrayStart;
        byte[] multiple = new byte[fixture.Length + vertexRecordLength];
        Array.Copy(fixture, 0, multiple, 0, endOfVertexArray);
        Array.Copy(fixture, vertexArrayStart, multiple, endOfVertexArray, vertexRecordLength);
        Array.Copy(fixture, endOfVertexArray, multiple,
            endOfVertexArray + vertexRecordLength, fixture.Length - endOfVertexArray);
        BinaryPrimitives.WriteUInt32BigEndian(multiple.AsSpan(markerOffset + 16, 4), 2);
        BinaryPrimitives.WriteUInt32BigEndian(multiple.AsSpan(0, 4),
            checked((uint)(multiple.Length - markerOffset)));

        string sourcePath = Path.Combine(directory, "nure-multibuffer-report.ghg");
        string outputPath = Path.Combine(directory, "nure-multibuffer-report.json");
        File.WriteAllBytes(sourcePath, multiple);
        TtGamesNuRenderMeshBlockSummary block =
            new TtGamesNuRenderMeshBlockReader().Read(multiple, markerOffset);
        if (block.IndexInterpretations.Count != 0 ||
            !block.Warnings.Any(warning => warning.Contains(
                "multiple non-empty vertex/index buffers", StringComparison.OrdinalIgnoreCase)))
            throw new Exception("Multi-buffer fixture did not retain the parser's explicit association warning.");

        var inventory = MakeInventory(sourcePath, multiple) with
        {
            NuRenderMeshBlocks = new[] { block }
        };
        var result = TtGamesMeshAfIndexDiagnosticReportExporter.Export(
            sourcePath, inventory, outputPath);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(outputPath));
        JsonElement meshBlock = document.RootElement.GetProperty("NuRenderMeshBlocks")[0];
        if (result.NuRenderMeshHypothesisCount != 0 ||
            meshBlock.GetProperty("NonEmptyVertexBufferCount").GetInt32() != 2 ||
            meshBlock.GetProperty("VertexBuffers").GetArrayLength() != 2 ||
            meshBlock.GetProperty("IndexBuffers").GetArrayLength() != 1 ||
            meshBlock.GetProperty("IndexBuffers")[0].GetProperty("DataOffset").GetInt64() != indexPayloadOffset + vertexRecordLength ||
            meshBlock.GetProperty("IndexInterpretations").GetArrayLength() != 0 ||
            !meshBlock.GetProperty("Warnings").ToString().Contains(
                "multiple non-empty vertex/index buffers", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Report invented a multi-buffer index association or dropped its skip warning.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("index diagnostic report rejects source fingerprint mismatch", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx) with { SourceSha256 = new string('0', 64) };
        Expect<InvalidDataException>(() =>
            TtGamesMeshAfIndexDiagnosticReportExporter.Export(
                sourcePath, inventory, Path.Combine(directory, "out.json")));
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("index diagnostic report enforces its five-million-value budget before decoding", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "over-budget.json");
        File.WriteAllBytes(sourcePath, little);
        TtGamesDx11MeshAfPart oversizedPart = dx.Parts[0] with
        {
            IndexCount = checked((uint)(TtGamesMeshAfIndexDiagnosticReportExporter.MaximumIndexValues + 1))
        };
        TtGamesDx11MeshAfSummary oversizedSummary = dx with
        {
            Parts = new[] { oversizedPart }
        };
        var inventory = MakeInventory(sourcePath, little, oversizedSummary);
        InvalidOperationException? failure = null;
        try
        {
            TtGamesMeshAfIndexDiagnosticReportExporter.Export(
                sourcePath, inventory, outputPath);
        }
        catch (InvalidOperationException ex)
        {
            failure = ex;
        }

        if (failure is null ||
            !failure.Message.Contains("budget", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(outputPath))
            throw new Exception("Over-budget index values were not rejected before decoding or output publication.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("index diagnostic report honors pre-cancellation", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx);
        Expect<OperationCanceledException>(() =>
            TtGamesMeshAfIndexDiagnosticReportExporter.Export(
                sourcePath, inventory, Path.Combine(directory, "out.json"),
                new CancellationToken(true)));
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter writes source-verified positions and OBJ point elements without faces", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "fixture.obj");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx);
        var result = TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, outputPath);
        string obj = File.ReadAllText(outputPath);
        if (result.PartCount != 1 || result.VertexCount != 2 ||
            !obj.Contains("v 1.25 -2.5 3.75", StringComparison.Ordinal) ||
            !obj.Contains("v 4.5 5.5 6.5", StringComparison.Ordinal) ||
            !obj.Contains("p 1 2", StringComparison.Ordinal) ||
            obj.Split('\n').Any(line => line.StartsWith("f ", StringComparison.Ordinal)))
            throw new Exception("Point-cloud OBJ did not contain the expected positions/point elements or emitted faces.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter rejects a changed source hash before publishing output", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "fixture.obj");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx) with { SourceSha256 = new string('0', 64) };
        Expect<InvalidDataException>(() =>
            TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, outputPath));
        if (File.Exists(outputPath))
            throw new Exception("Exporter published output after source-hash mismatch.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter rejects source/output identity", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx);
        Expect<InvalidDataException>(() =>
            TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, sourcePath));
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter preserves an existing destination when no supported parts exist", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "fixture.obj");
        File.WriteAllBytes(sourcePath, little);
        File.WriteAllText(outputPath, "existing-output");
        var inventory = MakeInventory(sourcePath, little);
        Expect<InvalidOperationException>(() =>
            TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, outputPath));
        if (File.ReadAllText(outputPath) != "existing-output")
            throw new Exception("Existing destination was changed after an unsuccessful export.");
        if (Directory.GetFiles(directory, "*.tmp").Length != 0)
            throw new Exception("Temporary output file was not cleaned up.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter honors cancellation before touching source/output", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "fixture.obj");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx);
        Expect<OperationCanceledException>(() =>
            TtGamesMeshAfPointCloudObjExporter.Export(
                sourcePath, inventory, outputPath, new CancellationToken(true)));
        if (File.Exists(outputPath))
            throw new Exception("Exporter published output after cancellation.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});


Check("point-cloud exporter handles the NXG big-endian position path", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nxg-fixture.gsc");
        string outputPath = Path.Combine(directory, "nxg-fixture.obj");
        File.WriteAllBytes(sourcePath, big);
        var inventory = MakeInventory(sourcePath, big, nxSummary: nx);
        var result = TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, outputPath);
        string obj = File.ReadAllText(outputPath);
        if (result.PartCount != 1 || result.VertexCount != 2 ||
            !obj.Contains("v 1.25 -2.5 3.75", StringComparison.Ordinal) ||
            !obj.Contains("v 4.5 5.5 6.5", StringComparison.Ordinal) ||
            !obj.Contains("p 1 2", StringComparison.Ordinal) ||
            obj.Split('\n').Any(line => line.StartsWith("f ", StringComparison.Ordinal)))
            throw new Exception("NXG point-cloud output did not preserve decoded big-endian positions or emitted faces.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter rejects an inventory from a different source filename", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "actual.ghg");
        string otherPath = Path.Combine(directory, "other.ghg");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(otherPath, little, dx);
        Expect<InvalidDataException>(() =>
            TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, Path.Combine(directory, "out.obj")));
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter rejects a non-OBJ destination before publishing", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "fixture.txt");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx);
        Expect<NotSupportedException>(() =>
            TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, outputPath));
        if (File.Exists(outputPath))
            throw new Exception("Exporter created a destination with an unsupported extension.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});


Check("point-cloud exporter keeps OBJ point indices global across multiple parts", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "multi-part.ghg");
        string outputPath = Path.Combine(directory, "multi-part.obj");
        File.WriteAllBytes(sourcePath, little);
        var first = dx.Parts[0] with
        {
            Index = 0, IndexOffset = 0, IndexCount = 1, VertexOffset = 0, VertexCount = 1
        };
        var second = dx.Parts[0] with
        {
            Index = 1, IndexOffset = 1, IndexCount = 1, VertexOffset = 1, VertexCount = 1
        };
        var summary = dx with { Parts = new[] { first, second } };
        var inventory = MakeInventory(sourcePath, little, summary);
        var result = TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, outputPath);
        string[] lines = File.ReadAllLines(outputPath);
        string[] pointLines = lines.Where(line => line.StartsWith("p ", StringComparison.Ordinal)).ToArray();
        if (result.PartCount != 2 || result.VertexCount != 2 ||
            !lines.Contains("p 1") || !lines.Contains("p 2") ||
            pointLines.Length != 2 ||
            lines.Count(line => line.StartsWith("o ", StringComparison.Ordinal)) != 2 ||
            lines.Any(line => line.StartsWith("f ", StringComparison.Ordinal)))
            throw new Exception("Multi-part OBJ did not preserve globally increasing point indices or emitted faces.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("point-cloud exporter rejects a source length changed after inventory", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "fixture.ghg");
        string outputPath = Path.Combine(directory, "fixture.obj");
        File.WriteAllBytes(sourcePath, little);
        File.WriteAllText(outputPath, "existing-output");
        var inventory = MakeInventory(sourcePath, little, dx) with { SourceBytes = little.Length + 1 };
        Expect<InvalidDataException>(() =>
            TtGamesMeshAfPointCloudObjExporter.Export(sourcePath, inventory, outputPath));
        if (File.ReadAllText(outputPath) != "existing-output")
            throw new Exception("Existing destination changed after source-length mismatch.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});


Check("raw-payload exporter archives exact DX11 vertex/index byte ranges with a manifest", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "raw-fixture.ghg");
        string outputPath = Path.Combine(directory, "raw-fixture.zip");
        File.WriteAllBytes(sourcePath, little);
        var inventory = MakeInventory(sourcePath, little, dx);
        var result = TtGamesMeshAfRawPayloadExporter.Export(sourcePath, inventory, outputPath);
        using ZipArchive archive = ZipFile.OpenRead(outputPath);
        ZipArchiveEntry vertexEntry = archive.GetEntry("dx11-mesh-af-0-vertex-list-00010.bin")
            ?? throw new Exception("DX11 vertex-list payload entry is missing.");
        ZipArchiveEntry indexEntry = archive.GetEntry("dx11-mesh-af-0-index-list-00020.bin")
            ?? throw new Exception("DX11 index-list payload entry is missing.");
        ZipArchiveEntry manifestEntry = archive.GetEntry("manifest.json")
            ?? throw new Exception("Raw-payload manifest is missing.");
        using var vertexStream = vertexEntry.Open();
        using var vertexBytes = new MemoryStream();
        vertexStream.CopyTo(vertexBytes);
        using var indexStream = indexEntry.Open();
        using var indexBytes = new MemoryStream();
        indexStream.CopyTo(indexBytes);
        if (result.PayloadCount != 2 || result.PayloadBytes != 40 ||
            !vertexBytes.ToArray().SequenceEqual(little.AsSpan(4, 32).ToArray()) ||
            !indexBytes.ToArray().SequenceEqual(little.AsSpan(40, 8).ToArray()) ||
            archive.GetEntry("structure.json") is null ||
            manifestEntry.Length == 0)
            throw new Exception("Raw-payload archive did not preserve the exact inventoried source ranges.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("raw-payload exporter rejects a changed source fingerprint without replacing output", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "raw-fixture.ghg");
        string outputPath = Path.Combine(directory, "raw-fixture.zip");
        File.WriteAllBytes(sourcePath, little);
        File.WriteAllText(outputPath, "existing-archive");
        var inventory = MakeInventory(sourcePath, little, dx) with { SourceSha256 = new string('0', 64) };
        Expect<InvalidDataException>(() =>
            TtGamesMeshAfRawPayloadExporter.Export(sourcePath, inventory, outputPath));
        if (File.ReadAllText(outputPath) != "existing-archive")
            throw new Exception("Existing raw-payload archive changed after source-hash mismatch.");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Check("GHG/GSC inventory caps aggregate decoded NTBL metadata strings", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "metadata-budget.ghg");
        using (var stream = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write("02UN"u8);
            WriteU32BigEndian(stream, 1);
            byte[] table = new byte[4 * 1024 * 1024];
            Array.Fill(table, (byte)'A');
            table[^1] = 0;
            for (int i = 0; i < 5; i++)
            {
                stream.Write("LBTN"u8);
                WriteU32BigEndian(stream, 1);
                WriteU32BigEndian(stream, (uint)table.Length);
                stream.Write(table);
            }
        }

        TtGamesGhGChunkInventory inventory =
            new TtGamesGhGChunkInventoryReader().Read(sourcePath);
        if (inventory.NameTables.Count != 4 ||
            !inventory.Warnings.Any(warning =>
                warning.Contains("aggregate metadata-string safety limit", StringComparison.Ordinal)))
            throw new Exception(
                $"Expected four retained name tables and an aggregate-budget warning; got {inventory.NameTables.Count} tables.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});



byte[] MakeNuRenderMeshFixture(
    out int attributeTypeOffset, out int centreXOffset,
    out long vertexPayloadOffset, out long indexPayloadOffset,
    uint declaredIndexElementSize = 2)
{
    using var stream = new MemoryStream();
    stream.Write(new byte[4]); // preceding outer-size word
    long markerOffset = stream.Position;
    stream.Write("HSEM"u8);
    WriteU32BigEndian(stream, 0xAD);
    WriteU32BigEndian(stream, 0); // inner size: preserved, semantics unresolved
    WriteU32BigEndian(stream, 1); // one index buffer
    WriteU32BigEndian(stream, 1); // one vertex buffer

    WriteU32BigEndian(stream, 1); // non-empty vertex buffer
    WriteU32BigEndian(stream, 0); // flags
    WriteU32BigEndian(stream, 2); // vertex count
    stream.Write("DXTV"u8);
    WriteU32BigEndian(stream, 0x2E); // counted descriptor form
    WriteU32BigEndian(stream, 1); // one attribute
    stream.WriteByte(0); // position semantic
    attributeTypeOffset = checked((int)stream.Position);
    stream.WriteByte(3); // vec3float, 12 bytes
    stream.WriteByte(0); // packed offset
    stream.Write(new byte[6]); // descriptor trailer
    vertexPayloadOffset = stream.Position;
    Span<byte> bits = stackalloc byte[4];
    foreach (float value in new[] { 1f, 2f, 3f, 4f, 5f, 6f })
    {
        BinaryPrimitives.WriteUInt32BigEndian(bits,
            unchecked((uint)BitConverter.SingleToInt32Bits(value)));
        stream.Write(bits);
    }
    WriteU32BigEndian(stream, 0); // array-item byte offset, semantics unresolved
    WriteU32BigEndian(stream, 0); // word before index buffers

    WriteU32BigEndian(stream, 1); // non-empty index buffer
    WriteU32BigEndian(stream, 0); // flags
    WriteU32BigEndian(stream, 3); // index count
    WriteU32BigEndian(stream, declaredIndexElementSize); // provisional element width
    indexPayloadOffset = stream.Position;
    if (declaredIndexElementSize == 4)
        stream.Write(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 2 });
    else
        stream.Write(new byte[] { 0, 0, 0, 1, 0, 2 }); // 2-byte payload or zero-width fallback fixture

    WriteU32BigEndian(stream, 0); // draw index-buffer offset
    WriteU32BigEndian(stream, 3); // draw index count
    WriteU32BigEndian(stream, 0); // draw index base
    WriteU32BigEndian(stream, 0); // unknown draw word
    WriteU16BigEndian(stream, 4); // primitive type, preserved only
    WriteU32BigEndian(stream, 1); // vertex-buffer used count
    WriteU32BigEndian(stream, 0); // instance bits
    WriteU32BigEndian(stream, 0); // skin-matrix map value
    stream.Write(new byte[16]); // unknown region
    centreXOffset = checked((int)stream.Position);
    foreach (float value in new[] { 0f, 0f, 0f, 1f, 1f, 1f })
    {
        BinaryPrimitives.WriteUInt32BigEndian(bits,
            unchecked((uint)BitConverter.SingleToInt32Bits(value)));
        stream.Write(bits);
    }
    WriteU32BigEndian(stream, 0); // defunct option flags

    byte[] result = stream.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4),
        checked((uint)(result.Length - markerOffset)));
    return result;
}

byte[] MakeNuRenderExtendedAttributeFixture(out long vertexPayloadOffset)
{
    using var stream = new MemoryStream();
    stream.Write(new byte[4]);
    long markerOffset = stream.Position;
    stream.Write("HSEM"u8);
    WriteU32BigEndian(stream, 0xAD);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0); // no index buffers
    WriteU32BigEndian(stream, 1); // one vertex buffer
    WriteU32BigEndian(stream, 1);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 2);
    stream.Write("DXTV"u8);
    WriteU32BigEndian(stream, 0x2E);
    WriteU32BigEndian(stream, 3); // Position Float3 + opaque type 10 + opaque type 11
    stream.WriteByte(0);
    stream.WriteByte(3);
    stream.WriteByte(0);
    stream.WriteByte(5);
    stream.WriteByte(10);
    stream.WriteByte(12);
    stream.WriteByte(6);
    stream.WriteByte(11);
    stream.WriteByte(16);
    stream.Write(new byte[6]);
    vertexPayloadOffset = stream.Position;

    void WriteFloatLittleEndian(float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.SingleToInt32Bits(value));
        stream.Write(bytes);
    }

    foreach (float value in new[] { 1f, 2f, 3f })
        WriteFloatLittleEndian(value);
    stream.Write(new byte[] { 0x00, 0x3C, 0x00, 0x40, 0x01, 0x02 });
    foreach (float value in new[] { 4f, 5f, 6f })
        WriteFloatLittleEndian(value);
    stream.Write(new byte[] { 0x00, 0x3C, 0x00, 0x40, 0x03, 0x04 });

    WriteU32BigEndian(stream, 0); // vertex-buffer array-item byte offset
    WriteU32BigEndian(stream, 0); // word before index buffers
    WriteU32BigEndian(stream, 0); // draw index-buffer offset
    WriteU32BigEndian(stream, 0); // draw index count
    WriteU32BigEndian(stream, 0); // draw index base
    WriteU32BigEndian(stream, 0); // unknown draw word
    WriteU16BigEndian(stream, 0);
    WriteU32BigEndian(stream, 1);
    WriteU32BigEndian(stream, 0);
    WriteU32BigEndian(stream, 0);
    stream.Write(new byte[16]);
    foreach (float value in new[] { 0f, 0f, 0f, 1f, 1f, 1f })
        WriteU32BigEndian(stream, unchecked((uint)BitConverter.SingleToInt32Bits(value)));
    WriteU32BigEndian(stream, 0);
    byte[] result = stream.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4),
        checked((uint)(result.Length - markerOffset)));
    return result;
}

byte[] nuRenderFixture = MakeNuRenderMeshFixture(
    out int nuRenderAttributeTypeOffset, out int nuRenderCentreXOffset,
    out long nuRenderVertexPayloadOffset, out long nuRenderIndexPayloadOffset);

Check("NuRenderMesh MESH >=0xAD reader inventories bounded raw vertex/index payloads", () =>
{
    var summary = new TtGamesNuRenderMeshBlockReader().Read(nuRenderFixture, 4);
    if (summary.Version != 0xAD || summary.VertexBuffers.Count != 1 ||
        summary.IndexBuffers.Count != 1 ||
        summary.VertexBuffers[0].VertexCount != 2 ||
        summary.VertexBuffers[0].Stride != 12 ||
        summary.VertexBuffers[0].DataOffset != nuRenderVertexPayloadOffset ||
        summary.VertexBuffers[0].DataLength != 24 ||
        summary.IndexBuffers[0].IndexCount != 3 ||
        summary.IndexBuffers[0].DataOffset != nuRenderIndexPayloadOffset ||
        summary.IndexBuffers[0].DataLength != 6 ||
        summary.ParsedEndOffset != nuRenderFixture.Length ||
        !summary.Warnings.Any(warning => warning.Contains("not been validated against a retail", StringComparison.Ordinal)))
        throw new Exception("NuRenderMesh structural summary did not preserve the fixture's raw extents and caveat.");
});

Check("NuRenderMesh reader preserves a four-byte declaration without guessing the cursor width", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(
        out _, out _, out _, out long indexPayloadOffset, declaredIndexElementSize: 4);
    var summary = new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    if (summary.IndexBuffers[0].DeclaredElementSize != 4 ||
        summary.IndexBuffers[0].DataOffset != indexPayloadOffset ||
        summary.IndexBuffers[0].DataLength != 6 ||
        !summary.Warnings.Any(warning => warning.Contains("two-byte cursor extent", StringComparison.OrdinalIgnoreCase)) ||
        !summary.Warnings.Any(warning => warning.Contains("draw fields", StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Four-byte declaration was not preserved or its potential draw-field misalignment was not disclosed.");
});

Check("NuRenderMesh reader defaults a zero index element-size field to two bytes", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(
        out _, out _, out _, out long indexPayloadOffset, declaredIndexElementSize: 0);
    var summary = new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    if (summary.IndexBuffers[0].DeclaredElementSize != 0 ||
        summary.IndexBuffers[0].DataOffset != indexPayloadOffset ||
        summary.IndexBuffers[0].DataLength != 6 ||
        summary.ParsedEndOffset != fixture.Length)
        throw new Exception("Zero-width fallback did not preserve the observed two-byte payload extent.");
});

Check("NuRenderMesh reader preserves unknown declared index widths with the two-byte fallback", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(
        out _, out _, out _, out long indexPayloadOffset, declaredIndexElementSize: 3);
    var summary = new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    if (summary.IndexBuffers[0].DeclaredElementSize != 3 ||
        summary.IndexBuffers[0].DataOffset != indexPayloadOffset ||
        summary.IndexBuffers[0].DataLength != 6 ||
        summary.ParsedEndOffset != fixture.Length)
        throw new Exception("Unknown index-size metadata was not preserved with the established two-byte cursor extent.");
});

Check("NuRenderMesh reader inventories extended opaque attribute widths while decoding only Position", () =>
{
    byte[] fixture = MakeNuRenderExtendedAttributeFixture(out long payloadOffset);
    TtGamesNuRenderMeshBlockSummary summary =
        new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    TtGamesNuVertexBufferSummary buffer = summary.VertexBuffers[0];
    TtGamesNuRenderMeshPositionBuffer decoded =
        TtGamesNuRenderMeshPositionDecoder.Decode(fixture, buffer);
    if (buffer.Stride != 18 || buffer.DataOffset != payloadOffset ||
        buffer.DataLength != 36 || buffer.Attributes.Count != 3 ||
        buffer.Attributes[0].Type != 3 || buffer.Attributes[0].SizeBytes != 12 ||
        buffer.Attributes[1].Type != 10 || buffer.Attributes[1].SizeBytes != 4 ||
        buffer.Attributes[2].Type != 11 || buffer.Attributes[2].SizeBytes != 2 ||
        !summary.Warnings.Any(warning => warning.Contains("types 10 and 11", StringComparison.Ordinal)) ||
        decoded.Positions.Count != 2 ||
        decoded.Positions[0] != new System.Numerics.Vector3(1f, 2f, 3f) ||
        decoded.Positions[1] != new System.Numerics.Vector3(4f, 5f, 6f))
        throw new Exception("Extended opaque attribute widths or position-only decoding were not preserved.");
});

Check("NuRenderMesh reader preserves an unknown index-size field with a bounded fallback cursor extent", () =>
{
    byte[] fixture = (byte[])nuRenderFixture.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(
        fixture.AsSpan(checked((int)nuRenderIndexPayloadOffset) - 4, 4), uint.MaxValue);
    TtGamesNuRenderMeshBlockSummary summary =
        new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    TtGamesNuIndexBufferSummary index = summary.IndexBuffers.Single();
    if (index.DeclaredElementSize != uint.MaxValue ||
        index.DataOffset != nuRenderIndexPayloadOffset ||
        index.DataLength != 6 ||
        summary.ParsedEndOffset != fixture.Length ||
        !summary.Warnings.Any(warning => warning.Contains("falls back", StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Reader did not preserve the unknown index-size field and bounded two-byte fallback extent.");
});

Check("NuRenderMesh reader rejects an outer block extending past the source", () =>
{
    byte[] invalid = (byte[])nuRenderFixture.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(0, 4), uint.MaxValue);
    Expect<InvalidDataException>(() => new TtGamesNuRenderMeshBlockReader().Read(invalid, 4));
});

Check("NuRenderMesh reader rejects an unknown vertex attribute type", () =>
{
    byte[] invalid = (byte[])nuRenderFixture.Clone();
    invalid[nuRenderAttributeTypeOffset] = byte.MaxValue;
    Expect<InvalidDataException>(() => new TtGamesNuRenderMeshBlockReader().Read(invalid, 4));
});

Check("NuRenderMesh reader rejects non-finite draw bounds", () =>
{
    byte[] invalid = (byte[])nuRenderFixture.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(nuRenderCentreXOffset, 4), 0x7FC00000);
    Expect<InvalidDataException>(() => new TtGamesNuRenderMeshBlockReader().Read(invalid, 4));
});

Check("NuRenderMesh reader rejects a truncated raw index payload or trailer", () =>
{
    byte[] invalid = nuRenderFixture[..^1];
    Expect<InvalidDataException>(() => new TtGamesNuRenderMeshBlockReader().Read(invalid, 4));
});

Check("NuRenderMesh reader honors pre-cancellation", () =>
    Expect<OperationCanceledException>(() =>
        new TtGamesNuRenderMeshBlockReader().Read(
            nuRenderFixture, 4, new CancellationToken(true))));



Check("NuRenderMesh reader rejects sequential attribute offsets that cannot establish a packed stride", () =>
{
    byte[] invalid = (byte[])nuRenderFixture.Clone();
    invalid[nuRenderAttributeTypeOffset + 1] = 4;
    Expect<InvalidDataException>(() => new TtGamesNuRenderMeshBlockReader().Read(invalid, 4));
});

Check("NuRenderMesh reader enforces the vertex-count safety limit before payload traversal", () =>
{
    byte[] invalid = (byte[])nuRenderFixture.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(32, 4),
        checked((uint)TtGamesNuRenderMeshBlockReader.MaximumVertexCount + 1));
    Expect<InvalidDataException>(() => new TtGamesNuRenderMeshBlockReader().Read(invalid, 4));
});

Check("GHG inventory opt-in routes MESH 0xAD candidates through NuRenderMesh structural parsing", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-mesh-fixture.ghg");
        using (var stream = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write("02UN"u8);
            WriteU32BigEndian(stream, 1);
            stream.Write(nuRenderFixture);
        }

        TtGamesGhGChunkInventory inventory = new TtGamesGhGChunkInventoryReader().Read(
            sourcePath, includeNuRenderMeshAf: true);
        if (inventory.MeshChunks.Count != 1 || inventory.NuRenderMeshBlocks.Count != 1 ||
            inventory.NuRenderMeshBlocks[0].MarkerOffset != 12 ||
            inventory.NuRenderMeshBlocks[0].VertexBuffers.Count != 1 ||
            inventory.NuRenderMeshBlocks[0].IndexBuffers.Count != 1)
            throw new Exception("GHG inventory did not route the MESH 0xAD candidate into the bounded NuRenderMesh reader.");

        string outputPath = Path.Combine(directory, "nure-raw-payloads.zip");
        TtGamesNuRenderMeshBlockSummary block = inventory.NuRenderMeshBlocks[0];
        TtGamesRawPayloadExportSummary export =
            TtGamesMeshAfRawPayloadExporter.Export(sourcePath, inventory, outputPath);
        using ZipArchive archive = ZipFile.OpenRead(outputPath);
        string marker = block.MarkerOffset.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
        ZipArchiveEntry vertexEntry = archive.GetEntry(
            $"nu-render-mesh-{marker}-vertex-buffer-0000.bin")
            ?? throw new Exception("NuRenderMesh vertex payload was not included in the raw-payload archive.");
        ZipArchiveEntry indexEntry = archive.GetEntry(
            $"nu-render-mesh-{marker}-index-buffer-0000.bin")
            ?? throw new Exception("NuRenderMesh index payload was not included in the raw-payload archive.");
        using var vertexStream = vertexEntry.Open();
        using var vertexBytes = new MemoryStream();
        vertexStream.CopyTo(vertexBytes);
        using var indexStream = indexEntry.Open();
        using var indexBytes = new MemoryStream();
        indexStream.CopyTo(indexBytes);
        if (export.PayloadCount != 2 || export.PayloadBytes != 30 ||
            !vertexBytes.ToArray().SequenceEqual(
                nuRenderFixture.AsSpan(checked((int)nuRenderVertexPayloadOffset), 24).ToArray()) ||
            !indexBytes.ToArray().SequenceEqual(
                nuRenderFixture.AsSpan(checked((int)nuRenderIndexPayloadOffset), 6).ToArray()))
            throw new Exception("NuRenderMesh raw-payload archive did not preserve the exact inventoried vertex/index ranges.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh candidate sample exporter packages the exact bounded source range", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-sample-fixture.ghg");
        using (var stream = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write("02UN"u8);
            WriteU32BigEndian(stream, 1);
            stream.Write(nuRenderFixture);
        }

        TtGamesGhGChunkInventory inventory = new TtGamesGhGChunkInventoryReader().Read(
            sourcePath, includeNuRenderMeshAf: true);
        TtGamesNuRenderMeshBlockSummary block = inventory.NuRenderMeshBlocks.Single();
        string outputPath = Path.Combine(directory, "candidate-samples.zip");
        TtGamesNuRenderMeshBlockSampleSummary summary =
            TtGamesNuRenderMeshBlockSampleExporter.Export(sourcePath, inventory, outputPath);
        using ZipArchive archive = ZipFile.OpenRead(outputPath);
        ZipArchiveEntry sampleEntry = archive.Entries.Single(entry => entry.FullName.EndsWith(".bin", StringComparison.Ordinal));
        using var sampleStream = sampleEntry.Open();
        using var sampleBytes = new MemoryStream();
        sampleStream.CopyTo(sampleBytes);
        byte[] exportedBlock = sampleBytes.ToArray();
        byte[] sourceBytes = File.ReadAllBytes(sourcePath);
        int expectedOffset = checked((int)block.MarkerOffset - 4);
        int expectedLength = checked((int)block.OuterBlockSize + 4);
        TtGamesNuRenderMeshBlockSummary reread =
            new TtGamesNuRenderMeshBlockReader().Read(exportedBlock, 4);
        ZipArchiveEntry manifestEntry = archive.GetEntry("manifest.json")
            ?? throw new Exception("Candidate sample manifest was not included.");
        using var manifestReader = new StreamReader(manifestEntry.Open());
        string manifest = manifestReader.ReadToEnd();
        if (summary.SampleCount != 1 || summary.SampleBytes != expectedLength ||
            exportedBlock.Length != expectedLength ||
            !exportedBlock.SequenceEqual(sourceBytes.AsSpan(expectedOffset, expectedLength).ToArray()) ||
            reread.MarkerOffset != 4 || reread.Version != block.Version ||
            reread.OuterBlockSize != block.OuterBlockSize ||
            reread.VertexBuffers.Count != block.VertexBuffers.Count ||
            reread.IndexBuffers.Count != block.IndexBuffers.Count ||
            reread.TrailingBytes != block.TrailingBytes ||
            !manifest.Contains("provisional", StringComparison.OrdinalIgnoreCase) ||
            archive.GetEntry("inventory.json") is null)
            throw new Exception("Candidate sample archive did not preserve a self-contained parser range or its provisional-boundary disclosure.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh candidate sample exporter includes unparsed MESH markers for alternate parsing", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-unparsed-candidate.ghg");
        byte[] unparsedFixture = MakeNuRenderMeshFixture(
            out int unparsedAttributeTypeOffset, out _, out _, out _, declaredIndexElementSize: 2);
        unparsedFixture[unparsedAttributeTypeOffset] = byte.MaxValue;
        using (var source = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write))
        {
            source.Write("02UN"u8);
            WriteU32BigEndian(source, 1);
            source.Write(unparsedFixture);
        }
        TtGamesGhGChunkInventory inventory = new TtGamesGhGChunkInventoryReader().Read(sourcePath);
        if (inventory.NuRenderMeshBlocks.Count != 0 ||
            !inventory.MeshChunks.Any(chunk => chunk.FourCc == "MESH" && chunk.Version == 0xAD))
            throw new Exception("Default inventory did not retain the unparsed MESH marker candidate.");
        string outputPath = Path.Combine(directory, "unparsed-candidate.zip");
        TtGamesNuRenderMeshBlockSampleSummary summary =
            TtGamesNuRenderMeshBlockSampleExporter.Export(sourcePath, inventory, outputPath);

        using ZipArchive archive = ZipFile.OpenRead(outputPath);
        ZipArchiveEntry sampleEntry = archive.Entries.Single(
            entry => entry.FullName.EndsWith(".bin", StringComparison.Ordinal));
        using var sampleStream = sampleEntry.Open();
        using var sampleBytes = new MemoryStream();
        sampleStream.CopyTo(sampleBytes);
        ZipArchiveEntry manifestEntry = archive.GetEntry("manifest.json")
            ?? throw new Exception("Unparsed candidate manifest was not included.");
        using var manifestReader = new StreamReader(manifestEntry.Open());
        using System.Text.Json.JsonDocument manifest =
            System.Text.Json.JsonDocument.Parse(manifestReader.ReadToEnd());
        System.Text.Json.JsonElement sample = manifest.RootElement
            .GetProperty("Samples")[0];
        if (summary.SampleCount != 1 ||
            !sampleBytes.ToArray().SequenceEqual(unparsedFixture) ||
            sample.GetProperty("ParserAccepted").GetBoolean() ||
            sample.GetProperty("TrailingBytes").ValueKind != System.Text.Json.JsonValueKind.Null ||
            !sample.GetProperty("Warnings").ToString().Contains(
                "raw size-prefixed MESH candidate", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Unparsed MESH candidate was not exported and labelled as raw evidence.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh candidate sample exporter rejects a changed source without replacing output", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-changed-source.ghg");
        using (var stream = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write("02UN"u8);
            WriteU32BigEndian(stream, 1);
            stream.Write(nuRenderFixture);
        }
        TtGamesGhGChunkInventory inventory = new TtGamesGhGChunkInventoryReader().Read(
            sourcePath, includeNuRenderMeshAf: true);
        byte[] changed = File.ReadAllBytes(sourcePath);
        changed[^1] ^= 0x5A;
        File.WriteAllBytes(sourcePath, changed);
        string outputPath = Path.Combine(directory, "existing-samples.zip");
        byte[] sentinel = "preserve-existing-output"u8.ToArray();
        File.WriteAllBytes(outputPath, sentinel);
        Expect<InvalidDataException>(() =>
            TtGamesNuRenderMeshBlockSampleExporter.Export(sourcePath, inventory, outputPath));
        if (!File.ReadAllBytes(outputPath).SequenceEqual(sentinel) ||
            Directory.GetFiles(directory, "*.tmp").Length != 0)
            throw new Exception("Changed-source rejection replaced output or left a temporary archive.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh candidate sample exporter honors pre-cancellation without publishing output", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-cancel-fixture.ghg");
        using (var stream = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write("02UN"u8);
            WriteU32BigEndian(stream, 1);
            stream.Write(nuRenderFixture);
        }
        TtGamesGhGChunkInventory inventory = new TtGamesGhGChunkInventoryReader().Read(
            sourcePath, includeNuRenderMeshAf: true);
        string outputPath = Path.Combine(directory, "cancelled-samples.zip");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Expect<OperationCanceledException>(() =>
            TtGamesNuRenderMeshBlockSampleExporter.Export(
                sourcePath, inventory, outputPath, cancellation.Token));
        if (File.Exists(outputPath) || Directory.GetFiles(directory, "*.tmp").Length != 0)
            throw new Exception("Pre-cancelled candidate sample export created output or left a temporary archive.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

byte[] nuRenderPositionFixture = (byte[])nuRenderFixture.Clone();
float[] nuRenderPositionValues = [1f, 2f, 3f, 4f, 5f, 6f];
for (int i = 0; i < nuRenderPositionValues.Length; i++)
{
    BinaryPrimitives.WriteInt32LittleEndian(
        nuRenderPositionFixture.AsSpan(checked((int)nuRenderVertexPayloadOffset) + i * 4, 4),
        BitConverter.SingleToInt32Bits(nuRenderPositionValues[i]));
}
TtGamesNuRenderMeshBlockSummary nuRenderPositionSummary =
    new TtGamesNuRenderMeshBlockReader().Read(nuRenderPositionFixture, 4);

Check("NuRenderMesh position decoder reads community-observed little-endian Position/Float3 values", () =>
{
    TtGamesNuRenderMeshPositionBuffer decoded =
        TtGamesNuRenderMeshPositionDecoder.Decode(
            nuRenderPositionFixture, nuRenderPositionSummary.VertexBuffers[0]);
    if (decoded.VertexCount != 2 || decoded.Stride != 12 ||
        decoded.Positions.Count != 2 ||
        decoded.Positions[0] != new System.Numerics.Vector3(1f, 2f, 3f) ||
        decoded.Positions[1] != new System.Numerics.Vector3(4f, 5f, 6f))
        throw new Exception("NuRenderMesh Position/Float3 values did not match the little-endian fixture.");
});

Check("NuRenderMesh position decoder honors a nonzero packed Position attribute offset", () =>
{
    int payloadOffset = checked((int)nuRenderVertexPayloadOffset);
    byte[] offsetFixture = new byte[nuRenderPositionFixture.Length + 8];
    Array.Copy(nuRenderPositionFixture, 0, offsetFixture, 0, payloadOffset);
    float[] values = [10f, 1f, 2f, 3f, 20f, 4f, 5f, 6f];
    for (int i = 0; i < values.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(
            offsetFixture.AsSpan(payloadOffset + i * 4, 4),
            BitConverter.SingleToInt32Bits(values[i]));
    Array.Copy(nuRenderPositionFixture, payloadOffset + 24,
        offsetFixture, payloadOffset + 32, nuRenderPositionFixture.Length - payloadOffset - 24);

    var buffer = nuRenderPositionSummary.VertexBuffers[0] with
    {
        Stride = 16,
        DataLength = 32,
        Attributes = new[]
        {
            new TtGamesNuVertexAttribute(1, 1, 0, 4),
            new TtGamesNuVertexAttribute(0, 3, 4, 12)
        }
    };
    TtGamesNuRenderMeshPositionBuffer decoded =
        TtGamesNuRenderMeshPositionDecoder.Decode(offsetFixture, buffer);
    using var stream = new MemoryStream(offsetFixture, writable: false);
    System.Numerics.Vector3[] streamed = TtGamesNuRenderMeshPositionDecoder.DecodePositions(
        stream, offsetFixture.Length, buffer).ToArray();
    if (decoded.Stride != 16 || decoded.PositionAttributeOffset != 4 ||
        decoded.Positions[0] != new System.Numerics.Vector3(1f, 2f, 3f) ||
        decoded.Positions[1] != new System.Numerics.Vector3(4f, 5f, 6f) ||
        !streamed.SequenceEqual(decoded.Positions))
        throw new Exception("Array or streaming decoder did not honor the nonzero Position descriptor offset.");
});

Check("NuRenderMesh position decoder supports Float4 attributes and preserves XYZ", () =>
{
    int payloadOffset = checked((int)nuRenderVertexPayloadOffset);
    byte[] fixture = new byte[nuRenderPositionFixture.Length + 8];
    Array.Copy(nuRenderPositionFixture, 0, fixture, 0, payloadOffset);
    float[] values = [1f, 2f, 3f, 1f, 4f, 5f, 6f, 1f];
    for (int i = 0; i < values.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(
            fixture.AsSpan(payloadOffset + i * 4, 4),
            BitConverter.SingleToInt32Bits(values[i]));
    Array.Copy(nuRenderPositionFixture, payloadOffset + 24,
        fixture, payloadOffset + 32, nuRenderPositionFixture.Length - payloadOffset - 24);

    var buffer = nuRenderPositionSummary.VertexBuffers[0] with
    {
        Stride = 16,
        DataLength = 32,
        Attributes = new[] { new TtGamesNuVertexAttribute(0, 4, 0, 16) }
    };
    TtGamesNuRenderMeshPositionBuffer decoded =
        TtGamesNuRenderMeshPositionDecoder.Decode(fixture, buffer);
    using var stream = new MemoryStream(fixture, writable: false);
    System.Numerics.Vector3[] streamed =
        TtGamesNuRenderMeshPositionDecoder.DecodePositions(stream, fixture.Length, buffer).ToArray();
    if (decoded.Positions[0] != new System.Numerics.Vector3(1f, 2f, 3f) ||
        decoded.Positions[1] != new System.Numerics.Vector3(4f, 5f, 6f) ||
        !streamed.SequenceEqual(decoded.Positions))
        throw new Exception("Float4 position decoder did not preserve the XYZ components.");
});

Check("NuRenderMesh position decoder rejects non-finite Float4 W components", () =>
{
    byte[] fixture = (byte[])nuRenderPositionFixture.Clone();
    int payloadOffset = checked((int)nuRenderVertexPayloadOffset);
    byte[] expanded = new byte[fixture.Length + 8];
    Array.Copy(fixture, 0, expanded, 0, payloadOffset);
    float[] values = [1f, 2f, 3f, float.NaN, 4f, 5f, 6f, 1f];
    for (int i = 0; i < values.Length; i++)
        BinaryPrimitives.WriteInt32LittleEndian(
            expanded.AsSpan(payloadOffset + i * 4, 4),
            BitConverter.SingleToInt32Bits(values[i]));
    Array.Copy(fixture, payloadOffset + 24,
        expanded, payloadOffset + 32, fixture.Length - payloadOffset - 24);

    var buffer = nuRenderPositionSummary.VertexBuffers[0] with
    {
        Stride = 16,
        DataLength = 32,
        Attributes = new[] { new TtGamesNuVertexAttribute(0, 4, 0, 16) }
    };
    Expect<InvalidDataException>(() =>
        TtGamesNuRenderMeshPositionDecoder.Decode(expanded, buffer));
});

Check("NuRenderMesh streaming position decoder reads Float3 values without materializing a vertex array", () =>
{
    using var stream = new MemoryStream(nuRenderPositionFixture, writable: false);
    System.Numerics.Vector3[] decoded = TtGamesNuRenderMeshPositionDecoder.DecodePositions(
        stream, nuRenderPositionFixture.Length, nuRenderPositionSummary.VertexBuffers[0]).ToArray();
    if (decoded.Length != 2 ||
        decoded[0] != new System.Numerics.Vector3(1f, 2f, 3f) ||
        decoded[1] != new System.Numerics.Vector3(4f, 5f, 6f))
        throw new Exception("Streaming decoder values did not match the fixture.");
});

Check("NuRenderMesh streaming position decoder honors cancellation", () =>
{
    using var stream = new MemoryStream(nuRenderPositionFixture, writable: false);
    Expect<OperationCanceledException>(() =>
        TtGamesNuRenderMeshPositionDecoder.DecodePositions(
            stream, nuRenderPositionFixture.Length, nuRenderPositionSummary.VertexBuffers[0],
            new CancellationToken(true)).ToArray());
});

Check("NuRenderMesh streaming decoder observes cancellation during a large buffer", () =>
{
    const int vertexCount = 1025;
    const int stride = 12;
    byte[] payload = new byte[vertexCount * stride];
    var buffer = nuRenderPositionSummary.VertexBuffers[0] with
    {
        VertexCount = vertexCount,
        Stride = stride,
        DataOffset = 0,
        DataLength = payload.Length,
        Attributes = new[] { new TtGamesNuVertexAttribute(0, 3, 0, 12) }
    };
    using var inner = new MemoryStream(payload, writable: false);
    using var cancellation = new CancellationTokenSource();
    using var stream = new CancellationAfterBytesReadStream(
        inner, cancellation, bytesBeforeCancellation: 1024 * stride);
    Expect<OperationCanceledException>(() =>
        TtGamesNuRenderMeshPositionDecoder.DecodePositions(
            stream, payload.Length, buffer, cancellation.Token).ToArray());
    if (stream.BytesRead != 1024 * stride)
        throw new Exception(
            $"Streaming decoder read {stream.BytesRead} bytes before cancellation; expected exactly {1024 * stride}.");
});

Check("NuRenderMesh position decoder rejects unsupported position attribute types", () =>
{
    var unsupported = nuRenderPositionSummary.VertexBuffers[0] with
    {
        Attributes = new[] { new TtGamesNuVertexAttribute(0, 2, 0, 8) }
    };
    Expect<NotSupportedException>(() =>
        TtGamesNuRenderMeshPositionDecoder.Decode(nuRenderPositionFixture, unsupported));
});

Check("NuRenderMesh position decoder rejects duplicate position attributes", () =>
{
    var duplicate = nuRenderPositionSummary.VertexBuffers[0] with
    {
        Attributes = new[]
        {
            new TtGamesNuVertexAttribute(0, 3, 0, 12),
            new TtGamesNuVertexAttribute(0, 3, 0, 12)
        }
    };
    Expect<InvalidDataException>(() =>
        TtGamesNuRenderMeshPositionDecoder.Decode(nuRenderPositionFixture, duplicate));
});

Check("NuRenderMesh position decoder rejects non-finite vertex coordinates", () =>
{
    byte[] invalid = (byte[])nuRenderPositionFixture.Clone();
    BinaryPrimitives.WriteInt32LittleEndian(
        invalid.AsSpan(checked((int)nuRenderVertexPayloadOffset), 4),
        BitConverter.SingleToInt32Bits(float.NaN));
    Expect<InvalidDataException>(() =>
        TtGamesNuRenderMeshPositionDecoder.Decode(invalid, nuRenderPositionSummary.VertexBuffers[0]));
});

Check("NuRenderMesh position decoder rejects a payload range outside the source", () =>
{
    var invalid = nuRenderPositionSummary.VertexBuffers[0] with
    {
        DataOffset = nuRenderPositionFixture.Length - 4,
        DataLength = 24
    };
    Expect<InvalidDataException>(() =>
        TtGamesNuRenderMeshPositionDecoder.Decode(nuRenderPositionFixture, invalid));
});

Check("NuRenderMesh position decoder honors pre-cancellation", () =>
    Expect<OperationCanceledException>(() =>
        TtGamesNuRenderMeshPositionDecoder.Decode(
            nuRenderPositionFixture, nuRenderPositionSummary.VertexBuffers[0],
            new CancellationToken(true))));

Check("NuRenderMesh point-cloud exporter writes only positions and OBJ point elements", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-position-fixture.ghg");
        File.WriteAllBytes(sourcePath, nuRenderPositionFixture);
        var inventory = new TtGamesGhGChunkInventory(
            Path.GetFileName(sourcePath), nuRenderPositionFixture.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(nuRenderPositionFixture)),
            Array.Empty<long>(), Array.Empty<uint>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<string>())
        {
            NuRenderMeshBlocks = new[] { nuRenderPositionSummary }
        };
        string outputPath = Path.Combine(directory, "nure-position-cloud.obj");
        TtGamesMeshAfPointCloudExportSummary result =
            TtGamesNuRenderMeshPointCloudObjExporter.Export(sourcePath, inventory, outputPath);
        string obj = File.ReadAllText(outputPath);
        if (result.PartCount != 1 || result.VertexCount != 2 ||
            !obj.Contains("v 1 2 3", StringComparison.Ordinal) ||
            !obj.Contains("v 4 5 6", StringComparison.Ordinal) ||
            !obj.Contains("p 1 2", StringComparison.Ordinal) ||
            obj.Contains("\nf ", StringComparison.Ordinal) ||
            !obj.Contains("CoordinateSystem=unknown", StringComparison.Ordinal))
            throw new Exception("NuRenderMesh point-cloud OBJ did not preserve the expected positions or point-only limitation.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh point-cloud exporter writes Float4 positions as XYZ points", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        int payloadOffset = checked((int)nuRenderVertexPayloadOffset);
        byte[] fixture = new byte[nuRenderPositionFixture.Length + 8];
        Array.Copy(nuRenderPositionFixture, 0, fixture, 0, payloadOffset);
        float[] values = [1f, 2f, 3f, 1f, 4f, 5f, 6f, 1f];
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(
                fixture.AsSpan(payloadOffset + i * 4, 4),
                BitConverter.SingleToInt32Bits(values[i]));
        Array.Copy(nuRenderPositionFixture, payloadOffset + 24,
            fixture, payloadOffset + 32, nuRenderPositionFixture.Length - payloadOffset - 24);

        var buffer = nuRenderPositionSummary.VertexBuffers[0] with
        {
            Stride = 16,
            DataLength = 32,
            Attributes = new[] { new TtGamesNuVertexAttribute(0, 4, 0, 16) }
        };
        var block = nuRenderPositionSummary with { VertexBuffers = new[] { buffer } };
        string sourcePath = Path.Combine(directory, "nure-float4.ghg");
        File.WriteAllBytes(sourcePath, fixture);
        var inventory = new TtGamesGhGChunkInventory(
            Path.GetFileName(sourcePath), fixture.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fixture)),
            Array.Empty<long>(), Array.Empty<uint>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<string>())
        {
            NuRenderMeshBlocks = new[] { block }
        };
        string outputPath = Path.Combine(directory, "float4.obj");
        TtGamesMeshAfPointCloudExportSummary result =
            TtGamesNuRenderMeshPointCloudObjExporter.Export(sourcePath, inventory, outputPath);
        string obj = File.ReadAllText(outputPath);
        if (result.VertexCount != 2 ||
            !obj.Contains("v 1 2 3", StringComparison.Ordinal) ||
            !obj.Contains("v 4 5 6", StringComparison.Ordinal))
            throw new Exception("Float4 point-cloud export did not emit the expected XYZ values.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh point-cloud exporter never publishes partial vertices from an invalid buffer", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        byte[] invalidFixture = (byte[])nuRenderPositionFixture.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(
            invalidFixture.AsSpan(checked((int)nuRenderVertexPayloadOffset) + 12, 4),
            BitConverter.SingleToInt32Bits(float.PositiveInfinity));
        string sourcePath = Path.Combine(directory, "nure-position-invalid.ghg");
        File.WriteAllBytes(sourcePath, invalidFixture);
        var inventory = new TtGamesGhGChunkInventory(
            Path.GetFileName(sourcePath), invalidFixture.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(invalidFixture)),
            Array.Empty<long>(), Array.Empty<uint>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<string>())
        {
            NuRenderMeshBlocks = new[] { nuRenderPositionSummary }
        };
        string outputPath = Path.Combine(directory, "invalid.obj");
        byte[] existingDestination = "keep-existing-output"u8.ToArray();
        File.WriteAllBytes(outputPath, existingDestination);
        Expect<InvalidOperationException>(() =>
            TtGamesNuRenderMeshPointCloudObjExporter.Export(sourcePath, inventory, outputPath));
        if (!File.ReadAllBytes(outputPath).SequenceEqual(existingDestination))
            throw new Exception("Invalid buffer replaced the existing destination or published partial OBJ vertices.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh point-cloud exporter rejects a changed source fingerprint", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-position-changed.ghg");
        File.WriteAllBytes(sourcePath, nuRenderPositionFixture);
        var inventory = new TtGamesGhGChunkInventory(
            Path.GetFileName(sourcePath), nuRenderPositionFixture.Length,
            new string('0', 64), Array.Empty<long>(), Array.Empty<uint>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<string>())
        {
            NuRenderMeshBlocks = new[] { nuRenderPositionSummary }
        };
        Expect<InvalidDataException>(() =>
            TtGamesNuRenderMeshPointCloudObjExporter.Export(
                sourcePath, inventory, Path.Combine(directory, "changed.obj")));
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh point-cloud exporter honors cancellation before publishing output", () =>
{
    string directory = MakeTempDirectory();
    try
    {
        string sourcePath = Path.Combine(directory, "nure-position-cancel.ghg");
        File.WriteAllBytes(sourcePath, nuRenderPositionFixture);
        var inventory = new TtGamesGhGChunkInventory(
            Path.GetFileName(sourcePath), nuRenderPositionFixture.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(nuRenderPositionFixture)),
            Array.Empty<long>(), Array.Empty<uint>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<TtGamesGhGChunkObservation>(), Array.Empty<TtGamesGhGChunkObservation>(),
            Array.Empty<string>())
        {
            NuRenderMeshBlocks = new[] { nuRenderPositionSummary }
        };
        string outputPath = Path.Combine(directory, "cancelled.obj");
        Expect<OperationCanceledException>(() =>
            TtGamesNuRenderMeshPointCloudObjExporter.Export(
                sourcePath, inventory, outputPath, new CancellationToken(true)));
        if (File.Exists(outputPath))
            throw new Exception("Cancelled export published an OBJ file.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
});

Check("NuRenderMesh index diagnostics report all bounded width and byte-order candidates without selecting one", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(out _, out _, out _, out _, declaredIndexElementSize: 4);
    TtGamesNuRenderMeshBlockSummary summary = new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    TtGamesNuIndexInterpretation[] candidates = summary.IndexInterpretations.ToArray();
    if (candidates.Length != 4 ||
        !candidates.Any(x => x.ElementSize == 2 && x.ByteOrder == "big-endian") ||
        !candidates.Any(x => x.ElementSize == 2 && x.ByteOrder == "little-endian") ||
        !candidates.Any(x => x.ElementSize == 4 && x.ByteOrder == "big-endian") ||
        !candidates.Any(x => x.ElementSize == 4 && x.ByteOrder == "little-endian") ||
        candidates.Any(x => x.DecodedCount != 3 || !x.FitsDeclaredOuterBlock) ||
        !candidates.Where(x => x.ElementSize == 4).All(x => x.ReadsBeyondProvisionalExtent) ||
        !summary.Warnings.Any(x => x.Contains("Index diagnostic only", StringComparison.Ordinal)))
        throw new Exception("Index diagnostics did not preserve all bounded alternatives and their caveats.");
});

Check("NuRenderMesh index diagnostics decline multi-buffer layouts instead of guessing association", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(out _, out _, out _, out _, declaredIndexElementSize: 2);
    TtGamesNuRenderMeshBlockSummary summary = new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    var multiple = summary with { VertexBuffers = summary.VertexBuffers.Concat(
        new[] { summary.VertexBuffers[0] with { Index = 1 } }).ToArray() };
    if (TtGamesNuRenderMeshIndexDiagnostics.Analyze(fixture, multiple).Count != 0)
        throw new Exception("Index diagnostics guessed a multi-buffer association.");
});

Check("NuRenderMesh index diagnostics reject width hypotheses beyond the outer block", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(
        out _, out _, out _, out _, declaredIndexElementSize: 4);
    TtGamesNuRenderMeshBlockSummary original =
        new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    TtGamesNuIndexBufferSummary index = original.IndexBuffers[0];
    long boundedEnd = index.DataOffset + index.DataLength;
    TtGamesNuRenderMeshBlockSummary bounded = original with
    {
        OuterBlockSize = checked((uint)(boundedEnd - original.MarkerOffset))
    };
    TtGamesNuIndexInterpretation[] candidates =
        TtGamesNuRenderMeshIndexDiagnostics.Analyze(fixture, bounded).ToArray();
    if (candidates.Length != 4 ||
        candidates.Where(candidate => candidate.ElementSize == 2).Any(candidate =>
            !candidate.FitsDeclaredOuterBlock || candidate.DecodedCount != index.IndexCount) ||
        candidates.Where(candidate => candidate.ElementSize == 4).Any(candidate =>
            candidate.FitsDeclaredOuterBlock || candidate.DecodedCount != 0))
        throw new Exception("Index diagnostics decoded a width hypothesis beyond the declared outer block.");
});

Check("NuRenderMesh reader safely declines index diagnostics for multiple vertex buffers", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(
        out _, out _, out _, out long indexPayloadOffset, declaredIndexElementSize: 2);
    const int markerOffset = 4;
    int vertexArrayStart = markerOffset + 20;
    int endOfVertexArray = checked((int)indexPayloadOffset - 20);
    int vertexRecordLength = endOfVertexArray - vertexArrayStart;
    byte[] multiple = new byte[fixture.Length + vertexRecordLength];
    Array.Copy(fixture, 0, multiple, 0, endOfVertexArray);
    Array.Copy(fixture, vertexArrayStart, multiple, endOfVertexArray, vertexRecordLength);
    Array.Copy(fixture, endOfVertexArray, multiple,
        endOfVertexArray + vertexRecordLength, fixture.Length - endOfVertexArray);
    BinaryPrimitives.WriteUInt32BigEndian(multiple.AsSpan(markerOffset + 16, 4), 2);
    BinaryPrimitives.WriteUInt32BigEndian(multiple.AsSpan(0, 4),
        checked((uint)(multiple.Length - markerOffset)));

    TtGamesNuRenderMeshBlockSummary summary =
        new TtGamesNuRenderMeshBlockReader().Read(multiple, markerOffset);
    if (summary.VertexBuffers.Count != 2 ||
        summary.IndexInterpretations.Count != 0 ||
        !summary.Warnings.Any(warning => warning.Contains(
            "multiple non-empty vertex/index buffers", StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Reader did not safely decline index diagnostics for a multi-vertex-buffer block.");
});

Check("NuRenderMesh index diagnostics cap large candidate scans without decoding", () =>
{
    byte[] fixture = MakeNuRenderMeshFixture(out _, out _, out _, out _, declaredIndexElementSize: 2);
    TtGamesNuRenderMeshBlockSummary original = new TtGamesNuRenderMeshBlockReader().Read(fixture, 4);
    uint largeCount = checked((uint)TtGamesNuRenderMeshIndexDiagnostics.MaximumDiagnosticIndices + 1);
    long candidateLength = checked((long)largeCount * 2);
    TtGamesNuIndexBufferSummary index = original.IndexBuffers[0] with
    {
        IndexCount = largeCount,
        DataLength = candidateLength
    };
    int sourceLength = checked((int)(index.DataOffset + candidateLength));
    byte[] source = new byte[sourceLength];
    TtGamesNuRenderMeshBlockSummary block = original with
    {
        OuterBlockSize = checked((uint)(source.Length - original.MarkerOffset)),
        IndexBuffers = new[] { index }
    };
    TtGamesNuIndexInterpretation[] candidates =
        TtGamesNuRenderMeshIndexDiagnostics.Analyze(source, block).ToArray();
    if (candidates.Length != 4 ||
        candidates.Where(candidate => candidate.ElementSize == 2).Any(candidate =>
            !candidate.FitsDeclaredOuterBlock ||
            candidate.DecodedCount != 0 ||
            !candidate.Caveat.Contains("diagnostic limit", StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Large index hypotheses were not bounded by the diagnostic element limit.");
});

Check("MESH 0xAF provisional candidates bridge into independently labelled, structurally valid AssetScene meshes", () =>
{
    var candidate = new TtGamesMeshAfPartDataCandidate(
        "NXGMESHAF", 7, 3, 5, 1, 4,
        new[]
        {
            new System.Numerics.Vector3(0, 0, 0),
            new System.Numerics.Vector3(1, 0, 0),
            new System.Numerics.Vector3(0, 1, 0),
            new System.Numerics.Vector3(1, 1, 0)
        },
        0, 3, new ushort[] { 1, 2, 3 },
        "big", "unresolved", "unresolved", "unknown", Array.Empty<string>());
    TtGamesMeshAfAssetSceneImportResult imported =
        TtGamesMeshAfAssetSceneAdapter.Create(
            new byte[] { 1, 2, 3, 4 }, "candidate.ghg", new[] { candidate },
            "lego-batman-3");
    AssetScene scene = imported.Scene;
    if (imported.CandidatePartCount != 1 || imported.InterpretationCount != 2 ||
        scene.Meshes.Count != 2 || !AssetSceneValidator.Validate(scene).IsValid ||
        scene.Meshes.Any(mesh => mesh.Provenance.Decoder?.Confidence != ConfidenceLevel.Hypothesis) ||
        scene.Meshes.Any(mesh => mesh.Coordinates != CoordinateSystem.Unknown) ||
        scene.Meshes.Any(mesh => mesh.Indices.Primitive != PrimitiveType.TriangleList ||
            mesh.Indices.Count != 3 || mesh.Indices.Read(0) >= 4) ||
        scene.Meshes.Select(mesh => mesh.Provenance.Steps.Single().Parameters["indexBaseHypothesis"])
            .Distinct(StringComparer.Ordinal).Count() != 2 ||
        scene.Meshes.Any(mesh => !mesh.Provenance.Warnings.Any(warning =>
            warning.Code == "MESHAF-NOT-RETAIL-VERIFIED")))
        throw new Exception("MESH 0xAF AssetScene bridge did not preserve both explicit hypotheses and their provisional provenance.");
});

Console.WriteLine($"TT Games MESH 0xAF focused checks: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

internal sealed class CancellationAfterBytesReadStream : Stream
{
    private readonly Stream _inner;
    private readonly CancellationTokenSource _cancellation;
    private readonly long _bytesBeforeCancellation;

    public CancellationAfterBytesReadStream(
        Stream inner,
        CancellationTokenSource cancellation,
        long bytesBeforeCancellation)
    {
        _inner = inner;
        _cancellation = cancellation;
        _bytesBeforeCancellation = bytesBeforeCancellation;
    }

    public long BytesRead { get; private set; }
    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _inner.Read(buffer, offset, count);
        ObserveRead(read);
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        int read = _inner.Read(buffer);
        ObserveRead(read);
        return read;
    }

    private void ObserveRead(int read)
    {
        BytesRead += read;
        if (BytesRead >= _bytesBeforeCancellation)
            _cancellation.Cancel();
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner.Dispose();
        base.Dispose(disposing);
    }
}

