using System.Globalization;
using System.Numerics;
using System.Text;

namespace PortingStudio.Services;

public sealed record MeshRepairOptions(
    double DuplicateTolerance = 0.000001,
    bool RemoveUnusedVertices = true,
    bool RemoveDegenerateTriangles = true,
    bool RepairFaceWinding = true,
    bool TriangulatePolygons = true,
    int QualityPercent = 100);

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
    IReadOnlyList<string> Warnings,
    int BoundaryEdgeCount = 0,
    int NonManifoldEdgeCount = 0,
    int WindingConflictCount = 0,
    int DuplicateFaceCount = 0)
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
    private const long MaximumSourceBytes = 256L * 1024 * 1024;
    private const int MaximumSourceLines = 5_000_000;
    private const int MaximumSourceLineLength = 1_000_000;
    private const int MaximumTopologyTriangles = 500_000;

    private sealed record FaceCorner(int V, string? Vt, string? Vn);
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
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("OBJ source was not found.", sourcePath);
        if (!Path.GetExtension(sourcePath).Equals(".obj", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("Only OBJ mesh repair is supported.");
        if (options.DuplicateTolerance < 0 || !double.IsFinite(options.DuplicateTolerance)) throw new ArgumentOutOfRangeException(nameof(options.DuplicateTolerance));
        if (options.QualityPercent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(options.QualityPercent));

        string source = Path.GetFullPath(sourcePath), output = Path.GetFullPath(outputPath);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(source, output, pathComparison)) throw new IOException("Output must not overwrite the source OBJ.");
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException($"Output path already exists: {output}");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string outputDirectory = Path.GetDirectoryName(output)!;
        if (HasReparsePointInPath(outputDirectory)) throw new InvalidOperationException("Output path cannot contain symbolic links or reparse points.");

        var lines = new List<string>();
        // Keep the input handle open for the complete read so the size check cannot
        // be bypassed by replacing or growing the source between validation and read.
        using (var sourceStream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var reader = new StreamReader(sourceStream, detectEncodingFromByteOrderMarks: true))
        {
            if (sourceStream.Length > MaximumSourceBytes)
                throw new InvalidDataException(
                    $"OBJ exceeds the {MaximumSourceBytes / (1024 * 1024)} MB mesh-repair input limit.");

            string? sourceLine;
            while ((sourceLine = reader.ReadLine()) is not null)
            {
                ct.ThrowIfCancellationRequested();
                if (sourceLine.Length > MaximumSourceLineLength)
                    throw new InvalidDataException(
                        $"OBJ contains a line longer than the {MaximumSourceLineLength:N0}-character mesh-repair limit.");
                if (lines.Count >= MaximumSourceLines)
                    throw new InvalidDataException(
                        $"OBJ exceeds the {MaximumSourceLines:N0}-line mesh-repair limit.");
                lines.Add(sourceLine);
            }
        }
        var positions = new List<Vector3>();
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
                vCount++;
                positionSourceLines.Add(lines[i]);
                if (p.Length >= 4 && TryFloat(p[1], out float x) && TryFloat(p[2], out float y) && TryFloat(p[3], out float z)) { positions.Add(new(x,y,z)); valid.Add(true); }
                else { positions.Add(default); valid.Add(false); }
            }
            else if (p.Length > 0 && p[0] == "vt") vtCount++;
            else if (p.Length > 0 && p[0] == "vn") vnCount++;
            vCountAtLine[i] = vCount; vtCountAtLine[i] = vtCount; vnCountAtLine[i] = vnCount;
        }

        if (positions.Count == 0) throw new InvalidDataException("OBJ contains no vertex declarations.");
        int inputVertices = valid.Count(v => v);
        var remap = Enumerable.Range(0, positions.Count).ToArray();
        double clusterTolerance = options.DuplicateTolerance;
        if (options.QualityPercent < 100)
        {
            Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
            foreach (var v in positions.Where((_, i) => valid[i])) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
            double dx = (double)max.X - min.X, dy = (double)max.Y - min.Y, dz = (double)max.Z - min.Z;
            double diagonal = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            // Quality 99 => 0.01% of diagonal; quality 1 => 0.99% of diagonal.
            if (double.IsFinite(diagonal)) clusterTolerance = Math.Max(clusterTolerance, diagonal * (100 - options.QualityPercent) / 10000d);
        }
        var buckets = new Dictionary<(long,long,long), List<int>>();
        for (int i = 0; i < positions.Count; i++)
        {
            if (!valid[i]) continue;
            Vector3 v = positions[i];
            var key = Bucket(v, clusterTolerance);
            int match = -1;
            if (clusterTolerance > 0)
            {
                for (int dx=-1; dx<=1 && match<0; dx++) for (int dy=-1; dy<=1 && match<0; dy++) for (int dz=-1; dz<=1 && match<0; dz++)
                    if (buckets.TryGetValue((key.Item1+dx,key.Item2+dy,key.Item3+dz), out var candidates))
                        foreach (int candidate in candidates) if (DistanceSquared(v, positions[candidate]) <= clusterTolerance * clusterTolerance) { match = remap[candidate]; break; }
            }
            if (match >= 0) remap[i] = match;
            else { remap[i] = i; if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new(); list.Add(i); }
        }

        var triangulationVertices = positions
            .Select(position => ((double)position.X, (double)position.Y, (double)position.Z))
            .ToList();
        var triangles = new List<Triangle>();
        void AddTriangle(Triangle triangle)
        {
            if (triangles.Count >= MaximumTopologyTriangles)
                throw new InvalidDataException(
                    $"OBJ exceeds the {MaximumTopologyTriangles:N0}-triangle mesh repair topology limit.");
            triangles.Add(triangle);
        }
        var invalidFaceLines = new HashSet<int>();
        int inputTriangles = 0;
        for (int li=0; li<lines.Count; li++)
        {
            ct.ThrowIfCancellationRequested();
            string[] p = Tokens(lines[li]); if (p.Length == 0 || p[0] != "f") continue;
            if (p.Length < 4) { invalidFaceLines.Add(li); continue; }
            var corners = new List<FaceCorner>(); bool ok = true;
            foreach (string token in p.Skip(1))
            {
                string[] parts = token.Split('/');
                if (!TryResolve(parts[0], vCountAtLine[li], out int vi) || !valid[vi]) { ok=false; break; }
                string? uv = parts.Length > 1 && parts[1].Length > 0 ? ResolveAttribute(parts[1], vtCountAtLine[li]) : null;
                string? normal = parts.Length > 2 && parts[2].Length > 0 ? ResolveAttribute(parts[2], vnCountAtLine[li]) : null;
                if ((parts.Length > 1 && parts[1].Length > 0 && uv == null) || (parts.Length > 2 && parts[2].Length > 0 && normal == null)) { ok=false; break; }
                corners.Add(new(remap[vi], uv, normal));
            }
            if (!ok) { invalidFaceLines.Add(li); continue; }
            int n = corners.Count - 2; inputTriangles += n;
            if (options.TriangulatePolygons && corners.Count == 3)
            {
                AddTriangle(new() { Corners = corners.ToArray(), LineIndex = li });
            }
            else if (options.TriangulatePolygons)
            {
                // Reuse the preparation pipeline's conservative ear clipper. A
                // triangle fan is not valid for every concave polygon and can
                // silently create geometry outside the source face.
                string[] triangulationCorners = corners
                    .Select(corner => (corner.V + 1).ToString(CultureInfo.InvariantCulture))
                    .ToArray();

                if (ObjPreparationService.TryTriangulateFace(
                        triangulationCorners, triangulationVertices,
                        out List<(int A, int B, int C)> triangulated, out _))
                {
                    foreach (var triangle in triangulated)
                    {
                        AddTriangle(new()
                        {
                            Corners = new[]
                            {
                                corners[triangle.A],
                                corners[triangle.B],
                                corners[triangle.C]
                            },
                            LineIndex = li
                        });
                    }
                }
                else
                {
                    invalidFaceLines.Add(li);
                }
            }
            else if (corners.Count == 3)
            {
                AddTriangle(new() { Corners = corners.ToArray(), LineIndex = li });
            }
            else
            {
                invalidFaceLines.Add(li);
            }
        }

        int degenerateRemoved = 0;
        if (options.RemoveDegenerateTriangles)
        {
            triangles.RemoveAll(t => { var c=t.Corners; bool bad=c[0].V==c[1].V||c[1].V==c[2].V||c[2].V==c[0].V || Area2(positions[Canonical(c[0].V,remap)],positions[Canonical(c[1].V,remap)],positions[Canonical(c[2].V,remap)]) < 1e-20; if(bad)degenerateRemoved++; return bad; });
        }
        (int boundaryEdges, int nonManifoldEdges, int duplicateFaces) = CountEdgeClasses(triangles);
        int windingConflicts = 0;
        int reoriented = options.RepairFaceWinding ? OrientTriangles(triangles, out windingConflicts) : 0;

        var used = triangles.SelectMany(t=>t.Corners).Select(c=>c.V).ToHashSet();
        if (!options.RemoveUnusedVertices) foreach (int i in Enumerable.Range(0,positions.Count).Where(i=>valid[i])) used.Add(remap[i]);
        var compact = new Dictionary<int,int>(); var outputPositions = new List<(Vector3 Position, string SourceLine)>();
        foreach (int old in used.OrderBy(i=>i)) if (!compact.ContainsKey(old)) { compact[old]=outputPositions.Count+1; outputPositions.Add((positions[old], positionSourceLines[old])); }
        int duplicatesMerged = inputVertices - positions.Select((v,i)=>(v,i)).Where(x=>valid[x.i]).Select(x=>remap[x.i]).Distinct().Count();
        int unusedRemoved = Math.Max(0, positions.Select((_,i)=>i).Where(i=>valid[i]).Select(i=>remap[i]).Distinct().Count()-used.Count);

        var trianglesByLine = triangles.GroupBy(t=>t.LineIndex).ToDictionary(g=>g.Key,g=>g.ToList());
        var sb = new StringBuilder(); bool wroteVertices = false;
        for (int li=0;li<lines.Count;li++)
        {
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

        // Stage beside the destination and commit with a no-overwrite rename. This
        // prevents a concurrent file creation from being silently replaced and keeps
        // partially written OBJ data out of the final output path.
        string temporaryOutput = Path.Combine(
            outputDirectory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            ct.ThrowIfCancellationRequested();
            using (var stream = new FileStream(
                temporaryOutput, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(sb.ToString());
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporaryOutput, output, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryOutput))
                File.Delete(temporaryOutput);
        }

        var warnings=new List<string>();
        if(options.QualityPercent<100) warnings.Add("Vertex-cluster simplification is approximate; inspect silhouettes, UV seams and thin features before use.");
        if (!string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(output), pathComparison) && lines.Any(line => Tokens(line).FirstOrDefault() == "mtllib"))
            warnings.Add("MTL and texture dependencies were not copied or rebased. Keep the original relative dependency layout or run the OBJ preparation pipeline and validate the prepared folder.");
        if(invalidFaceLines.Count>0) warnings.Add($"{invalidFaceLines.Count} invalid face declarations were preserved as comments for manual review.");
        if(reoriented>0) warnings.Add("Face winding was made locally consistent across manifold triangle adjacency; outward orientation is not guaranteed for open/non-manifold meshes.");
        if(windingConflicts>0) warnings.Add($"The mesh contains {windingConflicts} contradictory winding constraints. At least one non-orientable or inconsistently duplicated region could not be made globally consistent; inspect it manually.");
        if(boundaryEdges>0) warnings.Add($"The prepared mesh contains {boundaryEdges} boundary edges. These may be intentional open surfaces or holes; verify before export.");
        if(nonManifoldEdges>0) warnings.Add($"The prepared mesh contains {nonManifoldEdges} non-manifold edges shared by more than two triangles. Automatic winding propagation does not repair these edges.");
        if(duplicateFaces>0) warnings.Add($"The prepared mesh contains {duplicateFaces} duplicate triangles using the same vertex indices. Review and remove unintended overlapping faces.");
        if(triangles.Count==0) warnings.Add("No valid triangles remain after processing.");
        return new(output,inputVertices,outputPositions.Count,duplicatesMerged,unusedRemoved,inputTriangles,triangles.Count,degenerateRemoved,reoriented,invalidFaceLines.Count,0,0,warnings,boundaryEdges,nonManifoldEdges,windingConflicts,duplicateFaces);
    }

    private static bool HasReparsePointInPath(string path)
    {
        string full = Path.GetFullPath(path);
        DirectoryInfo? current = new DirectoryInfo(full);
        while (current != null)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            current = current.Parent;
        }
        return false;
    }

    private static (int BoundaryEdges, int NonManifoldEdges, int DuplicateFaces) CountEdgeClasses(List<Triangle> triangles)
    {
        var edgeUse = new Dictionary<(int A, int B), int>();
        var faceUse = new HashSet<(int A, int B, int C)>();
        int duplicateFaces = 0;

        foreach (Triangle triangle in triangles)
        {
            int faceA = triangle.Corners[0].V;
            int faceB = triangle.Corners[1].V;
            int faceC = triangle.Corners[2].V;
            if (faceA > faceB) (faceA, faceB) = (faceB, faceA);
            if (faceB > faceC) (faceB, faceC) = (faceC, faceB);
            if (faceA > faceB) (faceA, faceB) = (faceB, faceA);
            if (!faceUse.Add((faceA, faceB, faceC)))
                duplicateFaces++;

            for (int i = 0; i < 3; i++)
            {
                int first = triangle.Corners[i].V;
                int second = triangle.Corners[(i + 1) % 3].V;
                if (first == second)
                    continue;

                var key = first < second ? (first, second) : (second, first);
                edgeUse[key] = edgeUse.GetValueOrDefault(key) + 1;
            }
        }

        int boundary = edgeUse.Count(edge => edge.Value == 1);
        int nonManifold = edgeUse.Count(edge => edge.Value > 2);
        return (boundary, nonManifold, duplicateFaces);
    }

    private static int OrientTriangles(List<Triangle> triangles, out int conflicts)
    {
        var edges=new Dictionary<(int,int),List<(int Face,int Direction)>>();
        for(int fi=0;fi<triangles.Count;fi++) for(int e=0;e<3;e++) { int a=triangles[fi].Corners[e].V,b=triangles[fi].Corners[(e+1)%3].V; if(a==b)continue; var key=a<b?(a,b):(b,a); int dir=a<b?1:-1; if(!edges.TryGetValue(key,out var l))edges[key]=l=new(); l.Add((fi,dir)); }
        var adj=Enumerable.Range(0,triangles.Count).Select(_=>new List<(int Other,bool MustFlip)>()).ToArray();
        foreach(var list in edges.Values) if(list.Count==2) { var a=list[0];var b=list[1]; bool flip=a.Direction==b.Direction;adj[a.Face].Add((b.Face,flip));adj[b.Face].Add((a.Face,flip)); }
        var seen=new bool[triangles.Count]; int changed=0; conflicts=0;
        for(int start=0;start<triangles.Count;start++) if(!seen[start]) { var q=new Queue<int>();q.Enqueue(start);seen[start]=true;while(q.Count>0){int f=q.Dequeue();foreach(var (other,mustFlip) in adj[f]){bool desired=triangles[f].Flip ^ mustFlip;if(!seen[other]){seen[other]=true;triangles[other].Flip=desired;q.Enqueue(other);}else if(f<other && triangles[other].Flip!=desired){conflicts++;}}} }
        foreach(var t in triangles)if(t.Flip)changed++; return changed;
    }
    private static double DistanceSquared(Vector3 a, Vector3 b)
    {
        double x=(double)a.X-b.X, y=(double)a.Y-b.Y, z=(double)a.Z-b.Z;
        return x*x+y*y+z*z;
    }
    private static double Area2(Vector3 a, Vector3 b, Vector3 c)
    {
        double abx=(double)b.X-a.X, aby=(double)b.Y-a.Y, abz=(double)b.Z-a.Z;
        double acx=(double)c.X-a.X, acy=(double)c.Y-a.Y, acz=(double)c.Z-a.Z;
        double x=aby*acz-abz*acy, y=abz*acx-abx*acz, z=abx*acy-aby*acx;
        return x*x+y*y+z*z;
    }
    private static int Canonical(int v,int[] remap)=>remap[v];
    private static (long,long,long) Bucket(Vector3 v, double tolerance) => tolerance <= 0
        ? (BitConverter.SingleToInt32Bits(v.X), BitConverter.SingleToInt32Bits(v.Y), BitConverter.SingleToInt32Bits(v.Z))
        : (BucketCoordinate(v.X, tolerance), BucketCoordinate(v.Y, tolerance), BucketCoordinate(v.Z, tolerance));
    private static long BucketCoordinate(float value, double tolerance)
    {
        double scaled = Math.Floor(value / tolerance);
        if (!double.IsFinite(scaled) || scaled < long.MinValue + 2d || scaled > long.MaxValue - 2d)
            return BitConverter.SingleToInt32Bits(value);
        return (long)scaled;
    }
    private static bool TryFloat(string s,out float v)=>float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out v)&&float.IsFinite(v);
    private static bool TryResolve(string s,int count,out int index){index=-1;if(!int.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)||n==0)return false;index=n>0?n-1:count+n;return index>=0&&index<count;}
    private static string? ResolveAttribute(string s,int count)=>TryResolve(s,count,out int i)?(i+1).ToString(CultureInfo.InvariantCulture):null;
    private static string[] Tokens(string line){int hash=line.IndexOf('#');if(hash>=0)line=line[..hash];return line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);}
}
