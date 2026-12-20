using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record GlbMaterialAssetSceneImportResult(
    AssetScene Scene,
    int MaterialsImported,
    int TexturesImported,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Enriches a geometry-imported AssetScene with bounded glTF metallic/roughness
/// material parameters and decoded PNG/JPEG texture assets from the companion
/// GlbMaterialTextureExtractor manifest. Sampler/UV-transform details remain
/// explicitly disclosed in warnings and the extraction manifest.
/// </summary>
public sealed class GlbMaterialAssetSceneAdapter
{
    private const long MaximumDecodedImageBytes = 160L * 1024 * 1024;
    private const long MaximumSingleDecodedImageBytes = 128L * 1024 * 1024;
    private const long MaximumManifestBytes = 64L * 1024 * 1024;
    private const long MaximumImagePixels = 64L * 1024 * 1024;

    public GlbMaterialAssetSceneImportResult MergeFromExtraction(
        AssetScene geometryScene,
        GlbMaterialTextureExtractionResult extraction,
        string logicalArchivePath,
        string sourceGlbSha256,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(geometryScene);
        ArgumentNullException.ThrowIfNull(extraction);
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceGlbSha256);
        cancellationToken.ThrowIfCancellationRequested();

        string manifestPath = Path.GetFullPath(extraction.ManifestPath);
        string outputDirectory = Path.GetFullPath(extraction.OutputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "GLB material extraction directory");
        var manifestInfo = new FileInfo(manifestPath);
        if (!manifestInfo.Exists || manifestInfo.Length <= 0 || manifestInfo.Length > MaximumManifestBytes)
            throw new InvalidDataException("GLB material extraction manifest is missing, empty or exceeds 64 MiB.");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifestPath),
            new JsonDocumentOptions { MaxDepth = 64 });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out JsonElement schema) || schema.GetInt32() != 1 ||
            !root.TryGetProperty("sourceSha256", out JsonElement sourceHashElement) ||
            sourceHashElement.ValueKind != JsonValueKind.String ||
            !string.Equals(sourceHashElement.GetString(), sourceGlbSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GLB material manifest schema or source fingerprint does not match the verified candidate.");

        JsonElement imagesElement = root.TryGetProperty("images", out JsonElement imageArray) &&
            imageArray.ValueKind == JsonValueKind.Array ? imageArray : throw new InvalidDataException("GLB material manifest images must be an array.");
        JsonElement materialsElement = root.TryGetProperty("materials", out JsonElement materialArray) &&
            materialArray.ValueKind == JsonValueKind.Array ? materialArray : throw new InvalidDataException("GLB material manifest materials must be an array.");
        if (materialsElement.GetArrayLength() > 16384 || imagesElement.GetArrayLength() > 4096)
            throw new InvalidDataException("GLB material manifest exceeds the extractor's count limits.");

        var imageRecords = new Dictionary<int, (string FileName, string MimeType, int ByteLength, string Sha256)>();
        foreach (JsonElement image in imagesElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = RequiredIntEither(image, "imageIndex", "ImageIndex");
            string fileName = RequiredStringEither(image, "fileName", "FileName");
            string mimeType = RequiredStringEither(image, "mimeType", "MimeType");
            int byteLength = RequiredIntEither(image, "byteLength", "ByteLength");
            string sha256 = RequiredStringEither(image, "sha256", "Sha256");
            if (index < 0 || index >= 4096 || byteLength <= 0 ||
                mimeType is not ("image/png" or "image/jpeg") ||
                !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                fileName.Contains('/') || fileName.Contains('\\') ||
                !imageRecords.TryAdd(index, (fileName, mimeType, byteLength, sha256)))
                throw new InvalidDataException("GLB material image manifest contains an unsafe or duplicate image record.");
        }

        var textureCache = new Dictionary<(int ImageIndex, ColorSpace ColorSpace), TextureAsset>();
        var textureAssets = new List<TextureAsset>();
        var warnings = new List<string>(extraction.Warnings);
        long totalDecodedBytes = 0;

        TextureAsset GetTexture(int imageIndex, ColorSpace colorSpace)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (textureCache.TryGetValue((imageIndex, colorSpace), out TextureAsset? cached))
                return cached;
            if (!imageRecords.TryGetValue(imageIndex, out var record))
                throw new InvalidDataException($"GLB material references missing extracted image {imageIndex}.");
            string imagePath = Path.GetFullPath(Path.Combine(outputDirectory, record.FileName));
            string outputPrefix = Path.TrimEndingDirectorySeparator(outputDirectory) + Path.DirectorySeparatorChar;
            if (!imagePath.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Extracted GLB image path escapes the material output directory.");
            FileSystemPathSafety.RejectReparsePoints(imagePath, $"GLB material image {imageIndex}");
            byte[] encoded = File.ReadAllBytes(imagePath);
            if (encoded.Length != record.ByteLength ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(encoded)), record.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Extracted GLB image {imageIndex} failed its SHA-256 or byte-length check.");

            byte[] pixels;
            int width, height;
            try
            {
                using var stream = new MemoryStream(encoded, writable: false);
                BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0)
                    throw new InvalidDataException($"GLB image {imageIndex} has no decodable image frame.");
                BitmapSource frame = decoder.Frames[0];
                width = frame.PixelWidth;
                height = frame.PixelHeight;
                long pixelCount = checked((long)width * height);
                long decodedBytes = checked(pixelCount * 4);
                if (width <= 0 || height <= 0 || pixelCount > MaximumImagePixels ||
                    decodedBytes > MaximumSingleDecodedImageBytes ||
                    decodedBytes > MaximumDecodedImageBytes - totalDecodedBytes)
                    throw new InvalidDataException($"GLB image {imageIndex} exceeds the bounded decoded-pixel budget.");
                var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                converted.Freeze();
                int stride = checked(width * 4);
                pixels = new byte[checked(stride * height)];
                converted.CopyPixels(pixels, stride, 0);
                totalDecodedBytes = checked(totalDecodedBytes + pixels.LongLength);
                if (decoder.Frames.Count > 1)
                    warnings.Add($"GLB image {imageIndex} contains multiple frames; only the first frame is represented in AssetScene.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not InvalidDataException)
            {
                throw new InvalidDataException($"GLB image {imageIndex} could not be decoded to bounded BGRA8 pixels.", ex);
            }

            string imageHash = record.Sha256.ToLowerInvariant();
            string textureId = AssetIds.Create("texture",
                logicalArchivePath + "#image:" + imageIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                ":" + colorSpace, imageHash);
            var imageSource = new SourceRef("glb-image:" + imageHash[..16],
                logicalArchivePath + "#image:" + imageIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                0, encoded.LongLength, imageHash);
            var textureWarnings = new List<string>
            {
                "PNG/JPEG source pixels were decoded to BGRA8; the original encoded image is retained in the companion GLB material extraction directory."
            };
            var provenance = new Provenance
            {
                Source = imageSource,
                GameProfileId = geometryScene.GameProfileId,
                Decoder = new DecoderInfo("WPF BitmapDecoder", "1", ConfidenceLevel.Hypothesis),
                Steps = new[]
                {
                    new ConversionStep("gltf-image-to-bgra8",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["mimeType"] = record.MimeType,
                            ["colorSpaceUse"] = colorSpace.ToString(),
                            ["decodedPixelFormat"] = "BGRA8"
                        }, "1", imageHash, null)
                },
                Warnings = textureWarnings.Select(message => new AssetWarning("GLB-IMAGE-ASSETSCENE", message)).ToArray()
            };
            var texture = new TextureAsset(textureId,
                Path.GetFileNameWithoutExtension(record.FileName) + "-" + colorSpace,
                provenance, SurfaceKind.Texture2D, TextureFormat.Bgra8, colorSpace,
                record.MimeType == "image/jpeg" ? AlphaMode.None : AlphaMode.Straight,
                MemoryLayout.Linear, width, height, 1, 1,
                new[] { new MipLevel(0, width, height, 1, 0, pixels.LongLength) }, pixels);
            textureCache.Add((imageIndex, colorSpace), texture);
            textureAssets.Add(texture);
            return texture;
        }

        var enrichedMaterials = new List<MaterialAsset>(materialsElement.GetArrayLength());
        var usedExistingIds = new HashSet<string>(StringComparer.Ordinal);
        var existingByStableName = geometryScene.Materials
            .Where(item => item.Name.StartsWith("glb_material_", StringComparison.Ordinal))
            .GroupBy(item => item.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        long sourceGlbLength = new FileInfo(extraction.SourcePath).Length;
        if (sourceGlbLength <= 0)
            throw new InvalidDataException("GLB material source file is missing or empty.");
        for (int i = 0; i < materialsElement.GetArrayLength(); i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonElement material = materialsElement[i];
            int index = RequiredInt(material, "index");
            if (index != i)
                throw new InvalidDataException("GLB material manifest indices must be contiguous and ordered.");
            string stableName = $"glb_material_{index:D4}";
            string name = OptionalString(material, "name") ?? stableName;
            string? existingId = existingByStableName.TryGetValue(stableName, out MaterialAsset? existing)
                ? existing.Id : null;
            if (existingId is not null) usedExistingIds.Add(existingId);

            string alphaText = OptionalString(material, "alphaMode") ?? "OPAQUE";
            AlphaMode alpha = alphaText switch
            {
                "OPAQUE" => AlphaMode.None,
                "MASK" => AlphaMode.Cutout,
                "BLEND" => AlphaMode.Straight,
                _ => throw new InvalidDataException($"GLB material {index} uses unsupported alpha mode '{alphaText}'.")
            };
            bool twoSided = OptionalBoolean(material, "doubleSided", false);
            var parameters = new Dictionary<string, float[]>(StringComparer.Ordinal)
            {
                ["baseColorFactor"] = ReadFloatArray(material, "baseColorFactor", 4, [1, 1, 1, 1]),
                ["metallicFactor"] = [ReadFloat(material, "metallicFactor", 1)],
                ["roughnessFactor"] = [ReadFloat(material, "roughnessFactor", 1)],
                ["emissiveFactor"] = ReadFloatArray(material, "emissiveFactor", 3, [0, 0, 0]),
                ["normalScale"] = [ReadFloat(material, "normalScale", 1)],
                ["occlusionStrength"] = [ReadFloat(material, "occlusionStrength", 1)],
                ["alphaCutoff"] = [ReadFloat(material, "alphaCutoff", 0.5f)]
            };
            var textureSlots = new Dictionary<string, string>(StringComparer.Ordinal);
            var sourceFeatures = new List<string> { "gltf-pbr-metallic-roughness", "gltf-alpha-mode:" + alphaText };
            if (material.TryGetProperty("textures", out JsonElement slots) && slots.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty slot in slots.EnumerateObject())
                {
                    JsonElement value = slot.Value;
                    int imageIndex = RequiredInt(value, "imageIndex");
                    ColorSpace colorSpace = slot.Name is "baseColor" or "emissive"
                        ? ColorSpace.Srgb : slot.Name is "metallicRoughness" or "normal" or "occlusion"
                            ? ColorSpace.Linear : ColorSpace.Unknown;
                    TextureAsset texture = GetTexture(imageIndex, colorSpace);
                    textureSlots[slot.Name] = texture.Id;
                    sourceFeatures.Add("gltf-texture-slot:" + slot.Name);
                    int texCoord = OptionalInt(value, "texCoord", 0);
                    if (texCoord != 0)
                        warnings.Add($"Material {index} texture slot '{slot.Name}' uses TEXCOORD_{texCoord}; the current AssetScene mesh bridge only imports TEXCOORD_0.");
                    if (value.TryGetProperty("sampler", out JsonElement sampler) && sampler.ValueKind != JsonValueKind.Null)
                        warnings.Add($"Material {index} texture slot '{slot.Name}' has sampler metadata retained in materials.json but not yet represented in AssetScene.");
                    if (value.TryGetProperty("transform", out JsonElement transform) && transform.ValueKind != JsonValueKind.Null)
                        warnings.Add($"Material {index} texture slot '{slot.Name}' has KHR_texture_transform metadata retained in materials.json but not yet represented in AssetScene.");
                }
            }

            var materialWarnings = new List<string>();
            JsonElement extensions = material.TryGetProperty("extensions", out JsonElement extensionObject)
                ? extensionObject : default;
            if (extensions.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty extension in extensions.EnumerateObject())
                {
                    sourceFeatures.Add("gltf-extension:" + extension.Name);
                    materialWarnings.Add($"glTF material extension '{extension.Name}' is retained in materials.json but not converted into AssetScene parameters.");
                }
            }
            if (materialWarnings.Count > 0)
                warnings.AddRange(materialWarnings);
            var materialSource = new SourceRef("glb:" + sourceGlbSha256[..Math.Min(16, sourceGlbSha256.Length)].ToLowerInvariant(),
                logicalArchivePath + "#material:" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                0, sourceGlbLength, sourceGlbSha256.ToLowerInvariant());
            var provenance = new Provenance
            {
                Source = materialSource,
                GameProfileId = geometryScene.GameProfileId,
                Decoder = new DecoderInfo(nameof(GlbMaterialTextureExtractor), "1", ConfidenceLevel.Hypothesis),
                Steps = new[]
                {
                    new ConversionStep("gltf-pbr-material-to-assetscene",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["alphaMode"] = alphaText,
                            ["doubleSided"] = twoSided.ToString(),
                            ["textureSlotCount"] = textureSlots.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        }, "1", sourceGlbSha256.ToLowerInvariant(), null)
                },
                Warnings = materialWarnings.Select(message => new AssetWarning("GLB-MATERIAL-ASSETSCENE", message)).ToArray()
            };
            string materialId = existingId ?? AssetIds.Create("material",
                logicalArchivePath + "#material:" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                sourceGlbSha256.ToLowerInvariant());
            enrichedMaterials.Add(new MaterialAsset(materialId, name, provenance, alpha, twoSided,
                textureSlots, parameters, sourceFeatures.Distinct(StringComparer.Ordinal).ToArray()));
        }

        var finalMaterials = geometryScene.Materials
            .Where(item => !usedExistingIds.Contains(item.Id))
            .Concat(enrichedMaterials)
            .ToArray();
        var finalTextures = geometryScene.Textures.Concat(textureAssets).ToArray();
        AssetScene merged = geometryScene with { Materials = finalMaterials, Textures = finalTextures };
        ValidationReport validation = AssetSceneValidator.Validate(merged, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("GLB material-enriched AssetScene failed validation: " +
                string.Join("; ", validation.Findings.Where(item => item.Severity == Severity.Error)
                    .Select(item => $"{item.RuleId} at {item.Location}: {item.Message}")));
        return new GlbMaterialAssetSceneImportResult(merged, enrichedMaterials.Count,
            textureAssets.Count, warnings.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static int RequiredIntEither(JsonElement element, string property, string alternate)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"GLB material manifest property '{property}' must be an integer.");
        if (!element.TryGetProperty(property, out JsonElement value) &&
            !element.TryGetProperty(alternate, out value))
            throw new InvalidDataException($"GLB material manifest property '{property}' must be an integer.");
        return value.TryGetInt32(out int parsed) ? parsed :
            throw new InvalidDataException($"GLB material manifest property '{property}' must be an integer.");
    }

    private static string RequiredStringEither(JsonElement element, string property, string alternate)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"GLB material manifest property '{property}' must be a non-empty string.");
        if (!element.TryGetProperty(property, out JsonElement value) &&
            !element.TryGetProperty(alternate, out value))
            throw new InvalidDataException($"GLB material manifest property '{property}' must be a non-empty string.");
        return value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw new InvalidDataException($"GLB material manifest property '{property}' must be a non-empty string.");
    }

    private static int RequiredInt(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(property, out JsonElement value) ||
            !value.TryGetInt32(out int parsed))
            throw new InvalidDataException($"GLB material manifest property '{property}' must be an integer.");
        return parsed;
    }

    private static string RequiredString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(property, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"GLB material manifest property '{property}' must be a non-empty string.");
        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(property, out JsonElement value) ||
            value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() :
            throw new InvalidDataException($"GLB material manifest property '{property}' must be a string.");
    }

    private static int OptionalInt(JsonElement element, string property, int fallback)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out JsonElement value)) return fallback;
        return value.TryGetInt32(out int parsed) ? parsed :
            throw new InvalidDataException($"GLB material manifest property '{property}' must be an integer.");
    }

    private static bool OptionalBoolean(JsonElement element, string property, bool fallback)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out JsonElement value)) return fallback;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() :
            throw new InvalidDataException($"GLB material manifest property '{property}' must be boolean.");
    }

    private static float ReadFloat(JsonElement element, string property, float fallback)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out JsonElement value)) return fallback;
        if (!value.TryGetSingle(out float parsed) || !float.IsFinite(parsed))
            throw new InvalidDataException($"GLB material manifest property '{property}' must be a finite float.");
        return parsed;
    }

    private static float[] ReadFloatArray(JsonElement element, string property, int count, float[] fallback)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out JsonElement value)) return fallback;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count)
            throw new InvalidDataException($"GLB material manifest property '{property}' must contain {count} float values.");
        return value.EnumerateArray().Select(item =>
        {
            if (!item.TryGetSingle(out float parsed) || !float.IsFinite(parsed))
                throw new InvalidDataException($"GLB material manifest property '{property}' contains a non-finite float.");
            return parsed;
        }).ToArray();
    }
}
