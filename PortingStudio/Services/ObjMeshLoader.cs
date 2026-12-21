
using System.Globalization;
using System.IO;
using System.Threading;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Media3D;

namespace PortingStudio.Services;

public sealed record ObjMeshPart(
    string MaterialName,
    MeshGeometry3D Mesh);

public sealed record ObjMeshData(
    IReadOnlyList<ObjMeshPart> Parts,
    IReadOnlyDictionary<string, ObjMaterialDefinition> Materials,
    bool HasTextureCoordinates,
    IReadOnlyList<string> Warnings);

public sealed class ObjMeshLoader
{
    private const int MaxVertices = 2_000_000;
    private const int MaxTextureCoordinates = 2_000_000;
    private const int MaxNormals = 2_000_000;
    private const int MaxFaces = 2_000_000;
    private const int MaxFaceVertices = 100_000;
    private const int MaxMaterialLibraries = 256;
    private const int MaxWarnings = 10_000;
    private const long MaxObjBytes = 256L * 1024 * 1024;
    private const int MaxLineLength = 1_000_000;
    private const int MaxLines = 5_000_000;

    private readonly ObjMaterialLoader _materialLoader = new();

    private readonly record struct FaceCorner(
        int VertexIndex,
        int TextureIndex,
        int NormalIndex);

    private readonly record struct VertexKey(
        int VertexIndex,
        int TextureIndex,
        int NormalIndex,
        string SmoothingGroup,
        int FlatFaceId);

    private sealed class MeshBuilder
    {
        public MeshGeometry3D Mesh { get; } = new();

        public Dictionary<VertexKey, int> VertexLookup { get; } = new();

        public List<Vector3D> GeneratedNormalSums { get; } = new();

        public List<bool> HasExplicitNormal { get; } = new();
    }

    public ObjMeshData Load(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException(
                "An OBJ file path is required.",
                nameof(filePath));
        }

        cancellationToken.ThrowIfCancellationRequested();
        string fullObjPath = Path.GetFullPath(filePath);

        if (!File.Exists(fullObjPath))
        {
            throw new FileNotFoundException(
                "OBJ file was not found.",
                fullObjPath);
        }

        if (IsReparsePoint(fullObjPath))
        {
            throw new InvalidDataException(
                "The OBJ file cannot be a symbolic link or reparse point.");
        }

        // Validate and parse the same read-shared file handle so the source cannot
        // grow or be replaced between a separate size check and the preview read.
        using var sourceStream = new FileStream(
            fullObjPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (sourceStream.Length > MaxObjBytes)
            throw new InvalidDataException("OBJ file exceeds the 256 MB preview limit.");
        using var reader = new StreamReader(
            sourceStream, detectEncodingFromByteOrderMarks: true);

        string objDirectory =
            Path.GetDirectoryName(fullObjPath)
            ?? throw new InvalidDataException(
                "The OBJ file directory could not be determined.");

        var vertices = new List<Point3D>();
        var triangulationVertices = new List<(double X, double Y, double Z)>();
        var textureCoordinates = new List<Point>();
        var sourceNormals = new List<Vector3D>();
        var materialLibraries = new List<string>();

        var builders = new Dictionary<string, MeshBuilder>(
            StringComparer.OrdinalIgnoreCase);

        var warnings = new List<string>();

        string currentMaterial = "Default";
        string currentSmoothingGroup = string.Empty;

        bool foundFace = false;

        int faceCount = 0;
        int missingUvFaces = 0;
        int missingNormalFaces = 0;
        int degenerateTrianglesSkipped = 0;
        int vertexColorVertices = 0;
        int invalidFaces = 0;
        int lineNumber = 0;

        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (lineNumber > MaxLines)
                throw new InvalidDataException("OBJ file exceeds the 5,000,000-line preview limit.");
            if (rawLine.Length > MaxLineLength)
                throw new InvalidDataException($"OBJ line {lineNumber} exceeds the 1,000,000-character preview limit.");

            string line = rawLine.Trim();

            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            int commentIndex = line.IndexOf('#');

            if (commentIndex >= 0)
                line = line[..commentIndex].Trim();

            if (line.Length == 0)
                continue;

            string[] parts = Tokenize(line);

            if (parts.Length == 0)
                continue;

            switch (parts[0])
            {
                case "v":
                {
                    if (parts.Length < 4 ||
                        !TryNumber(parts[1], out double x) ||
                        !TryNumber(parts[2], out double y) ||
                        !TryNumber(parts[3], out double z))
                    {
                        AddWarning(
                            warnings,
                            $"Line {lineNumber}: Invalid vertex definition.");
                        break;
                    }

                    if (vertices.Count >= MaxVertices)
                    {
                        throw new InvalidDataException(
                            $"The OBJ exceeds the vertex safety limit of {MaxVertices:N0}.");
                    }

                    vertices.Add(new Point3D(x, y, z));
                    triangulationVertices.Add((x, y, z));
                    // Common OBJ vertex-color extensions append RGB (or RGBA) values
                    // after XYZ. The preview currently consumes position only.
                    if (parts.Length >= 7)
                        vertexColorVertices++;
                    break;
                }

                case "vt":
                {
                    if (parts.Length < 2 ||
                        !TryNumber(parts[1], out double u))
                    {
                        AddWarning(
                            warnings,
                            $"Line {lineNumber}: Invalid texture coordinate.");
                        break;
                    }

                    double v = 0;

                    if (parts.Length >= 3 &&
                        !TryNumber(parts[2], out v))
                    {
                        AddWarning(
                            warnings,
                            $"Line {lineNumber}: Invalid texture coordinate.");
                        break;
                    }

                    if (textureCoordinates.Count >= MaxTextureCoordinates)
                    {
                        throw new InvalidDataException(
                            $"The OBJ exceeds the texture-coordinate safety limit of {MaxTextureCoordinates:N0}.");
                    }

                    textureCoordinates.Add(new Point(u, 1.0 - v));
                    break;
                }

                case "vn":
                {
                    if (parts.Length < 4 ||
                        !TryNumber(parts[1], out double nx) ||
                        !TryNumber(parts[2], out double ny) ||
                        !TryNumber(parts[3], out double nz))
                    {
                        AddWarning(
                            warnings,
                            $"Line {lineNumber}: Invalid vertex normal.");
                        break;
                    }

                    if (sourceNormals.Count >= MaxNormals)
                    {
                        throw new InvalidDataException(
                            $"The OBJ exceeds the normal safety limit of {MaxNormals:N0}.");
                    }

                    var normal = new Vector3D(nx, ny, nz);

                    if (normal.Length > 0.0000001)
                        normal.Normalize();

                    sourceNormals.Add(normal);
                    break;
                }

                case "mtllib":
                {
                    if (parts.Length < 2)
                    {
                        AddWarning(
                            warnings,
                            $"Line {lineNumber}: Empty material library declaration.");
                        break;
                    }

                    foreach (string libraryName in parts.Skip(1))
                    {
                        if (materialLibraries.Count >= MaxMaterialLibraries)
                        {
                            AddWarning(
                                warnings,
                                "Material library safety limit reached.");
                            break;
                        }

                        if (!TryResolveSafeChildPath(
                                objDirectory,
                                libraryName,
                                out string libraryPath))
                        {
                            AddWarning(
                                warnings,
                                $"Line {lineNumber}: Unsafe or invalid material library path: {libraryName}");
                            continue;
                        }

                        materialLibraries.Add(libraryPath);
                    }

                    break;
                }

                case "usemtl":
                {
                    currentMaterial = parts.Length >= 2
                        ? string.Join(" ", parts.Skip(1))
                        : "Default";

                    break;
                }

                case "s":
                {
                    if (parts.Length < 2 ||
                        parts[1].Equals(
                            "off",
                            StringComparison.OrdinalIgnoreCase) ||
                        parts[1] == "0")
                    {
                        currentSmoothingGroup = string.Empty;
                    }
                    else
                    {
                        currentSmoothingGroup =
                            parts[1].Equals(
                                "on",
                                StringComparison.OrdinalIgnoreCase)
                                ? "1"
                                : parts[1];
                    }

                    break;
                }

                case "f":
                {
                    foundFace = true;
                    faceCount++;

                    if (faceCount > MaxFaces)
                    {
                        throw new InvalidDataException(
                            $"The OBJ exceeds the face safety limit of {MaxFaces:N0}.");
                    }

                    if (parts.Length < 4 ||
                        parts.Length - 1 > MaxFaceVertices)
                    {
                        invalidFaces++;

                        AddWarning(
                            warnings,
                            $"Line {lineNumber}: Face has an invalid number of vertices.");

                        break;
                    }

                    var corners = new List<FaceCorner>();

                    bool validFace = true;
                    bool faceHasUvs = true;
                    bool faceHasNormals = true;

                    for (int i = 1; i < parts.Length; i++)
                    {
                        if (!TryParseFaceCorner(
                                parts[i],
                                vertices.Count,
                                textureCoordinates.Count,
                                sourceNormals.Count,
                                out FaceCorner corner))
                        {
                            validFace = false;
                            break;
                        }

                        corners.Add(corner);

                        if (corner.TextureIndex < 0)
                            faceHasUvs = false;

                        if (corner.NormalIndex < 0)
                            faceHasNormals = false;
                    }

                    if (!validFace)
                    {
                        invalidFaces++;

                        AddWarning(
                            warnings,
                            $"Line {lineNumber}: Face contains an invalid vertex, texture-coordinate, or normal reference.");

                        break;
                    }

                    if (!faceHasUvs)
                        missingUvFaces++;

                    if (!faceHasNormals)
                        missingNormalFaces++;

                    if (!builders.TryGetValue(
                            currentMaterial,
                            out MeshBuilder? builder))
                    {
                        builder = new MeshBuilder();
                        builders[currentMaterial] = builder;
                    }

                    int flatFaceId = faceCount;

                    List<(int A, int B, int C)> faceTriangles;
                    if (corners.Count == 3)
                    {
                        faceTriangles = [(0, 1, 2)];
                    }
                    else
                    {
                        string[] triangulationCorners = corners
                            .Select(corner => (corner.VertexIndex + 1).ToString(CultureInfo.InvariantCulture))
                            .ToArray();

                        if (!ObjPreparationService.TryTriangulateFace(
                                triangulationCorners,
                                triangulationVertices,
                                out faceTriangles,
                                out _))
                        {
                            invalidFaces++;
                            AddWarning(
                                warnings,
                                $"Line {lineNumber}: Concave, non-planar, self-intersecting, or degenerate polygon could not be safely triangulated and was skipped.");
                            break;
                        }
                    }

                    foreach ((int A, int B, int C) triangle in faceTriangles)
                    {
                        FaceCorner c0 = corners[triangle.A];
                        FaceCorner c1 = corners[triangle.B];
                        FaceCorner c2 = corners[triangle.C];

                        Point3D p0 = vertices[c0.VertexIndex];
                        Point3D p1 = vertices[c1.VertexIndex];
                        Point3D p2 = vertices[c2.VertexIndex];

                        Vector3D faceNormal = Vector3D.CrossProduct(
                            p1 - p0,
                            p2 - p0);

                        if (faceNormal.Length < 0.0000001)
                        {
                            degenerateTrianglesSkipped++;
                            continue;
                        }

                        int i0 = GetOrCreateVertex(
                            builder,
                            c0,
                            faceNormal,
                            currentSmoothingGroup,
                            flatFaceId,
                            vertices,
                            textureCoordinates,
                            sourceNormals);

                        int i1 = GetOrCreateVertex(
                            builder,
                            c1,
                            faceNormal,
                            currentSmoothingGroup,
                            flatFaceId,
                            vertices,
                            textureCoordinates,
                            sourceNormals);

                        int i2 = GetOrCreateVertex(
                            builder,
                            c2,
                            faceNormal,
                            currentSmoothingGroup,
                            flatFaceId,
                            vertices,
                            textureCoordinates,
                            sourceNormals);

                        builder.Mesh.TriangleIndices.Add(i0);
                        builder.Mesh.TriangleIndices.Add(i1);
                        builder.Mesh.TriangleIndices.Add(i2);
                    }

                    break;
                }
            }
        }

        if (vertices.Count == 0)
        {
            throw new InvalidDataException(
                "The OBJ file contains no valid vertices.");
        }

        Point3D boundsMin = new(
            vertices.Min(p => p.X),
            vertices.Min(p => p.Y),
            vertices.Min(p => p.Z));

        Point3D boundsMax = new(
            vertices.Max(p => p.X),
            vertices.Max(p => p.Y),
            vertices.Max(p => p.Z));

        var partsResult = new List<ObjMeshPart>();

        foreach (var entry in builders)
        {
            MeshBuilder builder = entry.Value;
            MeshGeometry3D mesh = builder.Mesh;

            for (int i = 0; i < mesh.Positions.Count; i++)
            {
                if (!builder.HasExplicitNormal[i])
                {
                    Vector3D normal = builder.GeneratedNormalSums[i];

                    if (normal.Length < 0.0000001)
                    {
                        normal = new Vector3D(0, 1, 0);
                    }
                    else
                    {
                        normal.Normalize();
                    }

                    mesh.Normals[i] = normal;
                }

                if (double.IsNaN(mesh.TextureCoordinates[i].X))
                {
                    mesh.TextureCoordinates[i] = GenerateBoxUv(
                        mesh.Positions[i],
                        mesh.Normals[i],
                        boundsMin,
                        boundsMax);
                }
            }

            if (mesh.TriangleIndices.Count == 0)
                continue;

            mesh.Freeze();

            partsResult.Add(
                new ObjMeshPart(entry.Key, mesh));
        }

        if (partsResult.Count == 0)
        {
            throw new InvalidDataException(
                "No valid triangles could be generated from this OBJ file.");
        }

        Dictionary<string, ObjMaterialDefinition> materials =
            _materialLoader.Load(
                materialLibraries.Distinct(
                    StringComparer.OrdinalIgnoreCase));

        foreach (string libraryPath in materialLibraries.Distinct(
                     StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(libraryPath))
            {
                AddWarning(
                    warnings,
                    $"Missing material library: {libraryPath}");
            }
        }

        foreach (ObjMeshPart part in partsResult)
        {
            if (!materials.TryGetValue(
                    part.MaterialName,
                    out ObjMaterialDefinition? material) ||
                material == null)
            {
                if (!string.Equals(
                        part.MaterialName,
                        "Default",
                        StringComparison.OrdinalIgnoreCase))
                {
                    AddWarning(
                        warnings,
                        $"Material '{part.MaterialName}' was not found.");
                }

                continue;
            }

            if (!string.IsNullOrWhiteSpace(material.DiffuseTexturePath))
            {
                if (!File.Exists(material.DiffuseTexturePath))
                {
                    AddWarning(
                        warnings,
                        $"Texture missing for material '{material.Name}': " +
                        material.DiffuseTexturePath);
                }
                else if (IsReparsePoint(material.DiffuseTexturePath))
                {
                    AddWarning(
                        warnings,
                        $"Texture for material '{material.Name}' is a reparse point.");
                }
            }

            if (material.Opacity < 1.0)
            {
                AddWarning(
                    warnings,
                    $"Material '{material.Name}' uses transparency. " +
                    "The current viewer does not yet reproduce all transparency settings.");
            }
        }

        if (invalidFaces > 0)
        {
            AddWarning(
                warnings,
                $"Skipped {invalidFaces:N0} invalid face(s).");
        }

        if (missingUvFaces > 0)
        {
            AddWarning(
                warnings,
                $"Automatic UV mapping generated for {missingUvFaces:N0} face(s) " +
                "using box projection. Original valid UV coordinates were preserved.");
        }

        if (degenerateTrianglesSkipped > 0)
        {
            AddWarning(
                warnings,
                $"Skipped {degenerateTrianglesSkipped:N0} zero-area triangle(s) while building the preview mesh.");
        }

        if (vertexColorVertices > 0)
        {
            AddWarning(
                warnings,
                $"Detected color data on {vertexColorVertices:N0} OBJ vertex/vertices. Vertex RGB/RGBA extensions are not yet preserved by the preview or preparation pipeline.");
        }

        if (missingNormalFaces > 0)
        {
            AddWarning(
                warnings,
                $"Generated normals for {missingNormalFaces:N0} face(s). " +
                "OBJ smoothing groups were used where available.");
        }

        if (!foundFace)
            AddWarning(warnings, "The OBJ file contains no faces.");

        bool hasCompleteUvs =
            foundFace &&
            partsResult.All(part =>
                part.Mesh.TextureCoordinates.Count ==
                part.Mesh.Positions.Count);

        return new ObjMeshData(
            partsResult,
            materials,
            hasCompleteUvs,
            warnings.Distinct(
                StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static int GetOrCreateVertex(
        MeshBuilder builder,
        FaceCorner corner,
        Vector3D faceNormal,
        string smoothingGroup,
        int flatFaceId,
        List<Point3D> vertices,
        List<Point> textureCoordinates,
        List<Vector3D> sourceNormals)
    {
        bool hasExplicitNormal = corner.NormalIndex >= 0;

        string effectiveSmoothingGroup =
            hasExplicitNormal ? string.Empty : smoothingGroup;

        int effectiveFlatFaceId =
            hasExplicitNormal || !string.IsNullOrEmpty(smoothingGroup)
                ? 0
                : flatFaceId;

        var key = new VertexKey(
            corner.VertexIndex,
            corner.TextureIndex,
            corner.NormalIndex,
            effectiveSmoothingGroup,
            effectiveFlatFaceId);

        if (builder.VertexLookup.TryGetValue(
                key,
                out int existingIndex))
        {
            if (!hasExplicitNormal)
            {
                builder.GeneratedNormalSums[existingIndex] += faceNormal;
            }

            return existingIndex;
        }

        int index = builder.Mesh.Positions.Count;

        builder.VertexLookup.Add(key, index);

        builder.Mesh.Positions.Add(
            vertices[corner.VertexIndex]);

        builder.Mesh.Normals.Add(new Vector3D(0, 1, 0));

        if (corner.TextureIndex >= 0)
        {
            builder.Mesh.TextureCoordinates.Add(
                textureCoordinates[corner.TextureIndex]);
        }
        else
        {
            builder.Mesh.TextureCoordinates.Add(
                new Point(double.NaN, double.NaN));
        }

        if (hasExplicitNormal)
        {
            Vector3D normal = sourceNormals[corner.NormalIndex];

            if (normal.Length < 0.0000001)
                normal = faceNormal;
            else
                normal.Normalize();

            builder.Mesh.Normals[index] = normal;
            builder.HasExplicitNormal.Add(true);
            builder.GeneratedNormalSums.Add(new Vector3D());
        }
        else
        {
            builder.HasExplicitNormal.Add(false);
            builder.GeneratedNormalSums.Add(faceNormal);
        }

        return index;
    }

    private static bool TryParseFaceCorner(
        string corner,
        int vertexCount,
        int textureCoordinateCount,
        int normalCount,
        out FaceCorner result)
    {
        result = new FaceCorner(-1, -1, -1);

        string[] indices = corner.Split('/');

        if (indices.Length is < 1 or > 3)
            return false;

        if (!TryResolveIndex(
                indices[0],
                vertexCount,
                out int vertexIndex))
        {
            return false;
        }

        int textureIndex = -1;
        int normalIndex = -1;

        if (indices.Length >= 2 &&
            !string.IsNullOrWhiteSpace(indices[1]))
        {
            if (!TryResolveIndex(
                    indices[1],
                    textureCoordinateCount,
                    out textureIndex))
            {
                return false;
            }
        }

        if (indices.Length == 3)
        {
            if (string.IsNullOrWhiteSpace(indices[2]) ||
                !TryResolveIndex(
                    indices[2],
                    normalCount,
                    out normalIndex))
            {
                return false;
            }
        }

        result = new FaceCorner(
            vertexIndex,
            textureIndex,
            normalIndex);

        return true;
    }

    private static bool TryResolveIndex(
        string value,
        int itemCount,
        out int resolvedIndex)
    {
        resolvedIndex = -1;

        if (!int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int index) ||
            index == 0)
        {
            return false;
        }

        resolvedIndex = index > 0
            ? index - 1
            : itemCount + index;

        return resolvedIndex >= 0 &&
               resolvedIndex < itemCount;
    }

    private static bool TryResolveSafeChildPath(
        string rootDirectory,
        string relativePath,
        out string fullPath)
    {
        fullPath = string.Empty;

        try
        {
            if (string.IsNullOrWhiteSpace(relativePath) ||
                Path.IsPathRooted(relativePath))
            {
                return false;
            }

            string root = Path.GetFullPath(rootDirectory);

            string candidate = Path.GetFullPath(
                Path.Combine(root, relativePath));

            string relative = Path.GetRelativePath(root, candidate);

            if (relative == "." ||
                relative == ".." ||
                relative.StartsWith(
                    ".." + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal) ||
                Path.IsPathRooted(relative))
            {
                return false;
            }

            string current = root;

            string[] segments = relative.Split(
                new[]
                {
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar
                },
                StringSplitOptions.RemoveEmptyEntries);

            foreach (string segment in segments)
            {
                current = Path.Combine(current, segment);

                if ((File.Exists(current) || Directory.Exists(current)) &&
                    IsReparsePoint(current))
                {
                    return false;
                }
            }

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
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
            return false;
        }
    }

    private static void AddWarning(
        List<string> warnings,
        string message)
    {
        if (warnings.Count < MaxWarnings)
            warnings.Add(message);
    }

    private static Point GenerateBoxUv(
        Point3D point,
        Vector3D normal,
        Point3D boundsMin,
        Point3D boundsMax)
    {
        double ax = Math.Abs(normal.X);
        double ay = Math.Abs(normal.Y);
        double az = Math.Abs(normal.Z);

        if (ax >= ay && ax >= az)
        {
            return new Point(
                Normalize(point.Z, boundsMin.Z, boundsMax.Z),
                1.0 - Normalize(point.Y, boundsMin.Y, boundsMax.Y));
        }

        if (ay >= ax && ay >= az)
        {
            return new Point(
                Normalize(point.X, boundsMin.X, boundsMax.X),
                1.0 - Normalize(point.Z, boundsMin.Z, boundsMax.Z));
        }

        return new Point(
            Normalize(point.X, boundsMin.X, boundsMax.X),
            1.0 - Normalize(point.Y, boundsMin.Y, boundsMax.Y));
    }

    private static double Normalize(
        double value,
        double minimum,
        double maximum)
    {
        double range = maximum - minimum;

        if (range < 0.0000001)
            return 0.5;

        return Math.Clamp(
            (value - minimum) / range,
            0.0,
            1.0);
    }

    private static string[] Tokenize(string line)
    {
        return Regex.Matches(line, "\"([^\"]*)\"|\\S+")
            .Select(match =>
                match.Groups[1].Success
                    ? match.Groups[1].Value
                    : match.Value)
            .ToArray();
    }

    private static bool TryNumber(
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
}
