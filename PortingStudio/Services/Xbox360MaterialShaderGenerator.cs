using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

[Flags]
public enum Xbox360ShaderFeatures
{
    None = 0, Unlit = 1, DiffuseMap = 2, NormalMap = 4, Specular = 8,
    SpecularMap = 16, EmissiveMap = 32, OpacityMap = 64, AlphaTest = 128, PbrMap = 256,
    AmbientOcclusionMap = 512
}

public enum Xbox360AlphaMode { Opaque, AlphaTest, AlphaBlend }

public sealed record Xbox360ShaderGenerationOptions(
    bool TreatBumpAsNormalMap = false,
    bool BlendOpacityMaps = false,
    bool TextureVWasFlipped = false,
    bool FlipNormalGreen = false,
    double AlphaTestCutoff = 0.5);

public sealed record Xbox360SamplerBinding(int Register, string Property, string RelativePath, string AddressMode, string ContentKind);

public sealed record Xbox360ShaderConstant(int Register, string Name, float[] Value);

public sealed record Xbox360MaterialBinding(
    int SourceIndex, string MaterialName, string PixelShader, string VertexShader,
    Xbox360AlphaMode AlphaMode, bool DepthWrite, bool RequiresTangents,
    IReadOnlyList<Xbox360SamplerBinding> Samplers,
    IReadOnlyList<Xbox360ShaderConstant> PixelConstants,
    IReadOnlyList<string> ReviewItems,
    bool DoubleSided = false);

public sealed record Xbox360ShaderPackage(
    IReadOnlyDictionary<string, string> Shaders,
    IReadOnlyList<Xbox360MaterialBinding> Materials,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Generates Shader Model 3.0 HLSL source (the language level the Xbox 360 XDK compiler accepts)
/// plus per-material constant and sampler bindings. It emits source only: no XEX, no XDK resources.
/// Material names and paths never enter HLSL, so untrusted MTL text cannot become shader code.
/// </summary>
public sealed class Xbox360MaterialShaderGenerator
{
    private const int MaximumMaterials = 100_000;
    private const int MaximumTextures = 256;

    public Xbox360ShaderPackage Generate(
        IReadOnlyList<ConvertedMaterialDescription> materials,
        Xbox360ShaderGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(materials);
        options ??= new();
        cancellationToken.ThrowIfCancellationRequested();
        if (materials.Count > MaximumMaterials)
            throw new InvalidDataException($"Shader generation exceeds the {MaximumMaterials:N0}-material limit.");
        if (!(options.AlphaTestCutoff >= 0 && options.AlphaTestCutoff <= 1))
            throw new ArgumentOutOfRangeException(nameof(options), "The alpha-test cutoff must be between 0 and 1.");

        var shaders = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var bindings = new List<Xbox360MaterialBinding>(materials.Count);
        for (int i = 0; i < materials.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConvertedMaterialDescription material = materials[i]
                ?? throw new InvalidDataException("Shader generation received a null material.");
            bindings.Add(Bind(i, material, options, shaders));
        }

        return new Xbox360ShaderPackage(shaders, bindings,
        [
            "HLSL source only; compile with the Xbox 360 XDK compiler and integrate with a renderer that supplies the per-frame constants.",
            "Lighting is one directional light with Blinn-Phong. It approximates the source look and does not reproduce PS4 shaders.",
            "No gamma conversion is performed; color-space handling must be validated in the target renderer.",
            "Normal-map permutations require matching PSMB v2 geometry with a validated tangent frame for every referenced vertex.",
            "The renderer must supply the row-vector WorldInverseTranspose matrix in vertex constants c8-c11; tangent permutations also require the sign of det(World 3x3) in WorldTangentParams.x at c12."
        ]);
    }

    private static Xbox360MaterialBinding Bind(
        int index, ConvertedMaterialDescription material, Xbox360ShaderGenerationOptions options,
        IDictionary<string, string> shaders)
    {
        if (string.IsNullOrWhiteSpace(material.Name) || material.Name.Length > 1024)
            throw new InvalidDataException("A material has a missing or oversized name.");
        if (material.Textures is null || material.UnsupportedProperties is null || material.Textures.Count > MaximumTextures)
            throw new InvalidDataException($"Material '{material.Name}' has missing or oversized feature collections.");

        var review = new List<string>();
        var maps = new Dictionary<string, MaterialTextureReference>(StringComparer.Ordinal);
        foreach (MaterialTextureReference texture in material.Textures)
        {
            if (texture is null || string.IsNullOrWhiteSpace(texture.Property) ||
                string.IsNullOrWhiteSpace(texture.RelativePath) || texture.RelativePath.Length > 4096)
                throw new InvalidDataException($"Material '{material.Name}' has an invalid texture reference.");
            string property = texture.Property.ToLowerInvariant();
            string? role = property switch
            {
                "map_kd" => "diffuse",
                "map_ks" => "specular",
                "map_ke" => "emissive",
                "map_d" => "opacity",
                "norm" => "normal",
                "map_orm" => "pbr",
                "map_ka" => "ambientOcclusion",
                "bump" or "map_bump" when options.TreatBumpAsNormalMap => "normal",
                _ => null
            };
            if (role is null)
            {
                if (property == "map_rma")
                    review.Add("map_RMA is preserved as source metadata but is not sampled because its channel packing is not established; confirm the source layout and convert to the documented map_ORM green/blue convention or separate maps.");
                else if (property == "map_pr")
                    review.Add("map_Pr is a separate roughness map and is not sampled by this shader; bake it into the documented map_ORM green channel or provide a calibrated scalar roughness factor.");
                else if (property == "map_pm")
                    review.Add("map_Pm is a separate metallic map and is not sampled by this shader; bake it into the documented map_ORM blue channel or provide a calibrated scalar metallic factor.");
                else if (property == "map_ns")
                    review.Add("map_Ns is a per-pixel specular-power map and is not sampled by this shader; bake it into a calibrated material-wide Ns value or a supported specular approximation.");
                else
                    review.Add(property is "bump" or "map_bump"
                        ? $"{texture.Property} is a height map by MTL convention and was not sampled; convert it or enable TreatBumpAsNormalMap."
                        : $"{texture.Property} is not used by the generated shader.");
                continue;
            }
            if (!texture.Exists)
            {
                review.Add($"{texture.Property} texture is missing or unresolved; constants are used instead.");
                continue;
            }
            // "norm" is unambiguous and wins over a bump map reinterpreted as a normal map.
            if (role == "normal" && property != "norm" && maps.TryGetValue(role, out var existing) &&
                existing.Property.Equals("norm", StringComparison.OrdinalIgnoreCase))
                continue;
            if (maps.ContainsKey(role))
                review.Add($"Multiple {role} maps were declared; only one is sampled.");
            maps[role] = texture;
        }

        bool unlit = material.IlluminationModel == 0;
        if (material.Ambient is not null)
            review.Add("Ka ambient color is not applied; the renderer supplies the ambient-light term separately.");
        if (maps.ContainsKey("ambientOcclusion"))
            review.Add("map_Ka is interpreted as a red-channel ambient-occlusion mask; verify that the source texture uses this convention.");
        bool hasPbrMap = maps.ContainsKey("pbr");
        if (unlit && (material.Roughness.HasValue || material.Metallic.HasValue || hasPbrMap))
            review.Add("PBR factors and packed metallic/roughness maps are ignored because the material is unlit.");
        bool hasPbrFactors = !unlit && (material.Roughness.HasValue || material.Metallic.HasValue || hasPbrMap);
        float pbrMetallic = (float)Math.Clamp(Finite(material.Metallic ?? 0, "Pm"), 0, 1);
        float pbrRoughness = (float)Math.Clamp(Finite(material.Roughness ?? 1, "Pr"), 0, 1);
        float[] diffuse;
        float[] specular;
        float power;
        if (hasPbrFactors)
        {
            // Approximate glTF/MTL metallic-roughness with the existing Blinn-Phong
            // shader constants. A packed map supplies glTF G=roughness and B=metallic.
            float[] baseColor = Color(material.Diffuse, null, 1f, "Kd", review);
            if (hasPbrMap)
            {
                diffuse = baseColor;
                specular = baseColor;
                power = 1f;
            }
            else
            {
                diffuse = baseColor.Select(value => value * (1f - pbrMetallic)).ToArray();
                specular = baseColor.Select(value => 0.04f * (1f - pbrMetallic) + value * pbrMetallic).ToArray();
                double roughnessFloor = Math.Max(pbrRoughness, 0.045);
                power = (float)Math.Clamp(2d / Math.Pow(roughnessFloor, 4d) - 2d, 1d, 1000d);
            }
            review.Add("PBR metallic/roughness factors were approximated as Blinn-Phong diffuse, specular F0 and shininess; this is a visual approximation, not physically based shading.");
            if (material.Specular is not null)
                review.Add("The source Ks value is superseded by the metallic-roughness specular approximation.");
        }
        else
        {
            diffuse = Color(material.Diffuse, maps.ContainsKey("diffuse") ? 1f : null, 1f, "Kd", review);
            specular = Color(material.Specular, maps.ContainsKey("specular") ? 1f : null, 0f, "Ks", review);
            power = (float)Math.Clamp(Finite(material.Shininess, "Ns"), 1, 1000);
        }
        float[] emissive = Color(material.Emissive, maps.ContainsKey("emissive") ? 1f : null, 0f, "Ke", review);
        float opacity = (float)Math.Clamp(Finite(material.Opacity, "d"), 0, 1);
        float materialAlphaTestCutoff = (float)options.AlphaTestCutoff;
        Xbox360AlphaMode? explicitAlphaMode = material.PortingStudioAlphaMode?.ToLowerInvariant() switch
        {
            null => null,
            "mask" => Xbox360AlphaMode.AlphaTest,
            "blend" => Xbox360AlphaMode.AlphaBlend,
            _ => throw new InvalidDataException("Material has an invalid Porting Studio alpha mode.")
        };
        if (material.DoubleSided)
            review.Add("Source material is double-sided: the renderer must disable face culling and flip the geometric/shading normal on back faces; the generated HLSL does not perform that renderer-stage policy itself.");
        if (material.PortingStudioAlphaCutoff.HasValue)
        {
            double parsedCutoff = Finite(material.PortingStudioAlphaCutoff.Value, "PortingStudioAlphaCutoff");
            if (parsedCutoff is < 0 or > 1)
                throw new InvalidDataException("Porting Studio alpha cutoff must be between 0 and 1.");
            materialAlphaTestCutoff = (float)parsedCutoff;
        }

        // Alpha mode and cutoff affect shader permutation selection and constants,
        // so consume the map_d extensions before choosing the alpha permutation.
        MaterialTextureReference? opacitySource = maps.GetValueOrDefault("opacity") ??
            material.Textures.LastOrDefault(texture =>
                texture.Property.Equals("map_d", StringComparison.OrdinalIgnoreCase));
        if (opacitySource?.MapOptions is { } opacityOptions)
        {
            if (opacityOptions.TryGetValue("-ps-alpha-mode", out string? alphaModeText))
            {
                explicitAlphaMode = alphaModeText.Trim().ToLowerInvariant() switch
                {
                    "mask" => Xbox360AlphaMode.AlphaTest,
                    "blend" => Xbox360AlphaMode.AlphaBlend,
                    _ => throw new InvalidDataException("Map option -ps-alpha-mode must be 'mask' or 'blend'.")
                };
            }
            if (opacityOptions.TryGetValue("-ps-alpha-cutoff", out string? alphaCutoffText))
            {
                double parsedCutoff = Number(alphaCutoffText, "-ps-alpha-cutoff");
                if (parsedCutoff is < 0 or > 1)
                    throw new InvalidDataException("Map option -ps-alpha-cutoff must be between 0 and 1.");
                materialAlphaTestCutoff = (float)parsedCutoff;
            }
        }

        var features = Xbox360ShaderFeatures.None;
        if (unlit) features |= Xbox360ShaderFeatures.Unlit;
        if (maps.ContainsKey("diffuse")) features |= Xbox360ShaderFeatures.DiffuseMap;
        if (maps.ContainsKey("emissive")) features |= Xbox360ShaderFeatures.EmissiveMap;
        if (!unlit && maps.ContainsKey("normal")) features |= Xbox360ShaderFeatures.NormalMap;
        if (!unlit && hasPbrMap) features |= Xbox360ShaderFeatures.PbrMap;
        if (!unlit && maps.ContainsKey("ambientOcclusion")) features |= Xbox360ShaderFeatures.AmbientOcclusionMap;
        if (unlit && maps.Remove("pbr"))
            review.Add("The packed metallic/roughness map is ignored because the material is unlit.");
        if (unlit && maps.Remove("ambientOcclusion"))
            review.Add("map_Ka ambient occlusion is ignored because the material is unlit.");
        if (!unlit && material.IlluminationModel != 1 && (specular.Any(v => v > 0) || hasPbrMap))
        {
            features |= Xbox360ShaderFeatures.Specular;
            if (maps.ContainsKey("specular")) features |= Xbox360ShaderFeatures.SpecularMap;
        }

        var alpha = Xbox360AlphaMode.Opaque;
        if (maps.ContainsKey("opacity"))
        {
            features |= Xbox360ShaderFeatures.OpacityMap;
            // Testing a uniformly faded material against the cutoff could discard all of it.
            alpha = explicitAlphaMode ??
                (options.BlendOpacityMaps || opacity < 0.999f ? Xbox360AlphaMode.AlphaBlend : Xbox360AlphaMode.AlphaTest);
            review.Add(explicitAlphaMode.HasValue
                ? $"The Porting Studio MTL extension preserves the source alpha mode as {alpha}."
                : $"map_d was mapped to {alpha}; confirm against the source renderer.");
        }
        else if (explicitAlphaMode.HasValue) alpha = explicitAlphaMode.Value;
        else if (opacity < 0.999f) alpha = Xbox360AlphaMode.AlphaBlend;
        if (alpha == Xbox360AlphaMode.AlphaTest) features |= Xbox360ShaderFeatures.AlphaTest;

        // Features that were dropped above must not bind a sampler.
        if (unlit && maps.Remove("normal")) review.Add("The normal map is ignored because the material is unlit.");
        if (!features.HasFlag(Xbox360ShaderFeatures.SpecularMap) && maps.Remove("specular"))
            review.Add("map_Ks is ignored because this material has no specular term.");

        if (material.HaloDissolveFactor.HasValue) review.Add("Halo dissolve is not converted.");
        foreach (string unsupported in material.UnsupportedProperties)
            review.Add($"Unsupported source property: {unsupported}.");

        var samplers = new List<Xbox360SamplerBinding>();
        var constants = new List<Xbox360ShaderConstant>
        {
            new(0, "BaseColor", [diffuse[0], diffuse[1], diffuse[2], opacity]),
            new(1, "SpecularColorPower", [specular[0], specular[1], specular[2], power]),
            new(2, "EmissiveCutoff", [emissive[0], emissive[1], emissive[2], materialAlphaTestCutoff])
        };
        float bumpScale = 1f;
        float normalScaleMultiplier = 1f;
        float ambientOcclusionStrength = 1f;
        var mask = new float[] { 1, 0, 0, 0 };
        foreach (var (role, register) in new[] { ("diffuse", 0), ("normal", 1), ("specular", 2), ("emissive", 3), ("opacity", 4), ("pbr", 5), ("ambientOcclusion", 6) })
        {
            if (!maps.TryGetValue(role, out var texture)) continue;
            var (transform, clamp) = ReadOptions(texture, options.TextureVWasFlipped, review);
            constants.Add(new(8 + register, $"{char.ToUpperInvariant(role[0])}{role[1..]}Uv", transform));
            samplers.Add(new(register, texture.Property, texture.RelativePath, clamp ? "Clamp" : "Wrap",
                role is "normal" or "opacity" or "pbr" or "ambientOcclusion" ? "Data" : "Color"));
            if (role == "normal")
            {
                if (texture.MapOptions?.TryGetValue("-bm", out string? bm) == true)
                    bumpScale = (float)Math.Clamp(Number(bm, "-bm"), -16, 16);
                if (texture.MapOptions?.TryGetValue("-ps-normal-scale", out string? gltfNormalScale) == true)
                {
                    double parsedNormalScale = Number(gltfNormalScale, "-ps-normal-scale");
                    if (parsedNormalScale < 0)
                        throw new InvalidDataException("Map option -ps-normal-scale must be non-negative.");
                    normalScaleMultiplier = (float)parsedNormalScale;
                    review.Add("The Porting Studio -ps-normal-scale extension preserves the source glTF normalTexture scale.");
                }
            }
            if (role == "ambientOcclusion" &&
                texture.MapOptions?.TryGetValue("-ps-ao-strength", out string? aoStrength) == true)
            {
                double parsedStrength = Number(aoStrength, "-ps-ao-strength");
                if (parsedStrength is < 0 or > 1)
                    throw new InvalidDataException("Map option -ps-ao-strength must be between 0 and 1.");
                ambientOcclusionStrength = (float)parsedStrength;
                review.Add("The Porting Studio -ps-ao-strength extension preserves the source glTF occlusionTexture strength.");
            }
            if (role == "opacity")
            {
                bool sharedWithDiffuse = maps.TryGetValue("diffuse", out var d) &&
                    d.RelativePath.Equals(texture.RelativePath, StringComparison.OrdinalIgnoreCase);
                string channel = texture.MapOptions?.GetValueOrDefault("-imfchan")?.ToLowerInvariant()
                    ?? (sharedWithDiffuse ? "m" : "r");
                // "m" (matte) selects the alpha channel.
                mask = channel switch { "g" => [0, 1, 0, 0], "b" => [0, 0, 1, 0], "m" => [0, 0, 0, 1], _ => [1, 0, 0, 0] };
                if (channel is not ("r" or "g" or "b" or "m"))
                    review.Add($"map_d channel '{channel}' is not supported; red is used.");
            }
        }
        if (features.HasFlag(Xbox360ShaderFeatures.NormalMap))
            constants.Add(new(3, "NormalParams", [bumpScale * normalScaleMultiplier, options.FlipNormalGreen ? -1f : 1f, 0, 0]));
        if (features.HasFlag(Xbox360ShaderFeatures.OpacityMap))
            constants.Add(new(4, "OpacityMask", mask));
        if (features.HasFlag(Xbox360ShaderFeatures.PbrMap))
            constants.Add(new(5, "PbrFactors", [pbrMetallic, pbrRoughness, 0, 0]));
        if (features.HasFlag(Xbox360ShaderFeatures.AmbientOcclusionMap))
            constants.Add(new(15, "AmbientOcclusionParams", [ambientOcclusionStrength, 0, 0, 0]));

        bool tangents = features.HasFlag(Xbox360ShaderFeatures.NormalMap);
        if (tangents) review.Add("Normal mapping requires per-vertex TANGENT0 (xyz plus handedness); use a matching PSMB v2 mesh and validate its tangent convention.");
        string pixelName = $"ps_{(int)features:x2}.hlsl";
        string vertexName = tangents ? "vs_tangent.hlsl" : "vs_basic.hlsl";
        if (!shaders.ContainsKey(pixelName)) shaders[pixelName] = BuildPixelShader(features);
        if (!shaders.ContainsKey(vertexName)) shaders[vertexName] = BuildVertexShader(tangents);

        return new(index, material.Name, pixelName, vertexName, alpha, alpha != Xbox360AlphaMode.AlphaBlend,
            tangents, samplers, constants.OrderBy(c => c.Register).ToArray(), review.Distinct().ToArray(),
            material.DoubleSided);
    }

    private static (float[] Transform, bool Clamp) ReadOptions(MaterialTextureReference texture, bool vFlipped, List<string> review)
    {
        float su = 1, sv = 1, ou = 0, ov = 0;
        bool clamp = false;
        foreach (var (key, value) in texture.MapOptions ?? new Dictionary<string, string>())
        {
            string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (key.ToLowerInvariant())
            {
                case "-s":
                    if (parts.Length is < 1 or > 3)
                        throw new InvalidDataException($"Map option {key} must contain one to three numeric components.");
                    su = (float)Number(parts[0], key);
                    if (parts.Length > 1) sv = (float)Number(parts[1], key);
                    if (parts.Length > 2 && Number(parts[2], key) != 1)
                        review.Add($"{texture.Property} third -s component is ignored for 2D texture coordinates.");
                    break;
                case "-o":
                    if (parts.Length is < 1 or > 3)
                        throw new InvalidDataException($"Map option {key} must contain one to three numeric components.");
                    ou = (float)Number(parts[0], key);
                    if (parts.Length > 1) ov = (float)Number(parts[1], key);
                    if (parts.Length > 2 && Number(parts[2], key) != 0)
                        review.Add($"{texture.Property} third -o component is ignored for 2D texture coordinates.");
                    break;
                case "-clamp":
                    if (!value.Equals("on", StringComparison.OrdinalIgnoreCase) &&
                        !value.Equals("off", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Map option {key} must be 'on' or 'off'.");
                    clamp = value.Equals("on", StringComparison.OrdinalIgnoreCase);
                    break;
                case "-bm" or "-imfchan": break;
                case "-ps-ao-strength":
                    double strength = Number(value, key);
                    if (strength is < 0 or > 1)
                        throw new InvalidDataException($"Map option {key} must be between 0 and 1.");
                    break;
                case "-ps-normal-scale":
                    if (Number(value, key) < 0)
                        throw new InvalidDataException($"Map option {key} must be non-negative.");
                    break;
                case "-ps-alpha-mode":
                    if (!value.Equals("mask", StringComparison.OrdinalIgnoreCase) &&
                        !value.Equals("blend", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Map option {key} must be 'mask' or 'blend'.");
                    break;
                case "-ps-alpha-cutoff":
                    double cutoff = Number(value, key);
                    if (cutoff is < 0 or > 1)
                        throw new InvalidDataException($"Map option {key} must be between 0 and 1.");
                    break;
                default: review.Add($"{texture.Property} option {key} is not applied."); break;
            }
        }
        // MTL offsets are relative to a bottom-left origin; re-express them when the mesh V was flipped.
        if (vFlipped) ov = 1 - sv - ov;
        return ([su, sv, ou, ov], clamp);
    }

    private static double Number(string text, string name) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && Math.Abs(value) <= 1e6
            ? value : throw new InvalidDataException($"Map option {name} is not a bounded finite number.");

    private static double Finite(double value, string name) =>
        double.IsFinite(value) ? value : throw new InvalidDataException($"Material value {name} is not finite.");

    private static float[] Color(double[]? source, float? whenMapped, float fallback, string name, List<string> review)
    {
        if (source is null) { float v = whenMapped ?? fallback; return [v, v, v]; }
        if (source.Length != 3) throw new InvalidDataException($"Material color {name} must have three components.");
        float[] color = source.Select(c => (float)Math.Clamp(Finite(c, name), 0, 64)).ToArray();
        if (whenMapped.HasValue && color.All(c => c == 0))
        {
            review.Add($"{name} is black but has a texture map; white is used so the map remains visible.");
            return [1, 1, 1];
        }
        return color;
    }

    private static string BuildVertexShader(bool tangents)
    {
        var s = new StringBuilder();
        s.Append("// Generated by Porting Studio. Shader Model 3.0.\n");
        s.Append("float4x4 WorldViewProjection : register(c0);\nfloat4x4 World : register(c4);\nfloat4x4 WorldInverseTranspose : register(c8);\n");
        if (tangents) s.Append("float4 WorldTangentParams : register(c12); // x = sign(det(World 3x3))\n");
        s.Append("struct VSInput\n{\n    float3 position : POSITION0;\n    float3 normal : NORMAL0;\n    float2 uv : TEXCOORD0;\n");
        if (tangents) s.Append("    float4 tangent : TANGENT0;\n");
        s.Append("};\nstruct VSOutput\n{\n    float4 position : POSITION0;\n    float2 uv : TEXCOORD0;\n    float3 normal : TEXCOORD1;\n    float3 worldPosition : TEXCOORD2;\n");
        if (tangents) s.Append("    float4 tangent : TEXCOORD3;\n");
        s.Append("};\nVSOutput main(VSInput input)\n{\n    VSOutput o;\n");
        s.Append("    o.position = mul(float4(input.position, 1.0), WorldViewProjection);\n");
        s.Append("    o.worldPosition = mul(float4(input.position, 1.0), World).xyz;\n");
        s.Append("    o.normal = mul(input.normal, (float3x3)WorldInverseTranspose);\n    o.uv = input.uv;\n");
        if (tangents) s.Append("    o.tangent = float4(mul(input.tangent.xyz, (float3x3)World), input.tangent.w * WorldTangentParams.x);\n");
        return s.Append("    return o;\n}\n").ToString();
    }

    private static string BuildPixelShader(Xbox360ShaderFeatures f)
    {
        bool Has(Xbox360ShaderFeatures flag) => f.HasFlag(flag);
        var s = new StringBuilder();
        void Line(string text) => s.Append(text).Append('\n');
        void Sampler(Xbox360ShaderFeatures flag, string name, int register)
        {
            if (!Has(flag)) return;
            Line($"sampler2D {name}Map : register(s{register});");
            Line($"float4 {name}Uv : register(c{8 + register});");
        }
        string Sample(string name) => $"tex2D({name}Map, input.uv * {name}Uv.xy + {name}Uv.zw)";

        Line("// Generated by Porting Studio. Shader Model 3.0.");
        Line("float4 BaseColor : register(c0);");
        Line("float4 SpecularColorPower : register(c1);");
        Line("float4 EmissiveCutoff : register(c2);");
        if (Has(Xbox360ShaderFeatures.NormalMap)) Line("float4 NormalParams : register(c3);");
        if (Has(Xbox360ShaderFeatures.OpacityMap)) Line("float4 OpacityMask : register(c4);");
        if (Has(Xbox360ShaderFeatures.PbrMap)) Line("float4 PbrFactors : register(c5);");
        if (Has(Xbox360ShaderFeatures.AmbientOcclusionMap)) Line("float4 AmbientOcclusionParams : register(c15);");
        if (!Has(Xbox360ShaderFeatures.Unlit))
        {
            Line("// Per-frame constants supplied by the renderer.");
            Line("float4 LightDirection : register(c16);");
            Line("float4 LightColor : register(c17);");
            Line("float4 AmbientColor : register(c18);");
            Line("float4 CameraPosition : register(c19);");
        }
        Sampler(Xbox360ShaderFeatures.DiffuseMap, "Diffuse", 0);
        Sampler(Xbox360ShaderFeatures.NormalMap, "Normal", 1);
        Sampler(Xbox360ShaderFeatures.SpecularMap, "Specular", 2);
        Sampler(Xbox360ShaderFeatures.EmissiveMap, "Emissive", 3);
        Sampler(Xbox360ShaderFeatures.OpacityMap, "Opacity", 4);
        Sampler(Xbox360ShaderFeatures.PbrMap, "Pbr", 5);
        Sampler(Xbox360ShaderFeatures.AmbientOcclusionMap, "AmbientOcclusion", 6);
        Line("struct PSInput\n{\n    float2 uv : TEXCOORD0;\n    float3 normal : TEXCOORD1;\n    float3 worldPosition : TEXCOORD2;");
        if (Has(Xbox360ShaderFeatures.NormalMap)) Line("    float4 tangent : TEXCOORD3;");
        Line("};\nfloat4 main(PSInput input) : COLOR0\n{");
        if (Has(Xbox360ShaderFeatures.PbrMap))
        {
            Line($"    float2 pbrSample = {Sample("Pbr")}.gb;");
            Line("    float pbrRoughness = saturate(PbrFactors.y * pbrSample.x);");
            Line("    float pbrMetallic = saturate(PbrFactors.x * pbrSample.y);");
            Line("    float3 albedo = BaseColor.rgb * (1.0 - pbrMetallic);");
        }
        else
        {
            Line("    float3 albedo = BaseColor.rgb;");
        }
        Line("    float alpha = BaseColor.a;");
        if (Has(Xbox360ShaderFeatures.DiffuseMap)) Line($"    albedo *= {Sample("Diffuse")}.rgb;");
        if (Has(Xbox360ShaderFeatures.OpacityMap)) Line($"    alpha *= dot({Sample("Opacity")}, OpacityMask);");
        if (Has(Xbox360ShaderFeatures.AlphaTest)) Line("    clip(alpha - EmissiveCutoff.a);");
        Line("    float3 emissive = EmissiveCutoff.rgb;");
        if (Has(Xbox360ShaderFeatures.EmissiveMap)) Line($"    emissive *= {Sample("Emissive")}.rgb;");
        if (Has(Xbox360ShaderFeatures.Unlit))
        {
            Line("    float3 color = albedo + emissive;");
        }
        else
        {
            Line("    float3 n = normalize(input.normal);");
            if (Has(Xbox360ShaderFeatures.NormalMap))
            {
                // Z is rebuilt from XY, so two-channel and RGB tangent-space maps both work.
                Line($"    float2 xy = {Sample("Normal")}.xy * 2.0 - 1.0;");
                Line("    float z = sqrt(saturate(1.0 - dot(xy, xy)));");
                Line("    xy *= float2(NormalParams.x, NormalParams.x * NormalParams.y);");
                Line("    float3 t = normalize(input.tangent.xyz - n * dot(n, input.tangent.xyz));");
                Line("    float3 b = cross(n, t) * input.tangent.w;");
                Line("    n = normalize(t * xy.x + b * xy.y + n * z);");
            }
            Line("    float3 l = normalize(-LightDirection.xyz);");
            Line("    float nl = saturate(dot(n, l));");
            if (Has(Xbox360ShaderFeatures.AmbientOcclusionMap))
            {
                Line($"    float ambientOcclusionSample = {Sample("AmbientOcclusion")}.r;");
                Line("    float ambientOcclusion = lerp(1.0, ambientOcclusionSample, saturate(AmbientOcclusionParams.x));");
            }
            else
                Line("    float ambientOcclusion = 1.0;");
            Line("    float3 color = albedo * (AmbientColor.rgb * ambientOcclusion + LightColor.rgb * nl) + emissive;");
            if (Has(Xbox360ShaderFeatures.Specular))
            {
                Line("    float3 v = normalize(CameraPosition.xyz - input.worldPosition);");
                Line("    float3 h = normalize(l + v);");
                Line("    float3 specular = SpecularColorPower.rgb;");
                Line("    float specularPower = SpecularColorPower.a;");
                if (Has(Xbox360ShaderFeatures.PbrMap))
                {
                    Line("    specular = lerp(float3(0.04, 0.04, 0.04), BaseColor.rgb, pbrMetallic);");
                    Line("    specularPower = clamp(2.0 / pow(max(pbrRoughness, 0.045), 4.0) - 2.0, 1.0, 1000.0);");
                }
                if (Has(Xbox360ShaderFeatures.SpecularMap)) Line($"    specular *= {Sample("Specular")}.rgb;");
                Line("    color += specular * LightColor.rgb * pow(max(dot(n, h), 0.0001), specularPower) * (nl > 0.0 ? 1.0 : 0.0);");
            }
        }
        Line("    return float4(color, alpha);\n}");
        return s.ToString();
    }

    /// <summary>Writes shaders and material bindings into a new directory, all or nothing.</summary>
    public static void WritePackage(
        Xbox360ShaderPackage package,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        if (package.Shaders is null || package.Materials is null || package.Limitations is null)
            throw new InvalidDataException("Shader package collections cannot be null.");
        if (package.Shaders.Count is < 1 or > 1024 ||
            package.Materials.Count > MaximumMaterials ||
            package.Limitations.Count > 128)
            throw new InvalidDataException("Shader package collection counts exceed the supported limits.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalShaderBytes = 0;
        var utf8 = new UTF8Encoding(false, true);
        foreach (var (name, source) in package.Shaders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool validPixelName = name is { Length: 10 or 11 } &&
                name.StartsWith("ps_", StringComparison.Ordinal) &&
                name.EndsWith(".hlsl", StringComparison.Ordinal) &&
                name.AsSpan(3, name.Length - 8).ToString().All(Uri.IsHexDigit);
            bool validVertexName = name is "vs_basic.hlsl" or "vs_tangent.hlsl";
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
                name != Path.GetFileName(name) ||
                name.IndexOfAny(['/', '\\', ':']) >= 0 ||
                (!validPixelName && !validVertexName) ||
                !names.Add(name))
                throw new InvalidDataException("Shader package contains an invalid or duplicate generated shader filename.");
            if (source is null || source.Length > 2 * 1024 * 1024)
                throw new InvalidDataException($"Shader source '{name}' is null or exceeds the 2 MiB character limit.");
            totalShaderBytes = checked(totalShaderBytes + utf8.GetByteCount(source));
            if (totalShaderBytes > 32L * 1024 * 1024)
                throw new InvalidDataException("Shader sources exceed the 32 MiB aggregate package limit.");
        }

        foreach (Xbox360MaterialBinding material in package.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (material is null || string.IsNullOrWhiteSpace(material.MaterialName) ||
                material.MaterialName.Length > 1024 ||
                material.Samplers is null || material.Samplers.Count > 16 ||
                material.PixelConstants is null || material.PixelConstants.Count > 64 ||
                material.ReviewItems is null || material.ReviewItems.Count > 1024 ||
                !names.Contains(material.PixelShader) || !names.Contains(material.VertexShader) ||
                !Enum.IsDefined(typeof(Xbox360AlphaMode), material.AlphaMode) ||
                (material.AlphaMode == Xbox360AlphaMode.AlphaBlend && material.DepthWrite))
                throw new InvalidDataException("Shader package contains an invalid or oversized material binding.");

            var samplerRegisters = new HashSet<int>();
            foreach (Xbox360SamplerBinding sampler in material.Samplers)
            {
                if (sampler is null || sampler.Register is < 0 or > 15 ||
                    !samplerRegisters.Add(sampler.Register) ||
                    string.IsNullOrWhiteSpace(sampler.Property) ||
                    string.IsNullOrWhiteSpace(sampler.RelativePath) || sampler.RelativePath.Length > 4096 ||
                    sampler.RelativePath.Contains('\\') || sampler.RelativePath.Contains(':') ||
                    Path.IsPathRooted(sampler.RelativePath) ||
                    sampler.RelativePath.Split('/').Any(part => part is "." or ".."))
                    throw new InvalidDataException($"Material '{material.MaterialName}' contains an invalid sampler or unsafe texture binding path.");
            }

            var constantRegisters = new HashSet<int>();
            foreach (Xbox360ShaderConstant constant in material.PixelConstants)
            {
                if (constant is null || constant.Register is < 0 or > 31 ||
                    !constantRegisters.Add(constant.Register) ||
                    string.IsNullOrWhiteSpace(constant.Name) ||
                    constant.Value is null || constant.Value.Length != 4 ||
                    constant.Value.Any(value => !float.IsFinite(value)))
                    throw new InvalidDataException($"Material '{material.MaterialName}' contains an invalid shader constant.");
            }
            if (material.ReviewItems.Any(item => item is null || item.Length > 4096))
                throw new InvalidDataException($"Material '{material.MaterialName}' contains an invalid review item.");
        }
        if (package.Limitations.Any(item => item is null || item.Length > 4096))
            throw new InvalidDataException("Shader package contains an invalid limitation entry.");

        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Schema = "PortingStudio.Xbox360MaterialBindings.v1",
            package.Materials,
            package.Limitations
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
            MaxDepth = 32
        });
        if (manifestBytes.Length > 64 * 1024 * 1024)
            throw new InvalidDataException("Shader bindings manifest exceeds the 64 MiB package limit.");

        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string parent = Path.GetDirectoryName(target)
            ?? throw new InvalidDataException("Output has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Shader package output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "Shader package output parent");
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException("Shader package output already exists; choose a new directory.");

        string temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(temporary);
            FileSystemPathSafety.RejectReparsePoints(temporary, "Shader package staging directory");
            foreach (var (name, source) in package.Shaders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string shaderPath = Path.Combine(temporary, name);
                using var shaderStream = new FileStream(
                    shaderPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                byte[] shaderBytes = utf8.GetBytes(source);
                shaderStream.Write(shaderBytes);
                shaderStream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            string manifestPath = Path.Combine(temporary, "material-bindings.json");
            using (var manifestStream = new FileStream(
                       manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                manifestStream.Write(manifestBytes);
                manifestStream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(parent, "Shader package output parent");
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException("Shader package output appeared during generation; refusing to overwrite it.");
            Directory.Move(temporary, target);
        }
        finally
        {
            if (Directory.Exists(temporary))
                FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    temporary, "Shader generator temporary cleanup");
        }
    }
}
