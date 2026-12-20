using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360VertexStreamAttribute(
    string Semantic,
    string Format,
    int Offset,
    int SizeBytes,
    bool Normalized);

public sealed record Xbox360VertexStreamPayload(
    string RelativePath,
    long SizeBytes,
    string Sha256);

public sealed record Xbox360VertexStreamSubmesh(
    int Index,
    string MaterialName,
    int VertexCount,
    int IndexCount,
    int TriangleCount,
    int VertexStride,
    IReadOnlyList<Xbox360VertexStreamAttribute> Attributes,
    Xbox360VertexStreamPayload VertexPayload,
    Xbox360VertexStreamPayload IndexPayload);

public sealed record Xbox360VertexStreamManifest(
    int SchemaVersion,
    DateTimeOffset CreatedUtc,
    string PackageKind,
    string SourceFileName,
    string SourceSha256,
    ushort SourcePsmbVersion,
    int SubmeshCount,
    int VertexCount,
    int TriangleCount,
    string IndexFormat,
    string ByteOrder,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<Xbox360VertexStreamSubmesh> Submeshes);

public sealed record Xbox360VertexStreamPackageResult(
    string OutputDirectory,
    string ManifestPath,
    Xbox360VertexStreamManifest Manifest,
    Xbox360VertexStreamPackageVerificationReport Verification);

/// <summary>
/// Converts engine-neutral PSMB data into an application-defined vertex/index
/// stream intermediate. The layout labels are proposals, not an XDK-native
/// vertex declaration or a console-ready Xenos resource.
/// </summary>
public sealed class Xbox360VertexStreamPackageWriter
{
    public const string ManifestFileName = "portingstudio-xbox360-vertex-streams.json";
    private const long MaximumPackagePayloadBytes = 1024L * 1024 * 1024;
    private const int HashBufferSize = 128 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly string[] PackageLimitations =
    [
        "This is an application-defined vertex/index stream intermediate, not a native Xbox 360 XG/XPR resource or compiled GPU fetch descriptor.",
        "FLOAT3, SHORT4N and FLOAT16_2 are descriptive vertex-format labels; XDK declaration acceptance, fetch constants, stream binding and hardware alignment are not validated.",
        "Payload byte order is little-endian for this intermediate. Xbox 360-native resource byte order and title-specific fetch behavior are not inferred.",
        "Positions and UVs preserve the PSMB coordinate values; no game-specific axis, unit, UV-origin or winding convention is inferred.",
        "Skinning, bone indices/weights, vertex colors, morph targets, animation, LODs and collision streams are not represented."
    ];

    private readonly IndexedMeshBufferReader _reader;

    public Xbox360VertexStreamPackageWriter(IndexedMeshBufferReader? reader = null)
        => _reader = reader ?? new IndexedMeshBufferReader();

    public Xbox360VertexStreamPackageResult Write(
        string psmbPath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(psmbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(psmbPath);
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (!File.Exists(source))
            throw new FileNotFoundException("The PSMB source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "PSMB source");
        if (string.Equals(source, output, PathComparison()))
            throw new InvalidOperationException("The vertex-stream package cannot overwrite its PSMB source.");
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("The vertex-stream package output already exists; choose a new directory.");

        using var sourceGuard = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        long sourceLength = sourceGuard.Length;
        IndexedMeshBufferDocument document = _reader.Read(source, cancellationToken);
        if (document.Submeshes.Count is < 1 or > 100_000)
            throw new InvalidDataException("PSMB submesh count is outside the supported vertex-stream package limit.");

        string sourceHash = HashFile(source, cancellationToken);
        if (sourceGuard.Length != sourceLength)
            throw new IOException("The PSMB source length changed while its integrity hash was calculated.");

        string parent = Path.GetDirectoryName(output)
            ?? throw new InvalidOperationException("The vertex-stream output directory has no parent folder.");
        // Check existing ancestors before creation so a linked parent is never traversed
        // by Directory.CreateDirectory. Recheck afterward to catch a changed path.
        FileSystemPathSafety.RejectReparsePoints(parent, "Vertex-stream package parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "Vertex-stream package parent");

        string staging = Path.Combine(parent, ".PortingStudio-VertexStreams-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "Vertex-stream staging directory");

        try
        {
            string submeshDirectory = Path.Combine(staging, "submeshes");
            Directory.CreateDirectory(submeshDirectory);
            FileSystemPathSafety.RejectReparsePoints(submeshDirectory, "Vertex-stream submesh directory");
            var records = new List<Xbox360VertexStreamSubmesh>(document.Submeshes.Count);
            long totalPayloadBytes = 0;
            int totalVertices = 0;
            int totalTriangles = 0;

            for (int i = 0; i < document.Submeshes.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IndexedMeshSubmesh submesh = document.Submeshes[i];
                bool hasTangents = submesh.Tangents is not null;
                if (hasTangents && submesh.Tangents!.Count != submesh.Vertices.Count)
                    throw new InvalidDataException($"PSMB submesh {i} has an inconsistent tangent count.");

                int stride = hasTangents ? 32 : 24;
                long vertexBytes = checked((long)submesh.Vertices.Count * stride);
                long indexBytes = checked((long)submesh.Indices.Count * sizeof(ushort));
                totalPayloadBytes = checked(totalPayloadBytes + vertexBytes + indexBytes);
                if (totalPayloadBytes > MaximumPackagePayloadBytes)
                    throw new InvalidDataException("Vertex-stream payloads exceed the 1 GiB aggregate package limit.");

                string vertexRelative = $"submeshes/{i:D4}.vertices.bin";
                string indexRelative = $"submeshes/{i:D4}.indices.bin";
                string vertexPath = Path.Combine(staging, vertexRelative.Replace('/', Path.DirectorySeparatorChar));
                string indexPath = Path.Combine(staging, indexRelative.Replace('/', Path.DirectorySeparatorChar));

                Xbox360VertexStreamPayload vertexPayload = WriteVertexPayload(
                    vertexPath, submesh, hasTangents, stride, cancellationToken);
                Xbox360VertexStreamPayload indexPayload = WriteIndexPayload(
                    indexPath, submesh.Indices, cancellationToken);

                IReadOnlyList<Xbox360VertexStreamAttribute> attributes = BuildAttributes(hasTangents);
                records.Add(new Xbox360VertexStreamSubmesh(
                    i,
                    submesh.MaterialName,
                    submesh.Vertices.Count,
                    submesh.Indices.Count,
                    submesh.Indices.Count / 3,
                    stride,
                    attributes,
                    vertexPayload,
                    indexPayload));

                totalVertices = checked(totalVertices + submesh.Vertices.Count);
                totalTriangles = checked(totalTriangles + submesh.Indices.Count / 3);
            }

            var manifest = new Xbox360VertexStreamManifest(
                SchemaVersion: 1,
                CreatedUtc: DateTimeOffset.UtcNow,
                PackageKind: "PortingStudio.Xbox360VertexStreamIntermediate",
                SourceFileName: Path.GetFileName(source),
                SourceSha256: sourceHash,
                SourcePsmbVersion: document.Version,
                SubmeshCount: records.Count,
                VertexCount: totalVertices,
                TriangleCount: totalTriangles,
                IndexFormat: "UInt16",
                ByteOrder: "LittleEndian",
                Limitations: PackageLimitations,
                Submeshes: records.AsReadOnly());

            cancellationToken.ThrowIfCancellationRequested();
            string stagedManifest = Path.Combine(staging, ManifestFileName);
            using (var stream = new FileStream(
                stagedManifest, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                HashBufferSize, FileOptions.SequentialScan))
            {
                JsonSerializer.Serialize(stream, manifest, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            Xbox360VertexStreamPackageVerificationReport verification =
                new Xbox360VertexStreamPackageVerifier().VerifyAgainstSource(staging, source, cancellationToken);
            if (!verification.IsValid)
                throw new InvalidDataException(
                    "The staged vertex-stream package failed source-aware read-back verification: " +
                    string.Join("; ", verification.Issues.Take(8)));

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("The vertex-stream package destination appeared during generation; refusing to overwrite it.");
            Directory.Move(staging, output);

            string manifestPath = Path.Combine(output, ManifestFileName);
            return new Xbox360VertexStreamPackageResult(
                output, manifestPath, manifest, verification with
                {
                    PackageDirectory = output
                });
        }
        finally
        {
            // Staging is application-owned, but never recursively traverse a
            // path that may have been replaced by a reparse point.
            try
            {
                FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "Vertex-stream package staging cleanup");
            }
            catch
            {
                // Preserve the original write or verification failure.
            }
        }
    }

    internal static void ValidatePayloadsAgainstSource(
        string packageRoot,
        IndexedMeshBufferDocument source,
        IReadOnlyList<Xbox360VertexStreamSubmesh> manifestSubmeshes,
        CancellationToken cancellationToken)
    {
        if (manifestSubmeshes.Count != source.Submeshes.Count)
            throw new InvalidDataException("Vertex-stream manifest submesh count differs from the source PSMB.");

        for (int submeshIndex = 0; submeshIndex < source.Submeshes.Count; submeshIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IndexedMeshSubmesh sourceSubmesh = source.Submeshes[submeshIndex];
            Xbox360VertexStreamSubmesh manifest = manifestSubmeshes[submeshIndex]
                ?? throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} metadata is missing.");
            bool hasTangents = sourceSubmesh.Tangents is not null;
            int stride = hasTangents ? 32 : 24;
            if (manifest.VertexPayload is null || manifest.IndexPayload is null ||
                manifest.Index != submeshIndex ||
                !string.Equals(manifest.MaterialName, sourceSubmesh.MaterialName, StringComparison.Ordinal) ||
                manifest.VertexCount != sourceSubmesh.Vertices.Count ||
                manifest.IndexCount != sourceSubmesh.Indices.Count ||
                manifest.VertexStride != stride)
                throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} metadata differs from its source PSMB.");

            string expectedVertexRelativePath = $"submeshes/{submeshIndex:D4}.vertices.bin";
            string expectedIndexRelativePath = $"submeshes/{submeshIndex:D4}.indices.bin";
            string vertexPath = ResolveSourceValidatedPayloadPath(
                packageRoot, manifest.VertexPayload.RelativePath, expectedVertexRelativePath);
            string indexPath = ResolveSourceValidatedPayloadPath(
                packageRoot, manifest.IndexPayload.RelativePath, expectedIndexRelativePath);

            long expectedVertexBytes = checked((long)manifest.VertexCount * stride);
            long expectedIndexBytes = checked((long)manifest.IndexCount * sizeof(ushort));
            if (new FileInfo(vertexPath).Length != expectedVertexBytes ||
                new FileInfo(indexPath).Length != expectedIndexBytes)
                throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} payload lengths differ from its declared geometry.");

            using (var vertexStream = new FileStream(vertexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var indexStream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] vertexBytes = new byte[stride];
                byte[] indexBytes = new byte[sizeof(ushort)];
                for (int vertexIndex = 0; vertexIndex < sourceSubmesh.Vertices.Count; vertexIndex++)
                {
                    if ((vertexIndex & 1023) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    vertexStream.ReadExactly(vertexBytes);
                    ReadOnlySpan<byte> data = vertexBytes;
                    IndexedMeshVertex expected = sourceSubmesh.Vertices[vertexIndex];

                    if (BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0, 4)) != BitConverter.SingleToInt32Bits(expected.PositionX) ||
                        BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4, 4)) != BitConverter.SingleToInt32Bits(expected.PositionY) ||
                        BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8, 4)) != BitConverter.SingleToInt32Bits(expected.PositionZ))
                        throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} vertex {vertexIndex} position differs from its source PSMB.");

                    (float nx, float ny, float nz) = Normalize(expected.NormalX, expected.NormalY, expected.NormalZ, "normal");
                    if (ReadPackedSNorm16(data, 12) != QuantizeSNorm16(nx) ||
                        ReadPackedSNorm16(data, 14) != QuantizeSNorm16(ny) ||
                        ReadPackedSNorm16(data, 16) != QuantizeSNorm16(nz) ||
                        ReadPackedSNorm16(data, 18) != 0)
                        throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} vertex {vertexIndex} normal differs from its source PSMB.");

                    int uvOffset = 20;
                    if (hasTangents)
                    {
                        IndexedMeshTangent tangent = sourceSubmesh.Tangents![vertexIndex];
                        (float tx, float ty, float tz) = NormalizeTangent(
                            tangent.X, tangent.Y, tangent.Z, nx, ny, nz);
                        if (ReadPackedSNorm16(data, 20) != QuantizeSNorm16(tx) ||
                            ReadPackedSNorm16(data, 22) != QuantizeSNorm16(ty) ||
                            ReadPackedSNorm16(data, 24) != QuantizeSNorm16(tz) ||
                            ReadPackedSNorm16(data, 26) != QuantizeSNorm16(tangent.Handedness))
                            throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} vertex {vertexIndex} tangent differs from its source PSMB.");
                        uvOffset = 28;
                    }

                    ushort expectedU = BitConverter.HalfToUInt16Bits((Half)expected.TextureU);
                    ushort expectedV = BitConverter.HalfToUInt16Bits((Half)expected.TextureV);
                    if (BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(uvOffset, 2)) != expectedU ||
                        BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(uvOffset + 2, 2)) != expectedV)
                        throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} vertex {vertexIndex} UV differs from its source PSMB.");
                }

                for (int index = 0; index < sourceSubmesh.Indices.Count; index++)
                {
                    if ((index & 4095) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    indexStream.ReadExactly(indexBytes);
                    if (BinaryPrimitives.ReadUInt16LittleEndian(indexBytes) != sourceSubmesh.Indices[index])
                        throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} index {index} differs from its source PSMB.");
                }

                if (vertexStream.Position != vertexStream.Length || indexStream.Position != indexStream.Length)
                    throw new InvalidDataException($"Vertex-stream submesh {submeshIndex} payload contains trailing bytes.");
            }
        }
    }

    private static string ResolveSourceValidatedPayloadPath(
        string packageRoot,
        string relativePath,
        string expectedRelativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        if (!string.Equals(relativePath, expectedRelativePath, StringComparison.Ordinal))
            throw new InvalidDataException("A source-validated vertex-stream payload path is not canonical.");

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot));
        FileSystemPathSafety.RejectReparsePoints(root, "Source-validated vertex-stream package root");
        string fullPath = Path.GetFullPath(Path.Combine(
            root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string relative = Path.GetRelativePath(root, fullPath);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
            !File.Exists(fullPath))
            throw new InvalidDataException("A source-validated vertex-stream payload is missing or escapes its package.");

        // VerifyAgainstSource performs a full package audit before reaching this
        // comparison. Re-check the complete path here as well because this
        // method opens the payloads a second time, after that audit has ended.
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Source-validated vertex-stream payload");
        return fullPath;
    }

    private static short ReadPackedSNorm16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, sizeof(short)));

    private static short QuantizeSNorm16(float value)
    {
        int quantized = (int)Math.Round(
            Math.Clamp(value, -1f, 1f) * short.MaxValue,
            MidpointRounding.AwayFromZero);
        return checked((short)Math.Clamp(quantized, -short.MaxValue, short.MaxValue));
    }

    private static Xbox360VertexStreamPayload WriteVertexPayload(
        string path,
        IndexedMeshSubmesh submesh,
        bool hasTangents,
        int stride,
        CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            HashBufferSize, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[stride];

        for (int i = 0; i < submesh.Vertices.Count; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            IndexedMeshVertex vertex = submesh.Vertices[i];
            Span<byte> data = buffer;
            WriteSingle(data, 0, vertex.PositionX);
            WriteSingle(data, 4, vertex.PositionY);
            WriteSingle(data, 8, vertex.PositionZ);

            (float nx, float ny, float nz) = Normalize(vertex.NormalX, vertex.NormalY, vertex.NormalZ, "normal");
            WriteSNorm16(data, 12, nx);
            WriteSNorm16(data, 14, ny);
            WriteSNorm16(data, 16, nz);
            WriteSNorm16(data, 18, 0);

            int uvOffset = 20;
            if (hasTangents)
            {
                IndexedMeshTangent tangent = submesh.Tangents![i];
                (float tx, float ty, float tz) =
                    NormalizeTangent(tangent.X, tangent.Y, tangent.Z, nx, ny, nz);
                if (!float.IsFinite(tangent.Handedness) ||
                    Math.Abs(Math.Abs(tangent.Handedness) - 1f) > 0.025f)
                    throw new InvalidDataException("A PSMB tangent handedness value must be approximately -1 or +1.");
                WriteSNorm16(data, 20, tx);
                WriteSNorm16(data, 22, ty);
                WriteSNorm16(data, 24, tz);
                WriteSNorm16(data, 26, tangent.Handedness);
                uvOffset = 28;
            }

            WriteHalf(data, uvOffset, vertex.TextureU);
            WriteHalf(data, uvOffset + 2, vertex.TextureV);

            stream.Write(buffer);
            hash.AppendData(buffer);
        }

        stream.Flush(flushToDisk: true);
        return new Xbox360VertexStreamPayload(
            Path.GetRelativePath(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, path)
                .Replace('\\', '/'),
            stream.Length,
            Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static Xbox360VertexStreamPayload WriteIndexPayload(
        string path,
        IReadOnlyList<ushort> indices,
        CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            HashBufferSize, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[sizeof(ushort)];

        for (int i = 0; i < indices.Count; i++)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteUInt16LittleEndian(buffer, indices[i]);
            stream.Write(buffer);
            hash.AppendData(buffer);
        }

        stream.Flush(flushToDisk: true);
        return new Xbox360VertexStreamPayload(
            Path.GetRelativePath(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, path)
                .Replace('\\', '/'),
            stream.Length,
            Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static IReadOnlyList<Xbox360VertexStreamAttribute> BuildAttributes(bool hasTangents)
    {
        var attributes = new List<Xbox360VertexStreamAttribute>
        {
            new("POSITION", "FLOAT3", 0, 12, false),
            new("NORMAL", "SHORT4N", 12, 8, true)
        };
        if (hasTangents)
            attributes.Add(new("TANGENT", "SHORT4N", 20, 8, true));
        attributes.Add(new("TEXCOORD0", "FLOAT16_2", hasTangents ? 28 : 20, 4, false));
        return attributes.AsReadOnly();
    }

    private static (float X, float Y, float Z) Normalize(float x, float y, float z, string label)
    {
        double length = Math.Sqrt((double)x * x + (double)y * y + (double)z * z);
        if (!double.IsFinite(length) || length < 1e-12)
            throw new InvalidDataException($"A PSMB {label} vector has zero or invalid length.");
        return ((float)(x / length), (float)(y / length), (float)(z / length));
    }

    private static (float X, float Y, float Z) NormalizeTangent(
        float x, float y, float z,
        float normalX, float normalY, float normalZ)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            throw new InvalidDataException("A PSMB tangent vector contains a non-finite component.");

        // Apply Gram-Schmidt against the normalized normal before packing.
        double projection = (double)x * normalX + (double)y * normalY + (double)z * normalZ;
        float orthogonalX = (float)(x - projection * normalX);
        float orthogonalY = (float)(y - projection * normalY);
        float orthogonalZ = (float)(z - projection * normalZ);
        return Normalize(orthogonalX, orthogonalY, orthogonalZ, "orthogonalized tangent");
    }

    private static void WriteSingle(Span<byte> destination, int offset, float value)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException("A vertex position contains a non-finite value.");
        BinaryPrimitives.WriteInt32LittleEndian(
            destination.Slice(offset, sizeof(float)),
            BitConverter.SingleToInt32Bits(value));
    }

    private static void WriteSNorm16(Span<byte> destination, int offset, float value)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException("A normalized vertex component is non-finite.");
        int quantized = (int)Math.Round(
            Math.Clamp(value, -1f, 1f) * short.MaxValue,
            MidpointRounding.AwayFromZero);
        short packed = checked((short)Math.Clamp(quantized, -short.MaxValue, short.MaxValue));
        BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(offset, sizeof(short)), packed);
    }

    private static void WriteHalf(Span<byte> destination, int offset, float value)
    {
        if (!float.IsFinite(value))
            throw new InvalidDataException("A texture coordinate is non-finite.");
        Half half = (Half)value;
        if (!Half.IsFinite(half))
            throw new InvalidDataException("A texture coordinate exceeds the finite FLOAT16 range.");
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination.Slice(offset, sizeof(ushort)),
            BitConverter.HalfToUInt16Bits(half));
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            HashBufferSize, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[HashBufferSize];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
