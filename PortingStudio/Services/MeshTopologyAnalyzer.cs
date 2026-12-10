using System.Globalization;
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
        ObjMeshData meshData;
        try
        {
            meshData = new ObjMeshLoader().Load(fullPath);
        }
        catch (InvalidDataException ex) when (
            ex.Message == "No valid triangles could be generated from this OBJ file.")
        {
            // Keep analyzing source-level defects (notably zero-length face edges)
            // even when every face is degenerate and the render loader has no mesh.
            meshData = new ObjMeshData(
                Array.Empty<ObjMeshPart>(),
                new Dictionary<string, ObjMaterialDefinition>(StringComparer.OrdinalIgnoreCase),
                false,
                Array.Empty<string>());
        }

        var vertices = new List<Point3D>();
        var sourcePositions = new List<(double X, double Y, double Z)>();
        var triangles = new List<(int A, int B, int C)>();
        var positionLookup = new Dictionary<(double X, double Y, double Z), List<int>>();

        // Keep unreferenced source vertices in the report. The loader's mesh
        // contains only vertices that survived face validation and triangulation.
        foreach (string rawLine in File.ReadLines(fullPath))
        {
            string line = rawLine;
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];

            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0] != "v")
                continue;

            if (parts.Length < 4 ||
                !TryFinite(parts[1], out double x) ||
                !TryFinite(parts[2], out double y) ||
                !TryFinite(parts[3], out double z))
                continue;

            if (vertices.Count >= MaximumVertices)
                throw new InvalidDataException("OBJ exceeds the topology vertex-analysis limit.");

            int index = vertices.Count;
            vertices.Add(new Point3D(x, y, z));
            var key = (x, y, z);
            sourcePositions.Add(key);
            if (!positionLookup.TryGetValue(key, out List<int>? matching))
            {
                matching = new List<int>();
                positionLookup.Add(key, matching);
            }
            matching.Add(index);
        }

        foreach (ObjMeshPart part in meshData.Parts)
        {
            MeshGeometry3D mesh = part.Mesh;
            var localToGlobal = new int[mesh.Positions.Count];

            for (int i = 0; i < mesh.Positions.Count; i++)
            {
                if (part.SourcePositionIndices is not { } sourceIndices ||
                    sourceIndices.Count != mesh.Positions.Count)
                    throw new InvalidDataException("OBJ loader did not preserve a valid source-position mapping.");

                int sourceIndex = sourceIndices[i];
                if ((uint)sourceIndex >= (uint)vertices.Count)
                    throw new InvalidDataException("OBJ loader produced an out-of-range source-position index.");

                localToGlobal[i] = sourceIndex;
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
        var componentParent = new Dictionary<int, int>();

        // Inspect original face boundaries as well as generated triangles. A
        // degenerate face may be rejected by the render loader, but its repeated
        // source positions are still important topology diagnostics.
        int verticesDeclaredAtCurrentLine = 0;
        foreach (string rawLine in File.ReadLines(fullPath))
        {
            string line = rawLine;
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];

            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
                continue;

            if (tokens[0] == "v")
            {
                if (tokens.Length >= 4 &&
                    TryFinite(tokens[1], out _) &&
                    TryFinite(tokens[2], out _) &&
                    TryFinite(tokens[3], out _))
                    verticesDeclaredAtCurrentLine++;
                continue;
            }

            if (tokens.Length < 4 || tokens[0] != "f" || tokens.Length > 100_001)
                continue;

            var faceIndices = new List<int>(tokens.Length - 1);
            bool validFace = true;
            for (int i = 1; i < tokens.Length; i++)
            {
                string vertexToken = tokens[i].Split('/')[0];
                if (!int.TryParse(vertexToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rawIndex) ||
                    rawIndex == 0)
                {
                    validFace = false;
                    break;
                }

                int resolved = rawIndex > 0 ? rawIndex - 1 : verticesDeclaredAtCurrentLine + rawIndex;
                if ((uint)resolved >= (uint)verticesDeclaredAtCurrentLine)
                {
                    validFace = false;
                    break;
                }

                faceIndices.Add(resolved);
            }

            if (!validFace || faceIndices.Count < 3)
                continue;

            for (int i = 0; i < faceIndices.Count; i++)
                AddZeroLengthEdge(faceIndices[i], faceIndices[(i + 1) % faceIndices.Count]);
        }

        foreach (var triangle in triangles)
        {
            usedVertices.Add(triangle.A);
            usedVertices.Add(triangle.B);
            usedVertices.Add(triangle.C);

            AddEdge(triangle.A, triangle.B);
            AddEdge(triangle.B, triangle.C);
            AddEdge(triangle.C, triangle.A);
            AddComponentVertex(triangle.A);
            AddComponentVertex(triangle.B);
            AddComponentVertex(triangle.C);
            UnionComponents(triangle.A, triangle.B);
            UnionComponents(triangle.B, triangle.C);

            int[] sorted = { triangle.A, triangle.B, triangle.C };
            Array.Sort(sorted);
            string faceKey = $"{sorted[0]}:{sorted[1]}:{sorted[2]}";

            if (!duplicateFaces.Add(faceKey))
                duplicateFaceCount++;

            AddZeroLengthEdge(triangle.A, triangle.B);
            AddZeroLengthEdge(triangle.B, triangle.C);
            AddZeroLengthEdge(triangle.C, triangle.A);
        }

        // Mark all coincident source vertex records as used when their position
        // participates in a loaded triangle; OBJ seams can duplicate a position.
        foreach (int usedIndex in usedVertices.ToArray())
        {
            if (positionLookup.TryGetValue(sourcePositions[usedIndex], out List<int>? matching))
                usedVertices.UnionWith(matching);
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
        int connectedComponentCount = componentParent.Keys.Count(index => FindComponent(index) == index);

        AddIssue(zeroLengthEdgeCount, "Zero-length triangle edges", "Error",
            "Unique triangle edges whose endpoints occupy the same position.");

        AddIssue(Math.Max(0, connectedComponentCount - 1), "Disconnected mesh components", "Warning",
            "The triangle mesh contains multiple components that do not share vertices. This may be intentional for a multi-part model; inspect before merging or culling parts.");

        return new MeshTopologyResult(
            vertices.Count,
            triangles.Count,
            boundaryEdges,
            nonManifoldEdges,
            duplicateFaceCount,
            isolatedVertices,
            zeroLengthEdgeCount,
            issues,
            connectedComponentCount);

        void AddComponentVertex(int vertex)
        {
            if (!componentParent.ContainsKey(vertex))
                componentParent.Add(vertex, vertex);
        }

        int FindComponent(int vertex)
        {
            int root = vertex;
            while (componentParent[root] != root)
                root = componentParent[root];

            while (componentParent[vertex] != vertex)
            {
                int next = componentParent[vertex];
                componentParent[vertex] = root;
                vertex = next;
            }

            return root;
        }

        void UnionComponents(int first, int second)
        {
            int firstRoot = FindComponent(first);
            int secondRoot = FindComponent(second);
            if (firstRoot != secondRoot)
                componentParent[secondRoot] = firstRoot;
        }

        void AddEdge(int first, int second)
        {
            var key = first < second ? (first, second) : (second, first);
            edgeUse[key] = edgeUse.GetValueOrDefault(key) + 1;
        }

        bool SamePosition(int first, int second)
        {
            Point3D a = vertices[first];
            Point3D b = vertices[second];
            return a.X == b.X && a.Y == b.Y && a.Z == b.Z;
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
    int ConnectedComponentCount = 0);

