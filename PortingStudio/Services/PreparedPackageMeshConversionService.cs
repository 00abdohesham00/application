using System.IO;

namespace PortingStudio.Services;

public sealed record PreparedPackageMeshConversionItem(
    string SourceRelativePath,
    string OutputRelativePath,
    int Submeshes,
    int Vertices,
    int Triangles,
    int Indices,
    bool ReadBackValidated,
    IReadOnlyList<string> Warnings);

public sealed record PreparedPackageMeshConversionResult(
    string PackageRoot,
    string OutputRoot,
    int ModelsDiscovered,
    int ModelsConverted,
    int TotalSubmeshes,
    int TotalVertices,
    int TotalTriangles,
    IReadOnlyList<PreparedPackageMeshConversionItem> Items);

/// <summary>
/// Converts every prepared OBJ in a dependency-closed package to a validated,
/// engine-neutral PSMB intermediate. It does not emit Xbox 360-native resources.
/// </summary>
public sealed class PreparedPackageMeshConversionService
{
    private const int MaximumModels = 256;
    private const long MaximumOutputBytes = 2L * 1024 * 1024 * 1024;

    public Task<PreparedPackageMeshConversionResult> ConvertAsync(
        string packageRoot,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Convert(packageRoot, cancellationToken), cancellationToken);

    private static PreparedPackageMeshConversionResult Convert(
        string packageRoot,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        if (IsReparsePoint(root))
            throw new InvalidOperationException("Prepared package root cannot be a symbolic link or reparse point.");

        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "IntermediateMeshes");
        if (File.Exists(outputRoot) || Directory.Exists(outputRoot))
            throw new IOException("The intermediate mesh output folder already exists. Use a fresh prepared package.");

        string[] sources = EnumerateObjFiles(root, cancellationToken);
        if (sources.Length == 0)
            throw new InvalidDataException("The prepared package contains no OBJ models to convert.");

        // Stage beside the final output so publication is a same-volume directory
        // rename. This avoids exposing partially converted packages and avoids
        // cross-volume copy behavior for large asset batches.
        string stagingRoot = Path.Combine(root, ".portingstudio-meshbatch-" + Guid.NewGuid().ToString("N"));
        string stagingOutput = Path.Combine(stagingRoot, "IntermediateMeshes");
        Directory.CreateDirectory(stagingOutput);
        var items = new List<PreparedPackageMeshConversionItem>(sources.Length);
        long totalBytes = 0;

        try
        {
            foreach (string source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, source);
                string outputRelative = Path.ChangeExtension(relative, ".psmb");
                string stagedOutput = SafePath(stagingOutput, outputRelative);
                Directory.CreateDirectory(Path.GetDirectoryName(stagedOutput)!);

                IndexedMeshVerifiedExportResult verified =
                    new IndexedMeshBufferExporter().ExportWithReadBackValidation(source, stagedOutput);

                long fileLength = new FileInfo(stagedOutput).Length;
                totalBytes = checked(totalBytes + fileLength);
                if (totalBytes > MaximumOutputBytes)
                    throw new InvalidDataException("Batch PSMB output exceeds the 2 GiB safety limit.");

                IndexedMeshExportResult export = verified.Export;
                items.Add(new PreparedPackageMeshConversionItem(
                    relative.Replace('\\', '/'),
                    Path.Combine("Xbox360-Preparation", "IntermediateMeshes", outputRelative).Replace('\\', '/'),
                    export.PartsWritten,
                    export.VertexCount,
                    export.TriangleCount,
                    export.IndexCount,
                    verified.IsValid,
                    export.Warnings));
            }

            cancellationToken.ThrowIfCancellationRequested();
            int totalSubmeshes = 0;
            int totalVertices = 0;
            int totalTriangles = 0;
            foreach (PreparedPackageMeshConversionItem item in items)
            {
                totalSubmeshes = checked(totalSubmeshes + item.Submeshes);
                totalVertices = checked(totalVertices + item.Vertices);
                totalTriangles = checked(totalTriangles + item.Triangles);
            }

            var result = new PreparedPackageMeshConversionResult(
                root, outputRoot, sources.Length, items.Count,
                totalSubmeshes, totalVertices, totalTriangles, items);

            string outputParent = Path.GetDirectoryName(outputRoot)!;
            Directory.CreateDirectory(outputParent);
            if (IsReparsePoint(outputParent))
                throw new InvalidOperationException("The intermediate mesh output parent cannot be a symbolic link or reparse point.");
            if (File.Exists(outputRoot) || Directory.Exists(outputRoot))
                throw new IOException("The intermediate mesh output folder was created by another process.");

            // Directory.Move publishes the complete batch in one same-volume
            // operation. If another process wins the destination race, this fails
            // without replacing or deleting that process's output.
            Directory.Move(stagingOutput, outputRoot);
            return result;
        }
        catch
        {
            // Never remove outputRoot here: it may have been created by another
            // process after the initial preflight. Only our uniquely named stage
            // directory is safe to clean up.
            throw;
        }
        finally
        {
            try { if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, true); } catch { }
        }
    }

    private static string[] EnumerateObjFiles(string root, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsReparsePoint(entry))
                    throw new InvalidOperationException($"Prepared package contains a reparse point: {entry}");

                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                    continue;
                }

                if (Path.GetExtension(entry).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                {
                    if (files.Count >= MaximumModels)
                        throw new InvalidDataException($"Prepared package contains more than {MaximumModels} OBJ models.");
                    files.Add(Path.GetFullPath(entry));
                }
            }
        }

        return files.OrderBy(path => Path.GetRelativePath(root, path), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string SafePath(string root, string relative)
    {
        if (Path.IsPathRooted(relative) ||
            relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar })
                .Any(part => part is "" or "." or ".."))
            throw new InvalidOperationException("Unsafe relative mesh output path rejected.");

        string fullRoot = Path.GetFullPath(root);
        string fullPath = Path.GetFullPath(Path.Combine(fullRoot, relative));
        string prefix = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Mesh output path escapes its destination folder.");
        return fullPath;
    }

    private static bool IsReparsePoint(string path)
        => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
