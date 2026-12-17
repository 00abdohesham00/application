using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbMaterialMtlExportResult(
    string OutputPath,
    int MaterialsWritten,
    int TextureReferencesWritten,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Converts the portable material metadata emitted by GlbMaterialTextureExtractor
/// into a Wavefront MTL approximation so the existing MTL inspection and shader
/// preparation workflows can consume GLB materials. Original glTF metadata remains
/// authoritative in materials.json; MTL cannot represent all glTF semantics.
/// </summary>
public sealed class GlbMaterialMtlExporter
{
    private const long MaximumManifestBytes = 32L * 1024 * 1024;
    private const int MaximumMaterials = 16_384;
    private const int MaximumWarnings = 10_000;

    public GlbMaterialMtlExportResult Export(
        string manifestPath,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        cancellationToken.ThrowIfCancellationRequested();

        string manifest = Path.GetFullPath(manifestPath);
        FileSystemPathSafety.RejectReparsePoints(manifest, "GLB material manifest");
        var info = new FileInfo(manifest);
        if (!info.Exists) throw new FileNotFoundException("GLB material manifest was not found.", manifest);
        if (info.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("GLB material manifest is empty or exceeds the 32 MiB export limit.");

        string directory = Path.GetDirectoryName(manifest)
            ?? throw new InvalidDataException("GLB material manifest directory could not be determined.");
        string destination = Path.GetFullPath(outputPath ?? Path.Combine(directory, "materials.mtl"));
        if (!string.Equals(Path.GetDirectoryName(destination), directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The generated MTL must be stored beside materials.json so extracted texture paths remain relative and valid.");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("The generated MTL output already exists; choose a fresh extraction folder.");

        FileSystemPathSafety.RejectReparsePoints(destination, "Generated MTL output");
        using var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read);
        using JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out JsonElement schema) ||
            !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1)
            throw new InvalidDataException("The input is not a supported Porting Studio GLB material manifest (schema version 1).");
        if (!root.TryGetProperty("materials", out JsonElement materials) ||
            materials.ValueKind != JsonValueKind.Array || materials.GetArrayLength() > MaximumMaterials)
            throw new InvalidDataException("The GLB material manifest has an invalid or oversized materials array.");

        var output = new StringBuilder(Math.Min(4 * 1024 * 1024, Math.Max(1024, checked((int)Math.Min(info.Length, int.MaxValue)))));
        var warnings = new List<string>();
        int textureCount = 0;

        for (int i = 0; i < materials.GetArrayLength(); i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonElement material = materials[i];
            if (material.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"GLB material {i} must be an object.");

            // The GLB geometry importer uses the same stable index-based label.
            string name = $"glb_material_{i:D4}";
            JsonElement pbr = material.TryGetProperty("pbrMetallicRoughness", out JsonElement pbrElement)
                ? pbrElement : default;
            if (pbr.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
                throw new InvalidDataException($"GLB material {i} PBR data must be an object.");

            double[] baseColor = ReadNumberArray(pbr, "baseColorFactor", 4, [1, 1, 1, 1]);
            double[] emissive = ReadNumberArray(material, "emissiveFactor", 3, [0, 0, 0]);
            ValidateUnitArray(baseColor, $"GLB material {i} baseColorFactor");
            ValidateUnitArray(emissive, $"GLB material {i} emissiveFactor");
            double emissiveStrength = 1;
            if (material.TryGetProperty("extensions", out JsonElement emissiveExtensions) &&
                emissiveExtensions.ValueKind == JsonValueKind.Object &&
                emissiveExtensions.TryGetProperty("KHR_materials_emissive_strength", out JsonElement emissiveStrengthExtension))
            {
                if (emissiveStrengthExtension.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"GLB material {i} KHR_materials_emissive_strength must be an object.");
                emissiveStrength = ReadNonNegativeNumber(emissiveStrengthExtension, "emissiveStrength", 1);
                for (int channel = 0; channel < emissive.Length; channel++)
                {
                    emissive[channel] *= emissiveStrength;
                    if (!double.IsFinite(emissive[channel]))
                        throw new InvalidDataException($"GLB material {i} emissive strength produces a non-finite emissive factor.");
                }
            }
            double metallic = ReadUnitNumber(pbr, "metallicFactor", 1);
            double roughness = ReadUnitNumber(pbr, "roughnessFactor", 1);
            double alphaCutoff = ReadUnitNumber(material, "alphaCutoff", 0.5);
            double normalScale = ReadNonNegativeNumber(
                material.TryGetProperty("normalTexture", out JsonElement normalTextureData) ? normalTextureData : default,
                "scale", 1);
            double occlusionStrength = ReadUnitNumber(
                material.TryGetProperty("occlusionTexture", out JsonElement occlusionTextureData) ? occlusionTextureData : default,
                "strength", 1);
            string alphaMode = ReadString(material, "alphaMode", "OPAQUE");
            if (alphaMode is not ("OPAQUE" or "MASK" or "BLEND"))
                throw new InvalidDataException($"GLB material {i} has unsupported alphaMode '{alphaMode}'.");
            bool unlit = material.TryGetProperty("extensions", out JsonElement sourceExtensions) &&
                sourceExtensions.ValueKind == JsonValueKind.Object &&
                sourceExtensions.TryGetProperty("KHR_materials_unlit", out _);

            output.AppendLine($"newmtl {name}");
            output.AppendLine(FormattableString.Invariant($"Kd {baseColor[0]:R} {baseColor[1]:R} {baseColor[2]:R}"));
            // glTF ignores baseColorFactor alpha for OPAQUE materials.
            double opacity = alphaMode == "OPAQUE" ? 1 : baseColor[3];
            output.AppendLine(FormattableString.Invariant($"d {opacity:R}"));
            output.AppendLine(FormattableString.Invariant($"Pr {roughness:R}"));
            output.AppendLine(FormattableString.Invariant($"Pm {metallic:R}"));
            output.AppendLine(FormattableString.Invariant($"Ke {emissive[0]:R} {emissive[1]:R} {emissive[2]:R}"));
            if (emissive.Any(value => value > 64))
                AddWarning(warnings, $"Material '{name}' emissive strength exceeds the shader generator's supported color range and will be clamped during shader preparation.");
            output.AppendLine(unlit ? "illum 0" : "illum 2");
            if (alphaMode == "MASK")
                output.AppendLine("ps_alpha_mode mask " + alphaCutoff.ToString("R", CultureInfo.InvariantCulture));
            else if (alphaMode == "BLEND")
                output.AppendLine("ps_alpha_mode blend");
            if (ReadBoolean(material, "doubleSided", false))
                output.AppendLine("ps_double_sided on");

            JsonElement textures = material.TryGetProperty("textures", out JsonElement textureElement)
                ? textureElement : default;
            if (textures.ValueKind is JsonValueKind.Object)
            {
                textureCount += WriteTexture(textures, "baseColor", "map_Kd", output, directory, i, name, warnings);
                string normalScaleOption = Math.Abs(normalScale - 1) > 1e-12
                    ? "-ps-normal-scale " + normalScale.ToString("R", CultureInfo.InvariantCulture)
                    : string.Empty;
                textureCount += WriteTexture(textures, "normal", "norm", output, directory, i, name, warnings,
                    additionalOptions: normalScaleOption);
                textureCount += WriteTexture(textures, "emissive", "map_Ke", output, directory, i, name, warnings);
                if (textures.TryGetProperty("metallicRoughness", out _))
                    output.AppendLine("# glTF metallicRoughness uses green=roughness and blue=metallic; map_ORM is a preserved source reference, not a compiled target sampler.");
                textureCount += WriteTexture(textures, "metallicRoughness", "map_ORM", output, directory, i, name, warnings);
                string aoStrengthOption = Math.Abs(occlusionStrength - 1) > 1e-12
                    ? "-ps-ao-strength " + occlusionStrength.ToString("R", CultureInfo.InvariantCulture)
                    : string.Empty;
                textureCount += WriteTexture(textures, "occlusion", "map_Ka", output, directory, i, name, warnings,
                    additionalOptions: aoStrengthOption);
                if (alphaMode is "MASK" or "BLEND" &&
                    TryGetTextureFile(textures, "baseColor", directory, i, out string? alphaTexture, out JsonElement alphaSlot))
                {
                    string transformOptions = ReadMtlTransformOptions(alphaSlot, name, warnings);
                    output.AppendLine($"map_d -imfchan m {transformOptions}{alphaTexture}");
                    textureCount++;
                }
            }

            if (alphaMode == "MASK")
            {
                AddWarning(warnings, $"Material '{name}' uses glTF MASK alpha; the Porting Studio MTL extension preserves its per-material alpha-test cutoff.");
            }
            else if (alphaMode == "BLEND")
                AddWarning(warnings, $"Material '{name}' uses glTF BLEND alpha; the Porting Studio MTL extension preserves blend mode, but verify renderer sorting and depth-write behavior.");


            if (ReadBoolean(material, "doubleSided", false))
                AddWarning(warnings, $"Material '{name}' is double-sided; the Porting Studio MTL extension preserves the flag, but the target renderer must disable culling and handle back-face normals.");
            if (material.TryGetProperty("extensions", out JsonElement materialExtensions) &&
                materialExtensions.ValueKind != JsonValueKind.Null)
            {
                if (materialExtensions.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"GLB material {i} extensions must be an object or null.");
                foreach (JsonProperty extension in materialExtensions.EnumerateObject())
                {
                    if (extension.Value.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException($"GLB material extension '{extension.Name}' must be an object.");
                    if (extension.Name is not ("KHR_materials_unlit" or "KHR_materials_emissive_strength"))
                        AddWarning(warnings, $"Material '{name}' uses glTF extension '{extension.Name}'; its data is retained in materials.json but is not translated into the MTL approximation.");
                }
            }
            output.AppendLine();
        }

        cancellationToken.ThrowIfCancellationRequested();
        string temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
            {
                writer.Write(output.ToString());
                writer.Flush();
                file.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("Generated MTL output appeared during export; refusing to overwrite it.");
            File.Move(temporary, destination, false);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }

        return new GlbMaterialMtlExportResult(destination, materials.GetArrayLength(), textureCount, warnings.AsReadOnly());
    }

    private static int WriteTexture(
        JsonElement textures, string slot, string property, StringBuilder output,
        string directory, int materialIndex, string materialName, List<string> warnings,
        string? additionalOptions = null)
    {
        if (!TryGetTextureFile(textures, slot, directory, materialIndex, out string? file, out JsonElement texture))
            return 0;
        string transformOptions = ReadMtlTransformOptions(texture, materialName, warnings);
        string extra = string.IsNullOrWhiteSpace(additionalOptions) ? string.Empty : additionalOptions.Trim() + " ";
        output.AppendLine($"{property} {transformOptions}{extra}{file}");
        return 1;
    }

    private static bool TryGetTextureFile(
        JsonElement textures, string slot, string directory, int materialIndex,
        out string? file, out JsonElement texture)
    {
        file = null;
        texture = default;
        if (!textures.TryGetProperty(slot, out texture))
            return false;
        if (texture.ValueKind != JsonValueKind.Object ||
            !texture.TryGetProperty("file", out JsonElement fileElement) ||
            fileElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"GLB material {materialIndex} texture slot '{slot}' has an invalid extracted-image reference.");
        string value = fileElement.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(value) || value != Path.GetFileName(value) ||
            value.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new InvalidDataException($"GLB material {materialIndex} texture slot '{slot}' contains an unsafe image filename.");
        string fullPath = Path.Combine(directory, value);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Extracted GLB material image");
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"GLB material {materialIndex} references an extracted image that is missing.", fullPath);
        file = value;
        return true;
    }

    private static string ReadMtlTransformOptions(
        JsonElement texture, string materialName, List<string> warnings)
    {
        var options = new List<string>(2);
        if (texture.TryGetProperty("sampler", out JsonElement sampler) &&
            sampler.ValueKind == JsonValueKind.Object)
        {
            int wrapS = ReadSamplerInteger(sampler, "wrapS", 10497);
            int wrapT = ReadSamplerInteger(sampler, "wrapT", 10497);
            if (wrapS is not (33071 or 33648 or 10497) ||
                wrapT is not (33071 or 33648 or 10497))
                throw new InvalidDataException("GLB material manifest contains an unsupported sampler wrap mode.");
            if (wrapS == 33071 && wrapT == 33071)
                options.Add("-clamp on");
            else if (wrapS != 10497 || wrapT != 10497)
                AddWarning(warnings, $"Material '{materialName}' uses non-repeat or per-axis glTF texture wrapping; MTL can represent clamp only when both axes use CLAMP_TO_EDGE, so the original wrap modes remain in materials.json.");

            if (sampler.TryGetProperty("magFilter", out JsonElement magFilter))
            {
                if (!magFilter.TryGetInt32(out int mag) || mag is not (9728 or 9729))
                    throw new InvalidDataException("GLB material manifest contains an unsupported magnification filter.");
                AddWarning(warnings, $"Material '{materialName}' uses glTF magnification filter {mag}; MTL has no equivalent sampler-filter control.");
            }
            if (sampler.TryGetProperty("minFilter", out JsonElement minFilter))
            {
                if (!minFilter.TryGetInt32(out int min) || min is not (9728 or 9729 or 9984 or 9985 or 9986 or 9987))
                    throw new InvalidDataException("GLB material manifest contains an unsupported minification filter.");
                AddWarning(warnings, $"Material '{materialName}' uses glTF minification filter {min}; MTL has no equivalent sampler-filter control.");
            }
        }

        JsonElement transform = texture.TryGetProperty("transform", out JsonElement transformElement)
            ? transformElement : default;
        double[] offset = ReadNumberArray(transform, "offset", 2, [0, 0]);
        double[] scale = ReadNumberArray(transform, "scale", 2, [1, 1]);
        double rotation = ReadNumber(transform, "rotation", 0);
        int texCoord = texture.TryGetProperty("texCoord", out JsonElement coordinate)
            ? coordinate.TryGetInt32(out int parsedCoordinate) && parsedCoordinate >= 0
                ? parsedCoordinate : throw new InvalidDataException("GLB texture texCoord must be a non-negative integer.")
            : 0;
        if (transform.ValueKind == JsonValueKind.Object &&
            transform.TryGetProperty("texCoord", out JsonElement transformedCoordinate))
        {
            if (!transformedCoordinate.TryGetInt32(out texCoord) || texCoord < 0)
                throw new InvalidDataException("GLB texture-transform texCoord must be a non-negative integer.");
        }
        if (texCoord != 0)
            AddWarning(warnings, $"Material '{materialName}' uses TEXCOORD_{texCoord}; the MTL bridge records only UV0-compatible transforms, so this texture needs manual UV-set remapping.");
        if (Math.Abs(rotation) > 1e-12)
            AddWarning(warnings, $"Material '{materialName}' uses a rotated KHR_texture_transform; MTL scale/offset are preserved, but rotation remains only in materials.json.");
        if (!(offset.All(value => Math.Abs(value) < 1e-12) && scale.All(value => Math.Abs(value - 1) < 1e-12)))
            options.Add(FormattableString.Invariant(
                $"-s {scale[0]:R} {scale[1]:R} 1 -o {offset[0]:R} {offset[1]:R} 0"));
        return options.Count == 0 ? string.Empty : string.Join(" ", options) + " ";
    }

    private static int ReadSamplerInteger(JsonElement sampler, string property, int fallback)
    {
        if (!sampler.TryGetProperty(property, out JsonElement value))
            return fallback;
        if (!value.TryGetInt32(out int parsed))
            throw new InvalidDataException($"GLB material sampler property '{property}' must be an integer.");
        return parsed;
    }

    private static double ReadUnitNumber(JsonElement owner, string property, double fallback)
    {
        double value = ReadNumber(owner, property, fallback);
        if (value < 0 || value > 1)
            throw new InvalidDataException($"GLB material property '{property}' must be between 0 and 1.");
        return value;
    }

    private static double ReadNonNegativeNumber(JsonElement owner, string property, double fallback)
    {
        double value = ReadNumber(owner, property, fallback);
        if (value < 0)
            throw new InvalidDataException($"GLB material property '{property}' must be non-negative.");
        return value;
    }

    private static void ValidateUnitArray(double[] values, string label)
    {
        if (values.Any(value => value < 0 || value > 1))
            throw new InvalidDataException($"{label} values must be between 0 and 1.");
    }

    private static double ReadNumber(JsonElement owner, string property, double fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value))
            return fallback;
        if (!value.TryGetDouble(out double number) || !double.IsFinite(number))
            throw new InvalidDataException($"GLB material property '{property}' must be finite numeric data.");
        return number;
    }

    private static double[] ReadNumberArray(JsonElement owner, string property, int count, double[] fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count)
            throw new InvalidDataException($"GLB material property '{property}' must contain exactly {count} numeric values.");
        var result = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (!value[i].TryGetDouble(out result[i]) || !double.IsFinite(result[i]))
                throw new InvalidDataException($"GLB material property '{property}' contains a non-finite or non-numeric value.");
        }
        return result;
    }

    private static string ReadString(JsonElement owner, string property, string fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value))
            return fallback;
        if (value.ValueKind == JsonValueKind.Null)
            return fallback;
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"GLB material property '{property}' must be a string or null.");
        return value.GetString() ?? fallback;
    }

    private static bool ReadBoolean(JsonElement owner, string property, bool fallback)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out JsonElement value))
            return fallback;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException($"GLB material property '{property}' must be boolean.");
        return value.GetBoolean();
    }

    private static void AddWarning(List<string> warnings, string warning)
    {
        if (warnings.Count < MaximumWarnings) warnings.Add(warning);
        else if (warnings.Count == MaximumWarnings)
            warnings.Add("Additional GLB-to-MTL translation warnings were omitted after reaching the safety limit.");
    }
}
