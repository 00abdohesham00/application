using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageVertexStreamItem(
    string SourceRelativePath,
    string OutputRelativePath,
    int Submeshes,
    int Vertices,
    int Triangles,
    int FilesVerified);

public sealed record PreparedPackageVertexStreamBatchResult(
    string PackageRoot,
    string OutputRoot,
    int ModelsDiscovered,
    int ModelsConverted,
    int TotalSubmeshes,
    int TotalVertices,
    int TotalTriangles,
    IReadOnlyList<PreparedPackageVertexStreamItem> Items,
    string ReportPath);

public sealed record PreparedPackageVertexStreamBatchReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    int ModelsDiscovered,
    int ModelsConverted,
    int TotalSubmeshes,
    int TotalVertices,
    int TotalTriangles,
    IReadOnlyList<PreparedPackageVertexStreamItem> Items,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Converts every validated PSMB intermediate in a prepared package into an
/// independently verified vertex/index stream package. The result remains an
/// application-defined intermediate, not a native XDK/XPR resource.
/// </summary>
public sealed class PreparedPackageVertexStreamBatchService
{
    private const int MaximumModels = 256;
    private const int MaximumSourceEntries = 250_000;
    private const string ReportName = "vertex-stream-batch-report.json";

    public static bool HasSources(string packageRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        string sourceRoot = Path.Combine(root, "Xbox360-Preparation", "IntermediateMeshes");
        if (!Directory.Exists(sourceRoot))
            return false;
        FileSystemPathSafety.RejectReparsePoints(sourceRoot, "Intermediate mesh folder");
        return EnumeratePsmbFiles(sourceRoot, cancellationToken).Length > 0;
    }

    public Task<PreparedPackageVertexStreamBatchResult> ConvertAsync(
        string packageRoot,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Convert(packageRoot, cancellationToken), cancellationToken);

    private static PreparedPackageVertexStreamBatchResult Convert(
        string packageRoot,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        string sourceRoot = Path.Combine(root, "Xbox360-Preparation", "IntermediateMeshes");
        if (!Directory.Exists(sourceRoot))
            throw new DirectoryNotFoundException("Validated intermediate mesh folder was not found. Convert prepared OBJ models to PSMB first.");
        FileSystemPathSafety.RejectReparsePoints(sourceRoot, "Intermediate mesh folder");

        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "VertexStreams");
        if (File.Exists(outputRoot) || Directory.Exists(outputRoot))
            throw new IOException("The vertex-stream batch output already exists. Use a fresh prepared package.");

        string[] sources = EnumeratePsmbFiles(sourceRoot, cancellationToken);
        if (sources.Length == 0)
            throw new InvalidDataException("The prepared package contains no PSMB intermediates to convert.");

        string stagingRoot = Path.Combine(root, ".portingstudio-vertexbatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        FileSystemPathSafety.RejectReparsePoints(stagingRoot, "Vertex-stream batch staging directory");

        try
        {
            var items = new List<PreparedPackageVertexStreamItem>(sources.Length);
            int totalSubmeshes = 0, totalVertices = 0, totalTriangles = 0;

            foreach (string source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourceRelative = Path.GetRelativePath(sourceRoot, source);
                string relativeDirectory = Path.GetDirectoryName(sourceRelative) ?? string.Empty;
                string packageName = Path.GetFileNameWithoutExtension(source) + ".vertex-streams";
                string stagedOutput = Path.Combine(stagingRoot, relativeDirectory, packageName);
                string publishedRelative = Path.Combine("Xbox360-Preparation", "VertexStreams",
                    relativeDirectory, packageName).Replace('\\', '/');

                Xbox360VertexStreamPackageResult converted =
                    new Xbox360VertexStreamPackageWriter().Write(source, stagedOutput, cancellationToken);
                if (!converted.Verification.IsValid)
                    throw new InvalidDataException(
                        $"Vertex-stream package verification failed for {sourceRelative}: " +
                        string.Join("; ", converted.Verification.Issues));

                Xbox360VertexStreamManifest manifest = converted.Manifest;
                var item = new PreparedPackageVertexStreamItem(
                    sourceRelative.Replace('\\', '/'),
                    publishedRelative,
                    manifest.SubmeshCount,
                    manifest.VertexCount,
                    manifest.TriangleCount,
                    converted.Verification.FilesVerified + 1);
                items.Add(item);
                totalSubmeshes = checked(totalSubmeshes + item.Submeshes);
                totalVertices = checked(totalVertices + item.Vertices);
                totalTriangles = checked(totalTriangles + item.Triangles);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var report = new PreparedPackageVertexStreamBatchReport(
                "PortingStudio.PreparedPackageVertexStreamBatch.v1",
                DateTimeOffset.UtcNow,
                sources.Length,
                items.Count,
                totalSubmeshes,
                totalVertices,
                totalTriangles,
                items,
                [
                    "Vertex/index streams are application-defined intermediates, not native Xbox 360 XG/XPR resources or compiled GPU fetch descriptors.",
                    "Skinning, bone indices/weights, vertex colors, morph targets, animation, LODs and collision streams are not represented.",
                    "Successful read-back verification proves package integrity and internal layout consistency, not target-game or hardware compatibility."
                ]);

            string reportPath = Path.Combine(stagingRoot, ReportName);
            using (var stream = new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }

            string outputParent = Path.GetDirectoryName(outputRoot)!;
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Vertex-stream output parent");
            Directory.CreateDirectory(outputParent);
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Vertex-stream output parent");
            if (File.Exists(outputRoot) || Directory.Exists(outputRoot))
                throw new IOException("The vertex-stream batch output was created by another process.");

            Directory.Move(stagingRoot, outputRoot);
            return new PreparedPackageVertexStreamBatchResult(
                root, outputRoot, sources.Length, items.Count, totalSubmeshes,
                totalVertices, totalTriangles, items,
                Path.Combine(outputRoot, ReportName));
        }
        finally
        {
            // Never recursively clean a staging path until its full path has
            // been checked for symbolic links or other reparse points.
            try
            {
                FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    stagingRoot, "Vertex-stream batch staging cleanup");
            }
            catch { }
        }
    }

    private static string[] EnumeratePsmbFiles(string root, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        int entriesVisited = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entriesVisited > MaximumSourceEntries)
                    throw new InvalidDataException(
                        $"Intermediate mesh folder exceeds the {MaximumSourceEntries} filesystem-entry safety limit.");
                FileSystemPathSafety.RejectReparsePoints(entry, "Intermediate mesh package entry");
                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                    continue;
                }

                if (!Path.GetExtension(entry).Equals(".psmb", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (files.Count >= MaximumModels)
                    throw new InvalidDataException($"Prepared package contains more than {MaximumModels} PSMB intermediates.");
                files.Add(Path.GetFullPath(entry));
            }
        }

        return files.OrderBy(path => Path.GetRelativePath(root, path), StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
