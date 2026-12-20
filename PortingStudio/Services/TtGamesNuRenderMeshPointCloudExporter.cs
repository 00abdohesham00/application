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
/// It supports only the community-observed Position/Float3 combination and
/// little-endian vertex scalars. No index, topology, transform or platform
/// conversion semantics are inferred.
/// </summary>
public static class TtGamesNuRenderMeshPositionDecoder
{
    public const int MaximumVertexCount = TtGamesNuRenderMeshBlockReader.MaximumVertexCount;
    public const long MaximumSourceBytes = TtGamesNuRenderMeshBlockReader.MaximumBlockBytes;
    private const byte PositionSemantic = 0;
    private const byte Float3Type = 3;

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
        if (buffer.VertexCount > MaximumVertexCount)
            throw new InvalidDataException(
                $"Vertex count {buffer.VertexCount:N0} exceeds the {MaximumVertexCount:N0} position-decoding limit.");
        if (buffer.Stride <= 0)
            throw new InvalidDataException("NuRenderMesh vertex stride must be positive.");

        TtGamesNuVertexAttribute[] positions = buffer.Attributes
            .Where(attribute => attribute.Semantic == PositionSemantic)
            .ToArray();
        if (positions.Length == 0)
            throw new NotSupportedException("Vertex buffer has no Position (semantic 0) attribute.");
        if (positions.Length != 1)
            throw new InvalidDataException("Vertex buffer has multiple Position attributes; refusing to choose one.");
        TtGamesNuVertexAttribute position = positions[0];
        if (position.Type != Float3Type || position.SizeBytes != 12)
            throw new NotSupportedException(
                $"Position attribute type {position.Type} is not the supported Float3 type 3.");

        if (position.Offset > buffer.Stride - 12)
            throw new InvalidDataException("Position attribute extends beyond the declared vertex stride.");

        long expectedLength = checked((long)buffer.VertexCount * buffer.Stride);
        if (buffer.DataLength != expectedLength)
            throw new InvalidDataException(
                $"Vertex payload length {buffer.DataLength:N0} does not equal vertexCount * stride ({expectedLength:N0}).");
        if (buffer.DataOffset < 0 || buffer.DataOffset > source.Length ||
            buffer.DataLength > source.Length - buffer.DataOffset)
            throw new InvalidDataException("Vertex payload range is outside the supplied source bytes.");

        var decoded = new Vector3[checked((int)buffer.VertexCount)];
        for (int vertex = 0; vertex < decoded.Length; vertex++)
        {
            if ((vertex & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            int offset = checked((int)(buffer.DataOffset + (long)vertex * buffer.Stride + position.Offset));
            float x = ReadFloatLittleEndian(source.Slice(offset, 4));
            float y = ReadFloatLittleEndian(source.Slice(offset + 4, 4));
            float z = ReadFloatLittleEndian(source.Slice(offset + 8, 4));
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                throw new InvalidDataException(
                    $"Position vertex {vertex} contains a non-finite coordinate.");
            decoded[vertex] = new Vector3(x, y, z);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TtGamesNuRenderMeshPositionBuffer(
            buffer.Index, buffer.VertexCount, buffer.Stride, buffer.DataOffset,
            position.Offset, decoded);
    }

    private static float ReadFloatLittleEndian(ReadOnlySpan<byte> value) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(value));
}

/// <summary>
/// Exports only supported NuRenderMesh Position/Float3 buffers as OBJ point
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

        byte[] source = ReadAndVerifySource(sourceFullPath, inventory, cancellationToken);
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
                writer.WriteLine("# Experimental community-derived Position/Float3 little-endian decode.");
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

                        try
                        {
                            TtGamesNuRenderMeshPositionBuffer decoded =
                                TtGamesNuRenderMeshPositionDecoder.Decode(source, buffer, cancellationToken);
                            if (decoded.VertexCount == 0)
                                continue;
                            if (decoded.VertexCount > MaximumPointCloudVertices - exportedVertices)
                                throw new InvalidDataException(
                                    $"Point-cloud vertex count would exceed the {MaximumPointCloudVertices:N0} limit.");

                            writer.WriteLine(
                                $"o NuRenderMesh_{block.MarkerOffset:X}_vertex_buffer_{buffer.Index:D4}");
                            writer.WriteLine(
                                $"# VertexCount={decoded.VertexCount} Stride={decoded.Stride} PositionOffset={decoded.PositionAttributeOffset} SourceOffset=0x{decoded.SourceOffset:X}");
                            writer.WriteLine("# CoordinateSystem=unknown; values are copied as decoded, without axis/unit conversion.");

                            long firstObjVertex = exportedVertices + 1;
                            foreach (Vector3 position in decoded.Positions)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                writer.Write("v ");
                                writer.Write(position.X.ToString("R", CultureInfo.InvariantCulture));
                                writer.Write(' ');
                                writer.Write(position.Y.ToString("R", CultureInfo.InvariantCulture));
                                writer.Write(' ');
                                writer.WriteLine(position.Z.ToString("R", CultureInfo.InvariantCulture));
                            }

                            for (int start = 0; start < decoded.Positions.Count; start += PointElementLineSize)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                int count = Math.Min(PointElementLineSize, decoded.Positions.Count - start);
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
                            exportedVertices += decoded.VertexCount;
                        }
                        catch (Exception ex) when (
                            ex is InvalidDataException or NotSupportedException or OverflowException)
                        {
                            warnings.Add(
                                $"NuRenderMesh MESH at 0x{block.MarkerOffset:X}, vertex buffer {buffer.Index}: {ex.Message}");
                        }
                    }
                }

                if (exportedBuffers == 0 || exportedVertices == 0)
                    throw new InvalidOperationException(
                        "No supported NuRenderMesh Position/Float3 vertex buffers could be exported. " +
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

    private static byte[] ReadAndVerifySource(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        CancellationToken cancellationToken)
    {
        using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            CopyBufferBytes, FileOptions.SequentialScan);
        if (source.Length != inventory.SourceBytes)
            throw new InvalidDataException(
                "Source file length changed after the structure inventory was created.");
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"Source file exceeds the {MaximumSourceBytes:N0}-byte NuRenderMesh point-cloud limit.");

        byte[] bytes = new byte[checked((int)source.Length)];
        int offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(bytes, offset, Math.Min(CopyBufferBytes, bytes.Length - offset));
            if (read == 0)
                throw new EndOfStreamException("Source ended while loading NuRenderMesh point-cloud input.");
            offset = checked(offset + read);
        }

        string actualHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!actualHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "Source file SHA-256 changed after the structure inventory was created.");
        return bytes;
    }
}
