using System.Text.Json;

namespace PortingStudio.Services;

public sealed record MaterialTextureBindingPlan(
    string SourceProperty,
    string Slot,
    string RelativePath,
    bool Exists,
    string? ResolvedPath,
    IReadOnlyDictionary<string, string>? MapOptions = null);

public sealed record MaterialShaderTranslationItem(
    string MaterialName,
    string BaseColorMode,
    string LightingModel,
    string AlphaMode,
    string NormalMode,
    int EstimatedTextureSamplers,
    int EstimatedTextureStages,
    IReadOnlyList<MaterialTextureBindingPlan> TextureBindings,
    IReadOnlyList<string> ManualReviewItems,
    IReadOnlyList<string> Fallbacks,
    bool DoubleSided = false);

public sealed record MaterialShaderTranslationPlan(
    string Schema,
    DateTimeOffset GeneratedUtc,
    int MaterialsPlanned,
    int MaterialsRequiringManualReview,
    IReadOnlyList<MaterialShaderTranslationItem> Materials,
    IReadOnlyList<string> Limitations);

public sealed record MaterialShaderTranslationPlanResult(
    string OutputPath,
    MaterialShaderTranslationPlan Plan);

/// <summary>
/// Creates an explicit per-material translation/fallback plan from parsed MTL
/// data. It does not emit, assemble, or compile Xbox 360 shader bytecode.
/// </summary>
public sealed class MaterialShaderTranslationPlanner
{
    private const int MaximumMaterials = 100_000;
    private const int MaximumTextureBindingsPerMaterial = 256;
    private const int MaximumTextureBindingsTotal = 250_000;
    private const int MaximumMaterialNameLength = 1_024;
    private const int MaximumTexturePathLength = 4_096;

    public MaterialShaderTranslationPlanResult CreateAndWrite(
        IEnumerable<ConvertedMaterialDescription> source,
        string outputPath,
        CancellationToken cancellationToken = default,
        string? allowedTextureRootDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();
        string? textureRoot = string.IsNullOrWhiteSpace(allowedTextureRootDirectory)
            ? null
            : Path.GetFullPath(allowedTextureRootDirectory);
        if (textureRoot is not null && !Directory.Exists(textureRoot))
            throw new DirectoryNotFoundException("The allowed texture root directory does not exist.");
        var materialList = new List<ConvertedMaterialDescription>();
        using (IEnumerator<ConvertedMaterialDescription> enumerator = source.GetEnumerator())
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!enumerator.MoveNext()) break;
                if (materialList.Count == MaximumMaterials)
                    throw new InvalidDataException($"Shader planning exceeds the {MaximumMaterials:N0}-material limit.");
                materialList.Add(enumerator.Current);
            }
        }
        ConvertedMaterialDescription[] materials = materialList.ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        var plans = new List<MaterialShaderTranslationItem>(materials.Length);
        int totalTextureBindings = 0;
        foreach (ConvertedMaterialDescription material in materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (material is null)
                throw new InvalidDataException("Shader planning received a null material.");
            if (string.IsNullOrWhiteSpace(material.Name) || material.Name.Length > MaximumMaterialNameLength)
                throw new InvalidDataException("Shader planning received a material with a missing or oversized name.");
            if (material.Textures is null || material.UnsupportedProperties is null)
                throw new InvalidDataException($"Material '{material.Name}' contains missing feature collections.");
            ValidateMaterialValues(material);
            if (material.Textures.Count > MaximumTextureBindingsPerMaterial)
                throw new InvalidDataException($"Material '{material.Name}' exceeds the {MaximumTextureBindingsPerMaterial} texture-binding limit.");
            totalTextureBindings = checked(totalTextureBindings + material.Textures.Count);
            if (totalTextureBindings > MaximumTextureBindingsTotal)
                throw new InvalidDataException($"Shader planning exceeds the {MaximumTextureBindingsTotal:N0}-binding package limit.");

            var review = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var fallbacks = new List<string>();
            var bindings = new List<MaterialTextureBindingPlan>();
            for (int textureIndex = 0; textureIndex < material.Textures.Count; textureIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MaterialTextureReference texture = material.Textures[textureIndex]
                    ?? throw new InvalidDataException($"Material '{material.Name}' contains a null texture reference.");
                if (textureRoot is not null)
                    texture = NormalizeTextureReference(texture, textureRoot, textureIndex, material.Name);
                if (string.IsNullOrWhiteSpace(texture.Property) ||
                    string.IsNullOrWhiteSpace(texture.RelativePath) ||
                    texture.Property.Length > 256 || texture.RelativePath.Length > MaximumTexturePathLength ||
                    !IsSafeRelativeTexturePath(texture.RelativePath))
                    throw new InvalidDataException($"Material '{material.Name}' contains an invalid, unsafe or oversized texture reference.");
                if (texture.MapOptions is { } mapOptions)
                {
                    if (mapOptions.Count > 64)
                        throw new InvalidDataException($"Material '{material.Name}' texture '{texture.RelativePath}' exceeds the 64-option MTL map limit.");
                    int optionCharacters = 0;
                    foreach (KeyValuePair<string, string> option in mapOptions)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (string.IsNullOrWhiteSpace(option.Key) || option.Key.Length > 256 ||
                            option.Value is null || option.Value.Length > 4_096)
                            throw new InvalidDataException($"Material '{material.Name}' contains an invalid or oversized MTL map option.");
                        optionCharacters = checked(optionCharacters + option.Key.Length + option.Value.Length);
                        if (optionCharacters > 16_384)
                            throw new InvalidDataException($"Material '{material.Name}' exceeds the 16,384-character MTL map-option limit for one texture.");
                    }
                }
                string? slot = MapSlot(texture.Property);
                if (slot is null)
                {
                    review.Add($"Texture property '{texture.Property}' has no recognized target binding.");
                    continue;
                }

                bindings.Add(new MaterialTextureBindingPlan(
                    texture.Property, slot, texture.RelativePath, texture.Exists, texture.ResolvedPath,
                    texture.MapOptions));
                if (texture.MapOptions is { Count: > 0 })
                    review.Add($"Texture '{texture.RelativePath}' has preserved MTL map options that still need target UV/sampler translation.");
                if (!texture.Exists)
                    review.Add($"Texture '{texture.RelativePath}' is missing or unresolved.");
            }

            string baseColorMode = material.Textures.Any(t => Is(t.Property, "map_Kd"))
                ? "Texture map_Kd"
                : material.Diffuse is not null ? "Constant Kd color" : "Default white";
            bool unlit = material.IlluminationModel == 0;
            string lightingModel = unlit
                ? "Unlit (source illumination model 0)"
                : material.Textures.Any(t => Is(t.Property, "norm", "bump", "map_Bump"))
                    ? "Tangent-space normal-map candidate"
                    : material.Specular is not null || material.Shininess > 0 ||
                      material.Textures.Any(t => Is(t.Property, "map_Ks", "map_Ns"))
                        ? "Diffuse plus specular candidate"
                        : "Diffuse-only candidate";
            if (unlit && material.Textures.Any(t => Is(t.Property, "norm", "bump", "map_Bump")))
                review.Add("The source is unlit; normal-map data is preserved but does not contribute to the unlit target shader.");

            bool hasAlphaMap = material.Textures.Any(t => Is(t.Property, "map_d"));
            string? explicitAlphaMode = material.PortingStudioAlphaMode?.Trim().ToLowerInvariant();
            string alphaMode = explicitAlphaMode switch
            {
                "mask" => "Alpha test (source MASK)",
                "blend" => "Alpha blend (source BLEND)",
                null or "" => hasAlphaMap || material.HaloDissolveFactor.HasValue
                    ? "Alpha-test/blend requires manual selection"
                    : material.Opacity < 0.999 ? "Blended transparency candidate" : "Opaque",
                _ => "Invalid source alpha mode"
            };
            if (explicitAlphaMode is not (null or "" or "mask" or "blend"))
                review.Add("The Porting Studio alpha-mode metadata is invalid and needs correction.");
            else if (string.IsNullOrEmpty(explicitAlphaMode) && hasAlphaMap)
                review.Add("map_d does not establish whether the target should use alpha test or blending; inspect source alpha and sorting.");
            if (explicitAlphaMode == "mask" && material.PortingStudioAlphaCutoff is null)
                review.Add("The source MASK mode has no preserved cutoff; use the glTF default of 0.5 only if the source manifest confirms it.");
            if (explicitAlphaMode == "blend")
                review.Add("Source BLEND mode is preserved; validate transparent sorting, depth writes and target blend factors.");
            if (material.DoubleSided)
                review.Add("Source material is double-sided; target renderer must disable face culling and validate back-face normal orientation.");
            if (material.HaloDissolveFactor.HasValue)
                review.Add("The MTL halo dissolve effect is view-dependent and has no equivalent in this simple plan.");

            string normalMode = material.Textures.Any(t => Is(t.Property, "norm", "bump", "map_Bump"))
                ? "Normal map; validate tangent basis, handedness, channel convention and texture encoding"
                : "Vertex normals only";

            bool hasPbrData = material.Roughness.HasValue || material.Metallic.HasValue ||
                material.Textures.Any(t => Is(t.Property, "map_Pr", "map_Pm", "map_ORM", "map_RMA"));
            bool hasUnverifiedRmaPacking = material.Textures.Any(t => Is(t.Property, "map_RMA"));
            if (hasUnverifiedRmaPacking)
                review.Add("map_RMA is preserved as source metadata but has no target sampler because its channel packing is not established; convert it to the documented map_ORM convention or separate maps after confirming the source layout.");
            if (hasPbrData && !unlit)
            {
                review.Add("PBR roughness/metallic data needs an offline legacy-lighting approximation; values are not mapped directly.");
                fallbacks.Add("Bake a reference-lit diffuse/specular approximation and compare against the source renderer.");
            }
            else if (hasPbrData)
            {
                review.Add("PBR roughness/metallic values are preserved in the source manifest but do not affect an unlit material.");
            }
            if (material.Emissive is not null || material.Textures.Any(t => Is(t.Property, "map_Ke")))
                fallbacks.Add("Preserve emissive contribution as a separate stage where supported, otherwise bake it into albedo.");
            if (material.OpticalDensity != 1.0 || material.TransmissionFilter is not null)
                review.Add("Refraction or colored transmission requires a custom visual approximation.");
            if (material.IlluminationModel.HasValue && !unlit)
                review.Add($"MTL illumination model {material.IlluminationModel.Value} needs an explicit target lighting policy.");
            foreach (string unsupported in material.UnsupportedProperties)
                review.Add($"Unsupported source property: {unsupported}.");

            if (bindings.Count == 0)
                fallbacks.Add("Use a constant diffuse material and vertex normals.");
            if (material.Opacity < 0.999 && !hasAlphaMap)
                fallbacks.Add("Use blended transparency only after confirming sorting and depth-write behavior.");
            if (material.Textures.Any(t => Is(t.Property, "norm", "bump", "map_Bump")))
                fallbacks.Add("If tangent-space sampling is unavailable, bake normal detail into diffuse lighting.");

            bool hasBaseColorBinding = bindings.Any(binding => binding.Slot == "BaseColor");
            bool hasNormalBinding = !unlit && bindings.Any(binding => binding.Slot == "Normal");
            bool hasSpecularBinding = !unlit && bindings.Any(binding => binding.Slot == "Specular");
            bool hasPbrBinding = !unlit && bindings.Any(binding => binding.Slot == "PackedPbr");
            bool hasAmbientBinding = !unlit && bindings.Any(binding => binding.Slot == "Ambient");
            bool hasEmissiveBinding = bindings.Any(binding => binding.Slot == "Emissive");
            bool hasOpacityBinding = bindings.Any(binding => binding.Slot == "Opacity");
            int samplerCount = new[]
            {
                hasBaseColorBinding, hasNormalBinding, hasSpecularBinding, hasPbrBinding,
                hasAmbientBinding, hasEmissiveBinding, hasOpacityBinding
            }.Count(active => active);
            int stageEstimate = 1 + (hasNormalBinding ? 1 : 0) +
                (hasSpecularBinding ? 1 : 0) + (hasPbrBinding ? 1 : 0) +
                (hasAmbientBinding ? 1 : 0) + (hasEmissiveBinding ? 1 : 0) +
                (hasOpacityBinding ? 1 : 0);

            plans.Add(new MaterialShaderTranslationItem(
                material.Name, baseColorMode, lightingModel, alphaMode, normalMode,
                samplerCount, stageEstimate, bindings, review.ToArray(), fallbacks, material.DoubleSided));
        }

        cancellationToken.ThrowIfCancellationRequested();
        string fullOutput = Path.GetFullPath(outputPath);
        string outputDirectory = Path.GetDirectoryName(fullOutput)
            ?? throw new InvalidDataException("Shader plan output directory could not be determined.");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Shader translation plan output directory");
        if (File.Exists(fullOutput))
            throw new IOException("Shader translation plan already exists; choose a fresh package output.");

        var plan = new MaterialShaderTranslationPlan(
            "PortingStudio.MaterialShaderTranslationPlan.v1",
            DateTimeOffset.UtcNow,
            plans.Count,
            plans.Count(item => item.ManualReviewItems.Count > 0),
            plans,
            [
                "This is a per-material planning document, not Xbox 360 shader bytecode or a compiled material resource.",
                "Estimated texture sampler and stage counts are simple source-feature counts, not verified hardware limits or compiler allocation.",
                "Alpha mode/cutoff and double-sided intent are reported when Porting Studio MTL metadata is present; actual blend/depth/cull state and back-face normal handling still require target-renderer integration and validation.",
                "Texture filtering, UV transforms, color spaces, lighting and normal-map conventions require target-renderer validation; parsed MTL map options are retained but not applied to target sampler state.",
                "PBR, refraction, transmission, halo effects, displacement and unsupported MTL properties need manual visual approximation."
            ]);

        string temporary = fullOutput + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonSerializer.Serialize(stream, plan, new JsonSerializerOptions { WriteIndented = true });
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, fullOutput, false);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }

        return new MaterialShaderTranslationPlanResult(fullOutput, plan);
    }

    private static void ValidateMaterialValues(ConvertedMaterialDescription material)
    {
        static bool IsFinite(double value) => double.IsFinite(value);
        static void ValidateColor(double[]? color, string property, string materialName)
        {
            if (color is null) return;
            if (color.Length != 3 || color.Any(value => !double.IsFinite(value)))
                throw new InvalidDataException($"Material '{materialName}' has an invalid {property} color; expected three finite components.");
        }
        static void ValidateUnit(double? value, string property, string materialName)
        {
            if (value.HasValue && (!double.IsFinite(value.Value) || value.Value is < 0 or > 1))
                throw new InvalidDataException($"Material '{materialName}' has an invalid {property}; expected a finite value between 0 and 1.");
        }

        string name = material.Name;
        if (!IsFinite(material.Opacity) || material.Opacity is < 0 or > 1)
            throw new InvalidDataException($"Material '{name}' opacity must be finite and between 0 and 1.");
        if (!IsFinite(material.Shininess) || material.Shininess < 0)
            throw new InvalidDataException($"Material '{name}' shininess must be finite and non-negative.");
        if (!IsFinite(material.OpticalDensity) || !IsFinite(material.Sharpness))
            throw new InvalidDataException($"Material '{name}' contains a non-finite optical-density or sharpness value.");
        if (material.Sharpness is < 0 or > 1000)
            throw new InvalidDataException($"Material '{name}' sharpness must be between 0 and 1000.");
        ValidateUnit(material.Roughness, "roughness", name);
        ValidateUnit(material.Metallic, "metallic", name);
        ValidateUnit(material.HaloDissolveFactor, "halo dissolve factor", name);
        ValidateUnit(material.PortingStudioAlphaCutoff, "alpha cutoff", name);
        ValidateColor(material.Ambient, "ambient", name);
        ValidateColor(material.Diffuse, "diffuse", name);
        ValidateColor(material.Specular, "specular", name);
        ValidateColor(material.Emissive, "emissive", name);
        ValidateColor(material.TransmissionFilter, "transmission filter", name);
        if (material.UnsupportedProperties.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException($"Material '{name}' contains an empty unsupported-property entry.");
    }

    private static MaterialTextureReference NormalizeTextureReference(
        MaterialTextureReference texture,
        string allowedRoot,
        int textureIndex,
        string materialName)
    {
        if (texture.Exists)
        {
            if (string.IsNullOrWhiteSpace(texture.ResolvedPath) || !Path.IsPathRooted(texture.ResolvedPath))
                throw new InvalidDataException($"Material '{materialName}' marks texture '{texture.RelativePath}' as resolved without an absolute resolved path.");

            string fullPath = Path.GetFullPath(texture.ResolvedPath);
            if (!File.Exists(fullPath))
                throw new InvalidDataException($"Material '{materialName}' texture '{texture.RelativePath}' no longer exists at its resolved path.");
            FileSystemPathSafety.RejectReparsePoints(fullPath, "Material shader-plan texture");
            string relativePath = Path.GetRelativePath(allowedRoot, fullPath);
            if (Path.IsPathRooted(relativePath) || relativePath == ".." ||
                relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Material '{materialName}' texture '{texture.RelativePath}' resolves outside the allowed texture root.");

            string portablePath = relativePath.Replace('\\', '/');
            return texture with { RelativePath = portablePath, ResolvedPath = portablePath };
        }

        string normalized = texture.RelativePath.Replace('\\', '/');
        string safePath = IsSafeRelativeTexturePath(normalized)
            ? normalized
            : $"__unresolved__/texture_{textureIndex:D4}";
        return texture with { RelativePath = safePath, ResolvedPath = null };
    }

    private static bool IsSafeRelativeTexturePath(string path) =>
        !path.Contains('\\') && !path.Contains(':') && !Path.IsPathRooted(path) &&
        !path.Contains('\0') &&
        !path.Split('/').Any(part => part is "." or "..");

    private static string? MapSlot(string property) => property.ToLowerInvariant() switch
    {
        "map_kd" => "BaseColor",
        "map_ka" => "Ambient",
        "map_ks" => "Specular",
        "map_ns" => "SpecularPower",
        "map_ke" => "Emissive",
        "map_d" => "Opacity",
        "map_pr" => "Roughness",
        "map_pm" => "Metallic",
        "map_orm" => "PackedPbr",
        "norm" or "bump" or "map_bump" => "Normal",
        "disp" => "Displacement",
        "decal" => "Decal",
        "refl" => "Reflection",
        _ => null
    };

    private static bool Is(string property, params string[] names) =>
        names.Any(name => property.Equals(name, StringComparison.OrdinalIgnoreCase));
}
