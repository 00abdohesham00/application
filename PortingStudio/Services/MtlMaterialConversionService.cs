using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record MaterialTextureReference(
    string Property,
    string RelativePath,
    bool Exists,
    string? ResolvedPath,
    IReadOnlyDictionary<string, string>? MapOptions = null);
public sealed record ConvertedMaterialDescription(string Name, double[]? Ambient, double[]? Diffuse, double[]? Specular, double[]? Emissive, double Opacity, double Shininess, double OpticalDensity, double[]? TransmissionFilter, double Sharpness, double? Roughness, double? Metallic, int? IlluminationModel, IReadOnlyList<MaterialTextureReference> Textures, IReadOnlyList<string> UnsupportedProperties, double? HaloDissolveFactor = null, string? PortingStudioAlphaMode = null, double? PortingStudioAlphaCutoff = null, bool DoubleSided = false);
public sealed record MaterialConversionResult(string SourcePath, string OutputPath, int Materials, int TextureReferences, int UnsupportedProperties, IReadOnlyList<string> Warnings, IReadOnlyList<ConvertedMaterialDescription>? MaterialDescriptions = null);

/// <summary>Converts Wavefront MTL into a documented, engine-neutral JSON material manifest. It is not an Xbox 360 shader/material binary.</summary>
public sealed class MtlMaterialConversionService
{
    private const long MaxMaterialFileSize = 16L * 1024 * 1024;
    private const int MaxLineLength = 65_536;
    private const int MaxLines = 500_000;
    private const int MaxMaterials = 100_000;
    private const int MaxWarnings = 10_000;

    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    { "newmtl", "Ka", "Kd", "Ks", "Ke", "Ns", "Ni", "Tf", "sharpness", "Pr", "Pm", "d", "Tr", "illum", "ps_alpha_mode", "ps_double_sided", "map_Ka", "map_Kd", "map_Ks", "map_Ns", "map_Ke", "map_d", "map_Pr", "map_Pm", "map_ORM", "map_RMA", "bump", "map_Bump", "norm", "disp", "decal", "refl" };

    /// <param name="allowedRootDirectory">
    /// Root within which referenced textures may resolve. When omitted, the MTL directory is the allowed root.
    /// Pass the scanned project root to support conventional references such as ../Textures/albedo.png safely.
    /// </param>
    public MaterialConversionResult Convert(string mtlPath, string outputJsonPath, string? allowedRootDirectory = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputJsonPath))
            throw new ArgumentException("A material manifest output path is required.", nameof(outputJsonPath));
        return ConvertCore(mtlPath, outputJsonPath, allowedRootDirectory, cancellationToken);
    }

    /// <summary>
    /// Reads material properties and resolves texture references without writing a manifest.
    /// Useful for validation and dependency analysis workflows.
    /// </summary>
    public MaterialConversionResult Inspect(string mtlPath, string? allowedRootDirectory = null, CancellationToken cancellationToken = default)
        => ConvertCore(mtlPath, null, allowedRootDirectory, cancellationToken);

    private MaterialConversionResult ConvertCore(
        string mtlPath,
        string? outputJsonPath,
        string? allowedRootDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(mtlPath)) throw new ArgumentException("An MTL source path is required.", nameof(mtlPath));
        if (!File.Exists(mtlPath)) throw new FileNotFoundException("MTL file not found.", mtlPath);

        string source = Path.GetFullPath(mtlPath);
        string sourceDirectory = Path.GetDirectoryName(source)
            ?? throw new InvalidDataException("The MTL source directory could not be determined.");
        string root = Path.GetFullPath(allowedRootDirectory ?? sourceDirectory);
        string output = string.IsNullOrWhiteSpace(outputJsonPath)
            ? string.Empty
            : Path.GetFullPath(outputJsonPath);

        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Allowed project root not found: {root}");
        if (IsReparsePoint(root) || HasReparsePointBetween(root, source))
            throw new InvalidDataException("The project root and MTL source must not be symbolic links or reparse points.");
        if (!IsWithin(root, source))
            throw new InvalidOperationException("The MTL source is outside the selected project directory.");
        if (new FileInfo(source).Length > MaxMaterialFileSize)
            throw new InvalidDataException($"The MTL exceeds the {MaxMaterialFileSize / (1024 * 1024)} MiB safety limit.");
        if (output.Length > 0)
        {
            if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Material manifest cannot overwrite its MTL source.");
            if (File.Exists(output) || Directory.Exists(output))
                throw new IOException("Choose a new output file; existing files are not overwritten.");
        }

        var materials = new List<MutableMaterial>();
        var materialIndices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        MutableMaterial? current = null;
        var warnings = new List<string>();
        int lineNumber = 0;

        foreach (string raw in File.ReadLines(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (lineNumber > MaxLines)
                throw new InvalidDataException($"The MTL exceeds the {MaxLines:N0}-line safety limit.");
            if (raw.Length > MaxLineLength)
            {
                AddWarning(warnings, $"Line {lineNumber} exceeds the {MaxLineLength:N0}-character safety limit and was skipped.");
                continue;
            }

            string line = StripComment(raw).Trim();
            if (line.Length == 0) continue;

            if (!TryTokenize(line, out string[] parts))
            {
                AddWarning(warnings, $"Line {lineNumber}: unterminated quoted value was ignored.");
                continue;
            }
            if (parts.Length == 0) continue;

            string key = parts[0];
            if (key.Equals("newmtl", StringComparison.OrdinalIgnoreCase))
            {
                if (parts.Length < 2)
                {
                    AddWarning(warnings, $"Line {lineNumber}: empty newmtl declaration was ignored.");
                    current = null;
                    continue;
                }
                string materialName = string.Join(" ", parts.Skip(1));
                current = new MutableMaterial { Name = materialName };
                if (materialIndices.TryGetValue(materialName, out int duplicateIndex))
                {
                    AddWarning(warnings,
                        $"Line {lineNumber}: material '{materialName}' is declared more than once; the later definition replaces the earlier one.");
                    materials[duplicateIndex] = current;
                }
                else
                {
                    if (materials.Count >= MaxMaterials)
                        throw new InvalidDataException($"The MTL exceeds the {MaxMaterials:N0}-material safety limit.");

                    materialIndices.Add(materialName, materials.Count);
                    materials.Add(current);
                }
                continue;
            }

            if (current == null)
            {
                AddWarning(warnings, $"Line {lineNumber}: property '{key}' occurs before the first newmtl declaration.");
                continue;
            }
            if (!Known.Contains(key))
            {
                current.Unsupported.Add(key);
                continue;
            }

            switch (key.ToLowerInvariant())
            {
                case "ka":
                    current.Ambient = Vector(parts);
                    if (current.Ambient == null) current.Unsupported.Add("Ka (invalid value)");
                    break;
                case "kd":
                    current.Diffuse = Vector(parts);
                    if (current.Diffuse == null) current.Unsupported.Add("Kd (invalid value)");
                    break;
                case "ks":
                    current.Specular = Vector(parts);
                    if (current.Specular == null) current.Unsupported.Add("Ks (invalid value)");
                    break;
                case "ke":
                    current.Emissive = Vector(parts);
                    if (current.Emissive == null) current.Unsupported.Add("Ke (invalid value)");
                    break;
                case "ns":
                    if (TryScalar(parts, out double shininess)) current.Shininess = Math.Max(0, shininess);
                    else current.Unsupported.Add("Ns (invalid value)");
                    break;
                case "ni":
                    if (TryScalar(parts, out double opticalDensity) && opticalDensity > 0)
                        current.OpticalDensity = opticalDensity;
                    else
                        current.Unsupported.Add("Ni (invalid value)");
                    break;
                case "tf":
                    current.TransmissionFilter = Vector(parts);
                    if (current.TransmissionFilter == null) current.Unsupported.Add("Tf (invalid value)");
                    break;
                case "sharpness":
                    if (TryScalar(parts, out double sharpness)) current.Sharpness = Math.Clamp(sharpness, 0, 1000);
                    else current.Unsupported.Add("sharpness (invalid value)");
                    break;
                case "pr":
                    if (TryScalar(parts, out double roughness)) current.Roughness = Math.Clamp(roughness, 0, 1);
                    else current.Unsupported.Add("Pr (invalid value)");
                    break;
                case "pm":
                    if (TryScalar(parts, out double metallic)) current.Metallic = Math.Clamp(metallic, 0, 1);
                    else current.Unsupported.Add("Pm (invalid value)");
                    break;
                case "d":
                    if (parts.Length == 3 && parts[1].Equals("-halo", StringComparison.OrdinalIgnoreCase))
                    {
                        if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double haloDissolve) &&
                            double.IsFinite(haloDissolve) && haloDissolve is >= 0 and <= 1)
                            current.HaloDissolveFactor = haloDissolve;
                        else
                            current.Unsupported.Add("d -halo (invalid value)");
                    }
                    else if (TryScalar(parts, out double dissolve))
                        current.Opacity = Math.Clamp(dissolve, 0, 1);
                    else
                        current.Unsupported.Add("d (invalid value)");
                    break;
                case "tr":
                    if (TryScalar(parts, out double transparency)) current.Opacity = 1 - Math.Clamp(transparency, 0, 1);
                    else current.Unsupported.Add("Tr (invalid value)");
                    break;
                case "illum":
                    if (parts.Length > 1 &&
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int illum) &&
                        illum is >= 0 and <= 10)
                        current.Illumination = illum;
                    else
                        current.Unsupported.Add("illum (invalid value)");
                    break;
                case "ps_double_sided":
                    if (parts.Length == 2 && parts[1].Equals("on", StringComparison.OrdinalIgnoreCase))
                        current.DoubleSided = true;
                    else if (parts.Length == 2 && parts[1].Equals("off", StringComparison.OrdinalIgnoreCase))
                        current.DoubleSided = false;
                    else
                    {
                        current.Unsupported.Add("ps_double_sided (invalid value)");
                        AddWarning(warnings, $"Line {lineNumber}: material '{current.Name}' has an invalid Porting Studio double-sided declaration.");
                    }
                    break;
                case "ps_alpha_mode":
                    if (parts.Length == 2 && parts[1].Equals("blend", StringComparison.OrdinalIgnoreCase))
                    {
                        current.PortingStudioAlphaMode = "blend";
                        current.PortingStudioAlphaCutoff = null;
                    }
                    else if (parts.Length == 3 && parts[1].Equals("mask", StringComparison.OrdinalIgnoreCase) &&
                        double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double alphaCutoff) &&
                        double.IsFinite(alphaCutoff) && alphaCutoff is >= 0 and <= 1)
                    {
                        current.PortingStudioAlphaMode = "mask";
                        current.PortingStudioAlphaCutoff = alphaCutoff;
                    }
                    else
                    {
                        current.Unsupported.Add("ps_alpha_mode (invalid value)");
                        AddWarning(warnings, $"Line {lineNumber}: material '{current.Name}' has an invalid Porting Studio alpha-mode declaration.");
                    }
                    break;
                default:
                    if (IsTextureProperty(key))
                    {
                        if (!TryExtractTexturePath(parts.Skip(1).ToArray(),
                                out string texture, out IReadOnlyDictionary<string, string> mapOptions))
                        {
                            current.Unsupported.Add($"{key} (invalid or unsupported map options)");
                            AddWarning(warnings, $"Line {lineNumber}: material '{current.Name}' has an invalid texture-map option or empty texture reference.");
                            break;
                        }

                        if (!TryResolveTexturePath(root, sourceDirectory, texture, out string resolved, out string reason))
                        {
                            current.Textures.Add(new(key, texture, false, null, mapOptions));
                            AddWarning(warnings, $"Line {lineNumber}: material '{current.Name}' texture '{texture}' was rejected: {reason}");
                            break;
                        }

                        bool exists = File.Exists(resolved);
                        bool isReparse = exists && IsReparsePoint(resolved);
                        if (isReparse)
                        {
                            current.Textures.Add(new(key, texture, false, null));
                            AddWarning(warnings, $"Line {lineNumber}: material '{current.Name}' texture '{texture}' resolves through a reparse point and was rejected.");
                            break;
                        }

                        current.Textures.Add(new(key, texture, exists, exists ? resolved : null, mapOptions));
                        if (!exists)
                            AddWarning(warnings, $"Line {lineNumber}: material '{current.Name}' references missing texture '{texture}'.");
                    }
                    break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var descriptions = materials.Select(m => new ConvertedMaterialDescription(
            m.Name, m.Ambient, m.Diffuse, m.Specular, m.Emissive, m.Opacity,
            m.Shininess, m.OpticalDensity, m.TransmissionFilter, m.Sharpness,
            m.Roughness, m.Metallic, m.Illumination, m.Textures, m.Unsupported, m.HaloDissolveFactor,
            m.PortingStudioAlphaMode, m.PortingStudioAlphaCutoff, m.DoubleSided)).ToList();

        if (output.Length > 0)
        {
            string outputDirectory = Path.GetDirectoryName(output)!;
            FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Material manifest output directory");
            Directory.CreateDirectory(outputDirectory);
            var document = new
            {
                Schema = "PortingStudio.MaterialManifest.v1",
                Source = Path.GetFileName(source),
                Target = "Engine-neutral intermediate description; no Xbox 360 shader bytecode generated.",
                Materials = descriptions
            };
            string json = JsonSerializer.Serialize(document,
                new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
            WriteManifestAtomically(output, json, cancellationToken);
        }

        return new(source, output, descriptions.Count, descriptions.Sum(m => m.Textures.Count),
            descriptions.Sum(m => m.UnsupportedProperties.Count), warnings, descriptions);
    }


    private static void WriteManifestAtomically(string outputPath, string json, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(outputPath)!;
        string temporaryPath = Path.Combine(directory,
            $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] payload = new UTF8Encoding(false).GetBytes(json);
            using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            // The destination is intentionally never overwritten.
            File.Move(temporaryPath, outputPath);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // Preserve the original write/move exception; a leftover temp
                // file is safer than masking the actual conversion failure.
            }
            catch (UnauthorizedAccessException)
            {
                // Preserve the original conversion outcome.
            }
        }
    }

    private static bool TryTokenize(string line, out string[] parts)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;

        foreach (char character in line)
        {
            if (character == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (char.IsWhiteSpace(character) && !quoted)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(character);
        }

        if (quoted)
        {
            parts = Array.Empty<string>();
            return false;
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        parts = tokens.ToArray();
        return true;
    }

    private static string StripComment(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == '#' && !quoted) return line[..i];
        }
        return line;
    }

    private static bool TryExtractTexturePath(
        string[] arguments,
        out string texturePath,
        out IReadOnlyDictionary<string, string> mapOptions)
    {
        texturePath = string.Empty;
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        while (index < arguments.Length && arguments[index].StartsWith("-", StringComparison.Ordinal))
        {
            string option = arguments[index++].ToLowerInvariant();
            int valueStart = index;
            if (option is "-o" or "-s" or "-t")
            {
                int consumed = 0;
                while (index < arguments.Length && consumed < 3 &&
                       double.TryParse(arguments[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double component) &&
                       double.IsFinite(component))
                {
                    index++;
                    consumed++;
                }
                if (consumed == 0) { mapOptions = options; return false; }
            }
            else if (option == "-mm")
            {
                if (arguments.Length - index < 2 ||
                    !double.TryParse(arguments[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double baseValue) ||
                    !double.IsFinite(baseValue) ||
                    !double.TryParse(arguments[index + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double gain) ||
                    !double.IsFinite(gain))
                { mapOptions = options; return false; }
                index += 2;
            }
            else if (option is "-blendu" or "-blendv" or "-cc" or "-clamp")
            {
                if (index >= arguments.Length ||
                    !(arguments[index].Equals("on", StringComparison.OrdinalIgnoreCase) ||
                      arguments[index].Equals("off", StringComparison.OrdinalIgnoreCase)))
                { mapOptions = options; return false; }
                index++;
            }
            else if (option == "-imfchan")
            {
                if (index >= arguments.Length ||
                    !new[] { "r", "g", "b", "m", "l", "z" }.Contains(arguments[index], StringComparer.OrdinalIgnoreCase))
                { mapOptions = options; return false; }
                index++;
            }
            else if (option == "-texres")
            {
                if (index >= arguments.Length ||
                    !int.TryParse(arguments[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out int resolution) ||
                    resolution <= 0)
                { mapOptions = options; return false; }
                index++;
            }
            else if (option == "-ps-ao-strength")
            {
                if (index >= arguments.Length ||
                    !double.TryParse(arguments[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double strength) ||
                    !double.IsFinite(strength) || strength is < 0 or > 1)
                { mapOptions = options; return false; }
                index++;
            }
            else if (option == "-ps-normal-scale")
            {
                if (index >= arguments.Length ||
                    !double.TryParse(arguments[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double normalScale) ||
                    !double.IsFinite(normalScale) || normalScale < 0)
                { mapOptions = options; return false; }
                index++;
            }
            else if (option == "-ps-alpha-mode")
            {
                if (index >= arguments.Length ||
                    !(arguments[index].Equals("mask", StringComparison.OrdinalIgnoreCase) ||
                      arguments[index].Equals("blend", StringComparison.OrdinalIgnoreCase)))
                { mapOptions = options; return false; }
                index++;
            }
            else if (option == "-ps-alpha-cutoff")
            {
                if (index >= arguments.Length ||
                    !double.TryParse(arguments[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double cutoff) ||
                    !double.IsFinite(cutoff) || cutoff is < 0 or > 1)
                { mapOptions = options; return false; }
                index++;
            }
            else if (option is "-bm" or "-boost")
            {
                if (index >= arguments.Length ||
                    !double.TryParse(arguments[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double scalar) ||
                    !double.IsFinite(scalar) || (option == "-boost" && scalar < 0))
                { mapOptions = options; return false; }
                index++;
            }
            else if (option == "-type")
            {
                if (index >= arguments.Length ||
                    !new[] { "sphere", "cube_side", "cube_top", "cube_bottom", "cube_front", "cube_back", "cube_left", "cube_right" }
                        .Contains(arguments[index], StringComparer.OrdinalIgnoreCase))
                { mapOptions = options; return false; }
                index++;
            }
            else
            {
                mapOptions = options;
                return false;
            }

            options[option] = string.Join(" ", arguments[valueStart..index]);
        }

        texturePath = index >= arguments.Length
            ? string.Empty
            : string.Join(" ", arguments.Skip(index)).Trim().Trim('"');
        mapOptions = options;
        return !string.IsNullOrWhiteSpace(texturePath);
    }

    private sealed class MutableMaterial
    {
        public string Name = "";
        public double[]? Ambient, Diffuse, Specular, Emissive;
        public double Opacity = 1, Shininess, OpticalDensity = 1, Sharpness;
        public double? Roughness, Metallic, HaloDissolveFactor, PortingStudioAlphaCutoff;
        public string? PortingStudioAlphaMode;
        public bool DoubleSided;
        public double[]? TransmissionFilter;
        public int? Illumination;
        public List<MaterialTextureReference> Textures = new();
        public List<string> Unsupported = new();
    }

    private static bool IsTextureProperty(string key)
        => key.StartsWith("map_", StringComparison.OrdinalIgnoreCase)
            || key.Equals("bump", StringComparison.OrdinalIgnoreCase)
            || key.Equals("norm", StringComparison.OrdinalIgnoreCase)
            || key.Equals("disp", StringComparison.OrdinalIgnoreCase)
            || key.Equals("decal", StringComparison.OrdinalIgnoreCase)
            || key.Equals("refl", StringComparison.OrdinalIgnoreCase);

    private static bool TryResolveTexturePath(string root, string sourceDirectory, string texture,
        out string resolved, out string reason)
    {
        resolved = "";
        reason = "";
        try
        {
            string candidate = Path.GetFullPath(Path.Combine(sourceDirectory,
                texture.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
            if (!IsWithin(root, candidate))
            {
                reason = "the resolved path is outside the selected project directory";
                return false;
            }
            if (HasReparsePointBetween(root, candidate))
            {
                reason = "the resolved path contains a symbolic link or reparse point";
                return false;
            }
            resolved = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "the path is invalid";
            return false;
        }
    }

    private static bool HasReparsePointBetween(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        string current = root;
        foreach (string segment in relative.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if ((File.Exists(current) || Directory.Exists(current)) && IsReparsePoint(current))
                return true;
        }
        return false;
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative == "."
            || (!Path.IsPathRooted(relative)
                && relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static bool IsReparsePoint(string path)
        => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void AddWarning(List<string> warnings, string warning)
    {
        if (warnings.Count < MaxWarnings) warnings.Add(warning);
        else if (warnings.Count == MaxWarnings) warnings.Add("Additional warnings were omitted after reaching the safety limit.");
    }

    private static double[]? Vector(string[] parts)
    {
        if (parts.Length < 4) return null;
        var values = new double[3];
        for (int i = 0; i < values.Length; i++)
        {
            if (!double.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                !double.IsFinite(values[i]))
                return null;
        }
        return values;
    }

    private static bool TryScalar(string[] parts, out double value)
    {
        value = 0;
        return parts.Length > 1
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

}
