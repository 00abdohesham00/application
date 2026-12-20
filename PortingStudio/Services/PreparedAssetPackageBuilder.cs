using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record PreparedAssetPackageProgress(
    string Stage,
    int CompletedModels,
    int TotalModels,
    string ModelRelativePath,
    string Message);

public sealed record PreparedAssetPackageResult(
    string OutputRoot,
    int ModelsPrepared,
    int FilesWritten,
    int SharedDependenciesDeduplicated,
    int TrianglesWritten,
    int InvalidFaces,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<MeshRepairResult>? Repairs = null);

/// <summary>
/// Builds a dependency-closed prepared OBJ package by running the existing OBJ preparation
/// pipeline for each selected model, then merging its outputs without overwriting files.
/// This creates a prepared asset folder, not an Xbox 360 executable/package.
/// </summary>
public sealed class PreparedAssetPackageBuilder
{
    private const int MaxModels = 256;
    private const int MaxPackageFiles = 100_000;
    private const long MaxPackageBytes = 4L * 1024 * 1024 * 1024;
    private const int MaxPackageTriangles = 20_000_000;
    private const int MaxWarnings = 10_000;

    private readonly ObjPreparationService _objPreparation;

    public PreparedAssetPackageBuilder(ObjPreparationService? objPreparation = null)
        => _objPreparation = objPreparation ?? new ObjPreparationService();

    public async Task<PreparedAssetPackageResult> BuildAsync(
        IEnumerable<string> selectedObjPaths,
        string projectRoot,
        string outputRoot,
        CancellationToken cancellationToken = default,
        MeshRepairOptions? meshRepairOptions = null,
        IProgress<PreparedAssetPackageProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(selectedObjPaths);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(projectRoot);
        string output = Path.GetFullPath(outputRoot);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Project root not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Project root");
        if (PathsOverlap(root, output)) throw new InvalidOperationException("Prepared output must be completely separate from the source project.");

        // Materialize the selected models with cancellation checks. Stop as soon
        // as the configured limit is exceeded instead of enumerating an unbounded
        // caller-provided sequence through LINQ.
        var selectedModels = new List<string>(Math.Min(MaxModels + 1, 16));
        var selectedModelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (IEnumerator<string> modelEnumerator = selectedObjPaths.GetEnumerator())
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!modelEnumerator.MoveNext())
                    break;
                string modelPath = Path.GetFullPath(modelEnumerator.Current);
                if (!selectedModelPaths.Add(modelPath))
                    continue;
                selectedModels.Add(modelPath);
                if (selectedModels.Count > MaxModels)
                    break;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        string[] models = selectedModels.ToArray();
        if (models.Length > MaxModels)
            throw new InvalidDataException($"A prepared package may contain at most {MaxModels} selected OBJ models.");
        if (models.Length == 0) throw new ArgumentException("Select at least one OBJ model.", nameof(selectedObjPaths));
        foreach (string model in models)
        {
            if (!IsWithin(root, model)) throw new InvalidOperationException($"Selected model is outside the project root: {model}");
            if (!File.Exists(model)) throw new FileNotFoundException("Selected OBJ model was not found.", model);
            FileSystemPathSafety.RejectReparsePoints(model, "Selected OBJ model");
            if (!Path.GetExtension(model).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Only OBJ files can be processed by this package builder: {model}");
            if (IsReparsePoint(model)) throw new InvalidOperationException($"Symbolic-link model is not accepted: {model}");
        }

        FileSystemPathSafety.RejectReparsePoints(output, "Prepared package output path");
        Directory.CreateDirectory(output);
        FileSystemPathSafety.RejectReparsePoints(output, "Prepared package output root");
        if (Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Choose a new or empty output folder. Existing package files will never be overwritten.");

        string temporaryRoot = Path.Combine(Path.GetTempPath(), "PortingStudio-Package-" + Guid.NewGuid().ToString("N"));
        string mergedRoot = Path.Combine(temporaryRoot, "merged");
        Directory.CreateDirectory(mergedRoot);
        var warnings = new List<string>();
        var repairs = new List<MeshRepairResult>();
        int triangles = 0, invalidFaces = 0, deduplicated = 0;
        long packageBytes = 0;
        var stagedByRelativePath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stagedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var committed = new List<string>();

        try
        {
            for (int i = 0; i < models.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relativeModel = Path.GetRelativePath(root, models[i]);
                progress?.Report(new PreparedAssetPackageProgress(
                    "Preparing", i, models.Length, relativeModel,
                    $"Preparing dependencies and triangulating {relativeModel} ({i + 1}/{models.Length})."));
                string modelStage = Path.Combine(temporaryRoot, "model-" + i.ToString("D4"));
                ObjPreparationResult result = await _objPreparation.PrepareAsync(
                    models[i], root, modelStage, cancellationToken).ConfigureAwait(false);
                if (!result.Success) throw new InvalidOperationException($"OBJ preparation failed for '{models[i]}': {result.Message}");

                int modelTriangles = result.TrianglesWritten;
                invalidFaces = checked(invalidFaces + result.InvalidFaces);
                foreach (string warning in result.Warnings)
                {
                    if (warnings.Count < MaxWarnings)
                        warnings.Add($"{Path.GetRelativePath(root, models[i])}: {warning}");
                    else if (warnings.Count == MaxWarnings)
                        warnings.Add("Additional package warnings were omitted after reaching the safety limit.");
                }

                if (meshRepairOptions is not null)
                {
                    string preparedModel = SafePath(modelStage, relativeModel);
                    if (!File.Exists(preparedModel))
                        throw new FileNotFoundException("The prepared OBJ was not found for the optional repair stage.", preparedModel);

                    string repairSource = preparedModel + ".repair-source-" + Guid.NewGuid().ToString("N") + ".obj";
                    File.Move(preparedModel, repairSource);
                    try
                    {
                        MeshRepairResult repair = await new MeshRepairOptimizationService()
                            .RepairAsync(repairSource, preparedModel, meshRepairOptions, cancellationToken)
                            .ConfigureAwait(false);
                        repairs.Add(repair with { OutputPath = SafePath(output, relativeModel) });
                        modelTriangles = repair.OutputTriangles;
                        invalidFaces = checked(invalidFaces + repair.InvalidFacesPreservedAsComments);
                        foreach (string warning in repair.Warnings)
                        {
                            if (warnings.Count < MaxWarnings)
                                warnings.Add($"{relativeModel} (repair): {warning}");
                            else if (warnings.Count == MaxWarnings)
                                warnings.Add("Additional package warnings were omitted after reaching the safety limit.");
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(repairSource)) File.Delete(repairSource); }
                        catch { /* temporary staged source cleanup must not hide a repair failure */ }
                    }
                }

                triangles = checked(triangles + modelTriangles);
                if (triangles > MaxPackageTriangles)
                    throw new InvalidDataException($"The prepared package exceeds the {MaxPackageTriangles:N0}-triangle aggregate safety limit.");

                foreach (string stagedFile in Directory.EnumerateFiles(modelStage, "*", SearchOption.AllDirectories))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsReparsePoint(stagedFile)) throw new InvalidOperationException($"Staged reparse-point file is not accepted: {stagedFile}");
                    string relative = Path.GetRelativePath(modelStage, stagedFile).Replace('\\', '/');
                    string normalizedKey = relative.Replace('/', Path.DirectorySeparatorChar);
                    long fileSize = new FileInfo(stagedFile).Length;
                    string hash = HashFile(stagedFile, cancellationToken);
                    if (stagedHashes.TryGetValue(normalizedKey, out string? existingHash))
                    {
                        if (!string.Equals(existingHash, hash, StringComparison.OrdinalIgnoreCase))
                            throw new IOException($"Two selected models require different files at the same package path '{relative}'. Resolve the source layout conflict before packaging.");
                        deduplicated++;
                        continue;
                    }
                    if (stagedByRelativePath.Count >= MaxPackageFiles)
                        throw new InvalidDataException($"The prepared package exceeds the {MaxPackageFiles:N0}-file safety limit.");
                    packageBytes = checked(packageBytes + fileSize);
                    if (packageBytes > MaxPackageBytes)
                        throw new InvalidDataException($"The prepared package exceeds the {MaxPackageBytes / (1024 * 1024 * 1024)} GiB aggregate size limit.");
                    string stagedDestination = SafePath(mergedRoot, normalizedKey);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagedDestination)!);
                    CopyFileWithCancellation(stagedFile, stagedDestination, cancellationToken);
                    stagedByRelativePath.Add(normalizedKey, stagedDestination);
                    stagedHashes.Add(normalizedKey, hash);
                }

                progress?.Report(new PreparedAssetPackageProgress(
                    "Prepared", i + 1, models.Length, relativeModel,
                    $"Prepared {relativeModel} ({i + 1}/{models.Length}); {modelTriangles:N0} triangles."));
            }

            // Preflight the complete output set before committing any files.
            foreach (string relative in stagedByRelativePath.Keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string destination = SafePath(output, relative);
                if (File.Exists(destination) || Directory.Exists(destination))
                    throw new IOException($"Package destination already exists: {destination}");
                EnsureNoReparsePointAncestors(output, destination);
            }

            try
            {
                foreach (var entry in stagedByRelativePath)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string destination = SafePath(output, entry.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    EnsureNoReparsePointAncestors(output, destination);
                    CopyFileWithCancellation(entry.Value, destination, cancellationToken);
                    committed.Add(destination);
                }
            }
            catch
            {
                foreach (string file in committed.AsEnumerable().Reverse())
                {
                    try { if (File.Exists(file)) File.Delete(file); } catch { /* preserve original failure */ }
                }
                throw;
            }

            progress?.Report(new PreparedAssetPackageProgress(
                "Complete", models.Length, models.Length, string.Empty,
                $"Prepared package committed successfully: {models.Length} model(s), {committed.Count} file(s)."));
            return new PreparedAssetPackageResult(output, models.Length, committed.Count, deduplicated,
                triangles, invalidFaces, warnings, repairs);
        }
        finally
        {
            try { if (Directory.Exists(temporaryRoot)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    temporaryRoot, "Prepared asset package temporary cleanup"); }
            catch { /* temp cleanup failure must not hide the preparation result */ }
        }
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        const int bufferSize = 128 * 1024;
        byte[] buffer = new byte[bufferSize];
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0)
                break;
            hash.AppendData(buffer, 0, read);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void CopyFileWithCancellation(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        const int bufferSize = 128 * 1024;
        byte[] buffer = new byte[bufferSize];

        bool destinationCreated = false;
        try
        {
            using var source = new FileStream(
                sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize, FileOptions.SequentialScan);
            using var destination = new FileStream(
                destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize, FileOptions.SequentialScan);
            destinationCreated = true;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = source.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                destination.Write(buffer, 0, read);
            }

            cancellationToken.ThrowIfCancellationRequested();
            destination.Flush();
        }
        catch
        {
            try
            {
                if (destinationCreated && File.Exists(destinationPath))
                    File.Delete(destinationPath);
            }
            catch
            {
                // Preserve the original copy or cancellation failure.
            }
            throw;
        }
    }

    private static string SafePath(string root, string relative)
    {
        if (Path.IsPathRooted(relative)) throw new InvalidOperationException("Rooted package path rejected.");
        string full = Path.GetFullPath(Path.Combine(root, relative));
        if (!IsWithin(root, full)) throw new InvalidOperationException("Package path traversal rejected.");
        return full;
    }

    private static bool IsWithin(string root, string path)
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fullRoot, fullPath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathsOverlap(string a, string b)
        => IsWithin(a, b) || IsWithin(b, a);

    private static bool IsReparsePoint(string path)
        => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void EnsureNoReparsePointAncestors(string root, string destination)
    {
        string current = Path.GetDirectoryName(destination)!;
        while (IsWithin(root, current))
        {
            if (Directory.Exists(current) && IsReparsePoint(current))
                throw new InvalidOperationException($"Output path contains a symbolic link or reparse point: {current}");
            if (string.Equals(Path.GetFullPath(current), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) break;
            string? parent = Path.GetDirectoryName(current);
            if (parent == null) break;
            current = parent;
        }
    }
}
