using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using PortingStudio.Services;

namespace PortingStudio.Services;

public sealed record TtGamesNuRenderMeshPositionBuffer(
    int BufferIndex,
    uint VertexCount,
    int Stride,
    long SourceOffset,
    int PositionAttributeOffset,
    IReadOnlyList<Vector3> Positions);

/// <summary>
/// Experimental position-only decoder for the newer NuRenderMesh-style layout.
/// It supports only the community-observed Position/Float3 and Position/Float4 combinations and
/// little-endian vertex scalars. No index, topology, transform or platform
/// conversion semantics are inferred.
/// </summary>
public static class TtGamesNuRenderMeshPositionDecoder
{
    public const int MaximumVertexCount = TtGamesNuRenderMeshBlockReader.MaximumVertexCount;
    public const long MaximumSourceBytes = TtGamesNuRenderMeshBlockReader.MaximumBlockBytes;
    private const byte PositionSemantic = 0;
    private const byte Float3Type = 3;
    private const byte Float4Type = 4;

    public static TtGamesNuRenderMeshPositionBuffer Decode(
        ReadOnlySpan<byte> source,
        TtGamesNuVertexBufferSummary buffer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"Source exceeds the {MaximumSourceBytes:N0}-byte NuRenderMesh position-decoding limit.");
        TtGamesNuVertexAttribute position = ValidateBuffer(buffer, source.Length);
        var decoded = new Vector3[checked((int)buffer.VertexCount)];
        for (int vertex = 0; vertex < decoded.Length; vertex++)
        {
            if ((vertex & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            int offset = checked((int)(buffer.DataOffset + (long)vertex * buffer.Stride + position.Offset));
            float x = ReadFloatLittleEndian(source.Slice(offset, 4));
            float y = ReadFloatLittleEndian(source.Slice(offset + 4, 4));
            float z = ReadFloatLittleEndian(source.Slice(offset + 8, 4));
            float w = position.Type == 4
                ? ReadFloatLittleEndian(source.Slice(offset + 12, 4))
                : 1f;
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(w))
                throw new InvalidDataException(
                    $"Position vertex {vertex} contains a non-finite coordinate.");
            decoded[vertex] = new Vector3(x, y, z);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesNuRenderMeshPositionBuffer(
            buffer.Index, buffer.VertexCount, buffer.Stride, buffer.DataOffset,
            position.Offset, decoded);
    }

    /// <summary>
    /// Streams decoded positions from a seekable source without allocating a
    /// Vector3 array. The source stream remains owned by the caller.
    /// </summary>
    public static IEnumerable<Vector3> DecodePositions(
        Stream source,
        long sourceLength,
        TtGamesNuVertexBufferSummary buffer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(buffer);
        if (!source.CanRead || !source.CanSeek)
            throw new ArgumentException("NuRenderMesh position decoding requires a readable, seekable stream.", nameof(source));
        if (sourceLength < 0 || source.Length != sourceLength)
            throw new InvalidDataException("Source stream length does not match the supplied source length.");
        if (sourceLength > MaximumSourceBytes)
            throw new InvalidDataException(
                $"Source exceeds the {MaximumSourceBytes:N0}-byte NuRenderMesh position-decoding limit.");

        TtGamesNuVertexAttribute position = ValidateBuffer(buffer, sourceLength);
        source.Position = buffer.DataOffset;
        byte[] vertexBytes = new byte[buffer.Stride];
        for (int vertex = 0; vertex < buffer.VertexCount; vertex++)
        {
            if ((vertex & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            source.ReadExactly(vertexBytes);
            int attributeOffset = position.Offset;
            float x = BitConverter.Int32BitsToSingle(
                BinaryPrimitives.ReadInt32LittleEndian(vertexBytes.AsSpan(attributeOffset, 4)));
            float y = BitConverter.Int32BitsToSingle(
                BinaryPrimitives.ReadInt32LittleEndian(vertexBytes.AsSpan(attributeOffset + 4, 4)));
            float z = BitConverter.Int32BitsToSingle(
                BinaryPrimitives.ReadInt32LittleEndian(vertexBytes.AsSpan(attributeOffset + 8, 4)));
            float w = position.Type == 4
                ? BitConverter.Int32BitsToSingle(
                    BinaryPrimitives.ReadInt32LittleEndian(vertexBytes.AsSpan(attributeOffset + 12, 4)))
                : 1f;
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(w))
                throw new InvalidDataException(
                    $"Position vertex {vertex} contains a non-finite coordinate.");
            yield return new Vector3(x, y, z);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static TtGamesNuVertexAttribute ValidateBuffer(
        TtGamesNuVertexBufferSummary buffer,
        long sourceLength)
    {
        if (buffer.VertexCount > MaximumVertexCount)
            throw new InvalidDataException(
                $"Vertex count {buffer.VertexCount:N0} exceeds the {MaximumVertexCount:N0} position-decoding limit.");
        if (buffer.Stride <= 0 || buffer.Stride > 4096)
            throw new InvalidDataException("NuRenderMesh vertex stride is outside the supported 1-4096-byte range.");

        TtGamesNuVertexAttribute[] positions = buffer.Attributes
            .Where(attribute => attribute.Semantic == PositionSemantic)
            .ToArray();
        if (positions.Length == 0)
            throw new NotSupportedException("Vertex buffer has no Position (semantic 0) attribute.");
        if (positions.Length != 1)
            throw new InvalidDataException("Vertex buffer has multiple Position attributes; refusing to choose one.");
        TtGamesNuVertexAttribute position = positions[0];
        if ((position.Type != Float3Type && position.Type != Float4Type) ||
            position.SizeBytes != (position.Type == Float4Type ? 16 : 12))
            throw new NotSupportedException(
                $"Position attribute type {position.Type} is not a supported Float3/Float4 type (3/4).");
        if (position.Offset > buffer.Stride - position.SizeBytes)
            throw new InvalidDataException("Position attribute extends beyond the declared vertex stride.");

        long expectedLength = checked((long)buffer.VertexCount * buffer.Stride);
        if (buffer.DataLength != expectedLength)
            throw new InvalidDataException(
                $"Vertex payload length {buffer.DataLength:N0} does not equal vertexCount * stride ({expectedLength:N0}).");
        if (buffer.DataOffset < 0 || buffer.DataOffset > sourceLength ||
            buffer.DataLength > sourceLength - buffer.DataOffset)
            throw new InvalidDataException("Vertex payload range is outside the supplied source bytes.");
        return position;
    }

    private static float ReadFloatLittleEndian(ReadOnlySpan<byte> value) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(value));
}

/// <summary>
/// Exports only supported NuRenderMesh Position/Float3/Float4 buffers as OBJ point
/// elements. It deliberately emits no faces, normals, UVs, materials or transforms.
/// </summary>
public static class TtGamesNuRenderMeshPointCloudObjExporter
{
    public const long MaximumSourceBytes = TtGamesNuRenderMeshBlockReader.MaximumBlockBytes;
    public const long MaximumPointCloudVertices = 5_000_000;
    private const int CopyBufferBytes = 128 * 1024;
    private const int PointElementLineSize = 1024;

    public static TtGamesMeshAfPointCloudExportSummary Export(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        string sourceFullPath = Path.GetFullPath(sourcePath);
        string outputFullPath = Path.GetFullPath(outputPath);
        if (!Path.GetFileName(sourceFullPath).Equals(
                inventory.SourceFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "The selected source filename does not match the file used for the inventory.");
        if (sourceFullPath.Equals(outputFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The point-cloud OBJ cannot overwrite its source file.");
        if (!Path.GetExtension(sourceFullPath).Equals(".ghg", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(sourceFullPath).Equals(".gsc", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("NuRenderMesh point-cloud export accepts only .GHG or .GSC files.");
        if (!Path.GetExtension(outputFullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Point-cloud export destination must be a .obj file.");
        if (inventory.SourceBytes is <= 0 or > MaximumSourceBytes ||
            string.IsNullOrWhiteSpace(inventory.SourceSha256))
            throw new InvalidDataException("Inventory source size or SHA-256 metadata is invalid.");

        FileSystemPathSafety.RejectReparsePoints(sourceFullPath, "TT Games GHG/GSC source");
        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new InvalidDataException("Point-cloud output has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "NuRenderMesh point-cloud output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "NuRenderMesh point-cloud output directory");
        FileSystemPathSafety.RejectReparsePoints(outputFullPath, "NuRenderMesh point-cloud output file");

        using FileStream source = OpenAndVerifySource(sourceFullPath, inventory, cancellationToken);
        string temporaryPath = Path.Combine(
            outputDirectory, $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");
        var warnings = new List<string>();
        int exportedBuffers = 0;
        long exportedVertices = 0;
        int attemptedBuffers = 0;

        try
        {
            using (var output = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                CopyBufferBytes, FileOptions.SequentialScan))
            using (var writer = new StreamWriter(
                output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.WriteLine("# TT Games NuRenderMesh position-only point cloud");
                writer.WriteLine($"# Source: {inventory.SourceFile}");
                writer.WriteLine($"# Source SHA-256: {inventory.SourceSha256}");
                writer.WriteLine("# Experimental community-derived Position/Float3/Float4 little-endian decode.");
                writer.WriteLine("# Point elements only. No faces, index decoding, topology, transforms, or coordinate conversion.");
                writer.WriteLine();

                foreach (TtGamesNuRenderMeshBlockSummary block in inventory.NuRenderMeshBlocks)
                {
                    foreach (TtGamesNuVertexBufferSummary buffer in block.VertexBuffers)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        attemptedBuffers++;
                        if (attemptedBuffers > TtGamesNuRenderMeshBlockReader.MaximumBufferCount *
                            TtGamesGhGChunkInventoryReader.MaximumNuRenderMeshParseAttempts)
                            throw new InvalidDataException("NuRenderMesh point-cloud buffer attempts exceed the safety limit.");

                        if (buffer.VertexCount == 0)
                            continue;
                        if (buffer.VertexCount > MaximumPointCloudVertices - exportedVertices)
                        {
                            warnings.Add(
                                $"NuRenderMesh MESH at 0x{block.MarkerOffset:X}, vertex buffer {buffer.Index}: point-cloud vertex count would exceed the {MaximumPointCloudVertices:N0} limit.");
                            continue;
                        }

                        TtGamesNuVertexAttribute? positionAttribute = buffer.Attributes.FirstOrDefault(
                            attribute => attribute.Semantic == 0);
                        long validatedVertices = 0;
                        try
                        {
                            foreach (Vector3 _ in TtGamesNuRenderMeshPositionDecoder.DecodePositions(
                                source, inventory.SourceBytes, buffer, cancellationToken))
                                validatedVertices++;
                            if (validatedVertices != buffer.VertexCount)
                                throw new InvalidDataException(
                                    "Decoded point count did not match the vertex-buffer count.");
                        }
                        catch (Exception ex) when (
                            ex is InvalidDataException or NotSupportedException or OverflowException or EndOfStreamException)
                        {
                            warnings.Add(
                                $"NuRenderMesh MESH at 0x{block.MarkerOffset:X}, vertex buffer {buffer.Index}: {ex.Message}");
                            continue;
                        }

                        writer.WriteLine(
                            $"o NuRenderMesh_{block.MarkerOffset:X}_vertex_buffer_{buffer.Index:D4}");
                        writer.WriteLine(
                            $"# VertexCount={buffer.VertexCount} Stride={buffer.Stride} PositionOffset={positionAttribute?.Offset} SourceOffset=0x{buffer.DataOffset:X}");
                        writer.WriteLine("# CoordinateSystem=unknown; values are copied as decoded, without axis/unit conversion.");

                        long firstObjVertex = exportedVertices + 1;
                        foreach (Vector3 position in TtGamesNuRenderMeshPositionDecoder.DecodePositions(
                            source, inventory.SourceBytes, buffer, cancellationToken))
                        {
                            writer.Write("v ");
                            writer.Write(position.X.ToString("R", CultureInfo.InvariantCulture));
                            writer.Write(' ');
                            writer.Write(position.Y.ToString("R", CultureInfo.InvariantCulture));
                            writer.Write(' ');
                            writer.WriteLine(position.Z.ToString("R", CultureInfo.InvariantCulture));
                        }

                        for (long start = 0; start < validatedVertices; start += PointElementLineSize)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            int count = checked((int)Math.Min(PointElementLineSize, validatedVertices - start));
                            writer.Write('p');
                            for (int index = 0; index < count; index++)
                            {
                                writer.Write(' ');
                                writer.Write((firstObjVertex + start + index).ToString(CultureInfo.InvariantCulture));
                            }
                            writer.WriteLine();
                        }

                        writer.WriteLine();
                        exportedBuffers++;
                        exportedVertices += validatedVertices;
                    }
                }

                if (exportedBuffers == 0 || exportedVertices == 0)
                    throw new InvalidOperationException(
                        "No supported NuRenderMesh Position/Float3/Float4 vertex buffers could be exported. " +
                        (warnings.Count == 0 ? string.Empty : string.Join(" | ", warnings.Take(8))));

                writer.WriteLine("# Skipped/unsupported buffer warnings:");
                foreach (string warning in warnings)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    writer.WriteLine("# " + warning.Replace('\r', ' ').Replace('\n', ' '));
                }
                writer.Flush();
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputFullPath, overwrite: true);
            return new TtGamesMeshAfPointCloudExportSummary(
                outputFullPath, exportedBuffers, exportedVertices,
                inventory.SourceSha256, warnings.AsReadOnly());
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static FileStream OpenAndVerifySource(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        CancellationToken cancellationToken)
    {
        var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            CopyBufferBytes, FileOptions.RandomAccess);
        try
        {
            if (source.Length != inventory.SourceBytes)
                throw new InvalidDataException(
                    "Source file length changed after the structure inventory was created.");
            if (source.Length > MaximumSourceBytes)
                throw new InvalidDataException(
                    $"Source file exceeds the {MaximumSourceBytes:N0}-byte NuRenderMesh point-cloud limit.");

            using var hashingStream = new CancellationTokenReadStream(source, cancellationToken);
            string actualHash = Convert.ToHexString(SHA256.HashData(hashingStream));
            if (!actualHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "Source file SHA-256 changed after the structure inventory was created.");
            source.Position = 0;
            return source;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private sealed class CancellationTokenReadStream(Stream inner, CancellationToken cancellationToken) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return inner.Read(buffer, offset, count);
        }
        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return inner.Read(buffer);
        }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { base.Dispose(disposing); }
    }
}
