
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media.Media3D;

namespace PortingStudio.Services;

public readonly record struct MeshTangent(Vector3D Direction, double Handedness);

public sealed record ObjMeshPart(
    string MaterialName,
    MeshGeometry3D Mesh,
    IReadOnlyList<int>? SourcePositionIndices = null,
    IReadOnlyList<MeshTangent>? Tangents = null);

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
    private const int MaxTriangles = 10_000_000;
    private const int MaxLines = 4_000_000;
    private const int MaxFaceVertices = 256;
    private const int MaxMaterialLibraries = 256;
    private const int MaxWarnings = 10_000;
    private const long MaxObjFileSize = 512L * 1024 * 1024;
    private const int MaxLineLength = 8 * 1024 * 1024;

    private readonly ObjMaterialLoader _materialLoader = new();

    internal readonly record struct FaceCorner(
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

        public List<int> SourcePositionIndices { get; } = new();
    }

    public ObjMeshData Load(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException(
                "An OBJ file path is required.",
                nameof(filePath));
        }

        string fullObjPath = Path.GetFullPath(filePath);

        if (!File.Exists(fullObjPath))
        {
            throw new FileNotFoundException(
                "OBJ file was not found.",
                fullObjPath);
        }

        FileSystemPathSafety.RejectReparsePoints(fullObjPath, "OBJ source");

        var objInfo = new FileInfo(fullObjPath);
        if (objInfo.Length > MaxObjFileSize)
        {
            throw new InvalidDataException(
                $"The OBJ exceeds the file-size safety limit of {MaxObjFileSize / (1024 * 1024)} MiB.");
        }

        string objDirectory =
            Path.GetDirectoryName(fullObjPath)
            ?? throw new InvalidDataException(
                "The OBJ file directory could not be determined.");

        var vertices = new List<Point3D>();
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
        int totalTriangles = 0;
        int missingUvFaces = 0;
        int missingNormalFaces = 0;
        int invalidFaces = 0;
        int lineNumber = 0;

        foreach (string rawLine in File.ReadLines(fullObjPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (lineNumber > MaxLines)
            {
                throw new InvalidDataException(
                    $"The OBJ exceeds the line-count safety limit of {MaxLines:N0}.");
            }

            if (rawLine.Length > MaxLineLength)
            {
                AddWarning(
                    warnings,
                    $"Line {lineNumber}: Line exceeds the {MaxLineLength:N0}-character safety limit and was skipped.");
                continue;
            }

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

                    // Wavefront OBJ permits v x y z w and implementations may
                    // append RGB vertex colors after the weight. Plain RGB(A)
                    // extensions without a weight keep their xyz coordinates.
                    if (parts.Length is 5 or 8)
                    {
                        if (!TryNumber(parts[4], out double weight) || weight == 0)
                        {
                            AddWarning(warnings, $"Line {lineNumber}: Invalid homogeneous vertex weight.");
                            break;
                        }

                        x /= weight;
                        y /= weight;
                        z /= weight;
                        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                        {
                            AddWarning(warnings, $"Line {lineNumber}: Homogeneous vertex conversion produced non-finite coordinates.");
                            break;
                        }
                    }

                    if (vertices.Count >= MaxVertices)
                    {
                        throw new InvalidDataException(
                            $"The OBJ exceeds the vertex safety limit of {MaxVertices:N0}.");
                    }

                    vertices.Add(new Point3D(x, y, z));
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

                    // Normalize by component scaling rather than Vector3D.Length:
                    // squaring very large values can overflow, while squaring very
                    // small values can underflow to zero even for valid directions.
                    if (nx != 0 || ny != 0 || nz != 0)
                        normal = NormalizeVector(normal);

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

                    if (!TryTriangulatePolygon(corners, vertices, out List<(FaceCorner A, FaceCorner B, FaceCorner C)> triangles))
                    {
                        invalidFaces++;
                        AddWarning(warnings,
                            $"Line {lineNumber}: Polygon could not be triangulated safely and was skipped.");
                        break;
                    }

                    if (totalTriangles > MaxTriangles - triangles.Count)
                        throw new InvalidDataException(
                            $"The OBJ exceeds the generated-triangle safety limit of {MaxTriangles:N0}.");
                    totalTriangles += triangles.Count;

                    int flatFaceId = faceCount;

                    foreach ((FaceCorner c0, FaceCorner c1, FaceCorner c2) in triangles)
                    {
                        Point3D p0 = vertices[c0.VertexIndex];
                        Point3D p1 = vertices[c1.VertexIndex];
                        Point3D p2 = vertices[c2.VertexIndex];

                        if (!TryComputeUnitFaceNormal(p0, p1, p2, out Vector3D faceNormal))
                            continue;

                        int i0 = GetOrCreateVertex(builder, c0, faceNormal,
                            currentSmoothingGroup, flatFaceId, vertices,
                            textureCoordinates, sourceNormals);
                        int i1 = GetOrCreateVertex(builder, c1, faceNormal,
                            currentSmoothingGroup, flatFaceId, vertices,
                            textureCoordinates, sourceNormals);
                        int i2 = GetOrCreateVertex(builder, c2, faceNormal,
                            currentSmoothingGroup, flatFaceId, vertices,
                            textureCoordinates, sourceNormals);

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
            cancellationToken.ThrowIfCancellationRequested();
            MeshBuilder builder = entry.Value;
            MeshGeometry3D mesh = builder.Mesh;

            for (int i = 0; i < mesh.Positions.Count; i++)
            {
                if ((i & 1023) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (!builder.HasExplicitNormal[i])
                {
                    Vector3D normal = builder.GeneratedNormalSums[i];

                    normal = NormalizeVector(normal);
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

            IReadOnlyList<MeshTangent> tangents = BuildTangents(mesh, cancellationToken);
            mesh.Freeze();

            partsResult.Add(
                new ObjMeshPart(entry.Key, mesh, builder.SourcePositionIndices.ToArray(), tangents));
        }

        if (partsResult.Count == 0)
        {
            throw new InvalidDataException(
                "No valid triangles could be generated from this OBJ file.");
        }

        Dictionary<string, ObjMaterialDefinition> materials =
            _materialLoader.Load(
                materialLibraries.Distinct(
                    StringComparer.OrdinalIgnoreCase),
                objDirectory,
                cancellationToken);

        foreach (string libraryPath in materialLibraries.Distinct(
                     StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(libraryPath))
            {
                AddWarning(
                    warnings,
                    $"Missing material library: {libraryPath}");
            }
        }

        foreach (ObjMeshPart part in partsResult)
        {
            cancellationToken.ThrowIfCancellationRequested();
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


    private static IReadOnlyList<MeshTangent> BuildTangents(
        MeshGeometry3D mesh,
        CancellationToken cancellationToken)
    {
        int vertexCount = mesh.Positions.Count;
        var tangentSums = new Vector3D[vertexCount];
        var bitangentSums = new Vector3D[vertexCount];

        for (int i = 0; i + 2 < mesh.TriangleIndices.Count; i += 3)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            int i0 = mesh.TriangleIndices[i];
            int i1 = mesh.TriangleIndices[i + 1];
            int i2 = mesh.TriangleIndices[i + 2];

            Point3D p0 = mesh.Positions[i0];
            Point3D p1 = mesh.Positions[i1];
            Point3D p2 = mesh.Positions[i2];
            Point uv0 = mesh.TextureCoordinates[i0];
            Point uv1 = mesh.TextureCoordinates[i1];
            Point uv2 = mesh.TextureCoordinates[i2];

            Vector3D edge1 = p1 - p0;
            Vector3D edge2 = p2 - p0;
            double du1 = uv1.X - uv0.X;
            double dv1 = uv1.Y - uv0.Y;
            double du2 = uv2.X - uv0.X;
            double dv2 = uv2.Y - uv0.Y;
            double determinant = du1 * dv2 - du2 * dv1;

            if (!double.IsFinite(determinant) || Math.Abs(determinant) < 1e-20)
                continue;

            double reciprocal = 1.0 / determinant;
            Vector3D tangent = (edge1 * dv2 - edge2 * dv1) * reciprocal;
            Vector3D bitangent = (edge2 * du1 - edge1 * du2) * reciprocal;
            if (!IsFinite(tangent) || !IsFinite(bitangent))
                continue;

            tangentSums[i0] += tangent;
            tangentSums[i1] += tangent;
            tangentSums[i2] += tangent;
            bitangentSums[i0] += bitangent;
            bitangentSums[i1] += bitangent;
            bitangentSums[i2] += bitangent;
        }

        var result = new MeshTangent[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            Vector3D normal = mesh.Normals[i];
            if (!IsFinite(normal) || normal.LengthSquared < 1e-30)
                normal = new Vector3D(0, 0, 1);
            else
                normal.Normalize();

            Vector3D tangent = tangentSums[i] - normal * Vector3D.DotProduct(normal, tangentSums[i]);
            if (!IsFinite(tangent) || tangent.LengthSquared < 1e-30)
            {
                Vector3D axis = Math.Abs(normal.Z) < 0.9
                    ? new Vector3D(0, 0, 1)
                    : new Vector3D(0, 1, 0);
                tangent = Vector3D.CrossProduct(axis, normal);
            }

            tangent.Normalize();
            Vector3D bitangent = bitangentSums[i];
            double handedness = IsFinite(bitangent) && bitangent.LengthSquared > 1e-30 &&
                Vector3D.DotProduct(Vector3D.CrossProduct(normal, tangent), bitangent) < 0
                    ? -1.0
                    : 1.0;
            result[i] = new MeshTangent(tangent, handedness);
        }

        return result;
    }

    private static bool IsFinite(Vector3D value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);

    internal static bool TryTriangulatePolygon(
        IReadOnlyList<FaceCorner> corners,
        IReadOnlyList<Point3D> vertices,
        out List<(FaceCorner A, FaceCorner B, FaceCorner C)> triangles)
    {
        triangles = new List<(FaceCorner A, FaceCorner B, FaceCorner C)>();

        if (corners.Count < 3)
            return false;

        // Find a stable plane normal from the first non-collinear triangle.
        // Edges and cross products are scaled before multiplication so very
        // large finite coordinates cannot overflow the normal calculation.
        Point3D origin = vertices[corners[0].VertexIndex];
        Vector3D polygonNormal = default;
        bool foundPlane = false;
        for (int i = 1; i < corners.Count - 1; i++)
        {
            if (TryComputeUnitFaceNormal(
                    origin,
                    vertices[corners[i].VertexIndex],
                    vertices[corners[i + 1].VertexIndex],
                    out polygonNormal))
            {
                foundPlane = true;
                break;
            }
        }
        if (!foundPlane)
            return false;

        // A single OBJ face represents one polygon. Projecting a materially
        // non-planar face can change its shape and make the chosen diagonal
        // produce geometry that was never present in the source. Keep small
        // floating-point deviations, but reject faces whose vertices do not
        // share the plane established above.
        double spatialScale = 0;
        double maximumPlaneDistance = 0;
        for (int i = 0; i < corners.Count; i++)
        {
            Point3D point = vertices[corners[i].VertexIndex];
            double dx = SafeDifference(point.X, origin.X);
            double dy = SafeDifference(point.Y, origin.Y);
            double dz = SafeDifference(point.Z, origin.Z);
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(dz))
                return false;

            spatialScale = Math.Max(spatialScale,
                Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))));
            double distance = Math.Abs(
                polygonNormal.X * dx + polygonNormal.Y * dy + polygonNormal.Z * dz);
            if (!double.IsFinite(distance))
                return false;
            maximumPlaneDistance = Math.Max(maximumPlaneDistance, distance);
        }

        double planarityTolerance = Math.Max(spatialScale * 1e-8, 1e-300);
        if (spatialScale == 0 || maximumPlaneDistance > planarityTolerance)
            return false;

        double ax = Math.Abs(polygonNormal.X);
        double ay = Math.Abs(polygonNormal.Y);
        double az = Math.Abs(polygonNormal.Z);
        var projected = new Point[corners.Count];
        double projectionScale = 0;
        for (int i = 0; i < corners.Count; i++)
        {
            Point3D p = vertices[corners[i].VertexIndex];
            double x = ax >= ay && ax >= az
                ? SafeDifference(p.Y, origin.Y)
                : SafeDifference(p.X, origin.X);
            double y = ax >= ay && ax >= az
                ? SafeDifference(p.Z, origin.Z)
                : ay >= ax && ay >= az
                    ? SafeDifference(p.Z, origin.Z)
                    : SafeDifference(p.Y, origin.Y);
            projected[i] = new Point(x, y);
            projectionScale = Math.Max(projectionScale, Math.Max(Math.Abs(x), Math.Abs(y)));
        }
        if (!double.IsFinite(projectionScale) || projectionScale == 0)
            return false;
        for (int i = 0; i < projected.Length; i++)
            projected[i] = new Point(projected[i].X / projectionScale, projected[i].Y / projectionScale);

        double minX = projected.Min(point => point.X);
        double maxX = projected.Max(point => point.X);
        double minY = projected.Min(point => point.Y);
        double maxY = projected.Max(point => point.Y);
        double span = Math.Max(maxX - minX, maxY - minY);
        if (!double.IsFinite(span) || span <= 0)
            return false;

        // Scale the area tolerance to the polygon instead of using a fixed
        // world-unit threshold, so tiny and very large models behave alike.
        double areaEpsilon = Math.Max(span * span * 1e-12, 1e-300);
        double coordinateEpsilon = Math.Max(span * 1e-12, 1e-150);

        for (int i = 0; i < projected.Length; i++)
        {
            Point current = projected[i];
            Point next = projected[(i + 1) % projected.Length];
            if (Math.Abs(current.X - next.X) <= coordinateEpsilon &&
                Math.Abs(current.Y - next.Y) <= coordinateEpsilon)
                return false;
        }

        double signedAreaTwice = 0;
        for (int i = 0; i < projected.Length; i++)
        {
            Point a = projected[i];
            Point b = projected[(i + 1) % projected.Length];
            signedAreaTwice += a.X * b.Y - b.X * a.Y;
        }

        if (!double.IsFinite(signedAreaTwice) ||
            Math.Abs(signedAreaTwice) <= areaEpsilon)
            return false;

        // Ear clipping assumes a simple polygon. Reject crossing or touching
        // non-adjacent edges rather than producing overlapping triangles.
        for (int i = 0; i < projected.Length; i++)
        {
            Point a = projected[i];
            Point b = projected[(i + 1) % projected.Length];

            for (int j = i + 1; j < projected.Length; j++)
            {
                if (j == i ||
                    j == (i + 1) % projected.Length ||
                    (j + 1) % projected.Length == i)
                    continue;

                Point c = projected[j];
                Point d = projected[(j + 1) % projected.Length];

                if (SegmentsIntersect(a, b, c, d, areaEpsilon, coordinateEpsilon))
                    return false;
            }
        }

        double orientation = Math.Sign(signedAreaTwice);
        var remaining = Enumerable.Range(0, corners.Count).ToList();
        int attempts = 0;
        int maximumAttempts = corners.Count * corners.Count;

        while (remaining.Count > 3 && attempts++ < maximumAttempts)
        {
            bool clipped = false;

            for (int i = 0; i < remaining.Count; i++)
            {
                int previous = remaining[(i - 1 + remaining.Count) % remaining.Count];
                int current = remaining[i];
                int next = remaining[(i + 1) % remaining.Count];

                Point a = projected[previous];
                Point b = projected[current];
                Point d = projected[next];

                double cross = Cross2D(a, b, d);
                if (orientation * cross <= areaEpsilon)
                    continue;

                bool containsOtherPoint = false;
                foreach (int candidate in remaining)
                {
                    if (candidate == previous || candidate == current || candidate == next)
                        continue;

                    if (PointInTriangle(projected[candidate], a, b, d, orientation, areaEpsilon))
                    {
                        containsOtherPoint = true;
                        break;
                    }
                }

                if (containsOtherPoint)
                    continue;

                triangles.Add((corners[previous], corners[current], corners[next]));
                remaining.RemoveAt(i);
                clipped = true;
                break;
            }

            if (!clipped)
                return false;
        }

        if (remaining.Count != 3)
            return false;

        triangles.Add((corners[remaining[0]], corners[remaining[1]], corners[remaining[2]]));
        if (triangles.Count != corners.Count - 2)
        {
            triangles.Clear();
            return false;
        }

        // Treat triangulation as a geometry conversion boundary: verify that
        // the generated triangles preserve polygon winding and cover exactly
        // the polygon's projected area. This guards against regressions that
        // could otherwise emit overlapping triangles or leave gaps in concave
        // source faces while still producing the expected triangle count.
        int FindCornerIndex(FaceCorner corner)
        {
            for (int i = 0; i < corners.Count; i++)
                if (corners[i].Equals(corner))
                    return i;
            return -1;
        }

        double triangulatedAreaTwice = 0;
        foreach ((FaceCorner aCorner, FaceCorner bCorner, FaceCorner cCorner) in triangles)
        {
            int aIndex = FindCornerIndex(aCorner);
            int bIndex = FindCornerIndex(bCorner);
            int cIndex = FindCornerIndex(cCorner);
            if (aIndex < 0 || bIndex < 0 || cIndex < 0)
            {
                triangles.Clear();
                return false;
            }

            double triangleAreaTwice = Cross2D(
                projected[aIndex],
                projected[bIndex],
                projected[cIndex]);
            if (!double.IsFinite(triangleAreaTwice) ||
                orientation * triangleAreaTwice <= areaEpsilon)
            {
                triangles.Clear();
                return false;
            }

            triangulatedAreaTwice += triangleAreaTwice;
        }

        double areaTolerance = Math.Max(
            Math.Abs(signedAreaTwice) * 1e-10,
            areaEpsilon * corners.Count);
        if (!double.IsFinite(triangulatedAreaTwice) ||
            Math.Abs(triangulatedAreaTwice - signedAreaTwice) > areaTolerance)
        {
            triangles.Clear();
            return false;
        }

        return true;
    }

    private static double Cross2D(Point a, Point b, Point c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static bool SegmentsIntersect(
        Point a, Point b, Point c, Point d,
        double areaEpsilon, double coordinateEpsilon)
    {
        double abC = Cross2D(a, b, c);
        double abD = Cross2D(a, b, d);
        double cdA = Cross2D(c, d, a);
        double cdB = Cross2D(c, d, b);

        bool oppositeSidesAB =
            (abC > areaEpsilon && abD < -areaEpsilon) ||
            (abC < -areaEpsilon && abD > areaEpsilon);
        bool oppositeSidesCD =
            (cdA > areaEpsilon && cdB < -areaEpsilon) ||
            (cdA < -areaEpsilon && cdB > areaEpsilon);

        if (oppositeSidesAB && oppositeSidesCD)
            return true;

        return Math.Abs(abC) <= areaEpsilon && IsPointOnSegment(c, a, b, coordinateEpsilon) ||
               Math.Abs(abD) <= areaEpsilon && IsPointOnSegment(d, a, b, coordinateEpsilon) ||
               Math.Abs(cdA) <= areaEpsilon && IsPointOnSegment(a, c, d, coordinateEpsilon) ||
               Math.Abs(cdB) <= areaEpsilon && IsPointOnSegment(b, c, d, coordinateEpsilon);
    }

    private static bool IsPointOnSegment(
        Point point, Point start, Point end, double epsilon) =>
        point.X >= Math.Min(start.X, end.X) - epsilon &&
        point.X <= Math.Max(start.X, end.X) + epsilon &&
        point.Y >= Math.Min(start.Y, end.Y) - epsilon &&
        point.Y <= Math.Max(start.Y, end.Y) + epsilon;

    private static bool PointInTriangle(
        Point point, Point a, Point b, Point c,
        double orientation, double areaEpsilon) =>
        orientation * Cross2D(a, b, point) >= -areaEpsilon &&
        orientation * Cross2D(b, c, point) >= -areaEpsilon &&
        orientation * Cross2D(c, a, point) >= -areaEpsilon;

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
        builder.SourcePositionIndices.Add(corner.VertexIndex);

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

            if (normal.Length == 0 || !double.IsFinite(normal.Length))
                normal = faceNormal;

            builder.Mesh.Normals[index] = NormalizeVector(normal);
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

    internal static bool TryParseFaceCorner(
        string corner,
        int vertexCount,
        int textureCoordinateCount,
        int normalCount,
        out FaceCorner result)
    {
        result = new FaceCorner(-1, -1, -1);

        string[] indices = corner.Split('/');

        if (indices.Length is < 1 or > 3 ||
            (indices.Length == 2 && string.IsNullOrWhiteSpace(indices[1])))
        {
            return false;
        }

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

        if (!double.IsFinite(range) || range <= 0)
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

    private static bool TryComputeUnitFaceNormal(
        Point3D a, Point3D b, Point3D c, out Vector3D normal)
    {
        double abX = SafeDifference(b.X, a.X);
        double abY = SafeDifference(b.Y, a.Y);
        double abZ = SafeDifference(b.Z, a.Z);
        double acX = SafeDifference(c.X, a.X);
        double acY = SafeDifference(c.Y, a.Y);
        double acZ = SafeDifference(c.Z, a.Z);

        double abScale = Math.Max(Math.Abs(abX), Math.Max(Math.Abs(abY), Math.Abs(abZ)));
        double acScale = Math.Max(Math.Abs(acX), Math.Max(Math.Abs(acY), Math.Abs(acZ)));
        if (!double.IsFinite(abScale) || !double.IsFinite(acScale) || abScale == 0 || acScale == 0)
        {
            normal = default;
            return false;
        }

        abX /= abScale; abY /= abScale; abZ /= abScale;
        acX /= acScale; acY /= acScale; acZ /= acScale;
        Vector3D cross = Vector3D.CrossProduct(
            new Vector3D(abX, abY, abZ),
            new Vector3D(acX, acY, acZ));
        double crossScale = Math.Max(Math.Abs(cross.X), Math.Max(Math.Abs(cross.Y), Math.Abs(cross.Z)));
        if (!double.IsFinite(crossScale) || crossScale == 0)
        {
            normal = default;
            return false;
        }

        normal = NormalizeVector(cross);
        return true;
    }

    private static double SafeDifference(double value, double origin)
    {
        double difference = value - origin;
        return double.IsFinite(difference) ? difference : value * 0.5 - origin * 0.5;
    }

    private static Vector3D NormalizeVector(Vector3D value)
    {
        double scale = Math.Max(
            Math.Abs(value.X),
            Math.Max(Math.Abs(value.Y), Math.Abs(value.Z)));

        if (!double.IsFinite(scale) || scale == 0)
            return new Vector3D(0, 1, 0);

        double x = value.X / scale;
        double y = value.Y / scale;
        double z = value.Z / scale;
        double length = Math.Sqrt(x * x + y * y + z * z);

        if (!double.IsFinite(length) || length == 0)
            return new Vector3D(0, 1, 0);

        return new Vector3D(x / length, y / length, z / length);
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
