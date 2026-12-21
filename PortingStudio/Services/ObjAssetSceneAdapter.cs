using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record ObjAssetSceneImportResult(AssetScene Scene, IReadOnlyList<string> Warnings);

/// <summary>Adapts the bounded OBJ/MTL loader output into the shared AssetScene contract.</summary>
public sealed class ObjAssetSceneAdapter
{
    private const int MaximumEmbeddedTextureCount = 64;
    private const long MaximumAggregateDecodedTextureBytes = 256L * 1024 * 1024;

    public ObjAssetSceneImportResult ImportToAssetScene(
        string objPath,
        CoordinateSystem coordinates,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default,
        string? logicalSourcePath = null,
        string? logicalSourceRoot = null)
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

        string? normalizedSourceRoot = string.IsNullOrWhiteSpace(logicalSourceRoot)
            ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(logicalSourceRoot));
        if (normalizedSourceRoot is not null)
        {
            string rootPrefix = normalizedSourceRoot + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("OBJ source is outside the allowed candidate export root.");
        }
        if (normalizedSourceRoot is not null)
            FileSystemPathSafety.RejectReparsePoints(normalizedSourceRoot, "OBJ candidate export root");
        string relativeObjPath = normalizedSourceRoot is null
            ? Path.GetFileName(fullPath)
            : Path.GetRelativePath(normalizedSourceRoot, fullPath).Replace('\\', '/');
        string logicalPath = string.IsNullOrWhiteSpace(logicalSourcePath)
            ? relativeObjPath : logicalSourcePath.Replace('\\', '/');
        if (normalizedSourceRoot is not null &&
            !string.Equals(logicalPath, relativeObjPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("OBJ logical archive path does not match its location inside the verified candidate export root.");
        if (Path.IsPathRooted(logicalPath) || logicalPath.Split('/').Any(segment =>
                segment.Length == 0 || segment is "." or ".."))
            throw new InvalidDataException("OBJ logical source path must be a normalized archive-relative path.");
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

        var textures = new List<TextureAsset>();
        var textureIdsByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var textureWarnings = new Dictionary<string, AssetWarning>(StringComparer.OrdinalIgnoreCase);
        var rejectedTexturePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long aggregateDecodedTextureBytes = 0;
        foreach (var pair in materialIds.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjMaterialDefinition definition = imported.Materials[pair.Key];
            foreach (var slot in EnumerateMaterialTextureSlots(definition))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(slot.Path)) continue;
                string texturePath = Path.GetFullPath(slot.Path);
                string textureKey = MakeTextureKey(texturePath, slot.ColorSpace);
                string warningKey = pair.Key + "\\0" + slot.Slot;
                if (!File.Exists(texturePath))
                {
                    textureWarnings[warningKey] = new AssetWarning("OBJ-TEXTURE-MISSING",
                        $"{slot.Slot} texture for material '{definition.Name}' could not be found.");
                    continue;
                }
                FileSystemPathSafety.RejectReparsePoints(texturePath, $"OBJ {slot.Slot} texture");
                string extension = Path.GetExtension(texturePath);
                if (!IsSupportedObjTextureExtension(extension))
                {
                    textureWarnings[warningKey] = new AssetWarning("OBJ-TEXTURE-UNSUPPORTED",
                        $"{slot.Slot} texture for material '{definition.Name}' uses unsupported image extension '{extension}'.");
                    continue;
                }
                if (textureIdsByPath.ContainsKey(textureKey) || rejectedTexturePaths.Contains(textureKey))
                    continue;
                if (textures.Count >= MaximumEmbeddedTextureCount)
                {
                    rejectedTexturePaths.Add(textureKey);
                    textureWarnings[warningKey] = new AssetWarning("OBJ-TEXTURE-COUNT-LIMIT",
                        $"{slot.Slot} texture for material '{definition.Name}' was skipped because the OBJ AssetScene import reached its {MaximumEmbeddedTextureCount}-texture limit.");
                    continue;
                }

                string textureLogicalPath;
                if (normalizedSourceRoot is not null)
                {
                    string relativeTexturePath = Path.GetRelativePath(normalizedSourceRoot, texturePath);
                    if (Path.IsPathRooted(relativeTexturePath) ||
                        relativeTexturePath.Equals("..", StringComparison.Ordinal) ||
                        relativeTexturePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                        relativeTexturePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                        throw new InvalidDataException($"OBJ {slot.Slot} texture '{Path.GetFileName(texturePath)}' resolves outside the candidate export root.");
                    textureLogicalPath = relativeTexturePath.Replace('\\', '/');
                }
                else
                {
                    textureLogicalPath = Path.GetFileName(texturePath);
                }

                AlphaMode alphaMode = slot.AlphaMode;
                if (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                    alphaMode = AlphaMode.None;
                TextureAsset decoded = DecodeMaterialTexture(
                    texturePath, gameProfileId, cancellationToken, textureLogicalPath,
                    slot.ColorSpace, alphaMode);
                if (decoded.Data.LongLength > MaximumAggregateDecodedTextureBytes - aggregateDecodedTextureBytes)
                {
                    rejectedTexturePaths.Add(textureKey);
                    textureWarnings[warningKey] = new AssetWarning("OBJ-TEXTURE-AGGREGATE-LIMIT",
                        $"{slot.Slot} texture for material '{definition.Name}' was skipped because the OBJ AssetScene import would exceed its 256 MiB aggregate decoded-texture budget.");
                    continue;
                }
                textures.Add(decoded);
                aggregateDecodedTextureBytes = checked(aggregateDecodedTextureBytes + decoded.Data.LongLength);
                textureIdsByPath.Add(textureKey, decoded.Id);
            }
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
            var textureSlots = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var slot in EnumerateMaterialTextureSlots(definition))
            {
                if (string.IsNullOrWhiteSpace(slot.Path)) continue;
                string texturePath = Path.GetFullPath(slot.Path);
                string textureKey = MakeTextureKey(texturePath, slot.ColorSpace);
                if (textureIdsByPath.TryGetValue(textureKey, out string? textureId))
                {
                    textureSlots[slot.Slot] = textureId;
                }
                else
                {
                    losses.Add(new("Texture:" + slot.Slot,
                        $"The referenced {slot.Slot} image was unavailable, outside the verified export root, over budget, or unsupported by the bounded WPF decoder.",
                        "Texture slot omitted; original source files remain unchanged."));
                    string warningKey = pair.Key + "\\0" + slot.Slot;
                    if (textureWarnings.TryGetValue(warningKey, out AssetWarning? warning))
                        warnings.Add(warning);
                }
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
                ["illuminationModel"] = new[] { (float)definition.IlluminationModel },
            };
            if (definition.HaloDissolveFactor is double halo)
                parameters["haloDissolveFactor"] = new[] { ToFloat(halo, "material halo dissolve") };
            materials.Add(new MaterialAsset(pair.Value, definition.Name, MakeProvenance(losses, warnings),
                definition.Opacity < 0.999 ? AlphaMode.Straight : AlphaMode.None,
                false, textureSlots, parameters,
                new[] { "wavefront-obj", "wavefront-mtl" }
                    .Concat(textureSlots.Keys.Select(slot => "wavefront-mtl-map:" + slot)).ToArray()));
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
            Materials = materials,
            Textures = textures
        };
        var validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("OBJ AssetScene adapter produced invalid data: " +
                string.Join("; ", validation.Findings.Where(x => x.Severity == Severity.Error)
                    .Select(x => $"{x.RuleId} at {x.Location}: {x.Message}")));

        var warningsResult = imported.Warnings
            .Concat(textureWarnings.Values.Select(warning => warning.Message))
            .Concat(textures.SelectMany(texture => texture.Provenance.Warnings)
                .Select(warning => warning.Message))
            .Concat(new[]
            {
                "OBJ coordinates are not self-describing; the caller-supplied coordinate convention was recorded without guessing.",
                "MTL ambient, diffuse, specular, opacity, bump/normal, emissive, displacement, shininess, roughness, metallic and ambient-occlusion maps are imported when their image paths and encodings are supported. PNG/JPEG/BMP/TIFF images are decoded to BGRA8 within per-image, 64-texture and 256 MiB aggregate decoded-payload limits; unsupported, missing or over-budget maps are reported as explicit losses. MTL library file hashes are not currently part of provenance.",
                "This is a neutral AssetScene representation, not a native Xbox 360 mesh/material package."
            })
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new ObjAssetSceneImportResult(scene, warningsResult);
    }

    private static TextureAsset DecodeMaterialTexture(
        string path, string? gameProfileId, CancellationToken cancellationToken,
        string logicalSourcePath, ColorSpace colorSpace, AlphaMode alphaMode)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const long maximumSourceBytes = 256L * 1024 * 1024;
        const long maximumDecodedBytes = 128L * 1024 * 1024;
        var info = new FileInfo(path);
        if (!info.Exists || info.Length <= 0 || info.Length > maximumSourceBytes)
            throw new InvalidDataException("OBJ material image is empty or exceeds the 256 MiB source limit.");
        byte[] sourceBytes = File.ReadAllBytes(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceBytes.LongLength != info.Length)
            throw new IOException("OBJ diffuse image changed while it was being read.");
        string hash = Convert.ToHexString(SHA256.HashData(sourceBytes));
        using var stream = new MemoryStream(sourceBytes, writable: false);
        BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0)
            throw new InvalidDataException("OBJ material image contains no decodable frames.");
        BitmapSource frame = decoder.Frames[0];
        if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 ||
            (long)frame.PixelWidth * frame.PixelHeight > 33_554_432 ||
            (long)frame.PixelWidth * frame.PixelHeight * 4 > maximumDecodedBytes)
            throw new InvalidDataException("OBJ material image exceeds the 32-Mi-pixel / 128 MiB decoded-image limit.");
        var decodeWarnings = decoder.Frames.Count > 1
            ? new[] { new AssetWarning("OBJ-TEXTURE-MULTIFRAME",
                $"Image '{Path.GetFileName(path)}' contains {decoder.Frames.Count} frames; only the first frame was embedded.") }
            : Array.Empty<AssetWarning>();
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        converted.Freeze();
        int stride = checked(converted.PixelWidth * 4);
        byte[] pixels = new byte[checked(stride * converted.PixelHeight)];
        for (int row = 0; row < converted.PixelHeight; row++)
        {
            if ((row & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            converted.CopyPixels(new Int32Rect(0, row, converted.PixelWidth, 1),
                pixels, stride, 0);
        }
        var source = new SourceRef("image:" + hash[..16], logicalSourcePath, 0, sourceBytes.LongLength, hash);
        var provenance = new Provenance
        {
            Source = source,
            GameProfileId = gameProfileId,
            Decoder = new DecoderInfo("WPF-BitmapDecoder", "1", ConfidenceLevel.Hypothesis),
            Warnings = decodeWarnings,
            Steps = new[]
            {
                new ConversionStep("decode-mtl-image-to-bgra8",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["sourceExtension"] = Path.GetExtension(path).ToLowerInvariant(),
                        ["pixelFormat"] = "BGRA8",
                        ["colorSpace"] = colorSpace.ToString(),
                        ["alphaMode"] = alphaMode.ToString(),
                        ["frameIndex"] = "0"
                    }, "1", hash, Convert.ToHexString(SHA256.HashData(pixels)))
            }
        };
        return new TextureAsset(
            AssetIds.Create("texture", logicalSourcePath + "#" + colorSpace.ToString(), hash),
            Path.GetFileName(path), provenance, SurfaceKind.Texture2D, TextureFormat.Bgra8,
            colorSpace, alphaMode, MemoryLayout.Linear,
            converted.PixelWidth, converted.PixelHeight, 1, 1,
            new[] { new MipLevel(0, converted.PixelWidth, converted.PixelHeight, 1, 0, pixels.LongLength) },
            pixels);
    }

    private static IEnumerable<(string Slot, string? Path, ColorSpace ColorSpace, AlphaMode AlphaMode)>
        EnumerateMaterialTextureSlots(ObjMaterialDefinition definition)
    {
        yield return ("ambient", definition.AmbientTexturePath, ColorSpace.Srgb, AlphaMode.Straight);
        yield return ("diffuse", definition.DiffuseTexturePath, ColorSpace.Srgb, AlphaMode.Straight);
        yield return ("specular", definition.SpecularTexturePath, ColorSpace.Linear, AlphaMode.None);
        yield return ("opacity", definition.OpacityTexturePath, ColorSpace.Linear, AlphaMode.None);
        yield return ("normal", definition.BumpTexturePath, ColorSpace.Linear, AlphaMode.None);
        yield return ("emissive", definition.EmissiveTexturePath, ColorSpace.Srgb, AlphaMode.Straight);
        yield return ("displacement", definition.DisplacementTexturePath, ColorSpace.Linear, AlphaMode.None);
        yield return ("shininess", definition.ShininessTexturePath, ColorSpace.Linear, AlphaMode.None);
        yield return ("roughness", definition.RoughnessTexturePath, ColorSpace.Linear, AlphaMode.None);
        yield return ("metallic", definition.MetallicTexturePath, ColorSpace.Linear, AlphaMode.None);
        yield return ("ambientOcclusion", definition.AmbientOcclusionTexturePath, ColorSpace.Linear, AlphaMode.None);
    }

    private static string MakeTextureKey(string path, ColorSpace colorSpace) =>
        path + "\\0" + colorSpace.ToString();

    private static bool IsSupportedObjTextureExtension(string extension) =>
        extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase);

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

    private static byte[] PackPositions(IList<Point3D> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 12)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 12, ToFloat(values[i].X, "position")); WriteFloat(data, i * 12 + 4, ToFloat(values[i].Y, "position")); WriteFloat(data, i * 12 + 8, ToFloat(values[i].Z, "position")); }
        return data;
    }

    private static byte[] PackNormals(IList<Vector3D> values, CancellationToken ct)
    {
        var data = new byte[checked(values.Count * 12)];
        for (int i = 0; i < values.Count; i++) { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); WriteFloat(data, i * 12, ToFloat(values[i].X, "normal")); WriteFloat(data, i * 12 + 4, ToFloat(values[i].Y, "normal")); WriteFloat(data, i * 12 + 8, ToFloat(values[i].Z, "normal")); }
        return data;
    }

    private static byte[] PackUvs(IList<Point> values, CancellationToken ct)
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

    private static byte[] PackIndices(IList<int> values, CancellationToken ct)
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
