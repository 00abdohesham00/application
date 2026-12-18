using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media.Media3D;

namespace PortingStudio.Services;

public sealed record MeshRepairOptions(
    double? DuplicateTolerance = null,
    bool RemoveUnusedVertices = true,
    bool RemoveDegenerateTriangles = true,
    bool RepairFaceWinding = true,
    bool TriangulatePolygons = true,
    int QualityPercent = 100,
    bool PreserveBoundariesAndSharpEdges = false);

public sealed record MeshRepairResult(
    string OutputPath,
    int InputVertices,
    int OutputVertices,
    int DuplicateVerticesMerged,
    int UnusedVerticesRemoved,
    int InputTriangles,
    int OutputTriangles,
    int DegenerateTrianglesRemoved,
    int FacesReoriented,
    int InvalidFacesPreservedAsComments,
    int MaterialLibrariesCopied,
    int TextureDependenciesCopied,
    IReadOnlyList<string> Warnings)
{
    public double VertexReductionPercent => InputVertices == 0 ? 0 : (InputVertices - OutputVertices) * 100d / InputVertices;
    public double TriangleReductionPercent => InputTriangles == 0 ? 0 : (InputTriangles - OutputTriangles) * 100d / InputTriangles;
}

/// <summary>
/// Conservative OBJ repair/optimization. Writes only to a new output file, keeps
/// vt/vn declarations and face-corner attributes, and leaves section/material
/// directives in their original order. Simplification uses deterministic vertex
/// clustering; it is approximate and should be visually reviewed.
/// </summary>
public sealed class MeshRepairOptimizationService
{
    private const long MaxObjFileSize = 512L * 1024 * 1024;
    private const int MaxLineLength = 8 * 1024 * 1024;
    private const int MaxLines = 4_000_000;
    private const int MaxVertices = 2_000_000;
    private const int MaxTextureCoordinates = 2_000_000;
    private const int MaxNormals = 2_000_000;
    private const int MaxFaces = 2_000_000;
    private const int MaxTriangles = 10_000_000;
    private const int MaxFaceVertices = 256;
    private const int MaxFeatureEdges = 10_000_000;
    private const double SharpEdgeNormalDotThreshold = 0.7071067811865476;

    private sealed record FaceCorner(int V, string? Vt, string? Vn);
    private readonly record struct FeatureEdgeUse(int Count, double Nx, double Ny, double Nz, bool Sharp);
    private sealed class Triangle
    {
        public required FaceCorner[] Corners { get; set; }
        public required int LineIndex { get; init; }
        public bool Flip { get; set; }
    }

    public Task<MeshRepairResult> RepairAsync(string sourcePath, string outputPath, MeshRepairOptions? options = null, CancellationToken cancellationToken = default)
        => Task.Run(() => Repair(sourcePath, outputPath, options ?? new(), cancellationToken), cancellationToken);

    public MeshRepairResult Repair(string sourcePath, string outputPath, MeshRepairOptions options, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("OBJ source was not found.", sourcePath);
        FileSystemPathSafety.RejectReparsePoints(sourcePath, "Mesh repair source");
        if (!Path.GetExtension(sourcePath).Equals(".obj", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("Only OBJ mesh repair is supported.");
        if (options.DuplicateTolerance is double requestedTolerance && (requestedTolerance < 0 || !double.IsFinite(requestedTolerance))) throw new ArgumentOutOfRangeException(nameof(options.DuplicateTolerance));
        if (options.QualityPercent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(options.QualityPercent));

        string source = Path.GetFullPath(sourcePath), output = Path.GetFullPath(outputPath);
        if (new FileInfo(source).Length > MaxObjFileSize)
            throw new InvalidDataException($"The OBJ exceeds the repair file-size safety limit of {MaxObjFileSize / (1024 * 1024)} MiB.");
        if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase)) throw new IOException("Output must not overwrite the source OBJ.");
        if (File.Exists(output)) throw new IOException($"Output already exists: {output}");
        string outputDirectory = Path.GetDirectoryName(output)!;
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Mesh repair output path");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Mesh repair output directory");

        var lines = new List<string>();
        foreach (string line in File.ReadLines(source))
        {
            ct.ThrowIfCancellationRequested();
            if (line.Length > MaxLineLength)
                throw new InvalidDataException($"The OBJ contains a line longer than the {MaxLineLength:N0}-character repair safety limit.");
            if (lines.Count >= MaxLines)
                throw new InvalidDataException($"The OBJ exceeds the repair line-count safety limit of {MaxLines:N0}.");
            lines.Add(line);
        }
        var positions = new List<Point3D>();
        var positionSourceLines = new List<string>();
        var valid = new List<bool>();
        var vCountAtLine = new int[lines.Count];
        var vtCountAtLine = new int[lines.Count];
        var vnCountAtLine = new int[lines.Count];
        int vCount = 0, vtCount = 0, vnCount = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string[] p = Tokens(lines[i]);
            if (p.Length > 0 && p[0] == "v")
            {
                if (vCount >= MaxVertices) throw new InvalidDataException($"The OBJ exceeds the repair vertex safety limit of {MaxVertices:N0}.");
                vCount++;
                positionSourceLines.Add(lines[i]);
                double x = 0, y = 0, z = 0;
                bool validPosition = p.Length >= 4 &&
                    TryDouble(p[1], out x) &&
                    TryDouble(p[2], out y) &&
                    TryDouble(p[3], out z);
                if (validPosition && p.Length is 5 or 8)
                {
                    double weight = 0;
                    validPosition = TryDouble(p[4], out weight) && weight != 0;
                    if (validPosition)
                    {
                        x /= weight;
                        y /= weight;
                        z /= weight;
                        validPosition = double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z);
                    }
                }
                if (validPosition) { positions.Add(new Point3D(x,y,z)); valid.Add(true); }
                else { positions.Add(default); valid.Add(false); }
            }
            else if (p.Length > 0 && p[0] == "vt")
            {
                if (vtCount >= MaxTextureCoordinates) throw new InvalidDataException($"The OBJ exceeds the repair texture-coordinate safety limit of {MaxTextureCoordinates:N0}.");
                vtCount++;
            }
            else if (p.Length > 0 && p[0] == "vn")
            {
                if (vnCount >= MaxNormals) throw new InvalidDataException($"The OBJ exceeds the repair normal safety limit of {MaxNormals:N0}.");
                vnCount++;
            }
            vCountAtLine[i] = vCount; vtCountAtLine[i] = vtCount; vnCountAtLine[i] = vnCount;
        }

        if (positions.Count == 0) throw new InvalidDataException("OBJ contains no vertex declarations.");
        int inputVertices = 0;
        double minX = 0, minY = 0, minZ = 0;
        double maxX = 0, maxY = 0, maxZ = 0;
        for (int i = 0; i < positions.Count; i++)
        {
            if (!valid[i]) continue;
            Point3D point = positions[i];
            if (inputVertices == 0)
            {
                minX = maxX = point.X;
                minY = maxY = point.Y;
                minZ = maxZ = point.Z;
            }
            else
            {
                minX = Math.Min(minX, point.X);
                minY = Math.Min(minY, point.Y);
                minZ = Math.Min(minZ, point.Z);
                maxX = Math.Max(maxX, point.X);
                maxY = Math.Max(maxY, point.Y);
                maxZ = Math.Max(maxZ, point.Z);
            }
            inputVertices++;
        }

        var remap = Enumerable.Range(0, positions.Count).ToArray();
        double diagonal = 0;
        if (inputVertices > 0)
        {
            double dx = maxX - minX, dy = maxY - minY, dz = maxZ - minZ;
            double scale = Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz)));
            if (!double.IsFinite(scale))
            {
                // The true range exceeds the representable double range. Keep
                // the largest finite scale rather than collapsing the model
                // diagonal to zero and disabling the default tolerance.
                diagonal = double.MaxValue;
            }
            else if (scale > 0)
            {
                double normalizedLength = Math.Sqrt(
                    (dx / scale) * (dx / scale) +
                    (dy / scale) * (dy / scale) +
                    (dz / scale) * (dz / scale));
                diagonal = scale * normalizedLength;
                if (!double.IsFinite(diagonal))
                    diagonal = double.MaxValue;
            }
        }

        // An omitted tolerance scales with model bounds; an explicit value
        // remains an absolute distance in the OBJ coordinate system.
        double clusterTolerance = options.DuplicateTolerance ?? diagonal * 1e-6;
        if (options.QualityPercent < 100)
        {
            // Quality 99 => 0.01% of diagonal; quality 1 => 0.99% of diagonal.
            clusterTolerance = Math.Max(clusterTolerance, diagonal * (100 - options.QualityPercent) / 10000d);
        }
        HashSet<int> featureVertices = options.PreserveBoundariesAndSharpEdges && options.QualityPercent < 100
            ? FindFeatureVertices(lines, vCountAtLine, positions, valid, ct)
            : new HashSet<int>();
        var buckets = new Dictionary<(long,long,long), List<int>>();
        for (int i = 0; i < positions.Count; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (!valid[i]) continue;
            Point3D v = positions[i];
            var key = Bucket(v, clusterTolerance);
            int match = -1;
            if (clusterTolerance > 0)
            {
                for (int dx=-1; dx<=1 && match<0; dx++) for (int dy=-1; dy<=1 && match<0; dy++) for (int dz=-1; dz<=1 && match<0; dz++)
                    if (buckets.TryGetValue((key.Item1+dx,key.Item2+dy,key.Item3+dz), out var candidates))
                        foreach (int candidate in candidates) if (!featureVertices.Contains(i) && !featureVertices.Contains(candidate) && WithinTolerance(v, positions[candidate], clusterTolerance)) { match = remap[candidate]; break; }
            }
            if (match >= 0) remap[i] = match;
            else { remap[i] = i; if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new(); list.Add(i); }
        }

        var triangles = new List<Triangle>();
        var invalidFaceLines = new HashSet<int>();
        int inputTriangles = 0;
        int inputFaceCount = 0;
        for (int li=0; li<lines.Count; li++)
        {
            ct.ThrowIfCancellationRequested();
            string[] p = Tokens(lines[li]); if (p.Length == 0 || p[0] != "f") continue;
            if (inputFaceCount++ >= MaxFaces) throw new InvalidDataException($"The OBJ exceeds the repair face safety limit of {MaxFaces:N0}.");
            if (p.Length < 4 || p.Length - 1 > MaxFaceVertices) { invalidFaceLines.Add(li); continue; }
            var corners = new List<FaceCorner>(); bool ok = true;
            foreach (string token in p.Skip(1))
            {
                string[] parts = token.Split('/');
                if (parts.Length is < 1 or > 3 ||
                    (parts.Length == 2 && parts[1].Length == 0) ||
                    (parts.Length == 3 && parts[2].Length == 0) ||
                    !TryResolve(parts[0], vCountAtLine[li], out int vi) ||
                    !valid[vi])
                {
                    ok = false;
                    break;
                }

                string? uv = parts.Length > 1
                    ? ResolveAttribute(parts[1], vtCountAtLine[li])
                    : null;
                string? normal = parts.Length > 2
                    ? ResolveAttribute(parts[2], vnCountAtLine[li])
                    : null;

                if ((parts.Length > 1 && uv == null) ||
                    (parts.Length > 2 && normal == null))
                {
                    ok = false;
                    break;
                }

                corners.Add(new(vi, uv, normal));
            }
            if (!ok) { invalidFaceLines.Add(li); continue; }
            if (options.TriangulatePolygons)
            {
                if (!TryTriangulatePolygon(corners, positions, ct, out List<FaceCorner[]> faceTriangles))
                {
                    invalidFaceLines.Add(li);
                    continue;
                }

                if (inputTriangles > MaxTriangles - faceTriangles.Count)
                    throw new InvalidDataException(
                        $"The OBJ exceeds the repair generated-triangle safety limit of {MaxTriangles:N0}.");
                inputTriangles += faceTriangles.Count;
                foreach (FaceCorner[] faceTriangle in faceTriangles)
                {
                    FaceCorner[] remappedTriangle = faceTriangle
                        .Select(corner => corner with { V = remap[corner.V] })
                        .ToArray();
                    triangles.Add(new() { Corners = remappedTriangle, LineIndex = li });
                }
            }
            else if (corners.Count == 3)
            {
                if (inputTriangles >= MaxTriangles)
                    throw new InvalidDataException(
                        $"The OBJ exceeds the repair generated-triangle safety limit of {MaxTriangles:N0}.");
                inputTriangles++;
                FaceCorner[] remappedTriangle = corners
                    .Select(corner => corner with { V = remap[corner.V] })
                    .ToArray();
                triangles.Add(new() { Corners = remappedTriangle, LineIndex = li });
            }
            else
            {
                invalidFaceLines.Add(li);
            }
        }

        int degenerateRemoved = 0;
        if (options.RemoveDegenerateTriangles)
        {
            var retainedTriangles = new List<Triangle>(triangles.Count);
            for (int triangleIndex = 0; triangleIndex < triangles.Count; triangleIndex++)
            {
                if ((triangleIndex & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
                Triangle triangle = triangles[triangleIndex];
                FaceCorner[] corners = triangle.Corners;
                bool bad = corners[0].V == corners[1].V || corners[1].V == corners[2].V || corners[2].V == corners[0].V ||
                    IsDegenerateTriangle(
                        positions[Canonical(corners[0].V, remap)],
                        positions[Canonical(corners[1].V, remap)],
                        positions[Canonical(corners[2].V, remap)]);
                if (bad) degenerateRemoved++;
                else retainedTriangles.Add(triangle);
            }
            triangles = retainedTriangles;
        }
        int reoriented = options.RepairFaceWinding ? OrientTriangles(triangles, ct) : 0;

        var used = new SortedSet<int>();
        int processedCorners = 0;
        foreach (Triangle triangle in triangles)
        {
            foreach (FaceCorner corner in triangle.Corners)
            {
                if ((processedCorners++ & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
                used.Add(corner.V);
            }
        }
        if (!options.RemoveUnusedVertices)
        {
            for (int index = 0; index < positions.Count; index++)
            {
                if ((index & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
                if (valid[index]) used.Add(remap[index]);
            }
        }

        var compact = new Dictionary<int,int>();
        var outputPositions = new List<(Point3D Position, string SourceLine)>();
        foreach (int old in used)
        {
            if ((outputPositions.Count & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            if (!compact.ContainsKey(old))
            {
                compact[old] = outputPositions.Count + 1;
                outputPositions.Add((positions[old], positionSourceLines[old]));
            }
        }

        var uniqueRemappedVertices = new HashSet<int>();
        for (int index = 0; index < positions.Count; index++)
        {
            if ((index & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            if (valid[index]) uniqueRemappedVertices.Add(remap[index]);
        }
        int duplicatesMerged = inputVertices - uniqueRemappedVertices.Count;
        int unusedRemoved = Math.Max(0, uniqueRemappedVertices.Count - used.Count);

        var trianglesByLine = new Dictionary<int, List<Triangle>>();
        for (int triangleIndex = 0; triangleIndex < triangles.Count; triangleIndex++)
        {
            if ((triangleIndex & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            Triangle triangle = triangles[triangleIndex];
            if (!trianglesByLine.TryGetValue(triangle.LineIndex, out List<Triangle>? group))
                trianglesByLine.Add(triangle.LineIndex, group = new List<Triangle>());
            group.Add(triangle);
        }
        var sb = new StringBuilder(); bool wroteVertices = false;
        for (int li=0;li<lines.Count;li++)
        {
            if ((li & 1023) == 0) ct.ThrowIfCancellationRequested();
            string[] p=Tokens(lines[li]);
            if (p.Length>0 && p[0]=="v")
            {
                if (!wroteVertices) { foreach(var v in outputPositions) sb.AppendLine(v.SourceLine); wroteVertices=true; }
                continue;
            }
            if (p.Length>0 && p[0]=="f")
            {
                if (invalidFaceLines.Contains(li)) { sb.AppendLine($"# PORTING STUDIO: invalid source face preserved as comment: {lines[li]}"); continue; }
                if (trianglesByLine.TryGetValue(li,out var ts)) foreach(var t in ts)
                {
                    var c=t.Corners; if(t.Flip) c=new[]{c[0],c[2],c[1]};
                    sb.Append("f"); foreach(var corner in c) { sb.Append(' ').Append(compact[corner.V]); if(corner.Vt!=null || corner.Vn!=null) { sb.Append('/').Append(corner.Vt??""); if(corner.Vn!=null) sb.Append('/').Append(corner.Vn); } } sb.AppendLine();
                }
                continue;
            }
            sb.AppendLine(lines[li]);
        }
        if(!wroteVertices) foreach(var v in outputPositions) sb.AppendLine(v.SourceLine);
        WriteOutputAtomically(output, sb.ToString(), ct);

        var warnings=new List<string>();
        if(options.QualityPercent<100) warnings.Add("Vertex-cluster simplification is approximate; inspect silhouettes, UV seams and thin features before use.");
        if(options.QualityPercent<100 && options.PreserveBoundariesAndSharpEdges)
            warnings.Add($"Feature-aware clustering protected {featureVertices.Count:N0} vertices on open boundaries, non-manifold edges and sharp edges; this may reduce the achieved simplification ratio.");
        if (!string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(output), StringComparison.OrdinalIgnoreCase) && lines.Any(line => Tokens(line).FirstOrDefault() == "mtllib"))
            warnings.Add("MTL and texture dependencies were not copied or rebased. Keep the original relative dependency layout or run the OBJ preparation pipeline and validate the prepared folder.");
        if(invalidFaceLines.Count>0) warnings.Add($"{invalidFaceLines.Count} invalid face declarations were preserved as comments for manual review.");
        if(reoriented>0)
        {
            warnings.Add("Face winding was made locally consistent across manifold triangle adjacency; outward orientation is not guaranteed for open/non-manifold meshes.");
            if (vnCount > 0)
                warnings.Add("Existing explicit vertex normals were preserved, not recalculated. Review shading or regenerate normals after face-winding repair.");
        }
        if(triangles.Count==0) warnings.Add("No valid triangles remain after processing.");
        return new(output,inputVertices,outputPositions.Count,duplicatesMerged,unusedRemoved,inputTriangles,triangles.Count,degenerateRemoved,reoriented,invalidFaceLines.Count,0,0,warnings);
    }

    private static HashSet<int> FindFeatureVertices(
        IReadOnlyList<string> lines, IReadOnlyList<int> vertexCountsAtLine,
        IReadOnlyList<Point3D> positions, IReadOnlyList<bool> validPositions, CancellationToken cancellationToken)
    {
        var edges = new Dictionary<(int A, int B), FeatureEdgeUse>();
        var protectedVertices = new HashSet<int>();
        int faceCount = 0;
        for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] tokens = Tokens(lines[lineIndex]);
            if (tokens.Length == 0 || tokens[0] != "f") continue;
            if (faceCount++ >= MaxFaces) throw new InvalidDataException($"The OBJ exceeds the repair face safety limit of {MaxFaces:N0}.");
            if (tokens.Length < 4 || tokens.Length - 1 > MaxFaceVertices) continue;
            var vertices = new List<int>(tokens.Length - 1);
            bool validFace = true;
            foreach (string token in tokens.Skip(1))
            {
                string[] parts = token.Split('/');
                if (parts.Length is < 1 or > 3 || !TryResolve(parts[0], vertexCountsAtLine[lineIndex], out int index) || !validPositions[index]) { validFace = false; break; }
                vertices.Add(index);
            }
            if (!validFace || vertices.Distinct().Count() < 3)
            { foreach (int vertex in vertices) protectedVertices.Add(vertex); continue; }
            if (!TryGetPolygonNormal(vertices, positions, out double nx, out double ny, out double nz))
            { foreach (int vertex in vertices) protectedVertices.Add(vertex); continue; }
            for (int corner = 0; corner < vertices.Count; corner++)
            {
                int first = vertices[corner], second = vertices[(corner + 1) % vertices.Count];
                if (first == second) { protectedVertices.Add(first); continue; }
                var key = first < second ? (first, second) : (second, first);
                if (edges.TryGetValue(key, out FeatureEdgeUse previous))
                {
                    double alignment = Math.Abs(previous.Nx * nx + previous.Ny * ny + previous.Nz * nz);
                    bool sharp = previous.Sharp || (previous.Count == 1 && alignment < SharpEdgeNormalDotThreshold);
                    edges[key] = previous with { Count = Math.Min(3, previous.Count + 1), Sharp = sharp };
                }
                else
                {
                    if (edges.Count >= MaxFeatureEdges) throw new InvalidDataException($"Feature-aware simplification exceeds the {MaxFeatureEdges:N0}-edge safety limit.");
                    edges.Add(key, new FeatureEdgeUse(1, nx, ny, nz, false));
                }
            }
        }
        int processedEdges = 0;
        foreach (var edge in edges)
        {
            if ((processedEdges++ & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (edge.Value.Count != 2 || edge.Value.Sharp) { protectedVertices.Add(edge.Key.A); protectedVertices.Add(edge.Key.B); }
        }
        return protectedVertices;
    }

    private static bool TryGetPolygonNormal(IReadOnlyList<int> vertices, IReadOnlyList<Point3D> positions, out double nx, out double ny, out double nz)
    {
        nx = ny = nz = 0;
        Point3D origin = positions[vertices[0]];
        double scale = 0;
        foreach (int index in vertices)
        {
            Point3D point = positions[index];
            scale = Math.Max(scale, Math.Max(Math.Abs(point.X - origin.X), Math.Max(Math.Abs(point.Y - origin.Y), Math.Abs(point.Z - origin.Z))));
        }
        if (!double.IsFinite(scale) || scale == 0) return false;
        for (int i = 0; i < vertices.Count; i++)
        {
            Point3D a = positions[vertices[i]], b = positions[vertices[(i + 1) % vertices.Count]];
            double ax = (a.X - origin.X) / scale, ay = (a.Y - origin.Y) / scale, az = (a.Z - origin.Z) / scale;
            double bx = (b.X - origin.X) / scale, by = (b.Y - origin.Y) / scale, bz = (b.Z - origin.Z) / scale;
            nx += (ay - by) * (az + bz); ny += (az - bz) * (ax + bx); nz += (ax - bx) * (ay + by);
        }
        double magnitude = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!double.IsFinite(magnitude) || magnitude <= 1e-15) return false;
        nx /= magnitude; ny /= magnitude; nz /= magnitude;
        return true;
    }
    private static bool TryTriangulatePolygon(
        IReadOnlyList<FaceCorner> corners,
        IReadOnlyList<Point3D> positions,
        CancellationToken cancellationToken,
        out List<FaceCorner[]> triangles)
    {
        cancellationToken.ThrowIfCancellationRequested();
        triangles = new List<FaceCorner[]>();
        if (corners.Count < 3)
            return false;

        // Preserve triangles as declared, including degenerate ones, so the
        // repair stage can count and remove them instead of misclassifying the
        // entire source face as an untriangulatable polygon.
        if (corners.Count == 3)
        {
            triangles.Add(corners.ToArray());
            return true;
        }

        Point3D origin = positions[corners[0].V];
        double nx = 0, ny = 0, nz = 0;
        for (int i = 0; i < corners.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Point3D a = positions[corners[i].V];
            Point3D b = positions[corners[(i + 1) % corners.Count].V];
            double currentX = a.X - origin.X, currentY = a.Y - origin.Y, currentZ = a.Z - origin.Z;
            double nextX = b.X - origin.X, nextY = b.Y - origin.Y, nextZ = b.Z - origin.Z;
            nx += (currentY - nextY) * (currentZ + nextZ);
            ny += (currentZ - nextZ) * (currentX + nextX);
            nz += (currentX - nextX) * (currentY + nextY);
        }

        double ax = Math.Abs(nx), ay = Math.Abs(ny), az = Math.Abs(nz);
        double normalMagnitude = Math.Max(ax, Math.Max(ay, az));
        if (!double.IsFinite(normalMagnitude) || normalMagnitude == 0)
            return false;

        var projected = new Point[corners.Count];
        for (int i = 0; i < corners.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Point3D p = positions[corners[i].V];
            projected[i] = ax >= ay && ax >= az
                ? new Point(p.Y - origin.Y, p.Z - origin.Z)
                : ay >= ax && ay >= az
                    ? new Point(p.X - origin.X, p.Z - origin.Z)
                    : new Point(p.X - origin.X, p.Y - origin.Y);
        }

        double minX = projected.Min(p => p.X), maxX = projected.Max(p => p.X);
        double minY = projected.Min(p => p.Y), maxY = projected.Max(p => p.Y);
        double span = Math.Max(maxX - minX, maxY - minY);
        if (!double.IsFinite(span) || span <= 0)
            return false;

        double areaEpsilon = Math.Max(span * span * 1e-12, 1e-300);
        double coordinateEpsilon = Math.Max(span * 1e-12, 1e-150);

        for (int i = 0; i < projected.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Point a = projected[i], b = projected[(i + 1) % projected.Length];
            if (Math.Abs(a.X - b.X) <= coordinateEpsilon &&
                Math.Abs(a.Y - b.Y) <= coordinateEpsilon)
                return false;
        }

        double signedAreaTwice = 0;
        for (int i = 0; i < projected.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Point a = projected[i], b = projected[(i + 1) % projected.Length];
            signedAreaTwice += a.X * b.Y - b.X * a.Y;
        }

        if (!double.IsFinite(signedAreaTwice) || Math.Abs(signedAreaTwice) <= areaEpsilon)
            return false;

        for (int i = 0; i < projected.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Point a = projected[i], b = projected[(i + 1) % projected.Length];
            for (int j = i + 1; j < projected.Length; j++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (j == i || j == (i + 1) % projected.Length || (j + 1) % projected.Length == i)
                    continue;

                Point c = projected[j], d = projected[(j + 1) % projected.Length];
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
            cancellationToken.ThrowIfCancellationRequested();
            bool clipped = false;
            for (int i = 0; i < remaining.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int previous = remaining[(i - 1 + remaining.Count) % remaining.Count];
                int current = remaining[i];
                int next = remaining[(i + 1) % remaining.Count];
                Point a = projected[previous], b = projected[current], c = projected[next];

                if (orientation * Cross2D(a, b, c) <= areaEpsilon)
                    continue;

                bool containsOtherPoint = false;
                foreach (int candidate in remaining)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (candidate == previous || candidate == current || candidate == next)
                        continue;
                    if (PointInTriangle(projected[candidate], a, b, c, orientation, areaEpsilon))
                    {
                        containsOtherPoint = true;
                        break;
                    }
                }

                if (containsOtherPoint)
                    continue;

                triangles.Add(new[] { corners[previous], corners[current], corners[next] });
                remaining.RemoveAt(i);
                clipped = true;
                break;
            }

            if (!clipped)
            {
                triangles.Clear();
                return false;
            }
        }

        if (remaining.Count != 3)
        {
            triangles.Clear();
            return false;
        }

        triangles.Add(new[] { corners[remaining[0]], corners[remaining[1]], corners[remaining[2]] });
        return triangles.Count == corners.Count - 2;
    }

    private static double Cross2D(Point a, Point b, Point c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static bool SegmentsIntersect(
        Point a, Point b, Point c, Point d,
        double areaEpsilon, double coordinateEpsilon)
    {
        double abC = Cross2D(a, b, c), abD = Cross2D(a, b, d);
        double cdA = Cross2D(c, d, a), cdB = Cross2D(c, d, b);
        bool oppositeAB = (abC > areaEpsilon && abD < -areaEpsilon) ||
                          (abC < -areaEpsilon && abD > areaEpsilon);
        bool oppositeCD = (cdA > areaEpsilon && cdB < -areaEpsilon) ||
                          (cdA < -areaEpsilon && cdB > areaEpsilon);
        if (oppositeAB && oppositeCD)
            return true;

        return Math.Abs(abC) <= areaEpsilon && IsPointOnSegment(c, a, b, coordinateEpsilon) ||
               Math.Abs(abD) <= areaEpsilon && IsPointOnSegment(d, a, b, coordinateEpsilon) ||
               Math.Abs(cdA) <= areaEpsilon && IsPointOnSegment(a, c, d, coordinateEpsilon) ||
               Math.Abs(cdB) <= areaEpsilon && IsPointOnSegment(b, c, d, coordinateEpsilon);
    }

    private static bool IsPointOnSegment(Point p, Point a, Point b, double epsilon) =>
        p.X >= Math.Min(a.X, b.X) - epsilon && p.X <= Math.Max(a.X, b.X) + epsilon &&
        p.Y >= Math.Min(a.Y, b.Y) - epsilon && p.Y <= Math.Max(a.Y, b.Y) + epsilon;

    private static bool PointInTriangle(
        Point p, Point a, Point b, Point c, double orientation, double epsilon) =>
        orientation * Cross2D(a, b, p) >= -epsilon &&
        orientation * Cross2D(b, c, p) >= -epsilon &&
        orientation * Cross2D(c, a, p) >= -epsilon;

    private static void WriteOutputAtomically(string outputPath, string content, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(outputPath)!;
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Same-directory move keeps the final path invisible until the
            // complete file is ready and fails if another process created it.
            File.Move(temporaryPath, outputPath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static int OrientTriangles(List<Triangle> triangles, CancellationToken cancellationToken)
    {
        var edges = new Dictionary<(int, int), List<(int Face, int Direction)>>();
        for (int faceIndex = 0; faceIndex < triangles.Count; faceIndex++)
        {
            if ((faceIndex & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            for (int edgeIndex = 0; edgeIndex < 3; edgeIndex++)
            {
                int a = triangles[faceIndex].Corners[edgeIndex].V;
                int b = triangles[faceIndex].Corners[(edgeIndex + 1) % 3].V;
                if (a == b) continue;
                var key = a < b ? (a, b) : (b, a);
                int direction = a < b ? 1 : -1;
                if (!edges.TryGetValue(key, out List<(int Face, int Direction)>? uses))
                    edges[key] = uses = new List<(int Face, int Direction)>();
                uses.Add((faceIndex, direction));
            }
        }

        var adjacency = new List<(int Other, bool MustFlip)>[triangles.Count];
        for (int index = 0; index < adjacency.Length; index++)
        {
            if ((index & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            adjacency[index] = new List<(int Other, bool MustFlip)>();
        }

        int processedEdgeGroups = 0;
        foreach (List<(int Face, int Direction)> uses in edges.Values)
        {
            if ((processedEdgeGroups++ & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (uses.Count != 2) continue;
            var left = uses[0];
            var right = uses[1];
            bool mustFlip = left.Direction == right.Direction;
            adjacency[left.Face].Add((right.Face, mustFlip));
            adjacency[right.Face].Add((left.Face, mustFlip));
        }

        var seen = new bool[triangles.Count];
        int processedFaces = 0;
        for (int start = 0; start < triangles.Count; start++)
        {
            if ((start & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (seen[start]) continue;
            var queue = new Queue<int>();
            queue.Enqueue(start);
            seen[start] = true;
            while (queue.Count > 0)
            {
                if ((processedFaces++ & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
                int face = queue.Dequeue();
                foreach (var (other, mustFlip) in adjacency[face])
                {
                    bool desired = triangles[face].Flip ^ mustFlip;
                    if (!seen[other])
                    {
                        seen[other] = true;
                        triangles[other].Flip = desired;
                        queue.Enqueue(other);
                    }
                }
            }
        }

        int changed = 0;
        for (int index = 0; index < triangles.Count; index++)
        {
            if ((index & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (triangles[index].Flip) changed++;
        }
        return changed;
    }
    private static bool WithinTolerance(Point3D a, Point3D b, double tolerance)
    {
        double x = (double)a.X - b.X;
        double y = (double)a.Y - b.Y;
        double z = (double)a.Z - b.Z;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
            return false;

        double scale = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
        if (scale == 0)
            return true;
        if (scale > tolerance)
            return false;

        // Compare normalized lengths so squaring tiny/huge coordinates or the
        // tolerance cannot underflow to zero or overflow to infinity.
        double normalizedLength = Math.Sqrt(
            (x / scale) * (x / scale) +
            (y / scale) * (y / scale) +
            (z / scale) * (z / scale));
        return normalizedLength <= tolerance / scale;
    }
    private static bool IsDegenerateTriangle(Point3D a, Point3D b, Point3D c)
    {
        double abx = b.X - a.X, aby = b.Y - a.Y, abz = b.Z - a.Z;
        double acx = c.X - a.X, acy = c.Y - a.Y, acz = c.Z - a.Z;
        double scale = Math.Max(
            Math.Max(Math.Abs(abx), Math.Max(Math.Abs(aby), Math.Abs(abz))),
            Math.Max(Math.Abs(acx), Math.Max(Math.Abs(acy), Math.Abs(acz))));

        if (!double.IsFinite(scale) || scale == 0)
            return true;

        // Normalize before taking the cross product to avoid an absolute,
        // model-unit-dependent threshold and reduce overflow/underflow risk.
        abx /= scale; aby /= scale; abz /= scale;
        acx /= scale; acy /= scale; acz /= scale;

        double x = aby * acz - abz * acy;
        double y = abz * acx - abx * acz;
        double z = abx * acy - aby * acx;
        return x * x + y * y + z * z <= 1e-24;
    }
    private static int Canonical(int v,int[] remap)=>remap[v];
    private static (long,long,long) Bucket(Point3D v, double tolerance) => tolerance <= 0
        ? (BitConverter.DoubleToInt64Bits(v.X), BitConverter.DoubleToInt64Bits(v.Y), BitConverter.DoubleToInt64Bits(v.Z))
        : (BucketCoordinate(v.X, tolerance), BucketCoordinate(v.Y, tolerance), BucketCoordinate(v.Z, tolerance));
    private static long BucketCoordinate(double value, double tolerance)
    {
        double scaled = Math.Floor(value / tolerance);
        if (!double.IsFinite(scaled) || scaled < long.MinValue + 2d || scaled > long.MaxValue - 2d)
            return BitConverter.DoubleToInt64Bits(value);
        return (long)scaled;
    }
    private static bool TryDouble(string s,out double v)=>double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out v)&&double.IsFinite(v);
    private static bool TryResolve(string s,int count,out int index){index=-1;if(!int.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)||n==0)return false;index=n>0?n-1:count+n;return index>=0&&index<count;}
    private static string? ResolveAttribute(string s,int count)=>TryResolve(s,count,out int i)?(i+1).ToString(CultureInfo.InvariantCulture):null;
    private static string[] Tokens(string line){int hash=line.IndexOf('#');if(hash>=0)line=line[..hash];return line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);}
}
