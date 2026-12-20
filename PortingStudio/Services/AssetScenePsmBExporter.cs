using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record AssetScenePsmBExportResult(
    IndexedMeshVerifiedExportResult VerifiedExport,
    IReadOnlyList<string> Losses,
    IReadOnlyList<string> Warnings);

/// <summary>Loss-aware static AssetScene triangle export through the production OBJ/PSMB writer and reader.</summary>
public sealed class AssetScenePsmBExporter
{
    private const long MaxObjBytes = 512L * 1024 * 1024;

    public AssetScenePsmBExportResult ExportWithReadBackValidation(
        AssetScene scene, string outputPath, MeshCoordinateTransform? transform = null,
        IndexedMeshExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();
        var validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("Cannot export an invalid AssetScene: " +
                string.Join("; ", validation.Findings.Where(x => x.Severity == Severity.Error)
                    .Select(x => $"{x.RuleId} at {x.Location}: {x.Message}")));

        string destination = Path.GetFullPath(outputPath);
        FileSystemPathSafety.RejectReparsePoints(destination, "AssetScene PSMB output path");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("The PSMB output already exists.");
        string directory = Path.GetDirectoryName(destination)
            ?? throw new IOException("The PSMB output directory could not be determined.");
        Directory.CreateDirectory(directory);
        FileSystemPathSafety.RejectReparsePoints(directory, "AssetScene PSMB output directory");

        var losses = new List<string>();
        var warnings = new List<string>
        {
            "AssetScene coordinate metadata is not stored in PSMB; supply MeshCoordinateTransform explicitly when conversion is required.",
            "UV values are preserved as supplied unless MeshCoordinateTransform.FlipTextureV is explicitly enabled; PSMB does not record a UV-origin convention."
        };
        foreach (var mesh in scene.Meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh.SkeletonId is not null ||
                mesh.Streams.Any(s => s.Elements.Any(e => e.Semantic is VertexSemantic.BlendIndices or VertexSemantic.BlendWeights)))
                throw new NotSupportedException($"Mesh '{mesh.Name}' is skinned. This exporter is static-only and will not silently discard skinning data.");
            if (mesh.Indices.Primitive != PrimitiveType.TriangleList)
                throw new NotSupportedException($"Mesh '{mesh.Name}' is not a triangle list.");
            if (mesh.SubMeshes.Count == 0)
                throw new InvalidDataException($"Mesh '{mesh.Name}' has no submesh ranges.");
        }
        if (scene.Skeletons.Count > 0 || scene.Clips.Count > 0)
            throw new NotSupportedException("AssetScene contains skeleton or animation assets. Use the skeletal interchange workflow.");

        foreach (var material in scene.Materials)
        {
            foreach (var sourceLoss in material.Provenance.Losses)
                losses.Add($"Material '{material.Name}' inherited source loss {sourceLoss.Attribute}: {sourceLoss.Reason} Fallback: {sourceLoss.Fallback}");
            if (material.Parameters.Count > 0 || material.SourceFeatures.Count > 0 ||
                material.Alpha != AlphaMode.None || material.TwoSided)
                losses.Add($"Material '{material.Name}': shader parameters, source features, alpha and two-sided state are not represented in PSMB.");
            if (material.TextureSlots.Count > 0)
                losses.Add($"Material '{material.Name}': texture-slot bindings are not embedded in PSMB.");
        }
        foreach (var texture in scene.Textures)
            losses.Add($"Texture '{texture.Name}': texture payload and descriptor are not represented in PSMB.");
        if (scene.GameProfileId is not null)
            losses.Add($"Game profile '{scene.GameProfileId}' is metadata only and is not stored in PSMB.");

        string tempDirectory = Path.Combine(directory, ".assetscene-psmb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        FileSystemPathSafety.RejectReparsePoints(tempDirectory, "AssetScene PSMB temporary directory");
        string objPath = Path.Combine(tempDirectory, "scene.obj");
        try
        {
            WriteObj(scene, objPath, losses, warnings, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var verified = new IndexedMeshBufferExporter().ExportWithReadBackValidation(
                objPath, destination, transform, options, cancellationToken);
            return new AssetScenePsmBExportResult(verified, losses, warnings);
        }
        finally
        {
            try
            {
                FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    tempDirectory, "AssetScene PSMB temporary cleanup");
            }
            catch
            {
                // Preserve the original export or verification failure.
            }
        }
    }

    private static void WriteObj(AssetScene scene, string path, List<string> losses, List<string> warnings, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024);
        writer.WriteLine("# Generated from AssetScene; intermediate only.");
        writer.WriteLine("s off");
        var materials = scene.Materials.ToDictionary(x => x.Id, x => x.Name, StringComparer.Ordinal);
        bool anyNormals = scene.Meshes.Any(m => FindStream(m, VertexSemantic.Normal, false) is not null);
        bool allNormals = scene.Meshes.All(m => FindStream(m, VertexSemantic.Normal, false) is not null);
        bool anyUvs = scene.Meshes.Any(m => FindStream(m, VertexSemantic.TexCoord, false) is not null);
        bool allUvs = scene.Meshes.All(m => FindStream(m, VertexSemantic.TexCoord, false) is not null);
        if (anyNormals != allNormals || anyUvs != allUvs)
            throw new NotSupportedException("All meshes in one AssetScene export must either provide normals/UVs or omit that attribute consistently; mixed attribute presence cannot be represented safely by the OBJ bridge.");
        int globalVertex = 1;

        foreach (var mesh in scene.Meshes)
        {
            ct.ThrowIfCancellationRequested();
            var position = FindStream(mesh, VertexSemantic.Position, required: true)!;
            var normal = allNormals ? FindStream(mesh, VertexSemantic.Normal, required: false) : null;
            var uv = allUvs ? FindStream(mesh, VertexSemantic.TexCoord, required: false) : null;
            if (normal is null) losses.Add($"Mesh '{mesh.Name}': normals were absent; the OBJ importer regenerates them from triangle geometry.");
            if (uv is null) losses.Add($"Mesh '{mesh.Name}': texture coordinates were absent; the OBJ importer supplies defaults.");
            if (mesh.Streams.Any(s => s.Elements.Any(e => e.Semantic is VertexSemantic.Tangent or VertexSemantic.Binormal or VertexSemantic.Color)))
                losses.Add($"Mesh '{mesh.Name}': tangent/binormal/color streams are not directly represented; tangents are regenerated and colors omitted.");
            if (mesh.Streams.Count > 1)
                warnings.Add($"Mesh '{mesh.Name}': {mesh.Streams.Count} source streams are flattened into OBJ attributes.");

            foreach (var sub in mesh.SubMeshes)
            {
                ct.ThrowIfCancellationRequested();
                if (sub.FirstIndex < 0 || sub.IndexCount < 3 ||
                    sub.FirstIndex > mesh.Indices.Count - sub.IndexCount || sub.IndexCount % 3 != 0)
                    throw new InvalidDataException($"Mesh '{mesh.Name}' has an invalid submesh index range.");
                string materialName = sub.MaterialId is not null && materials.TryGetValue(sub.MaterialId, out string? found)
                    ? found : sub.Name;
                if (string.IsNullOrWhiteSpace(materialName)) materialName = "Default";
                if (materialName.Length > 1024 || materialName.Any(char.IsControl))
                    throw new InvalidDataException("A material name contains control characters or exceeds the supported 1,024-character limit.");
                writer.WriteLine("o " + SafeObjName(mesh.Name));
                writer.WriteLine("g " + SafeObjName(sub.Name));
                writer.WriteLine("usemtl " + materialName);

                int count = sub.IndexCount;
                for (int i = 0; i < count; i++)
                {
                    if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                    uint raw = mesh.Indices.Read(sub.FirstIndex + i);
                    long adjusted = (long)raw + sub.BaseVertex;
                    if (adjusted < 0 || adjusted >= position.VertexCount)
                        throw new InvalidDataException($"Mesh '{mesh.Name}' contains an index outside its position stream.");
                    int index = checked((int)adjusted);
                    WriteVector(writer, "v", ReadVector(position, VertexSemantic.Position, index, 3));
                    if (uv is not null) WriteUv(writer, ReadVector(uv, VertexSemantic.TexCoord, index, 2));
                    if (normal is not null) WriteVector(writer, "vn", ReadVector(normal, VertexSemantic.Normal, index, 3));
                    if ((i & 4095) == 4095)
                    {
                        writer.Flush();
                        if (stream.Length > MaxObjBytes) throw new InvalidDataException("Generated OBJ exceeds the 512 MiB safety limit.");
                    }
                }

                int faceBase = globalVertex;
                for (int i = 0; i < count; i += 3)
                {
                    writer.Write("f ");
                    WriteFaceIndex(writer, faceBase + i, uv is not null, normal is not null);
                    writer.Write(' ');
                    WriteFaceIndex(writer, faceBase + i + 1, uv is not null, normal is not null);
                    writer.Write(' ');
                    WriteFaceIndex(writer, faceBase + i + 2, uv is not null, normal is not null);
                    writer.WriteLine();
                }
                writer.Flush();
                if (stream.Length > MaxObjBytes) throw new InvalidDataException("Generated OBJ exceeds the 512 MiB safety limit.");
                globalVertex = checked(globalVertex + count);
            }
        }
        writer.Flush();
        stream.Flush(true);
    }

    private static VertexStream? FindStream(MeshAsset mesh, VertexSemantic semantic, bool required)
    {
        foreach (var stream in mesh.Streams)
            if (stream.Elements.Any(e => e.Semantic == semantic && e.SemanticIndex == 0))
                return stream;
        if (required) throw new InvalidDataException($"Mesh '{mesh.Name}' has no {semantic} vertex stream.");
        return null;
    }

    private static float[] ReadVector(VertexStream stream, VertexSemantic semantic, int vertex, int components)
    {
        VertexElement element = stream.Elements.First(e => e.Semantic == semantic && e.SemanticIndex == 0);
        int size = element.Format switch
        {
            ElementFormat.Float2 => 8, ElementFormat.Float3 => 12, ElementFormat.Half2 => 4,
            _ => throw new NotSupportedException($"AssetScene {element.Semantic} format {element.Format} is not supported.")
        };
        if ((components == 3 && element.Format != ElementFormat.Float3) ||
            (components == 2 && element.Format is not (ElementFormat.Float2 or ElementFormat.Half2)))
            throw new InvalidDataException($"Vertex element {element.Semantic} has an incompatible component format.");
        long offset = checked((long)vertex * stream.Stride + element.Offset);
        if (offset < 0 || offset + size > stream.Data.Length)
            throw new InvalidDataException("Vertex element extends beyond its source stream.");
        int p = checked((int)offset);
        var result = new float[components];
        for (int i = 0; i < components; i++)
        {
            result[i] = element.Format == ElementFormat.Half2
                ? (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(stream.Data.AsSpan(p + i * 2, 2)))
                : BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(stream.Data.AsSpan(p + i * 4, 4)));
            if (!float.IsFinite(result[i])) throw new InvalidDataException("Vertex stream contains a non-finite component.");
        }
        return result;
    }

    private static void WriteUv(StreamWriter writer, float[] uv)
    {
        writer.Write("vt ");
        writer.Write(uv[0].ToString("R", CultureInfo.InvariantCulture));
        writer.Write(' ');
        // ObjMeshLoader flips OBJ V on import; emit the inverse here so the
        // AssetScene value survives the OBJ bridge unchanged.
        writer.Write((1f - uv[1]).ToString("R", CultureInfo.InvariantCulture));
        writer.WriteLine();
    }

    private static void WriteVector(StreamWriter writer, string prefix, float[] values)
    {
        writer.Write(prefix);
        foreach (float value in values)
        {
            writer.Write(' ');
            writer.Write(value.ToString("R", CultureInfo.InvariantCulture));
        }
        writer.WriteLine();
    }

    private static void WriteFaceIndex(StreamWriter writer, int index, bool hasUv, bool hasNormal)
    {
        writer.Write(index.ToString(CultureInfo.InvariantCulture));
        if (hasUv || hasNormal)
        {
            writer.Write('/');
            if (hasUv) writer.Write(index.ToString(CultureInfo.InvariantCulture));
            if (hasNormal) { writer.Write('/'); writer.Write(index.ToString(CultureInfo.InvariantCulture)); }
        }
    }

    private static string SafeObjName(string value)
    {
        string result = string.Concat(value.Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c));
        return string.IsNullOrWhiteSpace(result) ? "unnamed" : result;
    }
}