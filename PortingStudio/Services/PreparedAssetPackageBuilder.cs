using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record PreparedAssetPackageResult(
    string OutputRoot,
    int ModelsPrepared,
    int FilesWritten,
    int SharedDependenciesDeduplicated,
    int TrianglesWritten,
    int InvalidFaces,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Builds a dependency-closed prepared OBJ package by running the existing OBJ preparation
/// pipeline for each selected model, then merging its outputs without overwriting files.
/// This creates a prepared asset folder, not an Xbox 360 executable/package.
/// </summary>
public sealed class PreparedAssetPackageBuilder
{
    private const int MaximumSelectedModels = 10_000;
    private const int MaximumPackageFiles = 1_000_000;
    private const int MaximumPackageEntries = 2_000_000;
    private const long MaximumPackageBytes = 8L * 1024 * 1024 * 1024;
    private const int MaximumWarnings = 10_000;
    private static StringComparer FileSystemPathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly ObjPreparationService _objPreparation;

    public PreparedAssetPackageBuilder(ObjPreparationService? objPreparation = null)
        => _objPreparation = objPreparation ?? new ObjPreparationService();

    public async Task<PreparedAssetPackageResult> BuildAsync(
        IEnumerable<string> selectedObjPaths,
        string projectRoot,
        string outputRoot,
        CancellationToken cancellationToken = default,
        IProgress<(int Completed, int Total, string Current)>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(selectedObjPaths);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(projectRoot);
        string output = Path.GetFullPath(outputRoot);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Project root not found: {root}");
        if (HasReparsePointInPath(root)) throw new InvalidOperationException("Project root cannot pass through a symbolic link or reparse point.");
        if (PathsOverlap(root, output)) throw new InvalidOperationException("Prepared output must be completely separate from the source project.");

        var modelList = new List<string>();
        var uniqueModels = new HashSet<string>(FileSystemPathComparer);
        int selectedPathCount = 0;
        foreach (string? selectedPath in selectedObjPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++selectedPathCount > MaximumSelectedModels)
                throw new InvalidDataException(
                    $"Package selection exceeds the {MaximumSelectedModels:N0}-path limit.");
            if (string.IsNullOrWhiteSpace(selectedPath))
                throw new ArgumentException("Selected model paths cannot be empty.", nameof(selectedObjPaths));
            string fullPath = Path.GetFullPath(selectedPath);
            if (uniqueModels.Add(fullPath))
                modelList.Add(fullPath);
        }
        string[] models = modelList.ToArray();
        if (models.Length == 0) throw new ArgumentException("Select at least one OBJ model.", nameof(selectedObjPaths));
        foreach (string model in models)
        {
            if (!IsWithin(root, model)) throw new InvalidOperationException($"Selected model is outside the project root: {model}");
            if (!File.Exists(model)) throw new FileNotFoundException("Selected OBJ model was not found.", model);
            if (!Path.GetExtension(model).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Only OBJ files can be processed by this package builder: {model}");
            if (HasReparsePointInPath(model)) throw new InvalidOperationException($"Model path cannot pass through a symbolic link or reparse point: {model}");
        }

        // Check every existing path component before creating anything. Checking only
        // the final directory misses a symlink/junction in one of its parent folders.
        if (HasReparsePointInPath(output))
            throw new InvalidOperationException("Output path cannot pass through a symbolic link or reparse point.");
        Directory.CreateDirectory(output);
        if (HasReparsePointInPath(output))
            throw new InvalidOperationException("Output path changed to a symbolic link or reparse point during creation.");
        if (Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Choose a new or empty output folder. Existing package files will never be overwritten.");

        string temporaryRoot = Path.Combine(Path.GetTempPath(), "PortingStudio-Package-" + Guid.NewGuid().ToString("N"));
        string mergedRoot = Path.Combine(temporaryRoot, "merged");
        Directory.CreateDirectory(mergedRoot);
        var warnings = new List<string>();
        int omittedWarnings = 0;
        long stagedBytes = 0;
        int triangles = 0, invalidFaces = 0, deduplicated = 0;
        var stagedByRelativePath = new Dictionary<string, string>(FileSystemPathComparer);
        var stagedHashes = new Dictionary<string, string>(FileSystemPathComparer);
        var committed = new List<string>();
        var createdOutputDirectories = new List<string>();

        try
        {
            for (int i = 0; i < models.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report((i, models.Length, $"Preparing {Path.GetFileName(models[i])}"));
                string modelStage = Path.Combine(temporaryRoot, "model-" + i.ToString("D4"));
                ObjPreparationResult result = await _objPreparation.PrepareAsync(
                    models[i], root, modelStage, cancellationToken).ConfigureAwait(false);
                if (!result.Success) throw new InvalidOperationException($"OBJ preparation failed for '{models[i]}': {result.Message}");
                progress?.Report((i + 1, models.Length, $"Prepared {Path.GetFileName(models[i])}; collecting dependencies"));
                triangles = checked(triangles + result.TrianglesWritten);
                invalidFaces = checked(invalidFaces + result.InvalidFaces);
                foreach (string warning in result.Warnings)
                {
                    string qualifiedWarning = $"{Path.GetRelativePath(root, models[i])}: {warning}";
                    if (warnings.Count < MaximumWarnings - 1)
                        warnings.Add(qualifiedWarning);
                    else
                        omittedWarnings++;
                }

                foreach (string stagedFile in EnumerateSafeFiles(modelStage, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report((i + 1, models.Length, $"Collecting {Path.GetFileName(stagedFile)}"));
                    string relative = Path.GetRelativePath(modelStage, stagedFile).Replace('\\', '/');
                    string normalizedKey = relative.Replace('/', Path.DirectorySeparatorChar);
                    if (stagedHashes.TryGetValue(normalizedKey, out string? existingHash))
                    {
                        string duplicateHash = HashFile(stagedFile, cancellationToken);
                        if (!string.Equals(existingHash, duplicateHash, StringComparison.OrdinalIgnoreCase))
                            throw new IOException($"Two selected models require different files at the same package path '{relative}'. Resolve the source layout conflict before packaging.");
                        deduplicated++;
                        continue;
                    }
                    if (stagedByRelativePath.Count >= MaximumPackageFiles)
                        throw new InvalidDataException(
                            $"Prepared package exceeds the {MaximumPackageFiles:N0}-file limit.");
                    string stagedDestination = SafePath(mergedRoot, normalizedKey);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagedDestination)!);
                    (string hash, long fileBytes) = CopyAndHashFile(
                        stagedFile, stagedDestination, MaximumPackageBytes - stagedBytes, cancellationToken);
                    stagedBytes = checked(stagedBytes + fileBytes);
                    stagedByRelativePath.Add(normalizedKey, stagedDestination);
                    stagedHashes.Add(normalizedKey, hash);
                }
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

            progress?.Report((models.Length, models.Length, $"Writing {stagedByRelativePath.Count:N0} package files"));
            try
            {
                int committedCount = 0;
                foreach (var entry in stagedByRelativePath)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string destination = SafePath(output, entry.Key);
                    CreateDirectoriesTracked(
                        output, Path.GetDirectoryName(destination)!, createdOutputDirectories);
                    EnsureNoReparsePointAncestors(output, destination);
                    CopyFile(entry.Value, destination, cancellationToken);
                    committed.Add(destination);
                    committedCount++;
                    progress?.Report((models.Length, models.Length, $"Writing package file {committedCount:N0}/{stagedByRelativePath.Count:N0}: {Path.GetFileName(destination)}"));
                }
            }
            catch
            {
                foreach (string file in committed.AsEnumerable().Reverse())
                {
                    try { if (File.Exists(file)) File.Delete(file); } catch { /* preserve original failure */ }
                }
                foreach (string directory in createdOutputDirectories.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (Directory.Exists(directory) &&
                            !Directory.EnumerateFileSystemEntries(directory).Any())
                            Directory.Delete(directory);
                    }
                    catch { /* preserve original failure; never delete non-empty directories */ }
                }
                throw;
            }

            progress?.Report((models.Length, models.Length, "Package complete"));
            if (omittedWarnings > 0)
                warnings.Add($"Additional warnings omitted: {omittedWarnings:N0} more warning(s) were generated.");
            return new PreparedAssetPackageResult(output, models.Length, committed.Count, deduplicated,
                triangles, invalidFaces, warnings);
        }
        finally
        {
            try { if (Directory.Exists(temporaryRoot)) Directory.Delete(temporaryRoot, true); }
            catch { /* temp cleanup failure must not hide the preparation result */ }
        }
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static (string Sha256, long BytesCopied) CopyAndHashFile(
        string sourcePath,
        string destinationPath,
        long remainingPackageBytes,
        CancellationToken cancellationToken)
    {
        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long originalLength = source.Length;
        if (originalLength > remainingPackageBytes)
            throw new InvalidDataException(
                $"Prepared package exceeds the {MaximumPackageBytes / (1024 * 1024 * 1024)} GiB size limit.");
        using var destination = new FileStream(
            destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long copied = 0;
        try
        {
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                copied = checked(copied + read);
                if (copied > remainingPackageBytes)
                    throw new InvalidDataException(
                        $"Prepared package exceeds the {MaximumPackageBytes / (1024 * 1024 * 1024)} GiB size limit.");
                destination.Write(buffer, 0, read);
                hash.AppendData(buffer, 0, read);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Length != originalLength || copied != originalLength)
                throw new IOException($"Staged package file changed while being copied: {sourcePath}");
            destination.Flush(flushToDisk: true);
            return (Convert.ToHexString(hash.GetHashAndReset()), copied);
        }
        catch
        {
            destination.Dispose();
            try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
            throw;
        }
    }

    private static void CopyFile(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var destination = new FileStream(
            destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[128 * 1024];
        try
        {
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                destination.Write(buffer, 0, read);
            }
            cancellationToken.ThrowIfCancellationRequested();
            destination.Flush(flushToDisk: true);
        }
        catch
        {
            destination.Dispose();
            try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
            throw;
        }
    }

    private static IEnumerable<string> EnumerateSafeFiles(
        string root,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        int visited = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++visited > MaximumPackageEntries)
                    throw new InvalidDataException(
                        $"Prepared model output exceeds the {MaximumPackageEntries:N0}-entry traversal limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(
                        $"Prepared model output contains a symbolic link or reparse point: {entry}");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                else
                    yield return entry;
            }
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
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison)
            || string.Equals(fullRoot, fullPath, comparison);
    }

    private static bool PathsOverlap(string a, string b)
        => IsWithin(a, b) || IsWithin(b, a);

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;
        if (PathExists(current) && IsReparsePoint(current))
            return true;

        foreach (string segment in fullPath[root.Length..].Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (PathExists(current) && IsReparsePoint(current))
                return true;
        }

        return false;
    }

    private static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; } // inaccessible paths are treated as unsafe
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    private static void CreateDirectoriesTracked(
        string root,
        string directory,
        List<string> createdDirectories)
    {
        string fullRoot = Path.GetFullPath(root);
        string fullDirectory = Path.GetFullPath(directory);
        if (!IsWithin(fullRoot, fullDirectory))
            throw new InvalidOperationException("Output directory escapes the package root.");

        var missing = new Stack<string>();
        string current = fullDirectory;
        while (!Directory.Exists(current))
        {
            if (File.Exists(current))
                throw new IOException($"A file blocks package directory creation: {current}");
            if (!IsWithin(fullRoot, current))
                throw new InvalidOperationException("Output directory escapes the package root.");
            missing.Push(current);
            if (string.Equals(current, fullRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new DirectoryNotFoundException($"Package output root is missing: {fullRoot}");
            current = Path.GetDirectoryName(current)
                ?? throw new DirectoryNotFoundException($"Package output parent is missing: {fullDirectory}");
        }

        while (missing.Count > 0)
        {
            string next = missing.Pop();
            Directory.CreateDirectory(next);
            createdDirectories.Add(next);
            if (IsReparsePoint(next))
                throw new InvalidOperationException(
                    $"Output path changed to a symbolic link or reparse point during creation: {next}");
        }
    }

    private static void EnsureNoReparsePointAncestors(string root, string destination)
    {
        string current = Path.GetDirectoryName(destination)!;
        while (IsWithin(root, current))
        {
            if (Directory.Exists(current) && IsReparsePoint(current))
                throw new InvalidOperationException($"Output path contains a symbolic link or reparse point: {current}");
            if (string.Equals(Path.GetFullPath(current), Path.GetFullPath(root), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) break;
            string? parent = Path.GetDirectoryName(current);
            if (parent == null) break;
            current = parent;
        }
    }
}
