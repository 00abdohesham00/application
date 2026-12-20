using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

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

public sealed record PreparedPackageMeshConversionReportFile(
    string RelativePath,
    long SizeBytes,
    string Sha256,
    int Submeshes,
    int Vertices,
    int Triangles,
    int Indices);

public sealed record PreparedPackageMeshConversionReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    int ModelsDiscovered,
    int ModelsConverted,
    int TotalSubmeshes,
    int TotalVertices,
    int TotalTriangles,
    IReadOnlyList<PreparedPackageMeshConversionReportFile> Files,
    IReadOnlyList<string> Limitations);

public sealed record PreparedPackageMeshConversionVerificationResult(
    bool IsValid,
    int FilesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Independently verifies a batch mesh-conversion report, its file hashes,
/// and the geometry counts read back from each PSMB intermediate.
/// </summary>
public sealed class PreparedPackageMeshConversionReportVerifier
{
    private const long MaximumReportBytes = 16L * 1024 * 1024;
    private const int MaximumReportFiles = 256;
    private const string ExpectedSchema = "PortingStudio.PreparedPackageMeshConversion.v1";

    public PreparedPackageMeshConversionVerificationResult Verify(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "IntermediateMeshes");
        string reportPath = Path.Combine(outputRoot, "mesh-conversion-report.json");
        if (!File.Exists(reportPath))
            return new PreparedPackageMeshConversionVerificationResult(false, 0,
                ["Mesh-conversion report is missing."]);
        FileSystemPathSafety.RejectReparsePoints(reportPath, "Mesh-conversion report");

        var reportInfo = new FileInfo(reportPath);
        if (reportInfo.Length > MaximumReportBytes)
            return new PreparedPackageMeshConversionVerificationResult(false, 0,
                ["Mesh-conversion report exceeds the 16 MiB verification limit."]);

        PreparedPackageMeshConversionReport? report;
        try
        {
            byte[] reportBytes;
            using (var reportStream = new FileStream(
                reportPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan))
            {
                if (reportStream.Length is <= 0 or > MaximumReportBytes)
                    return new PreparedPackageMeshConversionVerificationResult(false, 0,
                        ["Mesh-conversion report changed outside its supported size limit."]);
                reportBytes = new byte[checked((int)reportStream.Length)];
                reportStream.ReadExactly(reportBytes);
                if (reportStream.ReadByte() != -1 || reportStream.Length != reportBytes.LongLength)
                    return new PreparedPackageMeshConversionVerificationResult(false, 0,
                        ["Mesh-conversion report changed while it was being read."]);
            }
            using JsonDocument document = JsonDocument.Parse(reportBytes,
                new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                HasDuplicateProperties(document.RootElement))
                return new PreparedPackageMeshConversionVerificationResult(false, 0,
                    ["Mesh-conversion report must be a JSON object without duplicate property names."]);
            report = document.RootElement.Deserialize<PreparedPackageMeshConversionReport>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new PreparedPackageMeshConversionVerificationResult(false, 0,
                [$"Mesh-conversion report could not be read: {ex.Message}"]);
        }

        if (report is null || report.Schema != ExpectedSchema || report.Files is null)
            return new PreparedPackageMeshConversionVerificationResult(false, 0,
                ["Mesh-conversion report schema or file inventory is missing or unsupported."]);
        if (report.Files.Count is < 1 or > MaximumReportFiles)
            return new PreparedPackageMeshConversionVerificationResult(false, 0,
                [$"Mesh-conversion report must contain between 1 and {MaximumReportFiles} converted files."]);
        if (report.GeneratedUtc == default || report.Limitations is null || report.Limitations.Count == 0 ||
            report.ModelsDiscovered < 1 || report.ModelsConverted < 1 ||
            report.TotalSubmeshes < 1 || report.TotalVertices < 3 || report.TotalTriangles < 1 ||
            report.ModelsDiscovered != report.ModelsConverted ||
            report.ModelsConverted != report.Files.Count)
            return new PreparedPackageMeshConversionVerificationResult(false, 0,
                ["Mesh-conversion report timestamp, limitations or summary counts are inconsistent."]);

        var issues = new List<string>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int verified = 0, submeshes = 0, vertices = 0, triangles = 0;

        foreach (PreparedPackageMeshConversionReportFile? entry in report.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is null || string.IsNullOrWhiteSpace(entry.RelativePath) ||
                Path.IsPathRooted(entry.RelativePath) || entry.RelativePath.Contains('\\') ||
                entry.RelativePath.Split('/').Any(part => part is "" or "." or "..") ||
                !entry.RelativePath.StartsWith("Xbox360-Preparation/IntermediateMeshes/",
                    StringComparison.OrdinalIgnoreCase) ||
                !Path.GetExtension(entry.RelativePath).Equals(".psmb", StringComparison.OrdinalIgnoreCase) ||
                !paths.Add(entry.RelativePath) ||
                entry.SizeBytes <= 0 || entry.Submeshes < 1 || entry.Vertices < 3 ||
                entry.Triangles < 1 || entry.Indices < 3 ||
                (long)entry.Triangles * 3 != entry.Indices ||
                string.IsNullOrWhiteSpace(entry.Sha256) || entry.Sha256.Length != 64 ||
                !entry.Sha256.All(Uri.IsHexDigit))
            {
                issues.Add($"Invalid or duplicate mesh report entry: {entry?.RelativePath ?? "<null>"}");
                continue;
            }

            string filePath = Path.GetFullPath(Path.Combine(root,
                entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            string relativeToOutput = Path.GetRelativePath(outputRoot, filePath);
            if (Path.IsPathRooted(relativeToOutput) || relativeToOutput == ".." ||
                relativeToOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                issues.Add($"Mesh report path escapes the intermediate output folder: {entry.RelativePath}");
                continue;
            }

            try
            {
                if (!File.Exists(filePath))
                {
                    issues.Add($"Missing PSMB intermediate: {entry.RelativePath}");
                    continue;
                }
                FileSystemPathSafety.RejectReparsePoints(filePath, "PSMB intermediate");
                var info = new FileInfo(filePath);
                if (info.Length != entry.SizeBytes)
                {
                    issues.Add($"PSMB size mismatch: {entry.RelativePath}");
                    continue;
                }

                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    string hash = ComputeSha256(stream, cancellationToken);
                    if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add($"PSMB SHA-256 mismatch: {entry.RelativePath}");
                        continue;
                    }
                }

                IndexedMeshBufferDocument document = new IndexedMeshBufferReader().Read(filePath, cancellationToken);
                long actualIndices = document.Submeshes.Sum(mesh => (long)mesh.Indices.Count);
                if (document.Submeshes.Count != entry.Submeshes ||
                    document.VertexCount != entry.Vertices ||
                    document.TriangleCount != entry.Triangles ||
                    actualIndices != entry.Indices)
                {
                    issues.Add($"PSMB geometry metadata mismatch: {entry.RelativePath}");
                    continue;
                }

                // The hash pass and geometry read use separate file handles. Re-hash
                // after parsing so a concurrent replacement between those passes
                // cannot be accepted as the bytes whose digest was just verified.
                using (var confirmationStream = new FileStream(
                    filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.SequentialScan))
                {
                    if (confirmationStream.Length != entry.SizeBytes ||
                        !string.Equals(ComputeSha256(confirmationStream, cancellationToken),
                            entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add($"PSMB changed during verification: {entry.RelativePath}");
                        continue;
                    }
                }

                submeshes = checked(submeshes + document.Submeshes.Count);
                vertices = checked(vertices + document.VertexCount);
                triangles = checked(triangles + document.TriangleCount);
                verified++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException or InvalidOperationException)
            {
                issues.Add($"Could not verify PSMB intermediate {entry.RelativePath}: {ex.Message}");
            }
        }

        var actualPsmbPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(outputRoot))
        {
            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(outputRoot);
            int scannedEntries = 0;
            while (pendingDirectories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string directory = pendingDirectories.Pop();
                FileSystemPathSafety.RejectReparsePoints(directory, "Mesh conversion output directory");
                foreach (string entryPath in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++scannedEntries > MaximumReportFiles * 16)
                    {
                        issues.Add("Mesh conversion output exceeds the bounded directory-entry scan limit.");
                        pendingDirectories.Clear();
                        break;
                    }
                    FileAttributes attributes = File.GetAttributes(entryPath);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        issues.Add($"Mesh conversion output contains a reparse point: {Path.GetRelativePath(root, entryPath)}");
                        continue;
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pendingDirectories.Push(entryPath);
                        continue;
                    }
                    if (!Path.GetExtension(entryPath).Equals(".psmb", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string relativePath = Path.GetRelativePath(root, entryPath).Replace('\\', '/');
                    if (actualPsmbPaths.Count >= MaximumReportFiles)
                    {
                        issues.Add($"Mesh conversion output exceeds the {MaximumReportFiles} PSMB file limit.");
                        break;
                    }
                    actualPsmbPaths.Add(relativePath);
                }
            }
        }
        foreach (string unexpected in actualPsmbPaths.Except(paths, StringComparer.OrdinalIgnoreCase))
            issues.Add($"Unlisted PSMB intermediate: {unexpected}");
        foreach (string missing in paths.Except(actualPsmbPaths, StringComparer.OrdinalIgnoreCase))
            issues.Add($"Reported PSMB intermediate is missing from the output inventory: {missing}");

        if (submeshes != report.TotalSubmeshes || vertices != report.TotalVertices ||
            triangles != report.TotalTriangles)
            issues.Add("Mesh-conversion report aggregate geometry totals do not match the verified PSMB files.");

        return new PreparedPackageMeshConversionVerificationResult(
            issues.Count == 0 && verified == report.Files.Count, verified, issues);
    }
    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name) || HasDuplicateProperties(property.Value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                if (HasDuplicateProperties(item)) return true;
        }
        return false;
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return System.Convert.ToHexString(hash.GetHashAndReset());
    }
}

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
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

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
                    new IndexedMeshBufferExporter().ExportWithReadBackValidation(
                        source, stagedOutput, cancellationToken: cancellationToken);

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

            // Keep a portable, independently auditable inventory beside the generated
            // intermediates. The outer package manifest will hash this report too.
            var reportFiles = new List<PreparedPackageMeshConversionReportFile>(items.Count);
            foreach (PreparedPackageMeshConversionItem item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // OutputRelativePath includes the Xbox360-Preparation/IntermediateMeshes prefix;
                // map it back to the batch staging directory without trusting arbitrary paths.
                string meshRelative = Path.GetRelativePath(outputRoot, Path.Combine(root,
                    item.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                string stagedMesh = SafePath(stagingOutput, meshRelative);
                var info = new FileInfo(stagedMesh);
                using var stream = new FileStream(stagedMesh, FileMode.Open, FileAccess.Read, FileShare.Read);
                string sha256 = ComputeSha256(stream, cancellationToken);
                reportFiles.Add(new PreparedPackageMeshConversionReportFile(
                    item.OutputRelativePath, info.Length, sha256, item.Submeshes,
                    item.Vertices, item.Triangles, item.Indices));
            }

            var report = new PreparedPackageMeshConversionReport(
                "PortingStudio.PreparedPackageMeshConversion.v1", DateTimeOffset.UtcNow,
                sources.Length, items.Count, totalSubmeshes, totalVertices, totalTriangles,
                reportFiles,
                ["PSMB is an engine-neutral intermediate, not an Xbox 360-native mesh resource.",
                 "Read-back validation proves serialization consistency, not target-engine or hardware compatibility."]);
            string reportPath = Path.Combine(stagingOutput, "mesh-conversion-report.json");
            using (var reportStream = new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(reportStream, report, new JsonSerializerOptions { WriteIndented = true });
                reportStream.Flush(true);
            }

            string outputParent = Path.GetDirectoryName(outputRoot)!;
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Intermediate mesh output path");
            Directory.CreateDirectory(outputParent);
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Intermediate mesh output parent");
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
            try { if (Directory.Exists(stagingRoot)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    stagingRoot, "Prepared mesh conversion staging cleanup"); } catch { }
        }
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return System.Convert.ToHexString(hash.GetHashAndReset());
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
