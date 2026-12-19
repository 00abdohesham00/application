using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Media3D;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record ObjAssetSceneImportResult(AssetScene Scene, IReadOnlyList<string> Warnings);

/// <summary>Adapts the bounded OBJ/MTL loader output into the shared AssetScene contract.</summary>
public sealed class ObjAssetSceneAdapter
{
    public ObjAssetSceneImportResult ImportToAssetScene(
        string objPath,
        CoordinateSystem coordinates,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objPath);
        ArgumentNullException.ThrowIfNull(coordinates);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(objPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("OBJ source was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "OBJ AssetScene source");
        long sourceLength = new FileInfo(fullPath).Length;
        string hashBefore = HashFile(fullPath, cancellationToken);
        ObjMeshData imported = new ObjMeshLoader().Load(fullPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        string hashAfter = HashFile(fullPath, cancellationToken);
        if (sourceLength != new FileInfo(fullPath).Length || !string.Equals(hashBefore, hashAfter, StringComparison.Ordinal))
            throw new IOException("OBJ source changed during import; no AssetScene was produced.");

        string logicalPath = Path.GetFileName(fullPath);
        var source = new SourceRef("obj:" + hashBefore[..16], logicalPath, 0, sourceLength, hashBefore);
        var loaderWarnings = imported.Warnings.Select(x => new AssetWarning("OBJ-IMPORT", x)).ToList();
        var step = new ConversionStep("obj-mesh-to-assetscene",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sourceFormat"] = "wavefront-obj",
                ["partCount"] = imported.Parts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["materialDefinitionCount"] = imported.Materials.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, "1", hashBefore, null);

        Provenance MakeProvenance(IEnumerable<LossRecord>? losses = null, IEnumerable<AssetWarning>? extra = null) =>
            new()
            {
                Source = source,
                GameProfileId = gameProfileId,
                Decoder = new DecoderInfo(nameof(ObjMeshLoader), "1", ConfidenceLevel.Hypothesis),
                Steps = new[] { step },
                Warnings = loaderWarnings.Concat(extra ?? Array.Empty<AssetWarning>()).ToArray(),
                Losses = losses?.ToArray() ?? Array.Empty<LossRecord>()
            };

        var usedMaterialNames = imported.Parts.Select(p => p.MaterialName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var materialIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in usedMaterialNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (imported.Materials.ContainsKey(name))
                materialIds[name] = AssetIds.Create("material", logicalPath + "#mtl:" + name, hashBefore);
        }

        var materials = new List<MaterialAsset>();
        foreach (var pair in materialIds.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjMaterialDefinition definition = imported.Materials[pair.Key];
            var losses = new List<LossRecord>
            {
                new("TwoSided", "Wavefront MTL does not define two-sided rendering behavior.",
                    "TwoSided=false placeholder.")
            };
            var warnings = new List<AssetWarning>();
            if (!string.IsNullOrWhiteSpace(definition.DiffuseTexturePath))
            {
                losses.Add(new("DiffuseTexture", "The OBJ loader resolves map_Kd paths but this adapter does not decode or package image bytes.",
                    "Texture slot omitted; retain the original MTL/image files alongside this scene."));
                warnings.Add(new AssetWarning("OBJ-TEXTURE-NOT-EMBEDDED",
                    $"Diffuse texture for material '{definition.Name}' is referenced by path only and is not embedded in AssetScene."));
            }
            losses.Add(new("MaterialLibraryProvenance", "ObjMeshData does not expose the originating MTL library path/hash.",
                "Material properties are retained, but their exact MTL source-file identity is not independently bound."));
            var parameters = new Dictionary<string, float[]>(StringComparer.Ordinal)
            {
                ["ambientColor"] = ColorValues(definition.AmbientColor),
                ["diffuseColor"] = ColorValues(definition.DiffuseColor),
                ["specularColor"] = ColorValues(definition.SpecularColor),
                ["shininess"] = new[] { ToFloat(definition.Shininess, "material shininess") },
                ["opacity"] = new[] { ToFloat(definition.Opacity, "material opacity") },
                ["illuminationModel"] = new[] { definition.IlluminationModel },
            };
            if (definition.HaloDissolveFactor is double halo)
                parameters["haloDissolveFactor"] = new[] { ToFloat(halo, "material halo dissolve") };
            materials.Add(new MaterialAsset(pair.Value, definition.Name, MakeProvenance(losses, warnings),
                definition.Opacity < 0.999 ? AlphaMode.Straight : AlphaMode.None,
                false, new Dictionary<string, string>(StringComparer.Ordinal), parameters,
                new[] { "wavefront-obj", "wavefront-mtl" }));
        }

        var meshes = new List<MeshAsset>();
        for (int partIndex = 0; partIndex < imported.Parts.Count; partIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjMeshPart part = imported.Parts[partIndex];
            MeshGeometry3D geometry = part.Mesh;
            int vertexCount = geometry.Positions.Count;
            if (vertexCount == 0 || geometry.TriangleIndices.Count == 0 || geometry.TriangleIndices.Count % 3 != 0)
                throw new InvalidDataException($"OBJ part {partIndex} has empty or invalid triangle geometry.");

            var streams = new List<VertexStream>();
            AddStream(streams, VertexSemantic.Position, ElementFormat.Float3, 12,
                PackPositions(geometry.Positions, cancellationToken));
            if (geometry.Normals.Count > 0)
            {
                if (geometry.Normals.Count != vertexCount) throw new InvalidDataException($"OBJ part {partIndex} normal count does not match positions.");
                AddStream(streams, VertexSemantic.Normal, ElementFormat.Float3, 12,
                    PackNormals(geometry.Normals, cancellationToken));
            }
            if (geometry.TextureCoordinates.Count > 0)
            {
                if (geometry.TextureCoordinates.Count != vertexCount) throw new InvalidDataException($"OBJ part {partIndex} UV count does not match positions.");
                AddStream(streams, VertexSemantic.TexCoord, ElementFormat.Float2, 8,
                    PackUvs(geometry.TextureCoordinates, cancellationToken));
            }
            if (part.Tangents is { Count: > 0 } tangents)
            {
                if (tangents.Count != vertexCount) throw new InvalidDataException($"OBJ part {partIndex} tangent count does not match positions.");
                AddStream(streams, VertexSemantic.Tangent, ElementFormat.Float4, 16,
                    PackTangents(tangents, cancellationToken));
            }

            byte[] indexData = PackIndices(geometry.TriangleIndices, cancellationToken);
            string? materialId = materialIds.TryGetValue(part.MaterialName, out string? id) ? id : null;
            var losses = new List<LossRecord>();
            if (part.SourcePositionIndices is { Count: > 0 })
                losses.Add(new("SourcePositionIndices", "The OBJ loader expands vertices at normal/UV seams; source position-index remapping is not a field in MeshAsset.",
                    "Expanded vertex layout retained; original OBJ position-index mapping omitted."));
            if (materialId is null && !string.Equals(part.MaterialName, "Default", StringComparison.OrdinalIgnoreCase))
                loaderWarnings.Add(new AssetWarning("OBJ-MATERIAL-MISSING", $"Part '{part.MaterialName}' has no resolved MTL definition; its material binding was omitted."));
            string meshId = AssetIds.Create("mesh", logicalPath + "#part-" + partIndex + ":" + part.MaterialName, hashBefore);
            meshes.Add(new MeshAsset(meshId, $"{Path.GetFileNameWithoutExtension(fullPath)} / {part.MaterialName}",
                MakeProvenance(losses), coordinates, streams,
                new IndexBuffer(IndexFormat.UInt32, PrimitiveType.TriangleList, geometry.TriangleIndices.Count, indexData),
                new[] { new SubMesh(part.MaterialName, materialId, 0, geometry.TriangleIndices.Count, 0) }));
        }

        var scene = new AssetScene
        {
            Name = Path.GetFileNameWithoutExtension(fullPath),
            GameProfileId = gameProfileId,
            Meshes = meshes,
            Materials = materials
        };
        var validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("OBJ AssetScene adapter produced invalid data: " +
                string.Join("; ", validation.Findings.Where(x => x.Severity == Severity.Error)
                    .Select(x => $"{x.RuleId} at {x.Location}: {x.Message}")));

        var warningsResult = imported.Warnings.Concat(new[]
        {
            "OBJ coordinates are not self-describing; the caller-supplied coordinate convention was recorded without guessing.",
            "MTL material values are preserved as named parameters. map_Kd image paths are not decoded or embedded, and MTL library file hashes are not currently part of provenance.",
            "This is a neutral AssetScene representation, not a native Xbox 360 mesh/material package."
        }).ToArray();
        return new ObjAssetSceneImportResult(scene, warningsResult);
    }

    private static void AddStream(List<VertexStream> streams, VertexSemantic semantic, ElementFormat format, int stride, byte[] data) =>
        streams.Add(new VertexStream(streams.Count, stride, data.Length / stride,
            new[] { new VertexElement(semantic, 0, format, 0) }, data));

    private static float[] ColorValues(System.Windows.Media.Color color) =>
        new[] { color.R / 255f, color.G / 255f, color.B / 255f };

    private static float ToFloat(double value, string label)
    {
        if (!double.IsFinite(value) || value < -float.MaxValue || value > float.MaxValue)
            throw new InvalidDataException($"OBJ {label} is outside the finite single-precision range.");
        float result = (float)value;
        if (!float.IsFinite(result)) throw new InvalidDataException($"OBJ {label} is not finite after conversion.");
        return result;
    }

    private static byte[] PackPositions(IReadOnlyList<Point3D> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 12)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 12, ToFloat(values[i].X, "position")); WriteFloat(data, i * 12 + 4, ToFloat(values[i].Y, "position")); WriteFloat(data, i * 12 + 8, ToFloat(values[i].Z, "position")); }
        return data;
    }

    private static byte[] PackNormals(IReadOnlyList<Vector3D> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 12)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 12, ToFloat(values[i].X, "normal")); WriteFloat(data, i * 12 + 4, ToFloat(values[i].Y, "normal")); WriteFloat(data, i * 12 + 8, ToFloat(values[i].Z, "normal")); }
        return data;
    }

    private static byte[] PackUvs(IReadOnlyList<Point> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 8)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 8, ToFloat(values[i].X, "UV")); WriteFloat(data, i * 8 + 4, ToFloat(values[i].Y, "UV")); }
        return data;
    }

    private static byte[] PackTangents(IReadOnlyList<MeshTangent> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 16)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 16, ToFloat(values[i].Direction.X, "tangent")); WriteFloat(data, i * 16 + 4, ToFloat(values[i].Direction.Y, "tangent")); WriteFloat(data, i * 16 + 8, ToFloat(values[i].Direction.Z, "tangent")); WriteFloat(data, i * 16 + 12, ToFloat(values[i].Handedness, "tangent handedness")); }
        return data;
    }

    private static byte[] PackIndices(IReadOnlyList<int> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 4)];
        for (int i = 0; i < values.Count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            if (values[i] < 0) throw new InvalidDataException("OBJ loader returned a negative triangle index.");
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4, 4), checked((uint)values[i]));
        }
        return data;
    }

    private static void WriteFloat(byte[] destination, int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(destination.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));

    private static string HashFile(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
