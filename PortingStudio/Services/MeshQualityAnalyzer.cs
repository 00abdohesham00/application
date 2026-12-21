using System.Globalization;
using System.Threading;

namespace PortingStudio.Services;

/// <summary>
/// Performs geometric quality checks on OBJ position data and triangulated faces.
/// Results are structural hints, not proof of target-console compatibility.
/// </summary>
public sealed class MeshQualityAnalyzer
{
    private const long MaximumSourceBytes = 256L * 1024 * 1024;
    private const int MaximumVertices = 2_000_000;
    private const int MaximumLineLength = 1_000_000;
    private const int MaximumLines = 5_000_000;
    private const int MaximumFaces = 2_000_000;
    private const int MaximumFaceCorners = 256;
    private const long MaximumTopologyEdges = 4_000_000;
    private const double DuplicatePositionTolerance = 0.000001;
    private const long MaximumDuplicatePositionComparisons = 25_000_000;

    public MeshQualityResult Analyze(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(filePath);

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("OBJ file was not found.", fullPath);

        if (!Path.GetExtension(fullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Mesh quality analysis currently supports OBJ files only.");

        using var sourceStream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (sourceStream.Length > MaximumSourceBytes)
            throw new InvalidDataException("OBJ exceeds the 256 MB mesh quality-analysis input limit.");
        using var reader = new StreamReader(
            sourceStream, detectEncodingFromByteOrderMarks: true);

        // Keep one slot for every OBJ `v` declaration, including malformed ones.
        // OBJ face indices address declaration order, not only successfully parsed values.
        var vertices = new List<(double X, double Y, double Z)?>();
        var faces = new List<int[]>();
        var positionBuckets = new Dictionary<(double X, double Y, double Z), List<(double X, double Y, double Z)>>();

        int duplicateVertices = 0;
        long duplicatePositionComparisons = 0;
        int invalidFaces = 0;
        int lineCount = 0;
        long parsedFaceEdges = 0;

        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++lineCount > MaximumLines)
                throw new InvalidDataException($"OBJ exceeds the {MaximumLines:N0} line quality-analysis limit.");
            if (rawLine.Length > MaximumLineLength)
                throw new InvalidDataException($"OBJ contains a line longer than the {MaximumLineLength:N0}-character quality-analysis limit.");

            string line = rawLine;
            int comment = line.IndexOf('#');

            if (comment >= 0)
                line = line[..comment];

            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
                continue;

            if (parts[0] == "v")
            {
                if (vertices.Count >= MaximumVertices)
                    throw new InvalidDataException($"OBJ exceeds the {MaximumVertices:N0} vertex quality-analysis limit.");

                if (parts.Length < 4 ||
                    !TryFinite(parts[1], out double x) ||
                    !TryFinite(parts[2], out double y) ||
                    !TryFinite(parts[3], out double z))
                {
                    vertices.Add(null);
                    continue;
                }

                var vertex = (X: x, Y: y, Z: z);
                vertices.Add(vertex);

                var bucket = GetPositionBucket(vertex);
                bool duplicate = false;

                for (int dx = -1; dx <= 1 && !duplicate; dx++)
                for (int dy = -1; dy <= 1 && !duplicate; dy++)
                for (int dz = -1; dz <= 1 && !duplicate; dz++)
                {
                    var neighbour = (bucket.X + dx, bucket.Y + dy, bucket.Z + dz);

                    if (!positionBuckets.TryGetValue(neighbour, out List<(double X, double Y, double Z)>? candidates))
                        continue;

                    // Search newest candidates first. Repeated or locally clustered
                    // vertices then resolve quickly instead of repeatedly scanning a
                    // growing list from its oldest entry.
                    for (int candidateIndex = candidates.Count - 1; candidateIndex >= 0; candidateIndex--)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (++duplicatePositionComparisons > MaximumDuplicatePositionComparisons)
                            throw new InvalidDataException(
                                "OBJ exceeds the 25,000,000 duplicate-position comparison safety limit.");

                        var candidate = candidates[candidateIndex];
                        double differenceX = (double)vertex.X - candidate.X;
                        double differenceY = (double)vertex.Y - candidate.Y;
                        double differenceZ = (double)vertex.Z - candidate.Z;

                        double distanceSquared =
                            differenceX * differenceX +
                            differenceY * differenceY +
                            differenceZ * differenceZ;

                        if (distanceSquared <= DuplicatePositionTolerance * DuplicatePositionTolerance)
                        {
                            duplicate = true;
                            break;
                        }
                    }
                }

                if (duplicate)
                    duplicateVertices++;

                if (!positionBuckets.TryGetValue(bucket, out List<(double X, double Y, double Z)>? bucketVertices))
                {
                    bucketVertices = new List<(double X, double Y, double Z)>();
                    positionBuckets.Add(bucket, bucketVertices);
                }

                bucketVertices.Add(vertex);
            }
            else if (parts[0] == "f")
            {
                if (faces.Count >= MaximumFaces)
                    throw new InvalidDataException($"OBJ exceeds the {MaximumFaces:N0} face quality-analysis limit.");

                int cornerCount = parts.Length - 1;

                if (cornerCount < 3 || cornerCount > MaximumFaceCorners)
                {
                    invalidFaces++;
                    continue;
                }

                var indices = new int[cornerCount];
                bool valid = true;

                for (int i = 0; i < cornerCount; i++)
                {
                    string vertexToken = parts[i + 1].Split('/')[0];

                    if (!int.TryParse(
                            vertexToken,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int rawIndex) ||
                        rawIndex == 0)
                    {
                        valid = false;
                        break;
                    }

                    int resolved = rawIndex > 0
                        ? rawIndex - 1
                        : vertices.Count + rawIndex;

                    if (resolved < 0 || resolved >= vertices.Count || !vertices[resolved].HasValue)
                    {
                        valid = false;
                        break;
                    }

                    indices[i] = resolved;
                }

                if (valid)
                {
                    parsedFaceEdges += indices.Length;
                    if (parsedFaceEdges > MaximumTopologyEdges)
                        throw new InvalidDataException(
                            $"OBJ exceeds the {MaximumTopologyEdges:N0}-edge mesh topology-analysis safety limit.");
                    faces.Add(indices);
                }
                else
                    invalidFaces++;
            }
        }

        int triangles = 0;
        int degenerateTriangles = 0;
        int triangulatableFaces = 0;

        foreach (int[] face in faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Use the same conservative ear-clipping routine as OBJ preparation.
            // A fan can report the right triangle count while introducing degenerate
            // or geometrically incorrect triangles for concave polygons.
            var facePositions = new List<(double X, double Y, double Z)>(face.Length);
            foreach (int index in face)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var position = vertices[index]!.Value;
                facePositions.Add((position.X, position.Y, position.Z));
            }

            string[] cornerTokens = Enumerable.Range(1, face.Length)
                .Select(index => index.ToString(CultureInfo.InvariantCulture))
                .ToArray();

            if (!ObjPreparationService.TryTriangulateFace(
                    cornerTokens,
                    facePositions,
                    out List<(int A, int B, int C)> faceTriangles,
                    out _))
            {
                // A three-corner face is structurally a triangle even when its
                // area is zero. Keep it in the triangle/degeneracy metrics;
                // InvalidFaceCount is reserved for malformed or untriangulatable
                // polygon records, not geometric degeneracy of a triangle.
                if (face.Length == 3)
                {
                    triangulatableFaces++;
                    triangles++;
                    var a = vertices[face[0]]!.Value;
                    var b = vertices[face[1]]!.Value;
                    var c = vertices[face[2]]!.Value;
                    double areaSquared = CalculateAreaSquared(a, b, c);
                    if (IsDegenerateArea(a, b, c, areaSquared))
                    {
                        degenerateTriangles++;
                    }
                }
                else
                {
                    invalidFaces++;
                }

                continue;
            }

            triangulatableFaces++;
            foreach (var triangle in faceTriangles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                triangles++;

                var a = vertices[face[triangle.A]]!.Value;
                var b = vertices[face[triangle.B]]!.Value;
                var c = vertices[face[triangle.C]]!.Value;

                double areaSquared = CalculateAreaSquared(a, b, c);

                if (IsDegenerateArea(a, b, c, areaSquared))
                {
                    degenerateTriangles++;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        int inconsistentWindingEdges = CountInconsistentWindingEdges(faces, cancellationToken);

        return new MeshQualityResult(
            vertices.Count(vertex => vertex.HasValue),
            vertices.Count(vertex => vertex.HasValue) - duplicateVertices,
            duplicateVertices,
            triangulatableFaces,
            triangles,
            degenerateTriangles,
            invalidFaces,
            inconsistentWindingEdges);
    }

    private static double CalculateAreaSquared(
        (double X, double Y, double Z) a,
        (double X, double Y, double Z) b,
        (double X, double Y, double Z) c)
    {
        // Keep OBJ coordinates in double precision from parsing through subtraction
        // so large world translations do not collapse distinct nearby vertices.
        double abX = b.X - a.X;
        double abY = b.Y - a.Y;
        double abZ = b.Z - a.Z;
        double acX = c.X - a.X;
        double acY = c.Y - a.Y;
        double acZ = c.Z - a.Z;

        double crossX = abY * acZ - abZ * acY;
        double crossY = abZ * acX - abX * acZ;
        double crossZ = abX * acY - abY * acX;

        return crossX * crossX + crossY * crossY + crossZ * crossZ;
    }

    private static bool IsDegenerateArea(
        (double X, double Y, double Z) a,
        (double X, double Y, double Z) b,
        (double X, double Y, double Z) c,
        double areaSquared)
    {
        double abX = b.X - a.X, abY = b.Y - a.Y, abZ = b.Z - a.Z;
        double acX = c.X - a.X, acY = c.Y - a.Y, acZ = c.Z - a.Z;
        double bcX = c.X - b.X, bcY = c.Y - b.Y, bcZ = c.Z - b.Z;
        double abSquared = abX * abX + abY * abY + abZ * abZ;
        double acSquared = acX * acX + acY * acY + acZ * acZ;
        double bcSquared = bcX * bcX + bcY * bcY + bcZ * bcZ;
        double maxEdgeSquared = Math.Max(abSquared, Math.Max(acSquared, bcSquared));
        return !double.IsFinite(areaSquared) || !double.IsFinite(maxEdgeSquared) ||
               maxEdgeSquared == 0 ||
               areaSquared <= maxEdgeSquared * maxEdgeSquared * 1e-24;
    }

    private static (double X, double Y, double Z) GetPositionBucket((double X, double Y, double Z) vertex)
    {
        return (
            Math.Floor(vertex.X / DuplicatePositionTolerance),
            Math.Floor(vertex.Y / DuplicatePositionTolerance),
            Math.Floor(vertex.Z / DuplicatePositionTolerance));
    }

    private static int CountInconsistentWindingEdges(List<int[]> faces, CancellationToken cancellationToken)
    {
        var edges = new Dictionary<(int A, int B), (int Count, int DirectionSum)>();
        long processedEdges = 0;

        foreach (int[] face in faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < face.Length; i++)
            {
                if ((i & 1023) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (++processedEdges > MaximumTopologyEdges)
                    throw new InvalidDataException(
                        $"OBJ exceeds the {MaximumTopologyEdges:N0}-edge mesh topology-analysis safety limit.");

                int start = face[i];
                int end = face[(i + 1) % face.Length];

                if (start == end)
                    continue;

                var key = start < end ? (start, end) : (end, start);
                int direction = start < end ? 1 : -1;

                if (edges.TryGetValue(key, out var current))
                {
                    edges[key] = (current.Count + 1, current.DirectionSum + direction);
                }
                else
                {
                    edges.Add(key, (1, direction));
                }
            }
        }

        int inconsistent = 0;

        int inspectedEdges = 0;
        foreach (var edge in edges.Values)
        {
            if ((inspectedEdges++ & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            // Only compare edges shared by exactly two faces.
            // More than two incident faces are a separate non-manifold issue.
            if (edge.Count == 2 && Math.Abs(edge.DirectionSum) == 2)
                inconsistent++;
        }

        return inconsistent;
    }

    private static bool TryFinite(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
        double.IsFinite(result);
}

public sealed record MeshQualityResult(
    int VertexCount,
    int UniquePositionCount,
    int DuplicatePositionCount,
    int ValidFaceCount,
    int TriangleCount,
    int DegenerateTriangleCount,
    int InvalidFaceCount,
    int InconsistentWindingEdgeCount = 0);
