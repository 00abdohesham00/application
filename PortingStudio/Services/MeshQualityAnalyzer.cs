using System.Globalization;

namespace PortingStudio.Services;

/// <summary>
/// Performs geometric quality checks on OBJ position data and triangulated faces.
/// Results are structural hints, not proof of target-console compatibility.
/// </summary>
public sealed class MeshQualityAnalyzer
{
    private const long MaximumFileBytes = 512L * 1024 * 1024;
    private const int MaximumLineLength = 8 * 1024 * 1024;
    private const int MaximumLines = 4_000_000;
    private const int MaximumVertices = 2_000_000;
    private const int MaximumFaces = 2_000_000;
    private const int MaximumFaceCorners = 100_000;
    private const int MaximumTotalFaceCorners = 1_000_000;
    private const double DuplicatePositionTolerance = 0.000001;
    private const double DegenerateAngularCrossSquaredThreshold = 1e-24;

    public MeshQualityResult Analyze(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string fullPath = Path.GetFullPath(filePath);

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("OBJ file was not found.", fullPath);
        if (new FileInfo(fullPath).Length > MaximumFileBytes)
            throw new InvalidDataException($"OBJ exceeds the {MaximumFileBytes / (1024 * 1024)} MiB mesh-quality analysis limit.");

        if (!Path.GetExtension(fullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Mesh quality analysis currently supports OBJ files only.");

        // Keep one slot for every OBJ `v` declaration, including malformed ones.
        // OBJ face indices address declaration order, not only successfully parsed values.
        var vertices = new List<(double X, double Y, double Z)?>();
        var faces = new List<int[]>();
        var positionBuckets = new Dictionary<(double X, double Y, double Z), List<(double X, double Y, double Z)>>();

        int duplicateVertices = 0;
        int invalidFaces = 0;
        int totalFaceCorners = 0;
        int lineNumber = 0;

        foreach (string rawLine in File.ReadLines(fullPath))
        {
            if ((lineNumber & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (lineNumber > MaximumLines)
                throw new InvalidDataException($"OBJ exceeds the {MaximumLines:N0}-line mesh-quality analysis limit.");
            if (rawLine.Length > MaximumLineLength)
                throw new InvalidDataException($"OBJ line {lineNumber} exceeds the {MaximumLineLength:N0}-character mesh-quality analysis limit.");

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

                // A homogeneous weight may be followed by RGB vertex colors.
                // Plain RGB(A) extensions without a weight retain their xyz values.
                if (parts.Length is 5 or 8)
                {
                    if (!TryFinite(parts[4], out double weight) || weight == 0)
                    {
                        vertices.Add(null);
                        continue;
                    }
                    x /= weight;
                    y /= weight;
                    z /= weight;
                    if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                    {
                        vertices.Add(null);
                        continue;
                    }
                }

                var vertex = (X: x, Y: y, Z: z);
                vertices.Add(vertex);

                var bucket = GetPositionBucket(vertex);
                bool duplicate = false;

                for (int dx = -1; dx <= 1 && !duplicate; dx++)
                for (int dy = -1; dy <= 1 && !duplicate; dy++)
                for (int dz = -1; dz <= 1 && !duplicate; dz++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var neighbour = (bucket.X + dx, bucket.Y + dy, bucket.Z + dz);

                    if (!positionBuckets.TryGetValue(neighbour, out List<(double X, double Y, double Z)>? candidates))
                        continue;

                    foreach ((double X, double Y, double Z) candidate in candidates)
                    {
                        double differenceX = vertex.X - candidate.X;
                        double differenceY = vertex.Y - candidate.Y;
                        double differenceZ = vertex.Z - candidate.Z;

                        if (Math.Abs(differenceX) <= DuplicatePositionTolerance &&
                            Math.Abs(differenceY) <= DuplicatePositionTolerance &&
                            Math.Abs(differenceZ) <= DuplicatePositionTolerance &&
                            differenceX * differenceX + differenceY * differenceY + differenceZ * differenceZ <=
                                DuplicatePositionTolerance * DuplicatePositionTolerance)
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
                if (cornerCount > MaximumTotalFaceCorners - totalFaceCorners)
                    throw new InvalidDataException($"OBJ exceeds the {MaximumTotalFaceCorners:N0}-corner aggregate topology-analysis limit.");
                totalFaceCorners += cornerCount;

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
                    faces.Add(indices);
                else
                    invalidFaces++;
            }
        }

        int triangles = 0;
        int degenerateTriangles = 0;

        foreach (int[] face in faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 1; i < face.Length - 1; i++)
            {
                if ((triangles & 0x3FF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                triangles++;

                (double X, double Y, double Z) a = vertices[face[0]]!.Value;
                (double X, double Y, double Z) b = vertices[face[i]]!.Value;
                (double X, double Y, double Z) c = vertices[face[i + 1]]!.Value;

                if (IsDegenerateTriangle(a, b, c))
                    degenerateTriangles++;
            }
        }

        (int inconsistentWindingEdges, int nonManifoldEdges) = CountEdgeTopology(faces, cancellationToken);
        int validVertexCount = 0;
        for (int index = 0; index < vertices.Count; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (vertices[index].HasValue) validVertexCount++;
        }

        return new MeshQualityResult(
            validVertexCount,
            validVertexCount - duplicateVertices,
            duplicateVertices,
            faces.Count,
            triangles,
            degenerateTriangles,
            invalidFaces,
            inconsistentWindingEdges,
            nonManifoldEdges);
    }

    private static (double X, double Y, double Z) GetPositionBucket((double X, double Y, double Z) vertex)
    {
        return (
            GetBucketCoordinate(vertex.X),
            GetBucketCoordinate(vertex.Y),
            GetBucketCoordinate(vertex.Z));
    }

    private static double GetBucketCoordinate(double coordinate)
    {
        double scaled = coordinate / DuplicatePositionTolerance;
        // At extreme finite magnitudes, scaling can overflow to infinity. Keep
        // the original coordinate as the bucket key instead: distinct doubles
        // at that magnitude cannot be within the tiny duplicate tolerance.
        return double.IsFinite(scaled) ? Math.Floor(scaled) : coordinate;
    }

    private static bool IsDegenerateTriangle(
        (double X, double Y, double Z) a,
        (double X, double Y, double Z) b,
        (double X, double Y, double Z) c)
    {
        // Normalize each edge before the cross product. This makes the test
        // independent of world-unit scale and avoids overflow/underflow for
        // otherwise valid finite OBJ coordinates.
        double abX = SafeDifference(b.X, a.X);
        double abY = SafeDifference(b.Y, a.Y);
        double abZ = SafeDifference(b.Z, a.Z);
        double acX = SafeDifference(c.X, a.X);
        double acY = SafeDifference(c.Y, a.Y);
        double acZ = SafeDifference(c.Z, a.Z);

        double abScale = Math.Max(Math.Abs(abX), Math.Max(Math.Abs(abY), Math.Abs(abZ)));
        double acScale = Math.Max(Math.Abs(acX), Math.Max(Math.Abs(acY), Math.Abs(acZ)));
        if (!double.IsFinite(abScale) || !double.IsFinite(acScale) || abScale == 0 || acScale == 0)
            return true;

        abX /= abScale; abY /= abScale; abZ /= abScale;
        acX /= acScale; acY /= acScale; acZ /= acScale;

        double crossX = abY * acZ - abZ * acY;
        double crossY = abZ * acX - abX * acZ;
        double crossZ = abX * acY - abY * acX;
        double crossSquared = crossX * crossX + crossY * crossY + crossZ * crossZ;

        return !double.IsFinite(crossSquared) ||
            crossSquared <= DegenerateAngularCrossSquaredThreshold;
    }

    private static double SafeDifference(double value, double origin)
    {
        double difference = value - origin;
        return double.IsFinite(difference) ? difference : value * 0.5 - origin * 0.5;
    }

    private static (int InconsistentWindingEdges, int NonManifoldEdges) CountEdgeTopology(
        List<int[]> faces, CancellationToken cancellationToken)
    {
        var edges = new Dictionary<(int A, int B), (int Count, int DirectionSum)>();
        int processedCorners = 0;

        foreach (int[] face in faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < face.Length; i++)
            {
                if ((processedCorners++ & 0x3FF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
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
        int nonManifold = 0;

        int processedEdges = 0;
        foreach (var edge in edges.Values)
        {
            if ((processedEdges++ & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (edge.Count > 2)
            {
                nonManifold++;
                continue;
            }

            if (edge.Count == 2 && Math.Abs(edge.DirectionSum) == 2)
                inconsistent++;
        }

        return (inconsistent, nonManifold);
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
    int InconsistentWindingEdgeCount = 0,
    int NonManifoldEdgeCount = 0);
