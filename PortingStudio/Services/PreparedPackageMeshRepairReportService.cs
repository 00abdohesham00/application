using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageMeshRepairReportItem(
    string SourceRelativePath,
    int InputVertices,
    int OutputVertices,
    int DuplicateVerticesMerged,
    int UnusedVerticesRemoved,
    int InputTriangles,
    int OutputTriangles,
    int DegenerateTrianglesRemoved,
    int FacesReoriented,
    int InvalidFacesPreservedAsComments,
    IReadOnlyList<string> Warnings);

public sealed record PreparedPackageMeshRepairReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    MeshRepairOptions Options,
    int ModelsRepaired,
    int TotalDuplicateVerticesMerged,
    int TotalUnusedVerticesRemoved,
    int TotalDegenerateTrianglesRemoved,
    int TotalFacesReoriented,
    int TotalInvalidFacesPreservedAsComments,
    IReadOnlyList<PreparedPackageMeshRepairReportItem> Items,
    IReadOnlyList<string> Limitations);

public sealed record PreparedPackageMeshRepairReportResult(
    string OutputPath,
    int ModelsRepaired,
    int TotalDuplicateVerticesMerged,
    int TotalUnusedVerticesRemoved,
    int TotalDegenerateTrianglesRemoved,
    int TotalFacesReoriented);

/// <summary>
/// Writes a portable audit report for the optional OBJ repair stage in a prepared package.
/// Report paths are package-relative; the original source project is never modified.
/// </summary>
public sealed class PreparedPackageMeshRepairReportService
{
    private const int MaximumModels = 256;
    private const int MaximumWarnings = 10_000;
    private const string ExpectedSchema = "PortingStudio.PreparedPackageMeshRepair.v1";

    public PreparedPackageMeshRepairReportResult CreateAndWrite(
        string packageRoot,
        IReadOnlyList<MeshRepairResult> repairs,
        MeshRepairOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentNullException.ThrowIfNull(repairs);
        ArgumentNullException.ThrowIfNull(options);

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        if (repairs.Count == 0)
            throw new ArgumentException("At least one repair result is required to create a repair report.", nameof(repairs));
        if (repairs.Count > MaximumModels)
            throw new InvalidDataException($"A repair report may contain at most {MaximumModels} models.");

        var items = new List<PreparedPackageMeshRepairReportItem>(repairs.Count);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int duplicateVertices = 0;
        int unusedVertices = 0;
        int degenerateTriangles = 0;
        int facesReoriented = 0;
        int invalidFaces = 0;
        int warningCount = 0;

        foreach (MeshRepairResult repair in repairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(repair);

            string repairedObjPath = Path.GetFullPath(repair.OutputPath);
            if (!IsWithin(root, repairedObjPath) || !File.Exists(repairedObjPath))
                throw new InvalidDataException($"Repaired OBJ is missing or outside the prepared package: {repair.OutputPath}");
            FileSystemPathSafety.RejectReparsePoints(repairedObjPath, "Repaired package OBJ");

            string relativePath = Path.GetRelativePath(root, repairedObjPath).Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(relativePath) ||
                Path.IsPathRooted(relativePath) ||
                relativePath.Split('/').Any(part => part is "" or "." or "..") ||
                !paths.Add(relativePath))
                throw new InvalidDataException($"Invalid or duplicate repaired OBJ path: {relativePath}");

            if (repair.InputVertices < 0 || repair.OutputVertices < 0 ||
                repair.DuplicateVerticesMerged < 0 || repair.UnusedVerticesRemoved < 0 ||
                repair.InputTriangles < 0 || repair.OutputTriangles < 0 ||
                repair.DegenerateTrianglesRemoved < 0 || repair.FacesReoriented < 0 ||
                repair.InvalidFacesPreservedAsComments < 0)
                throw new InvalidDataException($"Repair report contains negative geometry counts: {relativePath}");

            duplicateVertices = checked(duplicateVertices + repair.DuplicateVerticesMerged);
            unusedVertices = checked(unusedVertices + repair.UnusedVerticesRemoved);
            degenerateTriangles = checked(degenerateTriangles + repair.DegenerateTrianglesRemoved);
            facesReoriented = checked(facesReoriented + repair.FacesReoriented);
            invalidFaces = checked(invalidFaces + repair.InvalidFacesPreservedAsComments);

            string[] warnings = repair.Warnings
                .Take(Math.Max(0, MaximumWarnings - warningCount))
                .ToArray();
            warningCount += warnings.Length;
            items.Add(new PreparedPackageMeshRepairReportItem(
                relativePath,
                repair.InputVertices,
                repair.OutputVertices,
                repair.DuplicateVerticesMerged,
                repair.UnusedVerticesRemoved,
                repair.InputTriangles,
                repair.OutputTriangles,
                repair.DegenerateTrianglesRemoved,
                repair.FacesReoriented,
                repair.InvalidFacesPreservedAsComments,
                warnings));
        }

        var limitations = new List<string>
        {
            "This report records OBJ-level repair and does not certify Xbox 360 or Xenos compatibility.",
            "Existing explicit vertex normals are preserved; they are not automatically regenerated after winding repair.",
            "A successful repair does not prove that a source game's skeleton, animation, LOD, collision or runtime dependencies are supported."
        };
        if (options.QualityPercent < 100)
            limitations.Add("Vertex-cluster simplification is approximate and is not quadric-error edge collapse; inspect silhouettes, UV seams and thin features.");

        var report = new PreparedPackageMeshRepairReport(
            ExpectedSchema,
            DateTimeOffset.UtcNow,
            options,
            items.Count,
            duplicateVertices,
            unusedVertices,
            degenerateTriangles,
            facesReoriented,
            invalidFaces,
            items,
            limitations);

        string outputDirectory = Path.Combine(root, "Xbox360-Preparation", "MeshRepair");
        string outputPath = Path.Combine(outputDirectory, "mesh-repair-report.json");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Mesh repair report directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Mesh repair report directory");
        if (File.Exists(outputPath) || Directory.Exists(outputPath))
            throw new IOException("Mesh repair report already exists; reports are never overwritten.");

        string temporaryPath = outputPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputPath, overwrite: false);
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch { /* temporary report cleanup must not hide the original failure */ }
        }

        return new PreparedPackageMeshRepairReportResult(
            outputPath, items.Count, duplicateVertices, unusedVertices,
            degenerateTriangles, facesReoriented);
    }

    private static bool IsWithin(string root, string path)
    {
        string fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fullRoot, fullPath, StringComparison.OrdinalIgnoreCase);
    }
}
