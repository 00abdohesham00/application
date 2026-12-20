using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbExtractedImage(int ImageIndex, string FileName, string MimeType, int ByteLength, string Sha256);
public sealed record GlbMaterialTextureExtractionResult(
    string SourcePath,
    string OutputDirectory,
    int MaterialsWritten,
    IReadOnlyList<GlbExtractedImage> Images,
    IReadOnlyList<string> Warnings,
    string ManifestPath,
    string MtlPath,
    string MtlReportPath);

/// <summary>
/// Extracts embedded PNG/JPEG image bufferViews and a bounded glTF PBR material
/// description. It does not decode image pixels or generate platform shaders.
/// </summary>
public sealed class GlbMaterialTextureExtractor
{
    private const long MaximumFileBytes = 512L * 1024 * 1024;
    private const int MaximumImageBytes = 64 * 1024 * 1024;
    private const long MaximumTotalImageBytes = 512L * 1024 * 1024;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;

    public GlbMaterialTextureExtractionResult Extract(
        string glbPath, string outputDirectory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(glbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        string source = Path.GetFullPath(glbPath);
        string destination = Path.GetFullPath(outputDirectory);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("GLB extraction output cannot be the source file or a child of it.");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("GLB extraction output directory already exists.");
        FileSystemPathSafety.RejectReparsePoints(source, "GLB material source");
        FileSystemPathSafety.RejectReparsePoints(destination, "GLB material output");

        var info = new FileInfo(source);
        if (!info.Exists) throw new FileNotFoundException("GLB source was not found.", source);
        if (info.Length is < 20 or > MaximumFileBytes)
            throw new InvalidDataException("GLB source is outside the supported 20-byte to 512-MiB range.");
        _ = new GlbStructuralInspector().Inspect(source, cancellationToken);
        byte[] file = File.ReadAllBytes(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (file.LongLength != info.Length) throw new IOException("GLB source length changed while it was being read.");
        byte[] sourceHash = SHA256.HashData(file);
        using (var verificationStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SHA256.HashData(verificationStream).AsSpan().SequenceEqual(sourceHash))
                throw new IOException("GLB source content changed during material extraction.");
        }

        ReadOnlyMemory<byte> jsonBytes = default;
        ReadOnlyMemory<byte> binary = default;
        int cursor = 12;
        while (cursor <= file.Length - 8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(cursor, 4));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(cursor + 4, 4));
            cursor += 8;
            if (length > file.Length - cursor) throw new InvalidDataException("GLB chunk exceeds the source container.");
            if (type == JsonChunk) jsonBytes = file.AsMemory(cursor, checked((int)length));
            else if (type == BinaryChunk) binary = file.AsMemory(cursor, checked((int)length));
            cursor = checked(cursor + (int)length);
        }
        using JsonDocument document = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { MaxDepth = 64 });
        JsonElement root = document.RootElement;
        JsonElement views = root.TryGetProperty("bufferViews", out JsonElement viewArray) && viewArray.ValueKind == JsonValueKind.Array
            ? viewArray : default;
        var warnings = new List<string>();
        var images = new List<GlbExtractedImage>();
        var textureFiles = new Dictionary<int, string>();
        long totalImageBytes = 0;
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent)) throw new InvalidOperationException("Output parent directory could not be determined.");
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB material output directory");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB material output directory");
        string staging = Path.Combine(parent, ".glb-materials-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            if (root.TryGetProperty("images", out JsonElement imageArray))
            {
                if (imageArray.ValueKind != JsonValueKind.Array) throw new InvalidDataException("GLB images must be an array.");
                if (imageArray.GetArrayLength() > 4096) throw new InvalidDataException("GLB image count exceeds the 4096-image extraction limit.");
                for (int i = 0; i < imageArray.GetArrayLength(); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    JsonElement image = imageArray[i];
                    if (image.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException($"GLB image {i} must be an object.");
                    bool hasBufferView = image.TryGetProperty("bufferView", out JsonElement viewElement);
                    bool hasUri = image.TryGetProperty("uri", out JsonElement uriElement);
                    if (hasBufferView == hasUri)
                        throw new InvalidDataException($"GLB image {i} must define exactly one of bufferView or uri.");
                    byte[] payload;
                    string mime;
                    if (hasBufferView)
                    {
                        if (!viewElement.TryGetInt32(out int viewIndex) || views.ValueKind != JsonValueKind.Array ||
                            viewIndex < 0 || viewIndex >= views.GetArrayLength())
                            throw new InvalidDataException($"GLB image {i} references an invalid bufferView.");
                        mime = image.TryGetProperty("mimeType", out JsonElement mimeElement) && mimeElement.ValueKind == JsonValueKind.String
                            ? mimeElement.GetString() ?? "" : "";
                        JsonElement view = views[viewIndex];
                        long offset = view.TryGetProperty("byteOffset", out JsonElement offsetElement) ? offsetElement.GetInt64() : 0;
                        long length = view.GetProperty("byteLength").GetInt64();
                        if (offset < 0 || length <= 0 || length > MaximumImageBytes ||
                            length > MaximumTotalImageBytes - totalImageBytes ||
                            offset > binary.Length || length > binary.Length - offset)
                            throw new InvalidDataException($"GLB image {i} payload is outside the bounded embedded buffer or exceeds 64 MiB.");
                        payload = binary.Slice(checked((int)offset), checked((int)length)).ToArray();
                    }
                    else if (uriElement.ValueKind == JsonValueKind.String)
                    {
                        string uri = uriElement.GetString() ?? "";
                        (payload, mime) = ReadUriImage(uri, source, i, cancellationToken);
                        if (image.TryGetProperty("mimeType", out JsonElement declaredMime) &&
                            (declaredMime.ValueKind != JsonValueKind.String ||
                             !string.Equals(declaredMime.GetString(), mime, StringComparison.Ordinal)))
                            throw new InvalidDataException($"GLB image {i} declared MIME type does not match its URI payload.");
                        if (payload.LongLength > MaximumImageBytes ||
                            payload.LongLength > MaximumTotalImageBytes - totalImageBytes)
                            throw new InvalidDataException($"GLB image {i} exceeds the per-image or aggregate 512-MiB extraction limit.");
                    }
                    else
                    {
                        warnings.Add($"Image {i} has neither an embedded bufferView nor a supported URI; it was not extracted.");
                        continue;
                    }
                    totalImageBytes = checked(totalImageBytes + payload.LongLength);
                    string extension = mime switch
                    {
                        "image/png" => ".png",
                        "image/jpeg" => ".jpg",
                        _ => throw new InvalidDataException($"GLB image {i} uses unsupported or missing MIME type '{mime}'.")
                    };
                    ValidateImageSignature(payload, mime, i);
                    string name = $"image_{i:D4}{extension}";
                    File.WriteAllBytes(Path.Combine(staging, name), payload);
                    images.Add(new GlbExtractedImage(i, name, mime, payload.Length, Convert.ToHexString(SHA256.HashData(payload))));
                    textureFiles[i] = name;
                }
            }

            var materials = new List<object>();
            if (root.TryGetProperty("materials", out JsonElement materialArray))
            {
                if (materialArray.ValueKind != JsonValueKind.Array || materialArray.GetArrayLength() > 16384)
                    throw new InvalidDataException("GLB materials must be an array containing no more than 16384 entries.");
                for (int i = 0; i < materialArray.GetArrayLength(); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    JsonElement material = materialArray[i];
                    if (material.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException($"GLB material {i} must be an object.");
                    JsonElement pbr = material.TryGetProperty("pbrMetallicRoughness", out JsonElement pbrElement) ? pbrElement : default;
                    if (pbr.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
                        throw new InvalidDataException("GLB pbrMetallicRoughness must be an object.");
                    JsonElement materialExtensions = material.TryGetProperty("extensions", out JsonElement extensionElement)
                        ? extensionElement : default;
                    if (materialExtensions.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
                        throw new InvalidDataException($"GLB material {i} extensions must be an object.");
                    var slots = new Dictionary<string, object?>();
                    AddTextureSlot(slots, "baseColor", pbr, "baseColorTexture", root, textureFiles, warnings, i);
                    AddTextureSlot(slots, "metallicRoughness", pbr, "metallicRoughnessTexture", root, textureFiles, warnings, i);
                    AddTextureSlot(slots, "normal", material, "normalTexture", root, textureFiles, warnings, i);
                    AddTextureSlot(slots, "occlusion", material, "occlusionTexture", root, textureFiles, warnings, i);
                    AddTextureSlot(slots, "emissive", material, "emissiveTexture", root, textureFiles, warnings, i);
                    materials.Add(new
                    {
                        index = i,
                        name = material.TryGetProperty("name", out JsonElement name) ? name.GetString() : null,
                        baseColorFactor = ReadNumberArray(pbr, "baseColorFactor", 4, [1, 1, 1, 1]),
                        metallicFactor = ReadNumber(pbr, "metallicFactor", 1),
                        roughnessFactor = ReadNumber(pbr, "roughnessFactor", 1),
                        emissiveFactor = ReadNumberArray(material, "emissiveFactor", 3, [0, 0, 0]),
                        normalScale = material.TryGetProperty("normalTexture", out JsonElement normalTexture)
                            ? ReadNumber(normalTexture, "scale", 1) : 1,
                        occlusionStrength = material.TryGetProperty("occlusionTexture", out JsonElement occlusionTexture)
                            ? ReadNumber(occlusionTexture, "strength", 1) : 1,
                        alphaMode = ReadString(material, "alphaMode", "OPAQUE"),
                        alphaCutoff = ReadNumber(material, "alphaCutoff", 0.5),
                        doubleSided = ReadBoolean(material, "doubleSided", false),
                        extensions = materialExtensions.ValueKind == JsonValueKind.Object ? materialExtensions.Clone() : (JsonElement?)null,
                        textures = slots
                    });
                }
            }

            var manifest = new
            {
                schemaVersion = 1,
                sourceFile = Path.GetFileName(source),
                sourceSha256 = Convert.ToHexString(sourceHash),
                materialCount = materials.Count,
                images,
                materials,
                limitations = new[]
                {
                    "Extracted images are copied byte-for-byte; pixel decoding and transcoding are not performed.",
                    "Only local relative file URIs and base64 PNG/JPEG data URIs are supported; remote URLs and other formats are rejected.",
                    "Sampler and UV-transform metadata are preserved in materials.json; the companion MTL maps only representable scale/offset and clamp settings, while filtering, rotation, alternate UV sets and per-axis wrapping still need target translation.",
                    "A companion MTL approximation is generated for the existing shader-preparation workflow; this does not compile shaders or create Xbox 360 resources."
                },
                warnings = warnings.Distinct(StringComparer.Ordinal).ToArray()
            };
            string manifestPath = Path.Combine(staging, "materials.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            cancellationToken.ThrowIfCancellationRequested();
            GlbMaterialMtlExportResult mtlExport = new GlbMaterialMtlExporter().Export(
                manifestPath, Path.Combine(staging, "materials.mtl"), cancellationToken);
            warnings.AddRange(mtlExport.Warnings);
            string mtlReportPath = Path.Combine(staging, "materials-mtl-report.json");
            var mtlReport = new
            {
                schemaVersion = 1,
                materialCount = mtlExport.MaterialsWritten,
                textureReferencesWritten = mtlExport.TextureReferencesWritten,
                outputFile = Path.GetFileName(mtlExport.OutputPath),
                warnings = mtlExport.Warnings
            };
            File.WriteAllText(
                mtlReportPath,
                JsonSerializer.Serialize(mtlReport, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("GLB material output directory was created by another process during extraction.");
            Directory.Move(staging, destination);
            string finalManifest = Path.Combine(destination, "materials.json");
            return new GlbMaterialTextureExtractionResult(source, destination, materials.Count,
                images.AsReadOnly(), warnings.AsReadOnly(), finalManifest,
                Path.Combine(destination, "materials.mtl"),
                Path.Combine(destination, "materials-mtl-report.json"));
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "GLB material texture staging cleanup"); }
            catch { /* Preserve the original extraction failure. */ }
            throw;
        }
    }

    private static void AddTextureSlot(Dictionary<string, object?> slots, string name, JsonElement owner,
        string property, JsonElement root, Dictionary<int, string> imageFiles, List<string> warnings, int materialIndex)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement slot)) return;
        if (slot.ValueKind != JsonValueKind.Object) throw new InvalidDataException("GLB material texture slot must be an object.");
        if (!slot.TryGetProperty("index", out JsonElement textureIndexElement) ||
            !textureIndexElement.TryGetInt32(out int textureIndex))
            throw new InvalidDataException($"GLB material {materialIndex} texture slot '{property}' has an invalid texture index.");
        if (!root.TryGetProperty("textures", out JsonElement textures) || textures.ValueKind != JsonValueKind.Array ||
            textureIndex < 0 || textureIndex >= textures.GetArrayLength())
            throw new InvalidDataException($"GLB material {materialIndex} references missing texture {textureIndex}.");
        JsonElement texture = textures[textureIndex];
        if (texture.ValueKind != JsonValueKind.Object) throw new InvalidDataException("GLB texture must be an object.");
        if (!texture.TryGetProperty("source", out JsonElement sourceElement) || !sourceElement.TryGetInt32(out int imageIndex))
        {
            warnings.Add($"Material {materialIndex} texture '{name}' uses an extension or missing image source and was not linked.");
            return;
        }
        if (!root.TryGetProperty("images", out JsonElement imageArray) || imageArray.ValueKind != JsonValueKind.Array ||
            imageIndex < 0 || imageIndex >= imageArray.GetArrayLength())
            throw new InvalidDataException("GLB texture references an out-of-range image.");
        if (!imageFiles.TryGetValue(imageIndex, out string? fileName))
        {
            warnings.Add($"Material {materialIndex} texture '{name}' references image {imageIndex}, which was not extracted.");
            return;
        }
        int texCoord = slot.TryGetProperty("texCoord", out JsonElement coord)
            ? coord.TryGetInt32(out int parsed) ? parsed : throw new InvalidDataException("GLB texture texCoord must be an integer.")
            : 0;
        if (texCoord < 0) throw new InvalidDataException("GLB texture texCoord cannot be negative.");
        slots[name] = new
        {
            textureIndex,
            imageIndex,
            file = fileName,
            texCoord,
            sampler = ReadSampler(root, texture),
            transform = ReadTextureTransform(slot, texCoord)
        };
    }

    private static object? ReadSampler(JsonElement root, JsonElement texture)
    {
        if (!texture.TryGetProperty("sampler", out JsonElement samplerIndexElement)) return null;
        if (!samplerIndexElement.TryGetInt32(out int samplerIndex) ||
            !root.TryGetProperty("samplers", out JsonElement samplers) ||
            samplers.ValueKind != JsonValueKind.Array ||
            samplerIndex < 0 || samplerIndex >= samplers.GetArrayLength())
            throw new InvalidDataException("GLB texture references an invalid sampler.");
        JsonElement sampler = samplers[samplerIndex];
        if (sampler.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("GLB texture sampler must be an object.");
        int? magFilter = ReadOptionalInt(sampler, "magFilter");
        int? minFilter = ReadOptionalInt(sampler, "minFilter");
        int wrapS = ReadOptionalInt(sampler, "wrapS") ?? 10497;
        int wrapT = ReadOptionalInt(sampler, "wrapT") ?? 10497;
        if (magFilter is not (null or 9728 or 9729) ||
            minFilter is not (null or 9728 or 9729 or 9984 or 9985 or 9986 or 9987) ||
            wrapS is not (33071 or 33648 or 10497) ||
            wrapT is not (33071 or 33648 or 10497))
            throw new InvalidDataException("GLB texture sampler contains an unsupported filter or wrap enum.");
        return new { index = samplerIndex, magFilter, minFilter, wrapS, wrapT };
    }

    private static int? ReadOptionalInt(JsonElement owner, string property)
    {
        if (!owner.TryGetProperty(property, out JsonElement value)) return null;
        if (!value.TryGetInt32(out int parsed))
            throw new InvalidDataException($"GLB sampler property '{property}' must be an integer.");
        return parsed;
    }

    private static object? ReadTextureTransform(JsonElement slot, int defaultTexCoord)
    {
        if (!slot.TryGetProperty("extensions", out JsonElement extensions) ||
            extensions.ValueKind != JsonValueKind.Object ||
            !extensions.TryGetProperty("KHR_texture_transform", out JsonElement transform))
            return null;
        if (transform.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("KHR_texture_transform must be an object.");
        int texCoord = transform.TryGetProperty("texCoord", out JsonElement coord)
            ? coord.TryGetInt32(out int parsed) ? parsed : throw new InvalidDataException("KHR_texture_transform texCoord must be an integer.")
            : defaultTexCoord;
        if (texCoord < 0) throw new InvalidDataException("KHR_texture_transform texCoord cannot be negative.");
        return new
        {
            offset = ReadNumberArray(transform, "offset", 2, [0, 0]),
            rotation = ReadNumber(transform, "rotation", 0),
            scale = ReadNumberArray(transform, "scale", 2, [1, 1]),
            texCoord
        };
    }

    private static double ReadNumber(JsonElement owner, string property, double fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value)) return fallback;
        if (!value.TryGetDouble(out double number) || !double.IsFinite(number))
            throw new InvalidDataException($"GLB material property '{property}' must be finite numeric data.");
        return number;
    }

    private static double[] ReadNumberArray(JsonElement owner, string property, int count, double[] fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value)) return fallback;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count)
            throw new InvalidDataException($"GLB material property '{property}' must contain exactly {count} numbers.");
        double[] numbers = value.EnumerateArray().Select(item =>
        {
            if (!item.TryGetDouble(out double number) || !double.IsFinite(number))
                throw new InvalidDataException($"GLB material property '{property}' contains a non-finite or non-numeric value.");
            return number;
        }).ToArray();
        return numbers;
    }

    private static string ReadString(JsonElement owner, string property, string fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value)) return fallback;
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback :
            throw new InvalidDataException($"GLB material property '{property}' must be a string.");
    }

    private static bool ReadBoolean(JsonElement owner, string property, bool fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value)) return fallback;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() :
            throw new InvalidDataException($"GLB material property '{property}' must be boolean.");
    }

    private static (byte[] Payload, string MimeType) ReadUriImage(
        string uri, string glbPath, int imageIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = uri.IndexOf(',');
            if (comma < 0 || !uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"GLB image {imageIndex} data URI must use base64 encoding.");
            string mime = uri[5..uri.IndexOf(';')];
            if (mime is not ("image/png" or "image/jpeg"))
                throw new InvalidDataException($"GLB image {imageIndex} data URI uses unsupported MIME type '{mime}'.");
            string encoded = uri[(comma + 1)..];
            long maximumEncoded = ((MaximumImageBytes + 2L) / 3L) * 4L + 4L;
            if (encoded.Length > maximumEncoded)
                throw new InvalidDataException($"GLB image {imageIndex} data URI exceeds the 64-MiB image limit.");
            try { return (Convert.FromBase64String(encoded), mime); }
            catch (FormatException ex) { throw new InvalidDataException($"GLB image {imageIndex} has invalid base64 data.", ex); }
        }

        if (uri.Length == 0 || uri.Contains(':') || uri.Contains('?') || uri.Contains('#') ||
            uri.StartsWith('/') || uri.StartsWith('\\') || uri.StartsWith("//", StringComparison.Ordinal))
            throw new InvalidDataException($"GLB image {imageIndex} URI must be a local relative path, not a URL or rooted path.");
        string decoded;
        try { decoded = Uri.UnescapeDataString(uri); }
        catch (UriFormatException ex) { throw new InvalidDataException($"GLB image {imageIndex} URI is malformed.", ex); }
        string relative = decoded.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relative))
            throw new InvalidDataException($"GLB image {imageIndex} URI resolves to a rooted path.");
        string sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(glbPath))
            ?? throw new InvalidDataException("GLB source directory could not be determined.");
        string imagePath = Path.GetFullPath(Path.Combine(sourceDirectory, relative));
        string rootPrefix = sourceDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!imagePath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"GLB image {imageIndex} URI escapes the source directory.");
        FileSystemPathSafety.RejectReparsePoints(imagePath, $"GLB image {imageIndex}");
        var info = new FileInfo(imagePath);
        if (!info.Exists || info.Length <= 0 || info.Length > MaximumImageBytes)
            throw new InvalidDataException($"GLB image {imageIndex} external file is missing, empty or exceeds 64 MiB.");
        cancellationToken.ThrowIfCancellationRequested();
        byte[] payload = File.ReadAllBytes(imagePath);
        if (payload.LongLength != info.Length)
            throw new IOException($"GLB image {imageIndex} changed while it was being read.");
        string mimeType = payload.Length >= 8 &&
            payload.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                ? "image/png"
                : payload.Length >= 3 && payload[0] == 0xFF && payload[1] == 0xD8 && payload[2] == 0xFF
                    ? "image/jpeg" : "";
        return (payload, mimeType);
    }

    private static void ValidateImageSignature(byte[] payload, string mime, int imageIndex)
    {
        bool valid = mime == "image/png"
            ? payload.Length >= 8 && payload.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            : payload.Length >= 3 && payload[0] == 0xFF && payload[1] == 0xD8 && payload[2] == 0xFF;
        if (!valid) throw new InvalidDataException($"GLB image {imageIndex} payload does not match its declared {mime} signature.");
    }
}
