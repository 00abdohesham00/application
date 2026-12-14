using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PortingStudio.Services;

public sealed record MaterialTextureReference(string Property, string RelativePath, bool Exists, string? ResolvedPath, string? MapOptions = null);
public sealed record ConvertedMaterialDescription(string Name, double[]? Ambient, double[]? Diffuse, double[]? Specular, double[]? Emissive, double Opacity, double Shininess, double? OpticalDensity, int? IlluminationModel, IReadOnlyList<MaterialTextureReference> Textures, IReadOnlyList<string> UnsupportedProperties, double? Roughness = null, double? Metallic = null, double[]? TransmissionFilter = null, double? Sharpness = null, bool HaloOpacity = false, IReadOnlyList<string>? UnsupportedPropertyLines = null);
public sealed record MaterialConversionResult(string SourcePath, string OutputPath, int Materials, int TextureReferences, int UnsupportedProperties, IReadOnlyList<string> Warnings);

/// <summary>Converts Wavefront MTL into a documented, engine-neutral JSON material manifest. It is not an Xbox 360 shader/material binary.</summary>
public sealed class MtlMaterialConversionService
{
    private const long MaximumMtlBytes = 32L * 1024 * 1024;
    private const int MaximumLineLength = 1_000_000;
    private const int MaximumLines = 1_000_000;
    private const int MaximumMaterials = 100_000;
    private const int MaximumTextureReferences = 200_000;
    private const int MaximumWarnings = 10_000;
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    { "newmtl", "Ka", "Kd", "Ks", "Ke", "Tf", "Ns", "Ni", "d", "Tr", "illum", "Pr", "Pm", "sharpness", "map_Ka", "map_Kd", "map_Ks", "map_Ke", "map_d", "map_Ns", "map_Pr", "map_Pm", "map_ORM", "bump", "map_Bump", "norm", "disp", "decal", "refl" };

    public MaterialConversionResult Convert(string mtlPath, string outputJsonPath) =>
        Convert(mtlPath, outputJsonPath, Path.GetDirectoryName(Path.GetFullPath(mtlPath))!);

    public MaterialConversionResult Convert(
        string mtlPath,
        string outputJsonPath,
        string assetRoot,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(mtlPath)) throw new FileNotFoundException("MTL file not found.", mtlPath);
        if (string.IsNullOrWhiteSpace(assetRoot)) throw new ArgumentException("Asset root is required.", nameof(assetRoot));
        string source = Path.GetFullPath(mtlPath), output = Path.GetFullPath(outputJsonPath);
        string normalizedAssetRoot = Path.GetFullPath(assetRoot);
        if (!Directory.Exists(normalizedAssetRoot))
            throw new DirectoryNotFoundException($"Asset root does not exist: {normalizedAssetRoot}");
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(source, output, pathComparison))
            throw new IOException("Material manifest cannot overwrite its MTL source.");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("Choose a new output file; existing files and directories are not overwritten.");
        if (HasReparsePointInPath(source) || HasReparsePointInPath(normalizedAssetRoot))
            throw new IOException("MTL source and asset root cannot pass through symbolic links or reparse points.");
        if (HasReparsePointInPath(output))
            throw new IOException("Material manifest output cannot pass through symbolic links or reparse points.");
        var materials = new List<MutableMaterial>(); MutableMaterial? current = null;
        var warnings = new List<string>();
        int omittedWarnings = 0;
        var materialNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int lineNumber = 0;
        int textureReferenceCount = 0;
        // Keep one read handle open for the entire parse. FileShare.Read prevents
        // concurrent writers/deleters from changing the source after its size check.
        using var sourceStream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (sourceStream.Length > MaximumMtlBytes)
            throw new InvalidDataException("MTL file exceeds the 32 MB conversion limit.");
        using var sourceReader = new StreamReader(sourceStream, detectEncodingFromByteOrderMarks: true);
        string? raw;
        while ((raw = sourceReader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++lineNumber > MaximumLines)
                throw new InvalidDataException("MTL file exceeds the 1,000,000-line conversion limit.");
            if (raw.Length > MaximumLineLength)
                throw new InvalidDataException($"MTL line {lineNumber} exceeds the 1,000,000-character conversion limit.");

            string line = StripComment(raw).Trim(); if (line.Length == 0) continue;
            string[] parts = Tokenize(line);
            string key = parts[0];
            if (key.Equals("newmtl", StringComparison.OrdinalIgnoreCase))
            {
                if (parts.Length < 2) { AddWarning(warnings, ref omittedWarnings, "An empty newmtl declaration was ignored."); current = null; continue; }
                if (materials.Count >= MaximumMaterials)
                    throw new InvalidDataException("MTL exceeds the 100,000-material conversion limit.");
                string materialName = string.Join(" ", parts.Skip(1));
                if (!materialNames.Add(materialName))
                    AddWarning(warnings, ref omittedWarnings, $"Material name '{materialName}' is declared more than once; duplicate entries are preserved in source order.");
                current = new MutableMaterial { Name = materialName }; materials.Add(current); continue;
            }
            if (current == null) { AddWarning(warnings, ref omittedWarnings, $"Property '{key}' occurs before the first newmtl declaration."); continue; }
            if (!Known.Contains(key))
            {
                current.Unsupported.Add(key);
                current.UnsupportedLines.Add(line);
                continue;
            }

            string normalizedKey = key.ToLowerInvariant();
            if (normalizedKey is "ka" or "kd" or "ks" or "ke" or "tf" or "ns" or "ni" or "d" or "tr" or "illum" or "pr" or "pm" or "sharpness")
            {
                if (!current.SeenProperties.Add(normalizedKey))
                    AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' declares '{key}' more than once; the last valid value is retained.");
                if ((normalizedKey == "d" && current.SeenProperties.Contains("tr")) ||
                    (normalizedKey == "tr" && current.SeenProperties.Contains("d")))
                    AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' declares both d and Tr opacity values; source order determines the final opacity.");
            }

            switch (normalizedKey)
            {
                case "ka":
                    double[]? ambient = Vector(parts);
                    if (ambient == null)
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Ka vector.");
                    else
                        current.Ambient = ambient;
                    break;
                case "kd":
                    double[]? diffuse = Vector(parts);
                    if (diffuse == null)
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Kd vector.");
                    else
                        current.Diffuse = diffuse;
                    break;
                case "ks":
                    double[]? specular = Vector(parts);
                    if (specular == null)
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Ks vector.");
                    else
                        current.Specular = specular;
                    break;
                case "ke":
                    double[]? emissive = Vector(parts);
                    if (emissive == null)
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Ke vector.");
                    else
                        current.Emissive = emissive;
                    break;
                case "tf":
                    double[]? transmissionFilter = Vector(parts);
                    if (transmissionFilter == null)
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Tf transmission-filter vector.");
                    else
                        current.TransmissionFilter = transmissionFilter;
                    break;
                case "sharpness":
                    if (TryScalar(parts, out double sharpness) && sharpness >= 0 && sharpness <= 1000)
                        current.Sharpness = sharpness;
                    else
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid sharpness value; expected a finite number from 0 to 1000.");
                    break;
                case "ns":
                    if (TryScalar(parts, out double shininess) && shininess >= 0)
                        current.Shininess = shininess;
                    else
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid or negative Ns shininess value.");
                    break;
                case "ni":
                    double? opticalDensity = NullableScalar(parts);
                    if (opticalDensity == null || opticalDensity <= 0)
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid or non-positive Ni optical-density value.");
                    else
                        current.OpticalDensity = opticalDensity;
                    break;
                case "d":
                    if (TryOpacityScalar(parts, out double dissolve, out bool haloOpacity))
                    {
                        if (dissolve < 0 || dissolve > 1)
                            AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has d opacity outside [0, 1]; the value was clamped.");
                        current.Opacity = Math.Clamp(dissolve, 0, 1);
                        current.HaloOpacity = haloOpacity;
                    }
                    else AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid d opacity value; expected 'd factor' or 'd -halo factor'.");
                    break;
                case "tr":
                    if (TryScalar(parts, out double transparency))
                    {
                        if (transparency < 0 || transparency > 1)
                            AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has Tr transparency outside [0, 1]; the value was clamped.");
                        current.Opacity = 1 - Math.Clamp(transparency, 0, 1);
                    }
                    else AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Tr transparency value.");
                    break;
                case "illum":
                    if (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int illum) && illum is >= 0 and <= 10)
                        current.Illumination = illum;
                    else
                        AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid illum model; expected an integer from 0 to 10."); 
                    break;
                case "pr":
                    if (TryScalar(parts, out double roughness))
                    {
                        if (roughness < 0 || roughness > 1)
                            AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has Pr roughness outside [0, 1]; the value was clamped.");
                        current.Roughness = Math.Clamp(roughness, 0, 1);
                    }
                    else AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Pr roughness value.");
                    break;
                case "pm":
                    if (TryScalar(parts, out double metallic))
                    {
                        if (metallic < 0 || metallic > 1)
                            AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has Pm metallic value outside [0, 1]; the value was clamped.");
                        current.Metallic = Math.Clamp(metallic, 0, 1);
                    }
                    else AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid Pm metallic value.");
                    break;
                default:
                    if (key.StartsWith("map_", StringComparison.OrdinalIgnoreCase) || key.Equals("bump", StringComparison.OrdinalIgnoreCase) || key.Equals("norm", StringComparison.OrdinalIgnoreCase) || key.Equals("disp", StringComparison.OrdinalIgnoreCase) || key.Equals("decal", StringComparison.OrdinalIgnoreCase) || key.Equals("refl", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!TryParseMapReference(parts, out string texture, out string? mapOptions, out string? mapError))
                        {
                            AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' has an invalid or unsupported '{key}' map declaration: {mapError}");
                            break;
                        }

                        string? resolved = TryResolveTexturePath(source, texture, normalizedAssetRoot);
                        bool exists = resolved != null && File.Exists(resolved);
                        current.Textures.Add(new(key, texture, exists, exists ? resolved : null, mapOptions));
                        if (++textureReferenceCount > MaximumTextureReferences)
                            throw new InvalidDataException("MTL exceeds the 200,000 texture-reference conversion limit.");
                        if (resolved == null)
                            AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' references texture '{texture}' outside the project asset root or with an invalid path; it was not resolved.");
                        else if (!exists)
                            AddWarning(warnings, ref omittedWarnings, $"Material '{current.Name}' references missing texture '{texture}'.");
                    }
                    break;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        var descriptions = materials.Select(m => new ConvertedMaterialDescription(m.Name,m.Ambient,m.Diffuse,m.Specular,m.Emissive,m.Opacity,m.Shininess,m.OpticalDensity,m.Illumination,m.Textures,m.Unsupported,m.Roughness,m.Metallic,m.TransmissionFilter,m.Sharpness,m.HaloOpacity,m.UnsupportedLines)).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        if (HasReparsePointInPath(output))
            throw new IOException("Material manifest output path contains a symbolic link or reparse point.");
        var document = new { Schema = "PortingStudio.MaterialManifest.v1", Source = Path.GetFileName(source), Target = "Engine-neutral intermediate description; no Xbox 360 shader bytecode generated.", Materials = descriptions };
        string serialized = JsonSerializer.Serialize(document,
            new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        string temporaryOutput = Path.Combine(
            Path.GetDirectoryName(output)!,
            $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            // Create the temporary file exclusively so an existing path cannot be
            // followed or truncated, then publish it with a non-overwriting move.
            using (var outputStream = new FileStream(
                temporaryOutput, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(outputStream, new System.Text.UTF8Encoding(false)))
            {
                writer.Write(serialized);
                writer.Flush();
                outputStream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (HasReparsePointInPath(temporaryOutput) || File.Exists(output) || Directory.Exists(output))
                throw new IOException("Material manifest output path changed or already exists.");
            File.Move(temporaryOutput, output);
        }
        finally
        {
            if (File.Exists(temporaryOutput))
                File.Delete(temporaryOutput);
        }

        if (omittedWarnings > 0)
            warnings.Add($"Additional material-conversion warnings omitted: {omittedWarnings:N0}.");
        return new(source, output, descriptions.Count, descriptions.Sum(m=>m.Textures.Count), descriptions.Sum(m=>m.UnsupportedProperties.Count), warnings);
    }

    private static void AddWarning(List<string> warnings, ref int omittedWarnings, string message)
    {
        if (warnings.Count < MaximumWarnings)
            warnings.Add(message);
        else
            omittedWarnings++;
    }

    private static string StripComment(string line)
    {
        bool insideQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"' && !IsEscaped(line, i))
                insideQuotes = !insideQuotes;
            else if (line[i] == '#' && !insideQuotes)
                return line[..i];
        }

        return line;
    }

    private static bool IsEscaped(string value, int index)
    {
        int backslashes = 0;
        for (int i = index - 1; i >= 0 && value[i] == '\\'; i--)
            backslashes++;
        return (backslashes & 1) != 0;
    }

    private static string[] Tokenize(string line)
    {
        var tokens = new List<string>();
        var token = new System.Text.StringBuilder();
        bool inQuotes = false;
        bool tokenStarted = false;

        for (int i = 0; i < line.Length; i++)
        {
            char current = line[i];
            if (current == '"' && !IsEscaped(line, i))
            {
                inQuotes = !inQuotes;
                tokenStarted = true;
                continue;
            }

            if (current == '"' && inQuotes && IsEscaped(line, i))
            {
                token.Length--;
                token.Append('"');
                tokenStarted = true;
                continue;
            }

            if (char.IsWhiteSpace(current) && !inQuotes)
            {
                if (tokenStarted)
                {
                    tokens.Add(token.ToString());
                    token.Clear();
                    tokenStarted = false;
                }
                continue;
            }

            token.Append(current);
            tokenStarted = true;
        }

        if (inQuotes)
            throw new InvalidDataException("An MTL line contains an unterminated quoted value.");

        if (tokenStarted)
            tokens.Add(token.ToString());

        return tokens.ToArray();
    }

    private static bool TryParseMapReference(
        string[] parts,
        out string texturePath,
        out string? mapOptions,
        out string? error)
    {
        texturePath = string.Empty;
        mapOptions = null;
        error = null;
        int index = 1;

        while (index < parts.Length && parts[index].StartsWith("-", StringComparison.Ordinal))
        {
            string option = parts[index].ToLowerInvariant();
            index++;

            int fixedArguments = option switch
            {
                "-mm" => 2,
                "-turb" => 3,
                "-bm" or "-boost" or "-texres" or "-clamp" or "-blendu" or
                "-blendv" or "-cc" or "-imfchan" or "-type" => 1,
                "-halo" => 0,
                "-o" or "-s" or "-t" => -1,
                _ => -2
            };

            if (fixedArguments == -2)
            {
                error = $"unknown map option '{option}'";
                return false;
            }

            if (fixedArguments == -1)
            {
                int consumed = 0;
                while (index < parts.Length && consumed < 3 &&
                       double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
                       double.IsFinite(value))
                {
                    index++;
                    consumed++;
                }

                if (consumed == 0)
                {
                    error = $"map option '{option}' requires one to three finite numeric values";
                    return false;
                }
            }
            else
            {
                if (parts.Length - index < fixedArguments)
                {
                    error = $"map option '{option}' is missing {fixedArguments} argument(s)";
                    return false;
                }

                ReadOnlySpan<string> optionArguments = parts.AsSpan(index, fixedArguments);
                if (!ValidMapOptionArguments(option, optionArguments))
                {
                    error = $"map option '{option}' has invalid argument values";
                    return false;
                }

                index += fixedArguments;
            }
        }

        if (index >= parts.Length)
        {
            error = "texture filename is missing";
            return false;
        }

        texturePath = string.Join(" ", parts.Skip(index)).Trim();
        if (texturePath.Length == 0)
        {
            error = "texture filename is empty";
            return false;
        }

        mapOptions = index > 1 ? string.Join(" ", parts.Skip(1).Take(index - 1)) : null;
        return true;
    }

    private static bool ValidMapOptionArguments(string option, ReadOnlySpan<string> arguments)
    {
        static bool FiniteNumber(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
            double.IsFinite(number);

        static bool OnOff(string value) =>
            value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("off", StringComparison.OrdinalIgnoreCase);

        return option switch
        {
            "-mm" or "-turb" => arguments.ToArray().All(FiniteNumber),
            "-bm" or "-boost" => FiniteNumber(arguments[0]),
            "-texres" => int.TryParse(arguments[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int resolution) && resolution > 0,
            "-clamp" or "-blendu" or "-blendv" or "-cc" => OnOff(arguments[0]),
            "-imfchan" => new[] { "r", "g", "b", "m", "l", "z" }.Contains(arguments[0], StringComparer.OrdinalIgnoreCase),
            "-type" => new[] { "sphere", "cube_top", "cube_bottom", "cube_front", "cube_back", "cube_left", "cube_right" }
                .Contains(arguments[0], StringComparer.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static string? TryResolveTexturePath(string sourceMtlPath, string texturePath, string assetRoot)
    {
        if (string.IsNullOrWhiteSpace(texturePath))
            return null;

        // Texture dependencies may use relative paths across project folders,
        // but must remain inside the caller-supplied project asset root.
        string normalized = texturePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized))
            return null;

        try
        {
            string candidate = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceMtlPath)!, normalized));
            string relative = Path.GetRelativePath(assetRoot, candidate);
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (Path.IsPathRooted(relative) ||
                relative.Equals("..", comparison) ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, comparison) ||
                relative.StartsWith(".." + Path.AltDirectorySeparatorChar, comparison) ||
                HasReparsePointInPath(candidate))
                return null;

            return candidate;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or
            NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool HasReparsePointInPath(string path)
    {
        string current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) ||
                string.Equals(parent, current, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
                break;

            current = parent;
        }

        return false;
    }

    private sealed class MutableMaterial { public string Name=""; public double[]? Ambient,Diffuse,Specular,Emissive; public double Opacity=1,Shininess; public double? OpticalDensity,Roughness,Metallic,Sharpness; public double[]? TransmissionFilter; public bool HaloOpacity; public int? Illumination; public HashSet<string> SeenProperties=new(StringComparer.OrdinalIgnoreCase); public List<MaterialTextureReference> Textures=new(); public List<string> Unsupported=new(); public List<string> UnsupportedLines=new(); }
    private static double[]? Vector(string[] p)
    {
        if (p.Length != 4 ||
            !TryNumber(p[1], out double x) ||
            !TryNumber(p[2], out double y) ||
            !TryNumber(p[3], out double z))
            return null;
        return new[] { x, y, z };
    }
    private static bool TryNumber(string text, out double value)
    {
        value = 0;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            double.IsFinite(value);
    }
    private static double? NullableScalar(string[] p)=>p.Length==2&&double.TryParse(p[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double d)&&double.IsFinite(d)?d:null;
    private static bool TryOpacityScalar(string[] parts, out double value, out bool haloOpacity)
    {
        haloOpacity = parts.Length == 3 &&
            parts[1].Equals("-halo", StringComparison.OrdinalIgnoreCase);
        if (haloOpacity)
            return TryNumber(parts[2], out value);

        return TryScalar(parts, out value);
    }

    private static bool TryScalar(string[] p, out double value)
    {
        value = 0;
        return p.Length == 2 &&
            double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            double.IsFinite(value);
    }
    
}
