using System.Globalization;
using System.Numerics;
using System.Windows.Media.Media3D;

namespace PortingStudio.Services;

public sealed class MeshTopologyAnalyzer
{
    private const int MaximumVertices = 2_000_000;
    private const int MaximumFaces = 2_000_000;

    public MeshTopologyResult Analyze(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("OBJ file was not found.", fullPath);

        if (!Path.GetExtension(fullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Topology analysis currently supports OBJ files only.");

        // Reuse the production OBJ loader so topology analysis sees the same
        // validated polygons and ear-clipped triangles as preview and export.
        ObjMeshData meshData = new ObjMeshLoader().Load(fullPath);

        var vertices = new List<Vector3>();
        var triangles = new List<(int A, int B, int C)>();
        var positionLookup = new Dictionary<(double X, double Y, double Z), int>();

        foreach (ObjMeshPart part in meshData.Parts)
        {
            MeshGeometry3D mesh = part.Mesh;
            var localToGlobal = new int[mesh.Positions.Count];

            for (int i = 0; i < mesh.Positions.Count; i++)
            {
                Point3D position = mesh.Positions[i];
                var key = (position.X, position.Y, position.Z);

                if (!positionLookup.TryGetValue(key, out int globalIndex))
                {
                    if (vertices.Count >= MaximumVertices)
                        throw new InvalidDataException("OBJ exceeds the topology vertex-analysis limit.");

                    globalIndex = vertices.Count;
                    positionLookup.Add(key, globalIndex);
                    vertices.Add(new Vector3((float)position.X, (float)position.Y, (float)position.Z));
                }

                localToGlobal[i] = globalIndex;
            }

            for (int i = 0; i + 2 < mesh.TriangleIndices.Count; i += 3)
            {
                if (triangles.Count >= MaximumFaces)
                    throw new InvalidDataException("OBJ exceeds the topology triangle-analysis limit.");

                int a = mesh.TriangleIndices[i];
                int b = mesh.TriangleIndices[i + 1];
                int c = mesh.TriangleIndices[i + 2];

                if ((uint)a >= (uint)localToGlobal.Length ||
                    (uint)b >= (uint)localToGlobal.Length ||
                    (uint)c >= (uint)localToGlobal.Length)
                    throw new InvalidDataException("OBJ loader produced an invalid triangle index.");

                triangles.Add((localToGlobal[a], localToGlobal[b], localToGlobal[c]));
            }
        }

        var usedVertices = new HashSet<int>();
        var edgeUse = new Dictionary<(int A, int B), int>();
        var duplicateFaces = new HashSet<string>(StringComparer.Ordinal);
        int duplicateFaceCount = 0;
        var zeroLengthEdges = new HashSet<(int A, int B)>();

        foreach (var triangle in triangles)
        {
            usedVertices.Add(triangle.A);
            usedVertices.Add(triangle.B);
            usedVertices.Add(triangle.C);

            AddEdge(triangle.A, triangle.B);
            AddEdge(triangle.B, triangle.C);
            AddEdge(triangle.C, triangle.A);

            int[] sorted = { triangle.A, triangle.B, triangle.C };
            Array.Sort(sorted);
            string faceKey = $"{sorted[0]}:{sorted[1]}:{sorted[2]}";

            if (!duplicateFaces.Add(faceKey))
                duplicateFaceCount++;

            AddZeroLengthEdge(triangle.A, triangle.B);
            AddZeroLengthEdge(triangle.B, triangle.C);
            AddZeroLengthEdge(triangle.C, triangle.A);
        }

        int boundaryEdges = edgeUse.Count(e => e.Value == 1);
        int nonManifoldEdges = edgeUse.Count(e => e.Value > 2);
        int isolatedVertices = vertices.Count - usedVertices.Count;

        var issues = new List<MeshTopologyIssue>();

        AddIssue(boundaryEdges, "Boundary edges", "Warning",
            "Edges belonging to only one triangle. These may indicate open borders or holes.");

        AddIssue(nonManifoldEdges, "Non-manifold edges", "Error",
            "Edges shared by more than two triangles.");

        AddIssue(duplicateFaceCount, "Duplicate faces", "Warning",
            "Repeated triangles using the same vertex indices.");

        AddIssue(isolatedVertices, "Isolated vertices", "Warning",
            "Vertices not referenced by any valid triangle.");

        int zeroLengthEdgeCount = zeroLengthEdges.Count;

        AddIssue(zeroLengthEdgeCount, "Zero-length triangle edges", "Error",
            "Unique triangle edges whose endpoints occupy the same position.");

        return new MeshTopologyResult(
            vertices.Count,
            triangles.Count,
            boundaryEdges,
            nonManifoldEdges,
            duplicateFaceCount,
            isolatedVertices,
            zeroLengthEdgeCount,
            issues);

        void AddEdge(int first, int second)
        {
            var key = first < second ? (first, second) : (second, first);
            edgeUse[key] = edgeUse.GetValueOrDefault(key) + 1;
        }

        bool SamePosition(int first, int second)
        {
            Vector3 difference = vertices[first] - vertices[second];
            return difference.LengthSquared() <= 1e-20f;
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

    private static bool TryFinite(string value, out float result) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
        float.IsFinite(result);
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
    IReadOnlyList<MeshTopologyIssue> Issues);

