using System.Numerics;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360SkinnedVertexStreamBatch(
    int BatchIndex,
    int VertexCount,
    int TriangleCount,
    int PaletteJointCount,
    IReadOnlyList<int> GlobalJointIndices,
    string VertexRelativePath,
    long VertexBytes,
    string VertexSha256,
    string IndexRelativePath,
    long IndexBytes,
    string IndexSha256);

public sealed record Xbox360SkinnedVertexStreamManifest(
    int SchemaVersion,
    string PackageKind,
    string SourceSkeletalFile,
    string SourceSkeletalSha256,
    string SourcePaletteFile,
    string SourcePaletteSha256,
    int SourceVertexCount,
    int SourceTriangleCount,
    int OutputVertexCount,
    int OutputTriangleCount,
    int JointCount,
    int WeightedVertices,
    int MaximumInfluencesPerVertex,
    int AnimationClips,
    int AnimationTracks,
    int AnimationKeyframes,
    int VertexStride,
    string VertexByteOrder,
    string IndexFormat,
    string IndexByteOrder,
    IReadOnlyList<string> Attributes,
    IReadOnlyList<Xbox360SkinnedVertexStreamBatch> Batches,
    IReadOnlyList<string> Limitations);

public sealed record Xbox360SkinnedVertexStreamVerification(
    bool IsValid,
    int FilesVerified,
    int BatchesVerified,
    int VerticesVerified,
    int TrianglesVerified,
    long PayloadBytes,
    IReadOnlyList<string> Issues);

public sealed record Xbox360SkinnedVertexStreamPackageResult(
    string OutputDirectory,
    string ManifestPath,
    Xbox360SkinnedVertexStreamManifest Manifest,
    Xbox360SkinnedVertexStreamVerification Verification);

/// <summary>
/// Serializes palette-partitioned skeletal geometry into an explicit, bounded
/// application-defined vertex/index intermediate. It is not an XDK declaration,
/// XG/XPR resource, compiled skinning shader or console-ready asset.
/// </summary>
public sealed class Xbox360SkinnedVertexStreamPackageWriter
{
    public const string ManifestFileName = "portingstudio-xbox360-skinned-streams.json";
    public const int VertexStride = 96;
    private const int MaximumBatches = 100_000;
    private const int MaximumPackageEntries = MaximumBatches * 3 + 1;
    private const int MaximumOutputVertices = 20_000_000;
    private const int MaximumTriangles = 10_000_000;
    private const long MaximumPayloadBytes = 1024L * 1024 * 1024;
    private const int HashBufferSize = 128 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public Xbox360SkinnedVertexStreamPackageResult Write(
        string skeletalInterchangePath,
        string palettePartitionPath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skeletalInterchangePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(palettePartitionPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string skeletonPath = Path.GetFullPath(skeletalInterchangePath);
        string palettePath = Path.GetFullPath(palettePartitionPath);
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (!File.Exists(skeletonPath))
            throw new FileNotFoundException("Skeletal interchange source was not found.", skeletonPath);
        if (!File.Exists(palettePath))
            throw new FileNotFoundException("Skeletal palette partition source was not found.", palettePath);
        FileSystemPathSafety.RejectReparsePoints(skeletonPath, "Skinned stream skeleton source");
        FileSystemPathSafety.RejectReparsePoints(palettePath, "Skinned stream palette source");
        if (new FileInfo(skeletonPath).Length is <= 0 or > SkeletalInterchangeFileService.MaximumFileBytes)
            throw new InvalidDataException("Skeletal interchange source is outside the supported size limit.");
        if (new FileInfo(palettePath).Length is <= 0 or > SkeletalPalettePartitionFileService.MaximumFileBytes)
            throw new InvalidDataException("Skeletal palette source is outside the supported size limit.");
        FileSystemPathSafety.RejectReparsePoints(output, "Skinned stream output");
        if (IsWithin(output, skeletonPath) || IsWithin(output, palettePath))
            throw new InvalidOperationException("Skinned stream output cannot contain either source sidecar.");
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("Skinned vertex-stream output already exists; choose a new directory.");

        string skeletonHash = HashFile(skeletonPath, cancellationToken);
        string paletteHash = HashFile(palettePath, cancellationToken);
        SkeletalInterchangeLoadResult skeletal =
            new SkeletalInterchangeFileService().Load(skeletonPath, cancellationToken);
        SkeletalPalettePartitionLoadResult palette =
            new SkeletalPalettePartitionFileService().Load(
                palettePath, skeletal.Document.Mesh, cancellationToken);
        SkeletalPalettePartitionResult partition = palette.Document.Partition;
        if (partition.Batches.Count is < 1 or > MaximumBatches ||
            partition.OutputVertexCount > MaximumOutputVertices ||
            partition.OutputTriangleCount > MaximumTriangles)
            throw new InvalidDataException("Skinned vertex-stream source exceeds the supported batch or geometry limits.");

        string parent = Path.GetDirectoryName(output)
            ?? throw new InvalidOperationException("Skinned vertex-stream output parent could not be determined.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Skinned vertex-stream output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "Skinned vertex-stream output parent");
        string staging = Path.Combine(parent, ".PortingStudio-SkinnedStreams-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "Skinned vertex-stream staging directory");

        try
        {
            string batchDirectory = Path.Combine(staging, "batches");
            Directory.CreateDirectory(batchDirectory);
            var records = new List<Xbox360SkinnedVertexStreamBatch>(partition.Batches.Count);
            long payloadBytes = 0;
            for (int i = 0; i < partition.Batches.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SkeletalPaletteBatch batch = partition.Batches[i];
                string vertexRelative = $"batches/{i:D5}.vertices.bin";
                string indexRelative = $"batches/{i:D5}.indices.bin";
                string vertexPath = Path.Combine(staging, vertexRelative.Replace('/', Path.DirectorySeparatorChar));
                string indexPath = Path.Combine(staging, indexRelative.Replace('/', Path.DirectorySeparatorChar));

                WriteVertexPayload(vertexPath, batch, cancellationToken);
                WriteIndexPayload(indexPath, batch.TriangleIndices, cancellationToken);
                long vertexBytes = new FileInfo(vertexPath).Length;
                long indexBytes = new FileInfo(indexPath).Length;
                payloadBytes = checked(payloadBytes + vertexBytes + indexBytes);
                if (payloadBytes > MaximumPayloadBytes)
                    throw new InvalidDataException("Skinned vertex-stream payloads exceed the 1 GiB package limit.");

                records.Add(new Xbox360SkinnedVertexStreamBatch(
                    i, batch.Positions.Count, batch.TriangleIndices.Count / 3,
                    batch.GlobalJointIndices.Count, batch.GlobalJointIndices.ToArray(),
                    vertexRelative, vertexBytes, HashFile(vertexPath, cancellationToken),
                    indexRelative, indexBytes, HashFile(indexPath, cancellationToken)));
            }

            string[] limitations =
            [
                "This is an application-defined skinned vertex/index intermediate, not an Xbox 360 XDK vertex declaration, XG/XPR resource or compiled GPU fetch descriptor.",
                "Vertex layout reserves 96 little-endian bytes: Position FLOAT3@0, optional Normal FLOAT3@12, optional Tangent FLOAT4@24, optional TEXCOORD_0 FLOAT2@40, eight palette-local UInt16 blend indices@48 and eight FLOAT32 blend weights@64. Missing optional attributes are zero-filled and omitted from the manifest attribute list.",
                "Index payloads use UInt32 little-endian so palette batches are not artificially limited to 65535 vertices.",
                "The 75-joint palette cap is a conservative planning limit, not a verified hardware or title-specific limit.",
                "Colors, additional UV sets, morph targets, LODs, collision, animation compression, runtime bindings and native resource packaging are not generated."
            ];
            var manifest = new Xbox360SkinnedVertexStreamManifest(
                2, "PortingStudio.Xbox360SkinnedVertexStreamIntermediate",
                Path.GetFileName(skeletonPath), skeletonHash,
                Path.GetFileName(palettePath), paletteHash,
                skeletal.MeshReport.VertexCount, skeletal.MeshReport.TriangleCount,
                partition.OutputVertexCount, partition.OutputTriangleCount,
                skeletal.MeshReport.JointCount, skeletal.MeshReport.WeightedVertexCount,
                skeletal.MeshReport.MaximumInfluencesPerVertex,
                skeletal.Document.Animation is null ? 0 : 1,
                skeletal.AnimationReport?.TrackCount ?? 0,
                skeletal.AnimationReport?.KeyframeCount ?? 0,
                VertexStride, "LittleEndian", "UInt32", "LittleEndian",
                BuildAttributeLayout(skeletal.Document.Mesh),
                records.AsReadOnly(), limitations);

            string manifestPath = Path.Combine(staging, ManifestFileName);
            using (var stream = new FileStream(
                manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                HashBufferSize, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, manifest, JsonOptions);
                stream.Flush(true);
            }

            Xbox360SkinnedVertexStreamVerification verification =
                VerifyAgainstSource(staging, skeletonPath, palettePath, cancellationToken);
            if (!verification.IsValid)
                throw new InvalidDataException(
                    "Generated skinned vertex-stream package failed read-back verification: " +
                    string.Join("; ", verification.Issues.Take(12)));

            if (!string.Equals(skeletonHash, HashFile(skeletonPath, cancellationToken), StringComparison.Ordinal) ||
                !string.Equals(paletteHash, HashFile(palettePath, cancellationToken), StringComparison.Ordinal))
                throw new IOException("Skeletal source sidecars changed while the skinned vertex-stream package was generated.");
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("Skinned vertex-stream output appeared during generation; refusing to overwrite it.");
            Directory.Move(staging, output);

            return new Xbox360SkinnedVertexStreamPackageResult(
                output, Path.Combine(output, ManifestFileName), manifest, verification);
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "Skinned vertex-stream staging cleanup"); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Verifies the generated skinned payloads against the exact skeletal
    /// interchange and palette-partition sidecars, not only their manifest hashes.
    /// </summary>
    public Xbox360SkinnedVertexStreamVerification VerifyAgainstSource(
        string packageDirectory,
        string skeletalInterchangePath,
        string palettePartitionPath,
        CancellationToken cancellationToken = default)
    {
        Xbox360SkinnedVertexStreamVerification integrity = Verify(packageDirectory, cancellationToken);
        if (!integrity.IsValid)
            return integrity;

        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(skeletalInterchangePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(palettePartitionPath);
            cancellationToken.ThrowIfCancellationRequested();
            string root = Path.GetFullPath(packageDirectory);
            string skeletonPath = Path.GetFullPath(skeletalInterchangePath);
            string palettePath = Path.GetFullPath(palettePartitionPath);
            if (!File.Exists(skeletonPath) || !File.Exists(palettePath))
                throw new FileNotFoundException("The skeletal interchange or palette source sidecar is missing.");
            FileSystemPathSafety.RejectReparsePoints(skeletonPath, "Source-validated skeletal interchange");
            FileSystemPathSafety.RejectReparsePoints(palettePath, "Source-validated palette partition");
            if (new FileInfo(skeletonPath).Length is <= 0 or > SkeletalInterchangeFileService.MaximumFileBytes)
                throw new InvalidDataException("Source skeletal interchange is outside the supported size limit.");
            if (new FileInfo(palettePath).Length is <= 0 or > SkeletalPalettePartitionFileService.MaximumFileBytes)
                throw new InvalidDataException("Source palette partition is outside the supported size limit.");

            string skeletonHash = HashFile(skeletonPath, cancellationToken);
            string paletteHash = HashFile(palettePath, cancellationToken);
            string manifestPath = Path.Combine(root, ManifestFileName);
            Xbox360SkinnedVertexStreamManifest? manifest;
            using (var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                manifest = JsonSerializer.Deserialize<Xbox360SkinnedVertexStreamManifest>(stream, JsonOptions);
            if (manifest is null ||
                !Path.GetFileName(skeletonPath).Equals(manifest.SourceSkeletalFile, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(palettePath).Equals(manifest.SourcePaletteFile, StringComparison.OrdinalIgnoreCase) ||
                !skeletonHash.Equals(manifest.SourceSkeletalSha256, StringComparison.OrdinalIgnoreCase) ||
                !paletteHash.Equals(manifest.SourcePaletteSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Skeletal or palette source identity/hash differs from the skinned vertex-stream manifest.");

            SkeletalInterchangeLoadResult skeletal =
                new SkeletalInterchangeFileService().Load(skeletonPath, cancellationToken);
            SkeletalPalettePartitionLoadResult palette =
                new SkeletalPalettePartitionFileService().Load(
                    palettePath, skeletal.Document.Mesh, cancellationToken);
            SkeletalPalettePartitionResult partition = palette.Document.Partition;
            SkeletalMeshValidationReport meshReport = skeletal.MeshReport;
            if (manifest.SourceVertexCount != meshReport.VertexCount ||
                manifest.SourceTriangleCount != meshReport.TriangleCount ||
                manifest.JointCount != meshReport.JointCount ||
                manifest.WeightedVertices != meshReport.WeightedVertexCount ||
                manifest.MaximumInfluencesPerVertex != meshReport.MaximumInfluencesPerVertex ||
                manifest.OutputVertexCount != partition.OutputVertexCount ||
                manifest.OutputTriangleCount != partition.OutputTriangleCount ||
                manifest.Batches.Count != partition.Batches.Count ||
                manifest.AnimationClips != (skeletal.Document.Animation is null ? 0 : 1) ||
                manifest.AnimationTracks != (skeletal.AnimationReport?.TrackCount ?? 0) ||
                manifest.AnimationKeyframes != (skeletal.AnimationReport?.KeyframeCount ?? 0) ||
                !manifest.Attributes.SequenceEqual(BuildAttributeLayout(skeletal.Document.Mesh), StringComparer.Ordinal))
                throw new InvalidDataException("Skinned vertex-stream manifest geometry, skeleton, animation or attribute totals differ from the source sidecars.");

            int verticesVerified = 0;
            int trianglesVerified = 0;
            for (int batchIndex = 0; batchIndex < partition.Batches.Count; batchIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SkeletalPaletteBatch expected = partition.Batches[batchIndex];
                Xbox360SkinnedVertexStreamBatch actual = manifest.Batches[batchIndex];
                if (actual.BatchIndex != batchIndex ||
                    actual.VertexCount != expected.Positions.Count ||
                    actual.TriangleCount != expected.TriangleIndices.Count / 3 ||
                    actual.PaletteJointCount != expected.GlobalJointIndices.Count ||
                    !actual.GlobalJointIndices.SequenceEqual(expected.GlobalJointIndices))
                    throw new InvalidDataException($"Skinned vertex-stream batch {batchIndex} metadata differs from the source palette partition.");

                string vertexRelative = $"batches/{batchIndex:D5}.vertices.bin";
                string indexRelative = $"batches/{batchIndex:D5}.indices.bin";
                if (actual.VertexRelativePath != vertexRelative || actual.IndexRelativePath != indexRelative)
                    throw new InvalidDataException($"Skinned vertex-stream batch {batchIndex} payload paths are not canonical.");
                string vertexPath = ResolveSourcePayloadPath(root, vertexRelative);
                string indexPath = ResolveSourcePayloadPath(root, indexRelative);
                long expectedVertexBytes = checked((long)expected.Positions.Count * VertexStride);
                long expectedIndexBytes = checked((long)expected.TriangleIndices.Count * sizeof(uint));
                if (new FileInfo(vertexPath).Length != expectedVertexBytes ||
                    new FileInfo(indexPath).Length != expectedIndexBytes)
                    throw new InvalidDataException($"Skinned vertex-stream batch {batchIndex} payload size differs from its source geometry.");

                using (var vertexStream = new FileStream(vertexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var indexStream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Span<byte> record = stackalloc byte[VertexStride];
                    for (int vertexIndex = 0; vertexIndex < expected.Positions.Count; vertexIndex++)
                    {
                        if ((vertexIndex & 1023) == 0)
                            cancellationToken.ThrowIfCancellationRequested();
                        vertexStream.ReadExactly(record);
                        Vector3 position = expected.Positions[vertexIndex];
                        if (!FloatBitsEqual(ReadFloat(record, 0), position.X) ||
                            !FloatBitsEqual(ReadFloat(record, 4), position.Y) ||
                            !FloatBitsEqual(ReadFloat(record, 8), position.Z))
                            throw new InvalidDataException($"Skinned batch {batchIndex} vertex {vertexIndex} position differs from the source palette partition.");

                        if (!CompareOptionalVector3(record, 12, expected.Normals?[vertexIndex]) ||
                            !CompareOptionalVector4(record, 24, expected.Tangents?[vertexIndex]) ||
                            !CompareOptionalVector2(record, 40, expected.TextureCoordinates?[vertexIndex]))
                            throw new InvalidDataException($"Skinned batch {batchIndex} vertex {vertexIndex} optional attributes differ from the source palette partition.");

                        IReadOnlyList<BoneWeight> weights = expected.VertexWeights[vertexIndex];
                        if (weights.Count is < 1 or > 8)
                            throw new InvalidDataException($"Skinned batch {batchIndex} vertex {vertexIndex} has an unsupported source influence count.");
                        for (int influence = 0; influence < 8; influence++)
                        {
                            ushort expectedJoint = influence < weights.Count
                                ? checked((ushort)weights[influence].JointIndex)
                                : (ushort)0;
                            float expectedWeight = influence < weights.Count ? weights[influence].Weight : 0f;
                            ushort actualJoint = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(48 + influence * 2, 2));
                            float actualWeight = ReadFloat(record, 64 + influence * 4);
                            if (actualJoint != expectedJoint || !FloatBitsEqual(actualWeight, expectedWeight))
                                throw new InvalidDataException($"Skinned batch {batchIndex} vertex {vertexIndex} influence {influence} differs from the source palette partition.");
                        }
                    }

                    Span<byte> indexBytes = stackalloc byte[sizeof(uint)];
                    for (int index = 0; index < expected.TriangleIndices.Count; index++)
                    {
                        if ((index & 4095) == 0)
                            cancellationToken.ThrowIfCancellationRequested();
                        indexStream.ReadExactly(indexBytes);
                        if (BinaryPrimitives.ReadUInt32LittleEndian(indexBytes) != checked((uint)expected.TriangleIndices[index]))
                            throw new InvalidDataException($"Skinned batch {batchIndex} index {index} differs from the source palette partition.");
                    }
                    if (vertexStream.Position != vertexStream.Length || indexStream.Position != indexStream.Length)
                        throw new InvalidDataException($"Skinned batch {batchIndex} contains trailing payload bytes.");
                }

                verticesVerified = checked(verticesVerified + expected.Positions.Count);
                trianglesVerified = checked(trianglesVerified + expected.TriangleIndices.Count / 3);
            }

            if (verticesVerified != partition.OutputVertexCount ||
                trianglesVerified != partition.OutputTriangleCount)
                throw new InvalidDataException("Source-validated skinned stream aggregate totals do not match the palette partition.");
            if (!skeletonHash.Equals(HashFile(skeletonPath, cancellationToken), StringComparison.OrdinalIgnoreCase) ||
                !paletteHash.Equals(HashFile(palettePath, cancellationToken), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Skeletal or palette source sidecar changed during source-aware verification.");

            // Re-run package integrity after the source comparison so a payload
            // or manifest replacement during the second read cannot pass.
            Xbox360SkinnedVertexStreamVerification finalIntegrity = Verify(root, cancellationToken);
            if (!finalIntegrity.IsValid)
                throw new InvalidDataException("Skinned package changed during source-aware verification: " +
                    string.Join("; ", finalIntegrity.Issues.Take(8)));
            return finalIntegrity with
            {
                IsValid = true,
                BatchesVerified = partition.Batches.Count,
                VerticesVerified = verticesVerified,
                TrianglesVerified = trianglesVerified
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                   JsonException or ArgumentException or InvalidOperationException or
                                   OverflowException or NotSupportedException or System.Security.SecurityException)
        {
            return integrity with
            {
                IsValid = false,
                Issues = integrity.Issues.Concat(new[] { "Source skeletal comparison failed: " + ex.Message }).ToArray()
            };
        }
    }

    private static string ResolveSourcePayloadPath(string root, string relativePath)
    {
        FileSystemPathSafety.RejectReparsePoints(root, "Source-validated skinned package root");
        string fullPath = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string relative = Path.GetRelativePath(root, fullPath);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, PathComparison()) ||
            !File.Exists(fullPath))
            throw new InvalidDataException("A source-validated skinned payload is missing or escapes its package.");
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Source-validated skinned payload");
        return fullPath;
    }

    private static bool FloatBitsEqual(float left, float right) =>
        BitConverter.SingleToInt32Bits(left) == BitConverter.SingleToInt32Bits(right);

    private static bool CompareOptionalVector2(ReadOnlySpan<byte> record, int offset, Vector2? expected)
    {
        Vector2 value = expected ?? Vector2.Zero;
        return FloatBitsEqual(ReadFloat(record, offset), value.X) &&
            FloatBitsEqual(ReadFloat(record, offset + 4), value.Y);
    }

    private static bool CompareOptionalVector3(ReadOnlySpan<byte> record, int offset, Vector3? expected)
    {
        Vector3 value = expected ?? Vector3.Zero;
        return FloatBitsEqual(ReadFloat(record, offset), value.X) &&
            FloatBitsEqual(ReadFloat(record, offset + 4), value.Y) &&
            FloatBitsEqual(ReadFloat(record, offset + 8), value.Z);
    }

    private static bool CompareOptionalVector4(ReadOnlySpan<byte> record, int offset, Vector4? expected)
    {
        Vector4 value = expected ?? Vector4.Zero;
        return FloatBitsEqual(ReadFloat(record, offset), value.X) &&
            FloatBitsEqual(ReadFloat(record, offset + 4), value.Y) &&
            FloatBitsEqual(ReadFloat(record, offset + 8), value.Z) &&
            FloatBitsEqual(ReadFloat(record, offset + 12), value.W);
    }

    public Xbox360SkinnedVertexStreamVerification Verify(
        string packageDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(packageDirectory);
        var issues = new List<string>();
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException(root);
        FileSystemPathSafety.RejectReparsePoints(root, "Skinned vertex-stream package root");
        string manifestPath = Path.Combine(root, ManifestFileName);
        if (!File.Exists(manifestPath))
            return Failure("Skinned vertex-stream manifest is missing.");
        FileSystemPathSafety.RejectReparsePoints(manifestPath, "Skinned vertex-stream manifest");

        Xbox360SkinnedVertexStreamManifest? manifest;
        try
        {
            byte[] manifestBytes;
            using (var stream = new FileStream(
                manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan))
            {
                if (stream.Length is <= 0 or > 64L * 1024 * 1024)
                    return Failure("Skinned vertex-stream manifest is outside the supported size limit.");
                manifestBytes = new byte[checked((int)stream.Length)];
                stream.ReadExactly(manifestBytes);
                if (stream.ReadByte() != -1 || stream.Length != manifestBytes.LongLength)
                    return Failure("Skinned vertex-stream manifest changed while it was being read.");
            }
            using JsonDocument document = JsonDocument.Parse(manifestBytes,
                new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                HasDuplicateProperties(document.RootElement))
                return Failure("Skinned vertex-stream manifest must be a JSON object without duplicate property names.");
            manifest = document.RootElement.Deserialize<Xbox360SkinnedVertexStreamManifest>(JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Failure("Skinned vertex-stream manifest could not be read: " + ex.Message);
        }

        if (manifest is null || manifest.SchemaVersion != 2 ||
            manifest.PackageKind != "PortingStudio.Xbox360SkinnedVertexStreamIntermediate" ||
            manifest.VertexStride != VertexStride ||
            manifest.VertexByteOrder != "LittleEndian" ||
            manifest.IndexFormat != "UInt32" || manifest.IndexByteOrder != "LittleEndian" ||
            manifest.Attributes is null ||
            !IsSupportedAttributeLayout(manifest.Attributes) ||
            manifest.Batches is null || manifest.Batches.Count is < 1 or > MaximumBatches ||
            manifest.JointCount is < 1 or > 256 ||
            manifest.SourceVertexCount is < 1 or > 10_000_000 ||
            manifest.SourceTriangleCount is < 1 or > MaximumTriangles ||
            manifest.OutputVertexCount is < 1 or > MaximumOutputVertices ||
            manifest.OutputTriangleCount != manifest.SourceTriangleCount ||
            (manifest.WeightedVertices < 0 || manifest.WeightedVertices > manifest.SourceVertexCount) ||
            manifest.MaximumInfluencesPerVertex is < 1 or > 8 ||
            manifest.AnimationClips is < 0 or > 1 ||
            manifest.AnimationTracks < 0 || manifest.AnimationKeyframes < 0 ||
            (manifest.AnimationClips == 0 && (manifest.AnimationTracks != 0 || manifest.AnimationKeyframes != 0)) ||
            !IsSha256(manifest.SourceSkeletalSha256) || !IsSha256(manifest.SourcePaletteSha256) ||
            manifest.Limitations is null || manifest.Limitations.Count == 0)
            return Failure("Skinned vertex-stream manifest schema, layout or summary is invalid.");

        long payloadBytes = 0;
        int filesVerified = 0, verticesVerified = 0, trianglesVerified = 0, batchesVerified = 0;
        var expectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestFileName };
        for (int i = 0; i < manifest.Batches.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360SkinnedVertexStreamBatch batch = manifest.Batches[i];
            if (batch is null || batch.BatchIndex != i ||
                batch.VertexCount is < 3 or > MaximumOutputVertices ||
                batch.TriangleCount is < 1 or > MaximumTriangles ||
                batch.PaletteJointCount is < 1 or > 75 ||
                batch.GlobalJointIndices is null || batch.GlobalJointIndices.Count != batch.PaletteJointCount)
            {
                issues.Add($"Batch {i} metadata is invalid.");
                continue;
            }

            var uniqueGlobalJoints = new HashSet<int>();
            bool invalidGlobalJoint = false;
            for (int jointIndex = 0; jointIndex < batch.GlobalJointIndices.Count; jointIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int joint = batch.GlobalJointIndices[jointIndex];
                if (joint < 0 || joint >= manifest.JointCount || !uniqueGlobalJoints.Add(joint))
                {
                    invalidGlobalJoint = true;
                    break;
                }
            }
            if (invalidGlobalJoint)
            {
                issues.Add($"Batch {i} global joint palette contains an invalid or duplicate joint index.");
                continue;
            }

            string expectedVertex = $"batches/{i:D5}.vertices.bin";
            string expectedIndex = $"batches/{i:D5}.indices.bin";
            if (batch.VertexRelativePath != expectedVertex || batch.IndexRelativePath != expectedIndex)
            {
                issues.Add($"Batch {i} payload paths are invalid.");
                continue;
            }
            expectedFiles.Add(expectedVertex);
            expectedFiles.Add(expectedIndex);
            long expectedVertexBytes = checked((long)batch.VertexCount * VertexStride);
            long expectedIndexBytes = checked((long)batch.TriangleCount * 3 * sizeof(uint));
            if (batch.VertexBytes != expectedVertexBytes || batch.IndexBytes != expectedIndexBytes)
            {
                issues.Add($"Batch {i} payload lengths do not match its declared geometry.");
                continue;
            }
            payloadBytes = checked(payloadBytes + expectedVertexBytes + expectedIndexBytes);
            if (payloadBytes > MaximumPayloadBytes)
            {
                issues.Add("Skinned vertex-stream payloads exceed the 1 GiB verification limit.");
                break;
            }

            string vertexPath = Path.GetFullPath(Path.Combine(root, expectedVertex));
            string indexPath = Path.GetFullPath(Path.Combine(root, expectedIndex));
            if (!IsWithin(root, vertexPath) || !IsWithin(root, indexPath))
            {
                issues.Add($"Batch {i} payload path escapes the package root.");
                continue;
            }
            try
            {
                FileSystemPathSafety.RejectReparsePoints(vertexPath, "Skinned vertex payload");
                FileSystemPathSafety.RejectReparsePoints(indexPath, "Skinned index payload");
                if (!VerifyHash(vertexPath, expectedVertexBytes, batch.VertexSha256, cancellationToken) ||
                    !VerifyHash(indexPath, expectedIndexBytes, batch.IndexSha256, cancellationToken))
                {
                    issues.Add($"Batch {i} payload is missing or fails its SHA-256/size check.");
                    continue;
                }
                if (!ValidateVertexPayload(vertexPath, batch.VertexCount, batch.PaletteJointCount,
                    manifest.Attributes.Contains("NORMAL:FLOAT32x3@12", StringComparer.Ordinal),
                    manifest.Attributes.Contains("TANGENT:FLOAT32x4@24", StringComparer.Ordinal),
                    manifest.Attributes.Contains("TEXCOORD_0:FLOAT32x2@40", StringComparer.Ordinal),
                    cancellationToken) ||
                    !ValidateIndexPayload(indexPath, batch.VertexCount, batch.TriangleCount, cancellationToken))
                {
                    issues.Add($"Batch {i} vertex/index payload contains invalid values.");
                    continue;
                }

                // Recheck both digests after the semantic read-back. This closes
                // the gap between the initial hash pass and the separate payload
                // readers, preventing a mid-verification replacement from passing.
                if (!VerifyHash(vertexPath, expectedVertexBytes, batch.VertexSha256, cancellationToken) ||
                    !VerifyHash(indexPath, expectedIndexBytes, batch.IndexSha256, cancellationToken))
                {
                    issues.Add($"Batch {i} payload changed during verification.");
                    continue;
                }
                filesVerified += 2;
                batchesVerified++;
                verticesVerified = checked(verticesVerified + batch.VertexCount);
                trianglesVerified = checked(trianglesVerified + batch.TriangleCount);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException)
            {
                issues.Add($"Batch {i} payload verification failed: {ex.Message}");
            }
        }

        foreach (string file in EnumerateFiles(root, cancellationToken))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!expectedFiles.Contains(relative))
                issues.Add($"Unexpected skinned vertex-stream package file: {relative}");
        }
        if (filesVerified + 1 != expectedFiles.Count)
            issues.Add("Skinned vertex-stream file verification count is inconsistent.");
        if (verticesVerified != manifest.OutputVertexCount ||
            trianglesVerified != manifest.OutputTriangleCount ||
            trianglesVerified != manifest.SourceTriangleCount)
            issues.Add("Skinned vertex-stream aggregate geometry counts do not match the manifest/source summary.");

        return new Xbox360SkinnedVertexStreamVerification(
            issues.Count == 0, filesVerified + 1, batchesVerified,
            verticesVerified, trianglesVerified, payloadBytes, issues);

        Xbox360SkinnedVertexStreamVerification Failure(string message) =>
            new(false, 0, 0, 0, 0, 0, [message]);
    }

    private static void WriteVertexPayload(string path, SkeletalPaletteBatch batch, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, HashBufferSize, FileOptions.SequentialScan);
        Span<byte> buffer = stackalloc byte[VertexStride];
        for (int vertex = 0; vertex < batch.Positions.Count; vertex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            buffer.Clear();
            var position = batch.Positions[vertex];
            WriteFloat(buffer, 0, position.X);
            WriteFloat(buffer, 4, position.Y);
            WriteFloat(buffer, 8, position.Z);
            if (batch.Normals is not null)
            {
                Vector3 normal = batch.Normals[vertex];
                WriteFloat(buffer, 12, normal.X); WriteFloat(buffer, 16, normal.Y); WriteFloat(buffer, 20, normal.Z);
            }
            if (batch.Tangents is not null)
            {
                Vector4 tangent = batch.Tangents[vertex];
                WriteFloat(buffer, 24, tangent.X); WriteFloat(buffer, 28, tangent.Y);
                WriteFloat(buffer, 32, tangent.Z); WriteFloat(buffer, 36, tangent.W);
            }
            if (batch.TextureCoordinates is not null)
            {
                Vector2 uv = batch.TextureCoordinates[vertex];
                WriteFloat(buffer, 40, uv.X); WriteFloat(buffer, 44, uv.Y);
            }
            IReadOnlyList<BoneWeight> weights = batch.VertexWeights[vertex];
            if (weights.Count is < 1 or > 8)
                throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} has an unsupported influence count.");
            float sum = 0;
            for (int influence = 0; influence < weights.Count; influence++)
            {
                BoneWeight weight = weights[influence];
                if (weight.JointIndex < 0 || weight.JointIndex >= batch.GlobalJointIndices.Count ||
                    !float.IsFinite(weight.Weight) || weight.Weight <= 0)
                    throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} has an invalid influence.");
                BinaryPrimitives.WriteUInt16LittleEndian(buffer.Slice(48 + influence * 2, 2), checked((ushort)weight.JointIndex));
                WriteFloat(buffer, 64 + influence * 4, weight.Weight);
                sum += weight.Weight;
            }
            if (Math.Abs(sum - 1f) > 0.001f)
                throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} weights do not sum to one.");
            stream.Write(buffer);
        }
        stream.Flush(true);
    }

    private static void WriteIndexPayload(string path, IReadOnlyList<int> indices, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, HashBufferSize, FileOptions.SequentialScan);
        Span<byte> value = stackalloc byte[4];
        foreach (int index in indices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index < 0)
                throw new InvalidDataException("Skinned vertex-stream index cannot be negative.");
            BinaryPrimitives.WriteUInt32LittleEndian(value, checked((uint)index));
            stream.Write(value);
        }
        stream.Flush(true);
    }

    private static bool ValidateVertexPayload(string path, int vertexCount, int paletteCount,
        bool hasNormals, bool hasTangents, bool hasTextureCoordinates, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, HashBufferSize, FileOptions.SequentialScan);
        Span<byte> buffer = stackalloc byte[VertexStride];
        for (int vertex = 0; vertex < vertexCount; vertex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(buffer);
            float x = ReadFloat(buffer, 0), y = ReadFloat(buffer, 4), z = ReadFloat(buffer, 8);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                return false;
            if (hasNormals)
            {
                float nx = ReadFloat(buffer, 12), ny = ReadFloat(buffer, 16), nz = ReadFloat(buffer, 20);
                if (!float.IsFinite(nx) || !float.IsFinite(ny) || !float.IsFinite(nz) ||
                    nx * nx + ny * ny + nz * nz < 1e-12f) return false;
            }
            if (hasTangents)
            {
                float tx = ReadFloat(buffer, 24), ty = ReadFloat(buffer, 28);
                float tz = ReadFloat(buffer, 32), tw = ReadFloat(buffer, 36);
                if (!float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(tz) ||
                    !float.IsFinite(tw) || tx * tx + ty * ty + tz * tz < 1e-12f ||
                    Math.Abs(Math.Abs(tw) - 1f) > 0.001f) return false;
            }
            if (hasTextureCoordinates &&
                (!float.IsFinite(ReadFloat(buffer, 40)) || !float.IsFinite(ReadFloat(buffer, 44)))) return false;
            float total = 0;
            bool zeroSeen = false;
            for (int influence = 0; influence < 8; influence++)
            {
                ushort joint = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(48 + influence * 2, 2));
                float weight = ReadFloat(buffer, 64 + influence * 4);
                if (!float.IsFinite(weight) || weight < 0)
                    return false;
                if (weight == 0)
                {
                    zeroSeen = true;
                    if (joint != 0) return false;
                    continue;
                }
                if (zeroSeen || joint >= paletteCount)
                    return false;
                total += weight;
            }
            if (Math.Abs(total - 1f) > 0.001f)
                return false;
        }
        return stream.Position == stream.Length;
    }

    private static bool ValidateIndexPayload(string path, int vertexCount, int triangleCount, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, HashBufferSize, FileOptions.SequentialScan);
        Span<byte> value = stackalloc byte[4];
        for (int i = 0; i < triangleCount * 3; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(value);
            if (BinaryPrimitives.ReadUInt32LittleEndian(value) >= vertexCount)
                return false;
        }
        return stream.Position == stream.Length;
    }

    private static IReadOnlyList<string> BuildAttributeLayout(SkeletalMeshData mesh)
    {
        var attributes = new List<string> { "POSITION:FLOAT32x3@0" };
        if (mesh.Normals is not null) attributes.Add("NORMAL:FLOAT32x3@12");
        if (mesh.Tangents is not null) attributes.Add("TANGENT:FLOAT32x4@24");
        if (mesh.TextureCoordinates is not null) attributes.Add("TEXCOORD_0:FLOAT32x2@40");
        attributes.Add("BLENDINDICES:UINT16x8@48");
        attributes.Add("BLENDWEIGHT:FLOAT32x8@64");
        return attributes.AsReadOnly();
    }

    private static bool IsSupportedAttributeLayout(IReadOnlyList<string>? attributes)
    {
        if (attributes is null) return false;
        var expected = new List<string> { "POSITION:FLOAT32x3@0" };
        foreach (string optional in new[]
        {
            "NORMAL:FLOAT32x3@12",
            "TANGENT:FLOAT32x4@24",
            "TEXCOORD_0:FLOAT32x2@40"
        })
            if (attributes.Contains(optional, StringComparer.Ordinal)) expected.Add(optional);
        expected.Add("BLENDINDICES:UINT16x8@48");
        expected.Add("BLENDWEIGHT:FLOAT32x8@64");
        return attributes.SequenceEqual(expected, StringComparer.Ordinal);
    }

    private static void WriteFloat(Span<byte> buffer, int offset, float value)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException("Skinned vertex payload contains a non-finite float.");
        BinaryPrimitives.WriteInt32LittleEndian(buffer.Slice(offset, 4), BitConverter.SingleToInt32Bits(value));
    }

    private static float ReadFloat(ReadOnlySpan<byte> buffer, int offset) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(offset, 4)));

    private static bool VerifyHash(string path, long expectedLength, string expectedHash, CancellationToken cancellationToken)
    {
        if (!File.Exists(path) || !IsSha256(expectedHash))
            return false;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, HashBufferSize, FileOptions.SequentialScan);
        if (stream.Length != expectedLength)
            return false;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[HashBufferSize];
        long bytesRead = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bytesRead = checked(bytesRead + read);
            if (bytesRead > expectedLength) return false;
            hash.AppendData(buffer, 0, read);
        }

        cancellationToken.ThrowIfCancellationRequested();
        string actualHash = Convert.ToHexString(hash.GetHashAndReset());
        return bytesRead == expectedLength &&
            string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase) &&
            stream.Length == expectedLength;
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, HashBufferSize, FileOptions.SequentialScan);
        byte[] buffer = new byte[HashBufferSize];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static IEnumerable<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        int entriesScanned = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "Skinned vertex-stream package directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entriesScanned > MaximumPackageEntries)
                    throw new InvalidDataException(
                        $"Skinned vertex-stream package exceeds the {MaximumPackageEntries:N0}-entry verification limit.");
                FileSystemPathSafety.RejectReparsePoints(entry, "Skinned vertex-stream package entry");
                if (Directory.Exists(entry)) pending.Push(entry);
                else yield return entry;
            }
        }
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name) || HasDuplicateProperties(property.Value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                if (HasDuplicateProperties(item)) return true;
        }
        return false;
    }

    private static bool IsSha256(string value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
