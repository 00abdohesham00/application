
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;

namespace PortingStudio.Services;

public sealed record ObjMaterialDefinition(
    string Name,
    Color DiffuseColor,
    string? DiffuseTexturePath)
{
    public Color AmbientColor { get; init; } = Colors.Black;
    public Color SpecularColor { get; init; } = Colors.Black;
    public double Shininess { get; init; }
    public double Opacity { get; init; } = 1.0;
    public int IlluminationModel { get; init; }
    public double? HaloDissolveFactor { get; init; }
    public string? AmbientTexturePath { get; init; }
    public string? SpecularTexturePath { get; init; }
    public string? OpacityTexturePath { get; init; }
    public string? BumpTexturePath { get; init; }
    public string? EmissiveTexturePath { get; init; }
    public string? DisplacementTexturePath { get; init; }
    public string? ShininessTexturePath { get; init; }
    public string? RoughnessTexturePath { get; init; }
    public string? MetallicTexturePath { get; init; }
    public string? AmbientOcclusionTexturePath { get; init; }
}

public sealed class ObjMaterialLoader
{
    private const long MaxMaterialFileSize = 16 * 1024 * 1024;
    private const int MaxLineLength = 65_536;
    private const int MaxLinesPerLibrary = 500_000;
    private const int MaxMaterials = 100_000;

    public Dictionary<string, ObjMaterialDefinition> Load(
        IEnumerable<string> materialLibraryPaths,
        string? allowedRootDirectory = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var materials = new Dictionary<string, ObjMaterialDefinition>(
            StringComparer.OrdinalIgnoreCase);

        if (materialLibraryPaths == null)
            return materials;

        foreach (string libraryPath in materialLibraryPaths
                     .Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (materials.Count >= MaxMaterials)
                break;

            try
            {
                LoadLibrary(libraryPath, materials, allowedRootDirectory, cancellationToken);
            }
            catch (IOException)
            {
                // Continue loading other material libraries.
            }
            catch (UnauthorizedAccessException)
            {
                // Continue loading other material libraries.
            }
            catch (ArgumentException)
            {
                // Ignore invalid library paths.
            }
            catch (NotSupportedException)
            {
                // Ignore unsupported paths.
            }
        }

        return materials;
    }

    private static void LoadLibrary(
        string libraryPath,
        Dictionary<string, ObjMaterialDefinition> materials,
        string? allowedRootDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fullLibraryPath = Path.GetFullPath(libraryPath);

        if (!File.Exists(fullLibraryPath))
            return;

        if (IsReparsePoint(fullLibraryPath))
            return;

        var fileInfo = new FileInfo(fullLibraryPath);

        if (fileInfo.Length > MaxMaterialFileSize)
            return;

        string libraryDirectory =
            Path.GetDirectoryName(fullLibraryPath)!;

        ObjMaterialDefinition? current = null;
        int lineCount = 0;

        foreach (string rawLine in File.ReadLines(fullLibraryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineCount++;

            if (lineCount > MaxLinesPerLibrary)
                break;

            if (rawLine.Length > MaxLineLength)
                continue;

            string line = RemoveComment(rawLine).Trim();

            if (line.Length == 0)
                continue;

            int separator = line.IndexOfAny([' ', '\t']);

            string command = separator < 0
                ? line
                : line[..separator];

            string value = separator < 0
                ? string.Empty
                : line[(separator + 1)..].Trim();

            switch (command)
            {
                case "newmtl":
                {
                    SaveCurrentMaterial(current, materials);

                    string name = Unquote(value).Trim();

                    current = string.IsNullOrWhiteSpace(name)
                        ? null
                        : new ObjMaterialDefinition(
                            name,
                            Colors.White,
                            null);

                    break;
                }

                case "Ka":
                    current = UpdateColor(
                        current,
                        value,
                        color => material => material with
                        {
                            AmbientColor = color
                        });
                    break;

                case "Kd":
                    current = UpdateColor(
                        current,
                        value,
                        color => material => material with
                        {
                            DiffuseColor = color
                        });
                    break;

                case "Ks":
                    current = UpdateColor(
                        current,
                        value,
                        color => material => material with
                        {
                            SpecularColor = color
                        });
                    break;

                case "Ns":
                    if (current != null &&
                        TryGetLastNumber(value, out double shininess))
                    {
                        current = current with
                        {
                            Shininess = Math.Clamp(shininess, 0, 1000)
                        };
                    }
                    break;

                case "d":
                    if (current == null)
                        break;

                    string[] dissolveParts = value.Split(
                        (char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (dissolveParts.Length == 2 &&
                        dissolveParts[0].Equals("-halo", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryFloat(dissolveParts[1], out double haloFactor))
                        {
                            current = current with
                            {
                                HaloDissolveFactor = Math.Clamp(haloFactor, 0, 1)
                            };
                        }
                    }
                    else if (TryGetLastNumber(value, out double dissolve))
                    {
                        current = current with
                        {
                            Opacity = Math.Clamp(dissolve, 0, 1)
                        };
                    }
                    break;

                case "Tr":
                    if (current != null &&
                        TryGetLastNumber(value, out double transparency))
                    {
                        current = current with
                        {
                            Opacity = 1.0 -
                                Math.Clamp(transparency, 0, 1)
                        };
                    }
                    break;

                case "illum":
                    if (current != null &&
                        int.TryParse(
                            value,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int illumination))
                    {
                        current = current with
                        {
                            IlluminationModel = Math.Clamp(
                                illumination, 0, 10)
                        };
                    }
                    break;

                case "map_Ka":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { AmbientTexturePath = path });
                    break;
                case "map_Kd":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { DiffuseTexturePath = path });
                    break;
                case "map_Ks":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { SpecularTexturePath = path });
                    break;
                case "map_d":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { OpacityTexturePath = path });
                    break;
                case "map_Bump":
                case "map_bump":
                case "bump":
                case "norm":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { BumpTexturePath = path });
                    break;
                case "map_Ke":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { EmissiveTexturePath = path });
                    break;
                case "disp":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { DisplacementTexturePath = path });
                    break;
                case "map_Ns":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { ShininessTexturePath = path });
                    break;
                case "map_Pr":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { RoughnessTexturePath = path });
                    break;
                case "map_Pm":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { MetallicTexturePath = path });
                    break;
                case "map_AO":
                    current = UpdateTexturePath(current, value, libraryDirectory, allowedRootDirectory,
                        (material, path) => material with { AmbientOcclusionTexturePath = path });
                    break;
            }
        }

        SaveCurrentMaterial(current, materials);
    }

    private static ObjMaterialDefinition? UpdateTexturePath(
        ObjMaterialDefinition? current,
        string value,
        string libraryDirectory,
        string? allowedRootDirectory,
        Func<ObjMaterialDefinition, string, ObjMaterialDefinition> update)
    {
        if (current is null)
            return null;
        string? textureName = ExtractTextureFilename(value);
        if (string.IsNullOrWhiteSpace(textureName))
            return current;
        string? texturePath = ResolveTexturePath(libraryDirectory, textureName, allowedRootDirectory);
        return texturePath is null ? current : update(current, texturePath);
    }

    private static void SaveCurrentMaterial(
        ObjMaterialDefinition? material,
        Dictionary<string, ObjMaterialDefinition> materials)
    {
        if (material == null ||
            string.IsNullOrWhiteSpace(material.Name))
        {
            return;
        }

        if (materials.Count >= MaxMaterials &&
            !materials.ContainsKey(material.Name))
        {
            return;
        }

        materials[material.Name] = material;
    }

    private static ObjMaterialDefinition? UpdateColor(
        ObjMaterialDefinition? current,
        string value,
        Func<Color, Func<ObjMaterialDefinition, ObjMaterialDefinition>> update)
    {
        if (current == null)
            return null;

        string[] values = value.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);

        if (values.Length < 3 ||
            !TryFloat(values[0], out double r) ||
            !TryFloat(values[1], out double g) ||
            !TryFloat(values[2], out double b))
        {
            return current;
        }

        Color color = Color.FromRgb(
            ToByte(r),
            ToByte(g),
            ToByte(b));

        return update(color)(current);
    }

    private static string RemoveComment(string line)
    {
        bool insideQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                insideQuotes = !insideQuotes;
            }
            else if (line[i] == '#' && !insideQuotes)
            {
                return line[..i];
            }
        }

        return line;
    }

    private static string Unquote(string value)
    {
        value = value.Trim();

        if (value.Length >= 2 &&
            value[0] == '"' &&
            value[^1] == '"')
        {
            return value[1..^1];
        }

        return value;
    }

    private static string? ExtractTextureFilename(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        List<string> tokens = Tokenize(value);
        if (tokens.Count == 0)
            return null;

        int index = 0;
        while (index < tokens.Count && tokens[index].StartsWith("-", StringComparison.Ordinal))
        {
            string option = tokens[index++].ToLowerInvariant();

            if (option is "-o" or "-s" or "-t")
            {
                int consumed = 0;
                while (index < tokens.Count && consumed < 3 &&
                       TryFloat(tokens[index], out _))
                {
                    index++;
                    consumed++;
                }

                if (consumed == 0)
                    return null;
                continue;
            }

            if (option == "-mm")
            {
                if (index + 1 >= tokens.Count ||
                    !TryFloat(tokens[index], out _) ||
                    !TryFloat(tokens[index + 1], out _))
                    return null;

                index += 2;
                continue;
            }

            if (option is "-bm" or "-boost" or "-texres")
            {
                if (index >= tokens.Count || !TryFloat(tokens[index], out _))
                    return null;

                index++;
                continue;
            }

            if (option is "-blendu" or "-blendv" or "-cc" or "-clamp")
            {
                if (index >= tokens.Count ||
                    !(tokens[index].Equals("on", StringComparison.OrdinalIgnoreCase) ||
                      tokens[index].Equals("off", StringComparison.OrdinalIgnoreCase)))
                    return null;

                index++;
                continue;
            }

            if (option == "-imfchan")
            {
                if (index >= tokens.Count ||
                    !new[] { "r", "g", "b", "m", "l", "z" }.Contains(
                        tokens[index], StringComparer.OrdinalIgnoreCase))
                    return null;

                index++;
                continue;
            }

            if (option == "-type")
            {
                if (index >= tokens.Count || tokens[index].StartsWith("-", StringComparison.Ordinal))
                    return null;

                index++;
                continue;
            }

            // Unknown switches cannot be safely skipped: doing so can mistake
            // an option argument or the map itself for a filename.
            return null;
        }

        if (index >= tokens.Count)
            return null;

        string filename = string.Join(" ", tokens.Skip(index)).Trim();
        return string.IsNullOrWhiteSpace(filename) ? null : filename;
    }

    private static List<string> Tokenize(string value)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();

        bool insideQuotes = false;

        foreach (char character in value)
        {
            if (character == '"')
            {
                insideQuotes = !insideQuotes;
                continue;
            }

            if (char.IsWhiteSpace(character) && !insideQuotes)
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

        if (insideQuotes)
            return new List<string>();

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }

    private static string? ResolveTexturePath(
        string libraryDirectory,
        string textureName,
        string? allowedRootDirectory)
    {
        try
        {
            string normalizedName = textureName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);

            if (Path.IsPathRooted(normalizedName))
                return null;

            string fullPath = Path.GetFullPath(
                Path.Combine(libraryDirectory, normalizedName));
            string baseDirectory = Path.GetFullPath(allowedRootDirectory ?? libraryDirectory);
            string relativePath = Path.GetRelativePath(baseDirectory, fullPath);

            if (Path.IsPathRooted(relativePath) ||
                relativePath == ".." ||
                relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }

            if (HasReparsePointInPath(fullPath))
                return null;

            return fullPath;
        }
        catch (Exception ex) when (
            ex is ArgumentException ||
            ex is IOException ||
            ex is NotSupportedException ||
            ex is UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);

        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;

        string relative = fullPath[root.Length..];

        string[] segments = relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries);

        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);

            if (File.Exists(current) || Directory.Exists(current))
            {
                if (IsReparsePoint(current))
                    return true;
            }
        }

        return false;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) &
                    FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static bool TryGetLastNumber(
        string value,
        out double result)
    {
        result = 0;

        string[] tokens = value.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);

        for (int i = tokens.Length - 1; i >= 0; i--)
        {
            if (TryFloat(tokens[i], out result))
                return true;
        }

        return false;
    }

    private static bool TryFloat(
        string value,
        out double result)
    {
        return double.TryParse(
            value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out result) &&
            double.IsFinite(result);
    }

    private static byte ToByte(double value)
    {
        return (byte)Math.Round(
            Math.Clamp(value, 0, 1) * 255);
    }
}
