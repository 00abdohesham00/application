using System.Globalization;
namespace PortingStudio.Services;

public sealed class MeshTopologyAnalyzer
{
    private const long MaximumSourceBytes = 256L * 1024 * 1024;
    private const int MaximumVertices = 2_000_000;
    private const int MaximumFaces = 2_000_000;
    private const int MaximumLineLength = 1_000_000;
    private const int MaximumLines = 5_000_000;
    private const int MaximumFaceCorners = 256;
    private const long MaximumTopologyEdges = 4_000_000;

    public MeshTopologyResult Analyze(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("OBJ file was not found.", fullPath);

        if (!Path.GetExtension(fullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Topology analysis currently supports OBJ files only.");

        cancellationToken.ThrowIfCancellationRequested();

        var vertexPositions = new List<(double X, double Y, double Z)>();
        var validVertexIndices = new HashSet<int>();
        int textureCoordinateCount = 0;
        int normalCount = 0;
        var validTextureCoordinateIndices = new HashSet<int>();
        var validNormalIndices = new HashSet<int>();
        int invalidVertexCount = 0;
        int invalidFaceCount = 0;
        int facesSeen = 0;
        int invalidPolygonCount = 0;
        var triangles = new List<(int A, int B, int C)>();
        var referencedVertices = new HashSet<int>();
        int lineCount = 0;

        // Keep one read-shared handle for both the byte-limit check and parsing.
        // This prevents a second open from observing a different or growing file.
        using (var sourceStream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var reader = new StreamReader(
            sourceStream, detectEncodingFromByteOrderMarks: true))
        {
            if (sourceStream.Length > MaximumSourceBytes)
                throw new InvalidDataException("OBJ exceeds the 256 MB topology-analysis input limit.");

            string? rawLine;
            while ((rawLine = reader.ReadLine()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
            if (++lineCount > MaximumLines)
                throw new InvalidDataException("OBJ exceeds the 5,000,000 line topology-analysis limit.");
            if (rawLine.Length > MaximumLineLength)
                throw new InvalidDataException("OBJ contains a line longer than the topology analysis safety limit.");

            string line = rawLine;
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];

            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            if (parts[0] == "v")
            {
                if (vertexPositions.Count >= MaximumVertices)
                    throw new InvalidDataException("OBJ exceeds the topology vertex-analysis limit.");

                int vertexIndex = vertexPositions.Count;
                if (parts.Length is 4 or 5 &&
                    parts.Skip(1).All(value => TryFinite(value, out _)) &&
                    TryFinite(parts[1], out double x) &&
                    TryFinite(parts[2], out double y) &&
                    TryFinite(parts[3], out double z))
                {
                    vertexPositions.Add((x, y, z));
                    validVertexIndices.Add(vertexIndex);
                }
                else
                {
                    // OBJ indices count every vertex declaration, including malformed ones.
                    // Keep the slot so later positive and negative face indices stay aligned.
                    vertexPositions.Add((double.NaN, double.NaN, double.NaN));
                    invalidVertexCount++;
                }
            }
            else if (parts[0] == "vt")
            {
                if (textureCoordinateCount >= MaximumVertices)
                    throw new InvalidDataException("OBJ exceeds the topology texture-coordinate analysis limit.");

                int textureIndex = textureCoordinateCount++;
                if (parts.Length is >= 2 and <= 4 &&
                    parts.Skip(1).All(value => TryFinite(value, out _)))
                    validTextureCoordinateIndices.Add(textureIndex);
            }
            else if (parts[0] == "vn")
            {
                if (normalCount >= MaximumVertices)
                    throw new InvalidDataException("OBJ exceeds the topology normal-analysis limit.");

                int normalIndex = normalCount++;
                if (parts.Length == 4 &&
                    parts.Skip(1).All(value => TryFinite(value, out _)))
                    validNormalIndices.Add(normalIndex);
            }
            else if (parts[0] == "f")
            {
                if (++facesSeen > MaximumFaces)
                    throw new InvalidDataException("OBJ exceeds the topology face-analysis limit.");

                int count = parts.Length - 1;
                if (count < 3)
                {
                    invalidFaceCount++;
                    continue;
                }
                if (count > MaximumFaceCorners)
                {
                    invalidPolygonCount++;
                    continue;
                }

                var indices = new int[count];
                bool valid = true;

                for (int i = 0; i < count; i++)
                {
                    string[] corner = parts[i + 1].Split('/');
                    if (corner.Length is < 1 or > 3 ||
                        !int.TryParse(corner[0], NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out int rawVertexIndex) ||
                        rawVertexIndex == 0 ||
                        (corner.Length == 2 && string.IsNullOrEmpty(corner[1])) ||
                        (corner.Length == 3 && string.IsNullOrEmpty(corner[2])))
                    {
                        valid = false;
                        break;
                    }

                    int vertexIndex = rawVertexIndex > 0
                        ? rawVertexIndex - 1
                        : vertexPositions.Count + rawVertexIndex;
                    if (vertexIndex < 0 || vertexIndex >= vertexPositions.Count ||
                        !validVertexIndices.Contains(vertexIndex))
                    {
                        valid = false;
                        break;
                    }

                    if (corner.Length >= 2 && !string.IsNullOrEmpty(corner[1]))
                    {
                        if (!int.TryParse(corner[1], NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out int rawTextureIndex) ||
                            rawTextureIndex == 0)
                        {
                            valid = false;
                            break;
                        }

                        int textureIndex = rawTextureIndex > 0
                            ? rawTextureIndex - 1
                            : textureCoordinateCount + rawTextureIndex;
                        if (textureIndex < 0 || textureIndex >= textureCoordinateCount ||
                            !validTextureCoordinateIndices.Contains(textureIndex))
                        {
                            valid = false;
                            break;
                        }
                    }

                    if (corner.Length == 3)
                    {
                        if (!int.TryParse(corner[2], NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out int rawNormalIndex) ||
                            rawNormalIndex == 0)
                        {
                            valid = false;
                            break;
                        }

                        int normalIndex = rawNormalIndex > 0
                            ? rawNormalIndex - 1
                            : normalCount + rawNormalIndex;
                        if (normalIndex < 0 || normalIndex >= normalCount ||
                            !validNormalIndices.Contains(normalIndex))
                        {
                            valid = false;
                            break;
                        }
                    }

                    indices[i] = vertexIndex;
                }

                if (!valid)
                {
                    invalidFaceCount++;
                    continue;
                }

                List<(int A, int B, int C)> faceTriangles;
                if (indices.Length == 3)
                {
                    faceTriangles = [(indices[0], indices[1], indices[2])];
                }
                else
                {
                    string[] corners = parts.Skip(1).ToArray();
                    if (!ObjPreparationService.TryTriangulateFace(
                            corners, vertexPositions, out List<(int A, int B, int C)> localTriangles, out _))
                    {
                        invalidPolygonCount++;
                        continue;
                    }

                    // The shared triangulator returns indices into this face's corner
                    // list. Convert those corner ordinals to the OBJ's resolved vertex
                    // indices before topology metrics use the triangles.
                    faceTriangles = localTriangles
                        .Select(t => (indices[t.A], indices[t.B], indices[t.C]))
                        .ToList();
                }

                if (triangles.Count + faceTriangles.Count > MaximumFaces)
                    throw new InvalidDataException("OBJ exceeds the topology triangle-analysis limit.");
                if (((long)triangles.Count + faceTriangles.Count) * 3 > MaximumTopologyEdges)
                    throw new InvalidDataException(
                        $"OBJ exceeds the {MaximumTopologyEdges:N0}-edge topology-analysis safety limit.");

                foreach (int index in indices)
                    referencedVertices.Add(index);

                triangles.AddRange(faceTriangles);
            }
            }
        }

        var usedVertices = new HashSet<int>();
        // Keep incidence and orientation in one value to avoid two large dictionaries
        // with identical edge keys on high-poly meshes.
        var edgeUse = new Dictionary<(int A, int B), (int Count, int DirectionBalance)>();
        // A value-tuple key avoids allocating one formatted string per triangle
        // while preserving orientation-independent duplicate-face detection.
        var duplicateFaces = new HashSet<(int A, int B, int C)>();
        int duplicateFaceCount = 0;
        var zeroLengthEdges = new HashSet<(int A, int B)>();

        int processedTriangles = 0;
        foreach (var triangle in triangles)
        {
            if ((processedTriangles++ & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            usedVertices.Add(triangle.A);
            usedVertices.Add(triangle.B);
            usedVertices.Add(triangle.C);

            AddEdge(triangle.A, triangle.B);
            AddEdge(triangle.B, triangle.C);
            AddEdge(triangle.C, triangle.A);

            // Sort three indices in registers instead of allocating a temporary
            // array for every triangle during duplicate-face detection.
            int first = triangle.A, second = triangle.B, third = triangle.C;
            if (first > second) (first, second) = (second, first);
            if (second > third) (second, third) = (third, second);
            if (first > second) (first, second) = (second, first);
            var faceKey = (first, second, third);

            if (!duplicateFaces.Add(faceKey))
                duplicateFaceCount++;

            AddZeroLengthEdge(triangle.A, triangle.B);
            AddZeroLengthEdge(triangle.B, triangle.C);
            AddZeroLengthEdge(triangle.C, triangle.A);
        }

        int boundaryEdges = 0;
        int nonManifoldEdges = 0;
        int inconsistentWindingEdges = 0;
        int inspectedEdges = 0;
        foreach (var edge in edgeUse)
        {
            if ((inspectedEdges++ & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (edge.Value.Count == 1)
                boundaryEdges++;
            else if (edge.Value.Count > 2)
                nonManifoldEdges++;
            else if (edge.Value.Count == 2 &&
                     Math.Abs(edge.Value.DirectionBalance) == 2)
                inconsistentWindingEdges++;
        }
        int isolatedVertices = validVertexIndices.Count - referencedVertices.Count;
        int degenerateTriangleCount = triangles.Count(t =>
            IsDegenerateTriangle(t.A, t.B, t.C));

        var issues = new List<MeshTopologyIssue>();

        AddIssue(invalidVertexCount, "Invalid vertex declarations", "Error",
            "Malformed or non-finite vertex declarations. Their OBJ index slots are preserved, but faces referencing them are excluded.");

        AddIssue(invalidFaceCount, "Invalid face references", "Error",
            "Faces with too few corners, malformed indices, zero indices or references to missing/invalid vertex declarations.");

        AddIssue(invalidPolygonCount, "Untriangulable polygons", "Error",
            "Polygon faces that could not be safely ear-clipped because they are non-planar, self-intersecting or degenerate.");

        AddIssue(degenerateTriangleCount, "Degenerate triangles", "Error",
            "Triangles whose three positions have zero or near-zero area.");

        AddIssue(boundaryEdges, "Boundary edges", "Warning",
            "Edges belonging to only one triangle. These may indicate open borders or holes.");

        AddIssue(nonManifoldEdges, "Non-manifold edges", "Error",
            "Edges shared by more than two triangles.");

        AddIssue(inconsistentWindingEdges, "Inconsistent face winding", "Warning",
            "Manifold edges whose two adjacent triangles traverse the shared edge in the same direction.");

        AddIssue(duplicateFaceCount, "Duplicate faces", "Warning",
            "Repeated triangles using the same vertex indices.");

        AddIssue(isolatedVertices, "Isolated vertices", "Warning",
            "Vertices not referenced by any valid triangle.");

        int zeroLengthEdgeCount = zeroLengthEdges.Count;

        AddIssue(zeroLengthEdgeCount, "Zero-length triangle edges", "Error",
            "Unique triangle edges whose endpoints occupy the same position.");

        return new MeshTopologyResult(
            vertexPositions.Count,
            triangles.Count,
            boundaryEdges,
            nonManifoldEdges,
            duplicateFaceCount,
            isolatedVertices,
            zeroLengthEdgeCount,
            issues,
            degenerateTriangleCount,
            invalidPolygonCount,
            invalidFaceCount);

        void AddEdge(int first, int second)
        {
            var key = first < second ? (first, second) : (second, first);
            // Consistently oriented adjacent triangles traverse a shared edge
            // in opposite directions. A balance of +/-2 means both agree.
            int direction = first < second ? 1 : -1;
            var current = edgeUse.GetValueOrDefault(key);
            edgeUse[key] = (current.Count + 1, current.DirectionBalance + direction);
        }

        bool IsDegenerateTriangle(int first, int second, int third)
        {
            var a = vertexPositions[first];
            var b = vertexPositions[second];
            var c = vertexPositions[third];

            double abX = b.X - a.X, abY = b.Y - a.Y, abZ = b.Z - a.Z;
            double acX = c.X - a.X, acY = c.Y - a.Y, acZ = c.Z - a.Z;
            double bcX = c.X - b.X, bcY = c.Y - b.Y, bcZ = c.Z - b.Z;

            double abSquared = abX * abX + abY * abY + abZ * abZ;
            double acSquared = acX * acX + acY * acY + acZ * acZ;
            double bcSquared = bcX * bcX + bcY * bcY + bcZ * bcZ;
            double maxEdgeSquared = Math.Max(abSquared, Math.Max(acSquared, bcSquared));

            if (!double.IsFinite(maxEdgeSquared) || maxEdgeSquared == 0)
                return true;

            double crossX = abY * acZ - abZ * acY;
            double crossY = abZ * acX - abX * acZ;
            double crossZ = abX * acY - abY * acX;
            double areaSquaredFour = crossX * crossX + crossY * crossY + crossZ * crossZ;

            // Compare area relative to the square of the largest edge length,
            // avoiding a fixed world-unit threshold that changes with model scale.
            return !double.IsFinite(areaSquaredFour) ||
                   areaSquaredFour <= maxEdgeSquared * maxEdgeSquared * 1e-24;
        }

        bool SamePosition(int first, int second)
        {
            var a = vertexPositions[first];
            var b = vertexPositions[second];
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            double coordinateMagnitude = Math.Max(
                Math.Max(Math.Abs(a.X), Math.Abs(b.X)),
                Math.Max(Math.Max(Math.Abs(a.Y), Math.Abs(b.Y)),
                    Math.Max(Math.Abs(a.Z), Math.Abs(b.Z))));
            double tolerance = coordinateMagnitude * 1.7763568394002505e-15; // 8 * double epsilon
            double toleranceSquared = tolerance * tolerance;
            return dx * dx + dy * dy + dz * dz <= toleranceSquared;
        }

        void AddZeroLengthEdge(int first, int second)
        {
            if (!SamePosition(first, second))
                return;

            var key = first < second ? (first, second) : (second, first);
            zeroLengthEdges.Add(key);
        }

        void AddIssue(int count, string name, string severity, string description)
        {
            if (count > 0)
                issues.Add(new MeshTopologyIssue(name, severity, count, description));
        }
    }

    private static bool TryFinite(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
        double.IsFinite(result);
}

public sealed record MeshTopologyIssue(
    string Name,
    string Severity,
    int Count,
    string Description);

public sealed record MeshTopologyResult(
    int VertexCount,
    int TriangleCount,
    int BoundaryEdgeCount,
    int NonManifoldEdgeCount,
    int DuplicateFaceCount,
    int IsolatedVertexCount,
    int ZeroLengthEdgeCount,
    IReadOnlyList<MeshTopologyIssue> Issues,
    int DegenerateTriangleCount = 0,
    int InvalidPolygonCount = 0,
    int InvalidFaceCount = 0);

