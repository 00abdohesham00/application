using System.IO;
using System.Windows;
using System.Windows.Media.Media3D;

namespace PortingStudio.Services;

/// <summary>
/// Writes a deterministic, engine-neutral indexed mesh container.
/// This is an intermediate asset format, not an Xbox 360 GPU-native format.
/// </summary>
public sealed class IndexedMeshBufferExporter
{
    private static readonly byte[] Magic = "PSMB"u8.ToArray();
    private const ushort FormatVersion = 2;
    private const long MaxOutputFileLength = 512L * 1024 * 1024;
    private const int MaxTotalVertices = 10_000_000;
    private const int MaxTotalIndices = 60_000_000;

    private sealed record ExportSubmesh(
        string MaterialName,
        List<Point3D> Positions,
        List<Vector3D> Normals,
        List<Point> TextureCoordinates,
        List<MeshTangent> Tangents,
        List<int> Indices);

    public IndexedMeshExportResult Export(
        string objPath,
        string outputPath,
        MeshCoordinateTransform? transform = null,
        IndexedMeshExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(objPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        string source = Path.GetFullPath(objPath);
        string destination = Path.GetFullPath(outputPath);

        if (!File.Exists(source))
            throw new FileNotFoundException("The OBJ source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "OBJ mesh export source");
        FileSystemPathSafety.RejectReparsePoints(destination, "Mesh export output path");
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The mesh export cannot overwrite its source OBJ file.");
        if (File.Exists(destination))
            throw new IOException("The mesh export output already exists.");

        transform ??= new MeshCoordinateTransform();
        options ??= new IndexedMeshExportOptions();
        transform.Validate();
        options.Validate();

        ObjMeshData model = new ObjMeshLoader().Load(source, cancellationToken);
        List<ExportSubmesh> submeshes = Partition(model.Parts, options.MaxVerticesPerSubmesh, options.MaxIndicesPerSubmesh, options.MaxSubmeshes, cancellationToken);
        if (submeshes.Count == 0)
            throw new InvalidDataException("The OBJ source contains no valid triangle geometry to export.");
        string? directory = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(directory))
            throw new InvalidOperationException("The output directory could not be determined.");
        FileSystemPathSafety.RejectReparsePoints(directory, "Mesh export output directory");
        Directory.CreateDirectory(directory);
        FileSystemPathSafety.RejectReparsePoints(directory, "Mesh export output directory");

        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        int totalVertices = 0;
        int totalIndices = 0;

        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write((ushort)0);
                writer.Write(submeshes.Count);

                foreach (ExportSubmesh part in submeshes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int projectedVertices = checked(totalVertices + part.Positions.Count);
                    int projectedIndices = checked(totalIndices + part.Indices.Count);
                    if (projectedVertices > MaxTotalVertices || projectedIndices > MaxTotalIndices)
                        throw new InvalidDataException("The PSMB output exceeds the reader's aggregate geometry safety limits.");

                    writer.Write(part.MaterialName);
                    writer.Write(part.Positions.Count);
                    writer.Write(part.Indices.Count);
                    writer.Write((byte)2); // Every partition is safe for unsigned 16-bit indices.
                    writer.Write((byte)0);
                    writer.Write((ushort)0);

                    for (int i = 0; i < part.Positions.Count; i++)
                    {
                        if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                        Point3D position = transform.Apply(part.Positions[i]);
                        Vector3D normal = transform.ApplyNormal(part.Normals[i]);
                        Point sourceUv = part.TextureCoordinates[i];
                        Point uv = transform.FlipTextureV
                            ? new Point(sourceUv.X, 1.0 - sourceUv.Y)
                            : sourceUv;

                        WriteFinite(writer, position.X, "position X");
                        WriteFinite(writer, position.Y, "position Y");
                        WriteFinite(writer, position.Z, "position Z");
                        WriteFinite(writer, normal.X, "normal X");
                        WriteFinite(writer, normal.Y, "normal Y");
                        WriteFinite(writer, normal.Z, "normal Z");
                        WriteFinite(writer, uv.X, "texture U");
                        WriteFinite(writer, uv.Y, "texture V");
                        MeshTangent tangent = part.Tangents[i];
                        Vector3D transformedTangent = transform.ApplyDirection(tangent.Direction);
                        WriteFinite(writer, transformedTangent.X, "tangent X");
                        WriteFinite(writer, transformedTangent.Y, "tangent Y");
                        WriteFinite(writer, transformedTangent.Z, "tangent Z");
                        WriteFinite(writer, tangent.Handedness * ((transform.ReversesHandedness ^ transform.FlipTextureV) ? -1 : 1), "tangent handedness");
                    }

                    for (int i = 0; i < part.Indices.Count; i += 3)
                    {
                        if ((i & 3071) == 0) cancellationToken.ThrowIfCancellationRequested();
                        int a = part.Indices[i];
                        int b = part.Indices[i + 1];
                        int c = part.Indices[i + 2];

                        if (transform.ReversesHandedness)
                            (b, c) = (c, b);

                        writer.Write(checked((ushort)a));
                        writer.Write(checked((ushort)b));
                        writer.Write(checked((ushort)c));
                    }

                    totalVertices = checked(totalVertices + part.Positions.Count);
                    totalIndices = checked(totalIndices + part.Indices.Count);
                    if (stream.Position > MaxOutputFileLength)
                        throw new InvalidDataException("The PSMB output exceeds the reader's 512 MiB file-size limit.");
                }

                writer.Flush();
                stream.Flush(true);
            }

            File.Move(temporary, destination);
        }
        catch
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
            throw;
        }

        return new IndexedMeshExportResult(
            destination,
            submeshes.Count,
            totalVertices,
            totalIndices / 3,
            totalIndices,
            model.Warnings);
    }


    /// <summary>
    /// Exports an engine-neutral PSMB intermediate and immediately validates it
    /// by reading the complete file back through the production reader.
    /// This is a serialization/round-trip gate, not Xbox 360 runtime validation.
    /// </summary>
    public IndexedMeshVerifiedExportResult ExportWithReadBackValidation(
        string objPath,
        string outputPath,
        MeshCoordinateTransform? transform = null,
        IndexedMeshExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(objPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        string source = Path.GetFullPath(objPath);
        string destination = Path.GetFullPath(outputPath);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The mesh export cannot overwrite its source OBJ file.");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("The mesh export output already exists.");

        // Build and validate a sibling candidate first. The final path becomes
        // visible only after the production reader accepts the complete file.
        string candidate = destination + "." + Guid.NewGuid().ToString("N") + ".verify.tmp";
        try
        {
            IndexedMeshExportResult candidateExport = Export(source, candidate, transform, options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            IndexedMeshBufferDocument document = new IndexedMeshBufferReader().Read(candidate, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var issues = new List<string>();

            if (document.Submeshes.Count != candidateExport.PartsWritten)
                issues.Add($"Submesh count mismatch: exporter wrote {candidateExport.PartsWritten}, reader found {document.Submeshes.Count}.");

            if (document.VertexCount != candidateExport.VertexCount)
                issues.Add($"Vertex count mismatch: exporter wrote {candidateExport.VertexCount}, reader found {document.VertexCount}.");

            if (document.TriangleCount != candidateExport.TriangleCount)
                issues.Add($"Triangle count mismatch: exporter wrote {candidateExport.TriangleCount}, reader found {document.TriangleCount}.");

            long indexCount = 0;
            foreach (IndexedMeshSubmesh submesh in document.Submeshes)
            {
                if (submesh.Vertices.Count < 3 || submesh.Indices.Count == 0 || submesh.Indices.Count % 3 != 0)
                    issues.Add($"Submesh '{submesh.MaterialName}' has an invalid vertex or triangle-index payload.");

                indexCount = checked(indexCount + submesh.Indices.Count);
                foreach (ushort index in submesh.Indices)
                {
                    if (index >= submesh.Vertices.Count)
                    {
                        issues.Add($"Submesh '{submesh.MaterialName}' contains an out-of-range index.");
                        break;
                    }
                }
            }

            if (indexCount != candidateExport.IndexCount)
                issues.Add($"Index count mismatch: exporter wrote {candidateExport.IndexCount}, reader found {indexCount}.");

            // Structural parsing alone cannot detect a writer that serializes
            // the wrong but finite vertex values. Rebuild the expected, transformed
            // source geometry and compare every serialized attribute and index.
            ValidateReadBackAgainstSource(
                source, document, transform ?? new MeshCoordinateTransform(),
                options ?? new IndexedMeshExportOptions(), issues, cancellationToken);

            if (issues.Count > 0)
                throw new InvalidDataException(
                    "PSMB read-back validation failed: " + string.Join(" ", issues));

            // File.Move without overwrite preserves a destination created by a
            // concurrent process and fails safely rather than replacing it.
            File.Move(candidate, destination);
            IndexedMeshExportResult publishedExport = candidateExport with { OutputPath = destination };
            return new IndexedMeshVerifiedExportResult(publishedExport, document, true, issues);
        }
        catch
        {
            if (File.Exists(candidate))
                File.Delete(candidate);
            throw;
        }
    }

    private static void ValidateReadBackAgainstSource(
        string sourcePath,
        IndexedMeshBufferDocument document,
        MeshCoordinateTransform transform,
        IndexedMeshExportOptions options,
        List<string> issues,
        CancellationToken cancellationToken)
    {
        ObjMeshData source = new ObjMeshLoader().Load(sourcePath, cancellationToken);
        List<ExportSubmesh> expectedParts = Partition(
            source.Parts, options.MaxVerticesPerSubmesh,
            options.MaxIndicesPerSubmesh, options.MaxSubmeshes, cancellationToken);

        if (expectedParts.Count != document.Submeshes.Count)
        {
            issues.Add($"Source geometry partition count mismatch: expected {expectedParts.Count}, read {document.Submeshes.Count}.");
            return;
        }

        for (int partIndex = 0; partIndex < expectedParts.Count; partIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExportSubmesh expected = expectedParts[partIndex];
            IndexedMeshSubmesh actual = document.Submeshes[partIndex];

            if (!string.Equals(expected.MaterialName, actual.MaterialName, StringComparison.Ordinal))
                issues.Add($"Submesh {partIndex} material mismatch: expected '{expected.MaterialName}', read '{actual.MaterialName}'.");

            if (expected.Positions.Count != actual.Vertices.Count ||
                expected.Indices.Count != actual.Indices.Count)
            {
                issues.Add($"Submesh {partIndex} geometry count mismatch: expected {expected.Positions.Count} vertices/{expected.Indices.Count} indices, read {actual.Vertices.Count}/{actual.Indices.Count}.");
                continue;
            }

            for (int vertexIndex = 0; vertexIndex < expected.Positions.Count; vertexIndex++)
            {
                if ((vertexIndex & 1023) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                Point3D position = transform.Apply(expected.Positions[vertexIndex]);
                Vector3D normal = transform.ApplyNormal(expected.Normals[vertexIndex]);
                Point sourceUv = expected.TextureCoordinates[vertexIndex];
                Point uv = transform.FlipTextureV
                    ? new Point(sourceUv.X, 1.0 - sourceUv.Y)
                    : sourceUv;
                MeshTangent tangent = expected.Tangents[vertexIndex];
                Vector3D tangentDirection = transform.ApplyDirection(tangent.Direction);
                float tangentHandedness = (float)(tangent.Handedness *
                    ((transform.ReversesHandedness ^ transform.FlipTextureV) ? -1 : 1));
                IndexedMeshVertex vertex = actual.Vertices[vertexIndex];

                if (vertex.PositionX != (float)position.X ||
                    vertex.PositionY != (float)position.Y ||
                    vertex.PositionZ != (float)position.Z ||
                    vertex.NormalX != (float)normal.X ||
                    vertex.NormalY != (float)normal.Y ||
                    vertex.NormalZ != (float)normal.Z ||
                    vertex.TextureU != (float)uv.X ||
                    vertex.TextureV != (float)uv.Y)
                {
                    issues.Add($"Submesh {partIndex} vertex {vertexIndex} position, normal, or UV data differs from the transformed source.");
                    break;
                }

                if (document.Version >= 2)
                {
                    IndexedMeshTangent? actualTangent = actual.Tangents is { Count: > 0 } tangents
                        ? tangents[vertexIndex]
                        : null;
                    if (actualTangent is null ||
                        actualTangent.X != (float)tangentDirection.X ||
                        actualTangent.Y != (float)tangentDirection.Y ||
                        actualTangent.Z != (float)tangentDirection.Z ||
                        actualTangent.Handedness != tangentHandedness)
                    {
                        issues.Add($"Submesh {partIndex} vertex {vertexIndex} tangent frame differs from the transformed source.");
                        break;
                    }
                }
            }

            for (int index = 0; index < expected.Indices.Count; index += 3)
            {
                if ((index & 3071) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                int a = expected.Indices[index];
                int b = expected.Indices[index + 1];
                int d = expected.Indices[index + 2];
                if (transform.ReversesHandedness)
                    (b, d) = (d, b);

                if (actual.Indices[index] != a ||
                    actual.Indices[index + 1] != b ||
                    actual.Indices[index + 2] != d)
                {
                    issues.Add($"Submesh {partIndex} triangle beginning at index {index} differs from the transformed source winding.");
                    break;
                }
            }
        }
    }

    private static List<ExportSubmesh> Partition(
        IReadOnlyList<ObjMeshPart> sourceParts,
        int maxVerticesPerSubmesh,
        int maxIndicesPerSubmesh,
        int maxSubmeshes,
        CancellationToken cancellationToken)
    {
        var result = new List<ExportSubmesh>();

        foreach (ObjMeshPart sourcePart in sourceParts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sourcePart.MaterialName is null || sourcePart.MaterialName.Length > 1_024)
                throw new InvalidDataException("A mesh material name exceeds the PSMB v2 limit of 1,024 characters.");

            MeshGeometry3D mesh = sourcePart.Mesh;
            if (mesh.Positions.Count == 0 || mesh.TriangleIndices.Count == 0)
                continue;
            if (mesh.TriangleIndices.Count % 3 != 0)
                throw new InvalidDataException("A mesh part contains an incomplete triangle.");
            if (mesh.Normals.Count != mesh.Positions.Count ||
                mesh.TextureCoordinates.Count != mesh.Positions.Count ||
                sourcePart.Tangents is null || sourcePart.Tangents.Count != mesh.Positions.Count)
                throw new InvalidDataException("Mesh vertex attributes, including tangent frames, are not aligned with the position buffer.");

            var positions = new List<Point3D>();
            var normals = new List<Vector3D>();
            var uvs = new List<Point>();
            var tangents = new List<MeshTangent>();
            var indices = new List<int>();
            var remap = new Dictionary<int, int>();

            void Flush()
            {
                if (indices.Count == 0)
                    return;

                if (result.Count >= maxSubmeshes)
                    throw new InvalidDataException(
                        $"The PSMB output exceeds the supported submesh limit of {maxSubmeshes:N0}.");

                result.Add(new ExportSubmesh(
                    sourcePart.MaterialName,
                    positions,
                    normals,
                    uvs,
                    tangents,
                    indices));

                positions = new List<Point3D>();
                normals = new List<Vector3D>();
                uvs = new List<Point>();
                tangents = new List<MeshTangent>();
                indices = new List<int>();
                remap = new Dictionary<int, int>();
            }

            for (int i = 0; i < mesh.TriangleIndices.Count; i += 3)
            {
                if ((i & 3071) == 0) cancellationToken.ThrowIfCancellationRequested();
                int a = mesh.TriangleIndices[i];
                int b = mesh.TriangleIndices[i + 1];
                int c = mesh.TriangleIndices[i + 2];

                ValidateIndex(a, mesh.Positions.Count);
                ValidateIndex(b, mesh.Positions.Count);
                ValidateIndex(c, mesh.Positions.Count);

                int additionalVertices =
                    (remap.ContainsKey(a) ? 0 : 1) +
                    (b == a || remap.ContainsKey(b) ? 0 : 1) +
                    (c == a || c == b || remap.ContainsKey(c) ? 0 : 1);

                if (indices.Count > 0 &&
                    (positions.Count + additionalVertices > maxVerticesPerSubmesh ||
                     indices.Count > maxIndicesPerSubmesh - 3))
                {
                    Flush();
                }

                indices.Add(GetLocalIndex(a));
                indices.Add(GetLocalIndex(b));
                indices.Add(GetLocalIndex(c));
            }

            Flush();

            int GetLocalIndex(int sourceIndex)
            {
                if (remap.TryGetValue(sourceIndex, out int localIndex))
                    return localIndex;

                localIndex = positions.Count;
                remap.Add(sourceIndex, localIndex);
                positions.Add(mesh.Positions[sourceIndex]);
                normals.Add(mesh.Normals[sourceIndex]);
                uvs.Add(mesh.TextureCoordinates[sourceIndex]);
                tangents.Add(sourcePart.Tangents![sourceIndex]);
                return localIndex;
            }
        }

        return result;
    }

    private static void WriteFinite(BinaryWriter writer, double value, string field)
    {
        if (!double.IsFinite(value) || value > float.MaxValue || value < -float.MaxValue)
            throw new InvalidDataException($"Mesh {field} is not representable as a finite 32-bit float.");
        writer.Write((float)value);
    }

    private static void ValidateIndex(int index, int vertexCount)
    {
        if (index < 0 || index >= vertexCount)
            throw new InvalidDataException("Mesh contains an out-of-range index.");
    }
}

public sealed record IndexedMeshExportOptions(
    int MaxVerticesPerSubmesh = ushort.MaxValue,
    int MaxIndicesPerSubmesh = 30_000_000,
    int MaxSubmeshes = 100_000)
{
    internal void Validate()
    {
        if (MaxVerticesPerSubmesh is < 3 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(
                nameof(MaxVerticesPerSubmesh),
                "A 16-bit indexed submesh must contain between 3 and 65,535 vertices.");

        if (MaxIndicesPerSubmesh is < 3 or > 30_000_000 || MaxIndicesPerSubmesh % 3 != 0)
            throw new ArgumentOutOfRangeException(
                nameof(MaxIndicesPerSubmesh),
                "A PSMB v2 submesh must contain between 3 and 30,000,000 indices, in complete triangles.");

        if (MaxSubmeshes is < 1 or > 100_000)
            throw new ArgumentOutOfRangeException(
                nameof(MaxSubmeshes),
                "A PSMB v2 container must contain between 1 and 100,000 submeshes.");
    }
}

public sealed record IndexedMeshVerifiedExportResult(
    IndexedMeshExportResult Export,
    IndexedMeshBufferDocument ReadBack,
    bool IsValid,
    IReadOnlyList<string> ValidationIssues);

public sealed record IndexedMeshExportResult(
    string OutputPath,
    int PartsWritten,
    int VertexCount,
    int TriangleCount,
    int IndexCount,
    IReadOnlyList<string> Warnings);

/// <summary>Optional scale, axis reflection, and texture-V convention conversion for intermediate export.</summary>
public sealed record MeshCoordinateTransform(
    double Scale = 1.0,
    bool FlipX = false,
    bool FlipY = false,
    bool FlipZ = false,
    bool FlipTextureV = false)
{
    internal bool ReversesHandedness =>
        (FlipX ? 1 : 0) + (FlipY ? 1 : 0) + (FlipZ ? 1 : 0) is 1 or 3;

    internal void Validate()
    {
        if (!double.IsFinite(Scale) || Scale <= 0 ||
            Math.Abs(Scale) > float.MaxValue)
            throw new ArgumentOutOfRangeException(
                nameof(Scale), "Scale must be finite, positive, and representable as a 32-bit float.");
    }

    internal Point3D Apply(Point3D value) => new(
        value.X * Scale * (FlipX ? -1 : 1),
        value.Y * Scale * (FlipY ? -1 : 1),
        value.Z * Scale * (FlipZ ? -1 : 1));

    internal Vector3D ApplyDirection(Vector3D value)
    {
        var result = new Vector3D(
            value.X * (FlipX ? -1 : 1),
            value.Y * (FlipY ? -1 : 1),
            value.Z * (FlipZ ? -1 : 1));
        if (result.Length > 0.0000001)
            result.Normalize();
        return result;
    }

    internal Vector3D ApplyNormal(Vector3D value)
    {
        var result = new Vector3D(
            value.X * (FlipX ? -1 : 1),
            value.Y * (FlipY ? -1 : 1),
            value.Z * (FlipZ ? -1 : 1));
        if (result.Length > 0.0000001)
            result.Normalize();
        return result;
    }
}
