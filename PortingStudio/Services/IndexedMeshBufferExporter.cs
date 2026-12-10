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
    private const ushort FormatVersion = 1;

    public IndexedMeshExportResult Export(
        string objPath,
        string outputPath,
        MeshCoordinateTransform? transform = null)
    {
        if (string.IsNullOrWhiteSpace(objPath))
            throw new ArgumentException("An OBJ source path is required.", nameof(objPath));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output path is required.", nameof(outputPath));

        string source = Path.GetFullPath(objPath);
        string destination = Path.GetFullPath(outputPath);

        if (!File.Exists(source))
            throw new FileNotFoundException("The OBJ source was not found.", source);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The mesh export cannot overwrite its source OBJ file.");
        if (File.Exists(destination))
            throw new IOException("The mesh export output already exists.");

        transform ??= new MeshCoordinateTransform();
        transform.Validate();

        ObjMeshData model = new ObjMeshLoader().Load(source);
        string? directory = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(directory))
            throw new InvalidOperationException("The output directory could not be determined.");
        Directory.CreateDirectory(directory);

        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        int totalVertices = 0;
        int totalIndices = 0;
        int partsWritten = 0;

        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write((ushort)0); // Header flags reserved for future versions.
                writer.Write(model.Parts.Count);

                foreach (ObjMeshPart part in model.Parts)
                {
                    MeshGeometry3D mesh = part.Mesh;
                    if (mesh.Positions.Count == 0 || mesh.TriangleIndices.Count == 0)
                        continue;
                    if (mesh.TriangleIndices.Count % 3 != 0)
                        throw new InvalidDataException("A mesh part contains an incomplete triangle.");

                    bool use16BitIndices = mesh.Positions.Count <= ushort.MaxValue;
                    writer.Write(part.MaterialName ?? string.Empty);
                    writer.Write(mesh.Positions.Count);
                    writer.Write(mesh.TriangleIndices.Count);
                    writer.Write((byte)(use16BitIndices ? 2 : 4));
                    writer.Write((byte)0); // Part flags.
                    writer.Write((ushort)0); // Reserved.

                    for (int i = 0; i < mesh.Positions.Count; i++)
                    {
                        Point3D position = transform.Apply(mesh.Positions[i]);
                        Vector3D normal = transform.ApplyNormal(mesh.Normals[i]);
                        Point uv = mesh.TextureCoordinates[i];

                        WriteFinite(writer, position.X, "position X");
                        WriteFinite(writer, position.Y, "position Y");
                        WriteFinite(writer, position.Z, "position Z");
                        WriteFinite(writer, normal.X, "normal X");
                        WriteFinite(writer, normal.Y, "normal Y");
                        WriteFinite(writer, normal.Z, "normal Z");
                        WriteFinite(writer, uv.X, "texture U");
                        WriteFinite(writer, uv.Y, "texture V");
                    }

                    for (int i = 0; i < mesh.TriangleIndices.Count; i += 3)
                    {
                        int a = mesh.TriangleIndices[i];
                        int b = mesh.TriangleIndices[i + 1];
                        int c = mesh.TriangleIndices[i + 2];

                        ValidateIndex(a, mesh.Positions.Count);
                        ValidateIndex(b, mesh.Positions.Count);
                        ValidateIndex(c, mesh.Positions.Count);

                        if (transform.ReversesHandedness)
                            (b, c) = (c, b);

                        WriteIndex(writer, a, use16BitIndices);
                        WriteIndex(writer, b, use16BitIndices);
                        WriteIndex(writer, c, use16BitIndices);
                    }

                    totalVertices = checked(totalVertices + mesh.Positions.Count);
                    totalIndices = checked(totalIndices + mesh.TriangleIndices.Count);
                    partsWritten++;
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
            partsWritten,
            totalVertices,
            totalIndices / 3,
            totalIndices,
            model.Warnings);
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

    private static void WriteIndex(BinaryWriter writer, int index, bool use16Bit)
    {
        if (use16Bit)
            writer.Write(checked((ushort)index));
        else
            writer.Write(checked((uint)index));
    }
}

public sealed record IndexedMeshExportResult(
    string OutputPath,
    int PartsWritten,
    int VertexCount,
    int TriangleCount,
    int IndexCount,
    IReadOnlyList<string> Warnings);

/// <summary>Optional scale and axis reflection applied during intermediate export.</summary>
public sealed record MeshCoordinateTransform(
    double Scale = 1.0,
    bool FlipX = false,
    bool FlipY = false,
    bool FlipZ = false)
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
