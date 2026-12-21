using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using PortingStudio.Services;

var joints = Enumerable.Range(0, 5)
    .Select(i => new SkeletonJoint("joint_" + i, i == 0 ? -1 : i - 1, Matrix4x4.Identity))
    .ToArray();
var mesh = new SkeletalMeshData(
    new[]
    {
        new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0),
        new Vector3(1, 1, 0), new Vector3(2, 1, 0)
    },
    joints,
    new IReadOnlyList<BoneWeight>[]
    {
        new[] { new BoneWeight(0, 1f) },
        new[] { new BoneWeight(1, 1f) },
        new[] { new BoneWeight(2, 1f) },
        new[] { new BoneWeight(3, 1f) },
        new[] { new BoneWeight(4, 1f) }
    },
    new[] { 0, 1, 2, 2, 3, 4 });

var service = new SkeletalPalettePartitionService();
SkeletalPalettePartitionResult result = service.Partition(mesh, 3);
Assert(result.Batches.Count == 2, "greedy partition creates two palette batches");
Assert(result.SourceTriangleCount == 2 && result.OutputTriangleCount == 2, "all triangles are retained");
Assert(result.Batches.All(batch => batch.GlobalJointIndices.Count <= 3), "palette limit is enforced");
Assert(result.OutputVertexCount == 6, "shared vertex is duplicated across batches");
Assert(result.DuplicatedVertexCount == 1, "one cross-batch vertex duplication is reported");
Assert(result.Batches[0].GlobalJointIndices.SequenceEqual(new[] { 0, 1, 2 }), "first palette is deterministic");
Assert(result.Batches[1].GlobalJointIndices.SequenceEqual(new[] { 2, 3, 4 }), "second palette is deterministic");

string outputDirectory = Path.Combine(Path.GetTempPath(), "PortingStudio.Palette.Tests." + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(outputDirectory);
try
{
    string outputPath = Path.Combine(outputDirectory, "partition.pspalette.json");
    new SkeletalPalettePartitionFileService().Save(outputPath, "source.psskel.json", result);
    using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(outputPath));
    Assert(saved.RootElement.GetProperty("schema").GetString() ==
        SkeletalPalettePartitionFileService.CurrentSchema, "versioned partition document is written");
    Assert(saved.RootElement.GetProperty("partition").GetProperty("batches").GetArrayLength() == 2,
        "all palette batches are serialized");
    JsonElement savedPosition = saved.RootElement.GetProperty("partition")
        .GetProperty("batches")[0].GetProperty("positions")[1];
    Assert(Math.Abs(savedPosition.GetProperty("x").GetSingle() - 1f) < 0.0001f,
        "Vector3 position fields are preserved in the JSON output");
    SkeletalPalettePartitionLoadResult loadedPartition =
        new SkeletalPalettePartitionFileService().Load(outputPath, mesh);
    Assert(loadedPartition.VerifiedBatches == 2 &&
        loadedPartition.VerifiedVertices == result.OutputVertexCount &&
        loadedPartition.VerifiedTriangles == result.OutputTriangleCount,
        "palette sidecar read-back validates local weights, global mappings and source topology");

    string duplicateRootPath = Path.Combine(outputDirectory, "duplicate-root.pspalette.json");
    string originalPaletteJson = File.ReadAllText(outputPath);
    const string schemaProperty = "\\"schema\\": \\"PortingStudio.SkeletalPalettePartition.v2\\"";
    Assert(originalPaletteJson.Contains(schemaProperty, StringComparison.Ordinal),
        "palette fixture contains its schema property");
    File.WriteAllText(duplicateRootPath, originalPaletteJson.Replace(
        schemaProperty, schemaProperty + ", " + schemaProperty, StringComparison.Ordinal));
    ExpectInvalidData(() => new SkeletalPalettePartitionFileService().Load(duplicateRootPath, mesh),
        "duplicate root JSON properties are rejected");

    string duplicateNestedPath = Path.Combine(outputDirectory, "duplicate-nested.pspalette.json");
    const string batchIndexProperty = "\\"batchIndex\\": 0";
    Assert(originalPaletteJson.Contains(batchIndexProperty, StringComparison.Ordinal),
        "palette fixture contains its batch index property");
    File.WriteAllText(duplicateNestedPath, originalPaletteJson.Replace(
        batchIndexProperty, batchIndexProperty + ", " + batchIndexProperty, StringComparison.Ordinal));
    ExpectInvalidData(() => new SkeletalPalettePartitionFileService().Load(duplicateNestedPath, mesh),
        "duplicate nested JSON properties are rejected");

    using (var cancelledPaletteLoad = new CancellationTokenSource())
    {
        cancelledPaletteLoad.Cancel();
        try
        {
            new SkeletalPalettePartitionFileService().Load(outputPath, mesh, cancelledPaletteLoad.Token);
            throw new Exception("pre-cancelled palette sidecar load should throw");
        }
        catch (OperationCanceledException) { }
    }

    string corruptedPath = Path.Combine(outputDirectory, "corrupted.pspalette.json");
    string corrupted = File.ReadAllText(outputPath).Replace(
        "\"jointIndex\": 0", "\"jointIndex\": 99", StringComparison.Ordinal);
    File.WriteAllText(corruptedPath, corrupted);
    ExpectInvalidData(() => new SkeletalPalettePartitionFileService().Load(corruptedPath, mesh),
        "out-of-range palette-local joint indices are rejected");

    string mismatchedSourcePath = Path.Combine(outputDirectory, "mismatched-source.pspalette.json");
    SkeletalPaletteBatch firstBatch = result.Batches[0];
    Vector3[] alteredPositions = firstBatch.Positions.ToArray();
    alteredPositions[0] += Vector3.UnitX;
    SkeletalPaletteBatch alteredBatch = firstBatch with { Positions = alteredPositions };
    SkeletalPalettePartitionResult mismatchedSource = result with
    {
        Batches = new[] { alteredBatch }.Concat(result.Batches.Skip(1)).ToArray()
    };
    new SkeletalPalettePartitionFileService().Save(
        mismatchedSourcePath, "source.psskel.json", mismatchedSource);
    ExpectInvalidData(
        () => new SkeletalPalettePartitionFileService().Load(mismatchedSourcePath, mesh),
        "palette sidecar positions must match their referenced source vertices");

    SkeletalMeshData attributedMesh = mesh with
    {
        Normals = Enumerable.Repeat(Vector3.UnitZ, mesh.Positions.Count).ToArray(),
        Tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), mesh.Positions.Count).ToArray(),
        TextureCoordinates = Enumerable.Range(0, mesh.Positions.Count)
            .Select(index => new Vector2(index * 0.25f, index * 0.5f)).ToArray()
    };
    SkeletalPalettePartitionResult attributedPartition = service.Partition(attributedMesh, 3);
    string attributedPath = Path.Combine(outputDirectory, "attributed.pspalette.json");
    new SkeletalPalettePartitionFileService().Save(
        attributedPath, "attributed.psskel.json", attributedPartition);
    SkeletalPalettePartitionLoadResult attributedLoad =
        new SkeletalPalettePartitionFileService().Load(attributedPath, attributedMesh);
    Assert(attributedLoad.VerifiedVertices == attributedPartition.OutputVertexCount,
        "palette sidecar preserves and validates optional normal, tangent and UV streams");

    SkeletalPaletteBatch attributedFirstBatch = attributedPartition.Batches[0];
    Vector3[] alteredNormals = attributedFirstBatch.Normals!.ToArray();
    alteredNormals[0] = -Vector3.UnitZ;
    SkeletalPalettePartitionResult alteredAttributePartition = attributedPartition with
    {
        Batches = new[]
        {
            attributedFirstBatch with { Normals = alteredNormals }
        }.Concat(attributedPartition.Batches.Skip(1)).ToArray()
    };
    string alteredAttributePath = Path.Combine(outputDirectory, "altered-attributes.pspalette.json");
    new SkeletalPalettePartitionFileService().Save(
        alteredAttributePath, "attributed.psskel.json", alteredAttributePartition);
    ExpectInvalidData(
        () => new SkeletalPalettePartitionFileService().Load(alteredAttributePath, attributedMesh),
        "palette sidecar optional attributes must match their source vertices");

    SkeletalPaletteBatch batchWithUnusedVertex = firstBatch with
    {
        SourceVertexIndices = firstBatch.SourceVertexIndices.Append(4).ToArray(),
        Positions = firstBatch.Positions.Append(mesh.Positions[4]).ToArray(),
        VertexWeights = firstBatch.VertexWeights
            .Append((IReadOnlyList<BoneWeight>)new[] { new BoneWeight(0, 1f) }).ToArray()
    };
    SkeletalPalettePartitionResult partitionWithUnusedVertex = result with
    {
        OutputVertexCount = result.OutputVertexCount + 1,
        DuplicatedVertexCount = result.DuplicatedVertexCount + 1,
        Batches = new[] { batchWithUnusedVertex }.Concat(result.Batches.Skip(1)).ToArray()
    };
    string unusedVertexPath = Path.Combine(outputDirectory, "unused-vertex.pspalette.json");
    new SkeletalPalettePartitionFileService().Save(
        unusedVertexPath, "source.psskel.json", partitionWithUnusedVertex);
    ExpectInvalidData(
        () => new SkeletalPalettePartitionFileService().Load(unusedVertexPath),
        "palette batches must not contain unreferenced output vertices");

    string skeletalPath = Path.Combine(outputDirectory, "source.psskel.json");
    new SkeletalInterchangeFileService().Save(skeletalPath, mesh);
    string streamOutput = Path.Combine(outputDirectory, "skinned-streams");
    Xbox360SkinnedVertexStreamPackageResult streamPackage =
        new Xbox360SkinnedVertexStreamPackageWriter().Write(skeletalPath, outputPath, streamOutput);
    Assert(streamPackage.Manifest.SchemaVersion == 2 && streamPackage.Manifest.VertexStride == 96 &&
        streamPackage.Manifest.Batches.Count == result.Batches.Count,
        "skinned vertex streams use the version-2 96-byte layout and preserve palette batches");
    Assert(streamPackage.Verification.IsValid &&
        streamPackage.Verification.VerticesVerified == result.OutputVertexCount &&
        streamPackage.Verification.TrianglesVerified == result.OutputTriangleCount,
        "skinned vertex/index payloads pass binary read-back verification");

    string skinnedManifestPath = Path.Combine(streamOutput,
        Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName);
    string originalSkinnedManifest = File.ReadAllText(skinnedManifestPath);
    const string skinnedSchemaProperty = "\"schemaVersion\": 2";
    if (!originalSkinnedManifest.Contains(skinnedSchemaProperty, StringComparison.Ordinal))
        throw new InvalidDataException("Skinned stream test fixture did not contain its expected schema version.");
    File.WriteAllText(skinnedManifestPath, originalSkinnedManifest.Replace(
        skinnedSchemaProperty, skinnedSchemaProperty + ", " + skinnedSchemaProperty,
        StringComparison.Ordinal));
    Assert(!new Xbox360SkinnedVertexStreamPackageWriter().Verify(streamOutput).IsValid,
        "duplicate JSON properties in skinned stream manifests are rejected");
    File.WriteAllText(skinnedManifestPath, originalSkinnedManifest);

    string unexpectedSkinnedFile = Path.Combine(streamOutput, "unexpected-extra.bin");
    File.WriteAllBytes(unexpectedSkinnedFile, new byte[] { 1, 2, 3, 4 });
    Assert(!new Xbox360SkinnedVertexStreamPackageWriter().Verify(streamOutput).IsValid,
        "unlisted files in skinned vertex-stream packages are rejected");
    File.Delete(unexpectedSkinnedFile);

    using (var cancelledVerification = new CancellationTokenSource())
    {
        cancelledVerification.Cancel();
        try
        {
            new Xbox360SkinnedVertexStreamPackageWriter().Verify(streamOutput, cancelledVerification.Token);
            throw new Exception("pre-cancelled skinned stream verification should throw");
        }
        catch (OperationCanceledException) { }
    }
    string firstVertexPayload = Path.Combine(streamOutput, streamPackage.Manifest.Batches[0].VertexRelativePath);
    byte[] vertexPayload = File.ReadAllBytes(firstVertexPayload);
    Assert(vertexPayload.Length == 3 * Xbox360SkinnedVertexStreamPackageWriter.VertexStride,
        "skinned vertex payload uses exactly 96 bytes per vertex");
    Assert(Math.Abs(BitConverter.Int32BitsToSingle(
        BinaryPrimitives.ReadInt32LittleEndian(vertexPayload.AsSpan(0, 4))) - 0f) < 0.0001f &&
        BinaryPrimitives.ReadUInt16LittleEndian(vertexPayload.AsSpan(48, 2)) == 0 &&
        Math.Abs(BitConverter.Int32BitsToSingle(
            BinaryPrimitives.ReadInt32LittleEndian(vertexPayload.AsSpan(64, 4))) - 1f) < 0.0001f,
        "binary payload stores FLOAT3 position, palette-local UInt16 joint and FLOAT32 weight at version-2 documented offsets");
    string firstIndexPayload = Path.Combine(streamOutput, streamPackage.Manifest.Batches[0].IndexRelativePath);
    byte[] indexPayload = File.ReadAllBytes(firstIndexPayload);
    Assert(indexPayload.Length == 3 * sizeof(uint) &&
        BinaryPrimitives.ReadUInt32LittleEndian(indexPayload.AsSpan(0, 4)) == 0 &&
        BinaryPrimitives.ReadUInt32LittleEndian(indexPayload.AsSpan(4, 4)) == 1 &&
        BinaryPrimitives.ReadUInt32LittleEndian(indexPayload.AsSpan(8, 4)) == 2,
        "index payload stores triangle indices as little-endian UInt32");
    using (var tamper = new FileStream(firstVertexPayload, FileMode.Open, FileAccess.Write, FileShare.None))
        tamper.WriteByte(0xFF);
    Assert(!new Xbox360SkinnedVertexStreamPackageWriter().Verify(streamOutput).IsValid,
        "tampered skinned vertex payload fails package verification");
}
finally
{
    try { Directory.Delete(outputDirectory, true); } catch { }
}

foreach (SkeletalPaletteBatch batch in result.Batches)
{
    for (int i = 0; i < batch.TriangleIndices.Count; i++)
        Assert(batch.TriangleIndices[i] >= 0 && batch.TriangleIndices[i] < batch.Positions.Count,
            "batch indices address local vertices");
    for (int vertex = 0; vertex < batch.VertexWeights.Count; vertex++)
        foreach (BoneWeight influence in batch.VertexWeights[vertex])
        {
            Assert(influence.JointIndex >= 0 && influence.JointIndex < batch.GlobalJointIndices.Count,
                "skin weights use palette-local joint indices");
            int sourceVertex = batch.SourceVertexIndices[vertex];
            int globalJoint = batch.GlobalJointIndices[influence.JointIndex];
            Assert(mesh.VertexWeights[sourceVertex].Any(source => source.JointIndex == globalJoint),
                "palette-local weights map back to the original joint");
        }
}

SkeletalPalettePartitionResult repeated = service.Partition(mesh, 3);
Assert(repeated.Batches.SelectMany(x => x.GlobalJointIndices).SequenceEqual(
    result.Batches.SelectMany(x => x.GlobalJointIndices)), "partition order is deterministic");
ExpectArgumentOutOfRange(() => service.Partition(mesh, 0), "zero palette limit is rejected");
ExpectInvalidData(() => service.Partition(mesh, 2), "a triangle that cannot fit the palette is rejected");

using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
try
{
    service.Partition(mesh, 3, cancelled.Token);
    throw new Exception("pre-cancelled partition should throw");
}
catch (OperationCanceledException) { }

Console.WriteLine("Skeletal palette partition tests passed; 0 failures.");

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception("Assertion failed: " + message);
}

static void ExpectArgumentOutOfRange(Action action, string message)
{
    try { action(); }
    catch (ArgumentOutOfRangeException) { return; }
    throw new Exception("Expected ArgumentOutOfRangeException: " + message);
}

static void ExpectInvalidData(Action action, string message)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Expected InvalidDataException: " + message);
}
