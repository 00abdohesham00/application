namespace PortingStudio.Services;

public sealed record ShaderFeatureItem(string Feature, string SourceEvidence, string TranslationStatus, string SuggestedFallback);
public sealed record MaterialShaderAnalysisReport(
    int MaterialsAnalyzed,
    int MaterialsWithTransparency,
    int MaterialsWithNormalMaps,
    int MaterialsWithPbrProperties,
    IReadOnlyList<ShaderFeatureItem> Features,
    IReadOnlyList<string> BlockingUnknowns,
    string PlatformNote);

/// <summary>
/// Describes shader/material features present in engine-neutral converted MTL data.
/// It proposes translation work; it does not compile or emit Xbox 360 shaders.
/// </summary>
public sealed class MaterialShaderFeatureAnalyzer
{
    public MaterialShaderAnalysisReport Analyze(
        IEnumerable<ConvertedMaterialDescription> materials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(materials);
        cancellationToken.ThrowIfCancellationRequested();
        var sourceList = new List<ConvertedMaterialDescription>();
        using (IEnumerator<ConvertedMaterialDescription> enumerator = materials.GetEnumerator())
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!enumerator.MoveNext()) break;
                if (sourceList.Count == 100_000)
                    throw new InvalidDataException("Material analysis exceeds the 100,000-material limit.");
                sourceList.Add(enumerator.Current);
            }
        }
        ConvertedMaterialDescription[] source = sourceList.ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        var features = new Dictionary<string, ShaderFeatureItem>(StringComparer.OrdinalIgnoreCase);
        var unknowns = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int transparent = 0, normalMaps = 0, pbr = 0, analyzedMaterials = 0;

        int totalTextureReferences = 0;
        foreach (ConvertedMaterialDescription material in source)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (material is null)
                throw new InvalidDataException("Material analysis received a null material.");
            if (material.Textures is null || material.UnsupportedProperties is null)
                throw new InvalidDataException($"Material '{material.Name}' contains missing feature collections.");
            if (material.Textures.Count > 256)
                throw new InvalidDataException($"Material '{material.Name}' exceeds the 256-texture analysis limit.");
            totalTextureReferences = checked(totalTextureReferences + material.Textures.Count);
            if (totalTextureReferences > 250_000)
                throw new InvalidDataException("Material analysis exceeds the 250,000-texture package limit.");
            if (material.Textures.Any(texture => texture is null ||
                string.IsNullOrWhiteSpace(texture.Property) || string.IsNullOrWhiteSpace(texture.RelativePath)))
                throw new InvalidDataException($"Material '{material.Name}' contains an invalid texture reference.");
            if (material.UnsupportedProperties.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException($"Material '{material.Name}' contains an empty unsupported-property entry.");
            analyzedMaterials++;
            bool hasAlphaMap = material.Textures.Any(t =>
                IsTextureProperty(t.Property, "map_d"));
            bool hasExplicitAlphaMode = !string.IsNullOrWhiteSpace(material.PortingStudioAlphaMode);
            if (material.Opacity < 0.999 || material.HaloDissolveFactor.HasValue || hasAlphaMap || hasExplicitAlphaMode)
                transparent++;

            bool unlit = material.IlluminationModel == 0;
            bool hasNormal = material.Textures.Any(t =>
                IsTextureProperty(t.Property, "norm", "bump", "map_Bump"));
            if (hasNormal) normalMaps++;

            bool hasPbrProperties = material.Roughness.HasValue || material.Metallic.HasValue ||
                material.Textures.Any(t =>
                    IsTextureProperty(t.Property, "map_Pr", "map_Pm", "map_ORM", "map_RMA"));
            if (hasPbrProperties) pbr++;
            bool hasUnverifiedRmaPacking = material.Textures.Any(t =>
                IsTextureProperty(t.Property, "map_RMA"));
            if (hasUnverifiedRmaPacking)
                unknowns.Add($"Material '{material.Name}' uses map_RMA, whose channel packing is not defined by this pipeline.");

            bool hasAmbientData = material.Ambient is not null ||
                material.Textures.Any(t => IsTextureProperty(t.Property, "map_Ka"));
            AddIf(hasAmbientData && !unlit,
                "Ambient term", "Ka ambient color or map_Ka occlusion texture",
                "map_Ka is sampled as an ambient-only occlusion mask by the generated HLSL; Ka ambient color and scene-wide indirect lighting still require an explicit renderer policy.",
                "Preserve Ka through a calibrated ambient constant, and use map_Ka only after validating the target ambient-light response.");
            AddIf(hasAmbientData && unlit,
                "Ignored ambient data on unlit material", "Ka or map_Ka",
                "Preserved in source metadata but not sampled by the unlit target shader.",
                "No ambient-light translation is required unless the material is changed to a lit model.");
            AddIf(material.Diffuse is not null || material.Textures.Any(t => IsTextureProperty(t.Property, "map_Kd")), "Diffuse/albedo", "Kd color or map_Kd",
                "Supported conceptually; bind the diffuse texture and preserve color.", "Use a basic diffuse texture/color stage.");
            bool hasSpecularData = material.Specular is not null || material.Shininess > 0 ||
                material.Textures.Any(t => IsTextureProperty(t.Property, "map_Ks", "map_Ns"));
            AddIf(hasSpecularData && !unlit,
                "Specular highlight", "Ks, Ns, map_Ks or map_Ns",
                "Requires a target shader equivalent and parameter remapping.", "Bake or approximate with a lower-cost specular term.");
            AddIf(hasSpecularData && unlit,
                "Ignored specular data on unlit material", "Ks, Ns, map_Ks or map_Ns",
                "Preserved in source metadata but does not affect unlit shading.",
                "No specular conversion is required unless the material becomes lit.");
            AddIf(material.Emissive is not null || material.Textures.Any(t => IsTextureProperty(t.Property, "map_Ke")),
                "Emissive", "Ke or map_Ke",
                "Requires a target emissive stage and lighting behavior decision.", "Preserve emissive color where supported; otherwise bake into albedo.");
            AddIf(material.OpticalDensity > 0 && Math.Abs(material.OpticalDensity - 1.0) > 0.000001,
                "Index of refraction", "Ni",
                "Refraction/IOR behavior requires an explicit shader and scene-lighting strategy; no direct fixed-function mapping is assumed.",
                "Ignore the IOR value or bake the visible refraction effect into textures after visual review.");
            AddIf(material.TransmissionFilter is not null,
                "Transmission filter", "Tf",
                "Colored transmission needs a deliberate blend/transmission model and may not map to the target renderer.",
                "Approximate with a calibrated diffuse tint or alpha treatment where visually acceptable.");
            AddIf(material.IlluminationModel == 0,
                "Unlit material", "illum 0 / KHR_materials_unlit",
                "Recognized by the target shader generator; direct lighting, ambient lighting and normal mapping are bypassed.",
                "Preserve base color and emissive contribution without adding lighting stages.");
            AddIf(material.IlluminationModel.HasValue && !unlit,
                "MTL illumination model", "illum value",
                "The MTL illumination mode must be mapped to an explicit target shader policy; the numeric mode is not a compiled shader.",
                "Map supported modes to the simplest matching diffuse/specular path and flag the rest for review.");
            AddIf(material.Sharpness > 0,
                "Specular highlight sharpness", "sharpness",
                "Requires calibration against the target specular response; do not assume the source numeric range matches the destination.",
                "Approximate with a remapped specular exponent after reference-render comparison.");
            AddIf(material.Opacity < 0.999 || material.HaloDissolveFactor.HasValue ||
                  material.PortingStudioAlphaMode is not null ||
                  material.Textures.Any(t => IsTextureProperty(t.Property, "map_d")),
                "Transparency/alpha test", "d, Tr, map_d or Porting Studio ps_alpha_mode",
                "Requires an explicit blend/alpha-test policy and sorting review.", "Prefer alpha test for cutouts; use blending only where needed.");
            AddIf(material.DoubleSided, "Double-sided rendering", "Porting Studio ps_double_sided",
                "Requires renderer-side face-culling disablement and back-face normal handling.",
                "Disable culling for this material and validate back-face lighting.");
            AddIf(material.HaloDissolveFactor.HasValue,
                "View-dependent halo dissolve", "d -halo factor",
                "Requires a view-angle-dependent transparency term; a constant opacity stage is not equivalent.",
                "Bake the appearance from reference views or omit only after visual review.");
            AddIf(hasNormal && !unlit, "Normal mapping", "norm, bump or map_Bump",
                "CPU tangent directions and handedness are generated for imported OBJ meshes; source normal-map convention, bitangent sign, channel packing and target texture encoding still require validation.", "Bake lighting into diffuse or use vertex normals if tangent-space support is unavailable.");
            AddIf(hasNormal && unlit, "Ignored normal map on unlit material", "norm, bump or map_Bump",
                "The source normal-map reference is preserved but is not sampled by the unlit target shader.",
                "No tangent-space conversion is required unless the material is changed to a lit model.");
            AddIf(hasPbrProperties && !unlit,
                "PBR metallic/roughness", "Pr, Pm, map_Pr, map_Pm, map_ORM or map_RMA",
                "No direct fixed-function equivalence is assumed; requires a deliberate legacy-shader approximation.", "Convert to calibrated diffuse/specular parameters using reference renders.");
            AddIf(hasPbrProperties && unlit, "Ignored PBR data on unlit material",
                "Pr, Pm, map_Pr, map_Pm, map_ORM or map_RMA",
                "Preserved in source metadata but does not affect the unlit target shader.",
                "No PBR lighting approximation is required for an unlit material.");
            AddIf(hasUnverifiedRmaPacking, "Unverified map_RMA packing", "map_RMA",
                "Preserved as source metadata but not sampled because its channel convention is not established.",
                "Confirm the source channel layout and convert to the documented map_ORM convention or separate texture maps.");
            AddIf(material.Textures.Any(t => IsTextureProperty(t.Property, "disp")),
                "Displacement", "disp texture",
                "Requires geometry tessellation/displacement support not established by this pipeline.", "Bake displacement into mesh geometry offline.");
            AddIf(material.Textures.Any(t => IsTextureProperty(t.Property, "refl")),
                "Reflection/environment", "refl texture",
                "Requires an environment/reflection strategy and target shader support.", "Use a baked environment approximation or omit with review.");

            foreach (string unsupported in material.UnsupportedProperties)
                unknowns.Add($"Material '{material.Name}' has unsupported MTL property '{unsupported}'.");

            foreach (MaterialTextureReference texture in material.Textures.Where(t => !t.Exists))
                unknowns.Add($"Material '{material.Name}' references missing or unresolved texture '{texture.RelativePath}' ({texture.Property}).");
        }

        return new MaterialShaderAnalysisReport(
            analyzedMaterials, transparent, normalMaps, pbr,
            features.Values.OrderBy(x => x.Feature, StringComparer.OrdinalIgnoreCase).ToArray(),
            unknowns.ToArray(),
            "Feature inventory only. No Xbox 360 shader bytecode is generated, compiled or validated; each feature needs target-runtime evidence and visual comparison.");

        void AddIf(bool condition, string feature, string evidence, string status, string fallback)
        {
            if (condition && !features.ContainsKey(feature))
                features.Add(feature, new ShaderFeatureItem(feature, evidence, status, fallback));
        }
    }

    private static bool IsTextureProperty(string property, params string[] names) =>
        names.Any(name => property.Equals(name, StringComparison.OrdinalIgnoreCase));
}
