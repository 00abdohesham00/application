using System.Text.Json;

namespace PortingStudio.Services;

public sealed record MeshSubmeshQuality(
    string MaterialName,
    int Vertices,
    int Triangles,
    int DegenerateTriangles,
    int RepeatedIndexTriangles,
    int OppositeNormalTriangles,
    int UvCoordinatesOutsideUnitRange,
    double MinimumX,
    double MinimumY,
    double MinimumZ,
    double MaximumX,
    double MaximumY,
    double MaximumZ,
    double MinimumU,
    double MinimumV,
    double MaximumU,
    double MaximumV,
    bool HasTangentFrames,
    int ReferencedVertices = 0,
    int UnreferencedVertices = 0,
    int VertexCacheMisses = 0,
    double EstimatedFifo16Acmr = 0,
    int ConnectedComponents = 0);

public sealed record MeshFileQuality(
    string SourceRelativePath,
    string IntermediateRelativePath,
    int Submeshes,
    int Vertices,
    int Triangles,
    int DegenerateTriangles,
    int RepeatedIndexTriangles,
    int OppositeNormalTriangles,
    IReadOnlyList<MeshSubmeshQuality> SubmeshDetails,
    IReadOnlyList<string> Warnings);

public sealed record PreparedPackageMeshQualityReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    int ModelsInspected,
    int TotalSubmeshes,
    int TotalVertices,
    int TotalTriangles,
    int DegenerateTriangles,
    int RepeatedIndexTriangles,
    int OppositeNormalTriangles,
    IReadOnlyList<MeshFileQuality> Files,
    IReadOnlyList<string> Limitations);

public sealed record PreparedPackageMeshQualityResult(
    string OutputPath,
    PreparedPackageMeshQualityReport Report);

/// <summary>
/// Performs geometry-quality checks on validated PSMB intermediates. This is
/// static mesh analysis, not skeletal, animation, collision, or engine validation.
/// </summary>
public sealed class PreparedPackageMeshQualityAnalyzer
{
    private const int MaximumModels = 256;
    private const string ExpectedPrefix = "Xbox360-Preparation/IntermediateMeshes/";

    public PreparedPackageMeshQualityResult AnalyzeAndWrite(
        string packageRoot,
        PreparedPackageMeshConversionResult conversion,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentNullException.ThrowIfNull(conversion);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        // Bind analysis to the exact PSMB files produced by the conversion
        // report. Matching only vertex/triangle counts would allow a replaced
        // intermediate with different geometry to be analyzed as if it were
        // the original conversion output.
        PreparedPackageMeshConversionVerificationResult initialVerification =
            new PreparedPackageMeshConversionReportVerifier().Verify(root, cancellationToken);
        if (!initialVerification.IsValid)
            throw new InvalidDataException(
                "Mesh quality analysis requires an intact, independently verified mesh-conversion report: " +
                string.Join("; ", initialVerification.Issues.Take(8)));

        if (conversion.Items.Count is < 1 or > MaximumModels)
            throw new InvalidDataException($"Mesh quality analysis requires between 1 and {MaximumModels} converted models.");

        string outputDirectory = Path.Combine(root, "Xbox360-Preparation", "MeshQuality");
        if (File.Exists(outputDirectory) || Directory.Exists(outputDirectory))
            throw new IOException("Mesh quality output already exists; use a fresh prepared package.");

        var files = new List<MeshFileQuality>(conversion.Items.Count);
        int totalSubmeshes = 0, totalVertices = 0, totalTriangles = 0;
        int totalDegenerate = 0, totalRepeated = 0, totalOpposite = 0;

        foreach (PreparedPackageMeshConversionItem item in conversion.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(item.OutputRelativePath) ||
                Path.IsPathRooted(item.OutputRelativePath) ||
                item.OutputRelativePath.Contains('\\') ||
                !item.OutputRelativePath.StartsWith(ExpectedPrefix, StringComparison.OrdinalIgnoreCase) ||
                item.OutputRelativePath.Split('/').Any(part => part is "" or "." or ".."))
                throw new InvalidDataException($"Unsafe mesh intermediate path: {item.OutputRelativePath}");

            string path = Path.GetFullPath(Path.Combine(root,
                item.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            string relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Mesh intermediate escapes the package root: {item.OutputRelativePath}");
            if (!File.Exists(path))
                throw new FileNotFoundException("Converted mesh intermediate is missing.", path);
            FileSystemPathSafety.RejectReparsePoints(path, "Mesh quality input");

            IndexedMeshBufferDocument document = new IndexedMeshBufferReader().Read(path, cancellationToken);
            if (document.Submeshes.Count != item.Submeshes ||
                document.VertexCount != item.Vertices ||
                document.TriangleCount != item.Triangles)
                throw new InvalidDataException($"Mesh quality input no longer matches conversion metadata: {item.OutputRelativePath}");

            var submeshDetails = document.Submeshes
                .Select(submesh => AnalyzeSubmesh(submesh, cancellationToken))
                .ToArray();
            var warnings = new List<string>();
            int degenerate = submeshDetails.Sum(value => value.DegenerateTriangles);
            int repeated = submeshDetails.Sum(value => value.RepeatedIndexTriangles);
            int opposite = submeshDetails.Sum(value => value.OppositeNormalTriangles);
            if (degenerate > 0) warnings.Add($"{degenerate} triangle(s) have near-zero geometric area.");
            if (repeated > 0) warnings.Add($"{repeated} triangle(s) repeat one or more vertex indices.");
            if (opposite > 0) warnings.Add($"{opposite} triangle(s) have geometric winding opposite to their averaged vertex normals.");
            if (submeshDetails.Any(value => value.UvCoordinatesOutsideUnitRange > 0))
                warnings.Add("One or more texture coordinates lie outside [0,1]; this may be intentional for wrapping or atlas layouts.");
            if (submeshDetails.Any(value => !value.HasTangentFrames))
                warnings.Add("One or more submeshes do not contain tangent frames.");
            if (submeshDetails.Any(value => value.UnreferencedVertices > 0))
                warnings.Add("One or more submeshes contain vertices not referenced by any triangle index.");
            if (submeshDetails.Any(value => value.ConnectedComponents > 1))
                warnings.Add("One or more submeshes contain disconnected geometry islands; review whether separate components are intentional.");
            if (submeshDetails.Any(value => value.EstimatedFifo16Acmr > 1.5))
                warnings.Add("One or more submeshes have high estimated FIFO-16 vertex-cache misses per triangle; index reordering may improve reuse.");

            files.Add(new MeshFileQuality(
                item.SourceRelativePath, item.OutputRelativePath,
                document.Submeshes.Count, document.VertexCount, document.TriangleCount,
                degenerate, repeated, opposite, submeshDetails, warnings));

            totalSubmeshes = checked(totalSubmeshes + document.Submeshes.Count);
            totalVertices = checked(totalVertices + document.VertexCount);
            totalTriangles = checked(totalTriangles + document.TriangleCount);
            totalDegenerate = checked(totalDegenerate + degenerate);
            totalRepeated = checked(totalRepeated + repeated);
            totalOpposite = checked(totalOpposite + opposite);
        }

        if (totalSubmeshes != conversion.TotalSubmeshes ||
            totalVertices != conversion.TotalVertices ||
            totalTriangles != conversion.TotalTriangles)
            throw new InvalidDataException("Mesh quality aggregate totals do not match the conversion result.");

        var report = new PreparedPackageMeshQualityReport(
            "PortingStudio.PreparedPackageMeshQuality.v1",
            DateTimeOffset.UtcNow,
            files.Count, totalSubmeshes, totalVertices, totalTriangles,
            totalDegenerate, totalRepeated, totalOpposite,
            files,
            [
                "Near-zero area uses a scale-relative geometric tolerance; flagged geometry requires visual/context review.",
                "Opposite winding is compared with averaged vertex normals and can be intentional for two-sided or unusual meshes.",
                "UV coordinates outside [0,1] may be intentional for wrapping and texture atlases.",
                "This report does not recover skeletons, skin weights, animation, LOD, collision, or engine-specific semantics.",
                "PSMB is an engine-neutral intermediate and this analysis does not establish Xbox 360 runtime compatibility."
            ]);

        cancellationToken.ThrowIfCancellationRequested();
        PreparedPackageMeshConversionVerificationResult finalVerification =
            new PreparedPackageMeshConversionReportVerifier().Verify(root, cancellationToken);
        if (!finalVerification.IsValid)
            throw new InvalidDataException(
                "Mesh conversion inputs changed during quality analysis: " +
                string.Join("; ", finalVerification.Issues.Take(8)));

        string preparationDirectory = Path.GetDirectoryName(outputDirectory)!;
        FileSystemPathSafety.RejectReparsePoints(preparationDirectory, "Mesh quality preparation directory");
        Directory.CreateDirectory(preparationDirectory);
        FileSystemPathSafety.RejectReparsePoints(preparationDirectory, "Mesh quality preparation directory");
        string stagingDirectory = outputDirectory + ".staging-" + Guid.NewGuid().ToString("N");
        string stagedOutputPath = Path.Combine(stagingDirectory, "mesh-quality-report.json");
        string temporary = stagedOutputPath + ".tmp-" + Guid.NewGuid().ToString("N");
        string outputPath = Path.Combine(outputDirectory, "mesh-quality-report.json");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(stagingDirectory);
            FileSystemPathSafety.RejectReparsePoints(stagingDirectory, "Mesh quality staging directory");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(true);
            }
            File.Move(temporary, stagedOutputPath, false);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stagingDirectory, outputDirectory);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            try
            {
                if (Directory.Exists(stagingDirectory))
                {
                    FileSystemPathSafety.RejectReparsePoints(stagingDirectory, "Mesh quality staging cleanup");
                    Directory.Delete(stagingDirectory, recursive: true);
                }
            }
            catch { }
        }

        return new PreparedPackageMeshQualityResult(outputPath, report);
    }

    private static MeshSubmeshQuality AnalyzeSubmesh(
        IndexedMeshSubmesh submesh,
        CancellationToken cancellationToken)
    {
        if (submesh.Vertices.Count == 0)
            throw new InvalidDataException("Mesh quality input contains an empty submesh.");

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        double minU = double.PositiveInfinity, minV = double.PositiveInfinity;
        double maxU = double.NegativeInfinity, maxV = double.NegativeInfinity;
        int outsideUv = 0;

        for (int vertexIndex = 0; vertexIndex < submesh.Vertices.Count; vertexIndex++)
        {
            if ((vertexIndex & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            IndexedMeshVertex vertex = submesh.Vertices[vertexIndex];
            minX = Math.Min(minX, vertex.PositionX); minY = Math.Min(minY, vertex.PositionY); minZ = Math.Min(minZ, vertex.PositionZ);
            maxX = Math.Max(maxX, vertex.PositionX); maxY = Math.Max(maxY, vertex.PositionY); maxZ = Math.Max(maxZ, vertex.PositionZ);
            minU = Math.Min(minU, vertex.TextureU); minV = Math.Min(minV, vertex.TextureV);
            maxU = Math.Max(maxU, vertex.TextureU); maxV = Math.Max(maxV, vertex.TextureV);
            if (vertex.TextureU < 0 || vertex.TextureU > 1 || vertex.TextureV < 0 || vertex.TextureV > 1)
                outsideUv++;
        }
        cancellationToken.ThrowIfCancellationRequested();

        double dx = maxX - minX, dy = maxY - minY, dz = maxZ - minZ;
        double diagonalSquared = dx * dx + dy * dy + dz * dz;
        double areaCrossThreshold = Math.Max(1e-24, diagonalSquared * diagonalSquared * 1e-20);
        int degenerate = 0, repeated = 0, opposite = 0;
        var referencedVertices = new HashSet<ushort>();
        int[] componentParents = Enumerable.Range(0, submesh.Vertices.Count).ToArray();
        byte[] componentRanks = new byte[submesh.Vertices.Count];
        var fifoCache = new Queue<ushort>();
        var fifoCacheSet = new HashSet<ushort>();
        int cacheMisses = 0;
        const int simulatedCacheSize = 16;
        IReadOnlyList<IndexedMeshTangent>? tangents = submesh.Tangents;

        int FindComponent(int vertex)
        {
            while (componentParents[vertex] != vertex)
            {
                componentParents[vertex] = componentParents[componentParents[vertex]];
                vertex = componentParents[vertex];
            }
            return vertex;
        }

        void JoinComponents(int left, int right)
        {
            int leftRoot = FindComponent(left);
            int rightRoot = FindComponent(right);
            if (leftRoot == rightRoot)
                return;
            if (componentRanks[leftRoot] < componentRanks[rightRoot])
                (leftRoot, rightRoot) = (rightRoot, leftRoot);
            componentParents[rightRoot] = leftRoot;
            if (componentRanks[leftRoot] == componentRanks[rightRoot])
                componentRanks[leftRoot]++;
        }

        void TrackVertex(ushort index)
        {
            referencedVertices.Add(index);
            if (fifoCacheSet.Add(index))
            {
                cacheMisses++;
                fifoCache.Enqueue(index);
                if (fifoCache.Count > simulatedCacheSize)
                    fifoCacheSet.Remove(fifoCache.Dequeue());
            }
        }

        for (int i = 0; i < submesh.Indices.Count; i += 3)
        {
            if ((i & 0xFFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            ushort ia = submesh.Indices[i], ib = submesh.Indices[i + 1], ic = submesh.Indices[i + 2];
            TrackVertex(ia);
            TrackVertex(ib);
            TrackVertex(ic);
            JoinComponents(ia, ib);
            JoinComponents(ib, ic);

            if (ia == ib || ib == ic || ia == ic)
            {
                repeated++;
                degenerate++;
                continue;
            }

            IndexedMeshVertex a = submesh.Vertices[ia], b = submesh.Vertices[ib], c = submesh.Vertices[ic];
            double abx = b.PositionX - a.PositionX, aby = b.PositionY - a.PositionY, abz = b.PositionZ - a.PositionZ;
            double acx = c.PositionX - a.PositionX, acy = c.PositionY - a.PositionY, acz = c.PositionZ - a.PositionZ;
            double nx = aby * acz - abz * acy;
            double ny = abz * acx - abx * acz;
            double nz = abx * acy - aby * acx;
            double areaCrossSquared = nx * nx + ny * ny + nz * nz;
            if (areaCrossSquared <= areaCrossThreshold)
            {
                degenerate++;
                continue;
            }

            double averageNormalX = a.NormalX + b.NormalX + c.NormalX;
            double averageNormalY = a.NormalY + b.NormalY + c.NormalY;
            double averageNormalZ = a.NormalZ + b.NormalZ + c.NormalZ;
            if (nx * averageNormalX + ny * averageNormalY + nz * averageNormalZ < 0)
                opposite++;
        }

        var componentRoots = new HashSet<int>();
        int referencedIndex = 0;
        foreach (ushort index in referencedVertices)
        {
            if ((referencedIndex++ & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            componentRoots.Add(FindComponent(index));
        }
        cancellationToken.ThrowIfCancellationRequested();
        int connectedComponents = componentRoots.Count;

        return new MeshSubmeshQuality(
            submesh.MaterialName, submesh.Vertices.Count, submesh.Indices.Count / 3,
            degenerate, repeated, opposite, outsideUv,
            minX, minY, minZ, maxX, maxY, maxZ,
            minU, minV, maxU, maxV,
            tangents is not null && tangents.Count == submesh.Vertices.Count,
            referencedVertices.Count,
            submesh.Vertices.Count - referencedVertices.Count,
            cacheMisses,
            submesh.Indices.Count == 0 ? 0 : (double)cacheMisses / (submesh.Indices.Count / 3),
            connectedComponents);
    }
}
