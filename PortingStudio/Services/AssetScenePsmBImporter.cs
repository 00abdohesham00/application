using System.Buffers.Binary;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record AssetScenePsmBImportResult(
    AssetScene Scene,
    IndexedMeshBufferDocument SourceDocument,
    string SourceSha256,
    IReadOnlyList<string> Warnings);

/// <summary>Imports the engine-neutral PSMB intermediate into the shared typed AssetScene model.</summary>
public sealed class AssetScenePsmBImporter
{
    private const long MaxAssetScenePayloadBytes = 192L * 1024 * 1024;

    public AssetScenePsmBImportResult ImportToAssetScene(
        string inputPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(inputPath);
        var document = new IndexedMeshBufferReader().Read(fullPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        string sha256 = document.SourceSha256;
        if (sha256.Length != 64 || document.SourceLength <= 0)
            throw new InvalidDataException("The PSMB reader did not provide a complete source-byte fingerprint.");
        var warnings = new List<string>
        {
            "PSMB does not store a coordinate convention; AssetScene.Coordinates is marked Unknown and must be confirmed before conversion.",
            "PSMB does not contain source game, shader, texture, skeleton, or animation metadata."
        };
        var materialIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var materials = new List<MaterialAsset>();
        var materialProvenance = CreateProvenance(fullPath, sha256, "PSMB material labels do not contain shader or texture definitions.", document.Version, document.SourceLength);

        foreach (var part in document.Submeshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = string.IsNullOrWhiteSpace(part.MaterialName) ? "Default" : part.MaterialName;
            if (materialIds.ContainsKey(name)) continue;
            string id = AssetIds.Create("material", $"material-{materials.Count:D6}", sha256);
            materialIds.Add(name, id);
            materials.Add(new MaterialAsset(
                id, name, materialProvenance, AlphaMode.None, false,
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, float[]>(StringComparer.Ordinal),
                Array.Empty<string>()));
        }

        int totalVertices = document.VertexCount;
        int totalIndices = checked(document.TriangleCount * 3);
        if (totalVertices < 3 || totalIndices < 3)
            throw new InvalidDataException("The PSMB document contains no importable triangle geometry.");
        bool hasTangents = document.Version >= 2 && document.Submeshes.All(x => x.Tangents?.Count == x.Vertices.Count);
        long projectedPayload = checked((long)totalVertices * (32 + (hasTangents ? 16 : 0)) + (long)totalIndices * 4);
        if (projectedPayload > MaxAssetScenePayloadBytes)
            throw new InvalidDataException($"The PSMB-to-AssetScene payload would require {projectedPayload:N0} bytes, exceeding the 192 MiB import safety limit.");

        byte[] positions = new byte[checked(totalVertices * 12)];
        byte[] normals = new byte[checked(totalVertices * 12)];
        byte[] uvs = new byte[checked(totalVertices * 8)];
        byte[]? tangents = hasTangents ? new byte[checked(totalVertices * 16)] : null;
        byte[] indices = new byte[checked(totalIndices * 4)];
        var subMeshes = new List<SubMesh>(document.Submeshes.Count);
        int vertexBase = 0, indexBase = 0, partNumber = 0;

        foreach (var part in document.Submeshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < part.Vertices.Count; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                IndexedMeshVertex v = part.Vertices[i];
                WriteFloat3(positions, (vertexBase + i) * 12, v.PositionX, v.PositionY, v.PositionZ);
                WriteFloat3(normals, (vertexBase + i) * 12, v.NormalX, v.NormalY, v.NormalZ);
                WriteFloat2(uvs, (vertexBase + i) * 8, v.TextureU, v.TextureV);
                if (tangents is not null)
                {
                    IndexedMeshTangent t = part.Tangents![i];
                    WriteFloat4(tangents, (vertexBase + i) * 16, t.X, t.Y, t.Z, t.Handedness);
                }
            }

            for (int i = 0; i < part.Indices.Count; i++)
            {
                if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                uint combined = checked((uint)(vertexBase + part.Indices[i]));
                BinaryPrimitives.WriteUInt32LittleEndian(indices.AsSpan((indexBase + i) * 4, 4), combined);
            }

            string materialName = string.IsNullOrWhiteSpace(part.MaterialName) ? "Default" : part.MaterialName;
            subMeshes.Add(new SubMesh(
                $"psmb-submesh-{partNumber:D6}", materialIds[materialName],
                indexBase, part.Indices.Count, 0));
            vertexBase = checked(vertexBase + part.Vertices.Count);
            indexBase = checked(indexBase + part.Indices.Count);
            partNumber++;
        }

        var streams = new List<VertexStream>
        {
            new(0, 12, totalVertices, new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) }, positions),
            new(1, 12, totalVertices, new[] { new VertexElement(VertexSemantic.Normal, 0, ElementFormat.Float3, 0) }, normals),
            new(2, 8, totalVertices, new[] { new VertexElement(VertexSemantic.TexCoord, 0, ElementFormat.Float2, 0) }, uvs)
        };
        if (tangents is not null)
            streams.Add(new VertexStream(3, 16, totalVertices,
                new[] { new VertexElement(VertexSemantic.Tangent, 0, ElementFormat.Float4, 0) }, tangents));
        else
            warnings.Add("The PSMB v1 source has no tangent frame; no tangent stream was synthesized.");

        var mesh = new MeshAsset(
            AssetIds.Create("mesh", Path.GetFileName(fullPath), sha256),
            Path.GetFileNameWithoutExtension(fullPath),
            CreateProvenance(fullPath, sha256, "Geometry and material labels were decoded from a validated PSMB intermediate.", document.Version, document.SourceLength),
            CoordinateSystem.Unknown, streams,
            new IndexBuffer(IndexFormat.UInt32, PrimitiveType.TriangleList, totalIndices, indices),
            subMeshes);

        var scene = new AssetScene
        {
            Name = Path.GetFileNameWithoutExtension(fullPath),
            Meshes = new[] { mesh },
            Materials = materials
        };
        var validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("The imported PSMB AssetScene failed validation: " +
                string.Join("; ", validation.Findings.Where(x => x.Severity == Severity.Error)
                    .Select(x => $"{x.RuleId} at {x.Location}: {x.Message}")));
        return new AssetScenePsmBImportResult(scene, document, sha256, warnings);
    }

    private static Provenance CreateProvenance(
        string path, string hash, string note, ushort version, long sourceLength) => new()
    {
        Source = new SourceRef("psmb-file", Path.GetFileName(path), 0, sourceLength, hash),
        Decoder = new DecoderInfo("PortingStudio.PSMB", version.ToString(System.Globalization.CultureInfo.InvariantCulture), ConfidenceLevel.SampleVerified),
        Warnings = new[] { new AssetWarning("PSMB-IMPORT-LIMITATION", note) }
    };

    private static void WriteFloat2(byte[] target, int offset, float x, float y)
    {
        BinaryPrimitives.WriteInt32LittleEndian(target.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(x));
        BinaryPrimitives.WriteInt32LittleEndian(target.AsSpan(offset + 4, 4), BitConverter.SingleToInt32Bits(y));
    }

    private static void WriteFloat3(byte[] target, int offset, float x, float y, float z)
    {
        WriteFloat2(target, offset, x, y);
        BinaryPrimitives.WriteInt32LittleEndian(target.AsSpan(offset + 8, 4), BitConverter.SingleToInt32Bits(z));
    }

    private static void WriteFloat4(byte[] target, int offset, float x, float y, float z, float w)
    {
        WriteFloat3(target, offset, x, y, z);
        BinaryPrimitives.WriteInt32LittleEndian(target.AsSpan(offset + 12, 4), BitConverter.SingleToInt32Bits(w));
    }
}
