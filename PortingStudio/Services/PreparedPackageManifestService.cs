using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageFile(string RelativePath, long SizeBytes, string Sha256, string Extension);
public sealed record PreparedPackageManifest(string Schema, string PackageName, DateTimeOffset CreatedUtc, string SourceProject, string ValidationProfile, string PackageStatus, long TotalBytes, int FileCount, IReadOnlyList<PreparedPackageFile> Files, IReadOnlyList<string> Limitations);
public sealed record PreparedPackageVerificationResult(bool IsValid, int VerifiedFileCount, IReadOnlyList<string> Issues);

/// <summary>Creates a reproducible inventory/checksum manifest for a prepared asset folder; it does not create an executable console build.</summary>
public sealed class PreparedPackageManifestService
{
    private const int MaximumPackageFiles = 100_000;
    private const long MaximumPackageBytes = 4L * 1024 * 1024 * 1024;
    private const long MaximumManifestBytes = 64L * 1024 * 1024;
    private const int MaximumScannedEntries = 250_000;

    public PreparedPackageManifest Create(
        string preparedRoot,
        string outputJson,
        string sourceProject,
        string profileName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(preparedRoot)) throw new DirectoryNotFoundException(preparedRoot);
        string root = Path.GetFullPath(preparedRoot), output = Path.GetFullPath(outputJson);
        string source = Path.GetFullPath(sourceProject);
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package manifest root");
        FileSystemPathSafety.RejectReparsePoints(output, "Prepared package manifest output path");
        if (PathsOverlap(root, source)) throw new InvalidOperationException("Prepared package folder must be separate from the original source project.");
        if (File.Exists(output)) throw new IOException("Manifest output already exists; choose a new filename.");
        if (!IsWithin(root, output)) throw new InvalidOperationException("Package manifest must be written inside the prepared package folder.");
        string[] packageFiles = EnumeratePackageFiles(root, cancellationToken);
        var files = new List<PreparedPackageFile>();
        long totalBytes = 0;
        foreach (string file in packageFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(Path.GetFullPath(file), output, StringComparison.OrdinalIgnoreCase)) continue;
            if (files.Count >= MaximumPackageFiles)
                throw new InvalidDataException($"Package manifest exceeds the {MaximumPackageFiles:N0}-file safety limit.");
            var info = new FileInfo(file);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException($"Reparse-point file is not accepted: {file}");
            using var stream = new FileStream(
                file, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 128 * 1024, FileOptions.SequentialScan);
            long fileBytes = stream.Length;
            totalBytes = checked(totalBytes + fileBytes);
            if (totalBytes > MaximumPackageBytes)
                throw new InvalidDataException("Package manifest exceeds the 4 GiB safety limit.");
            string hash = ComputeSha256(stream, cancellationToken);
            if (stream.Length != fileBytes)
                throw new IOException($"Package file length changed while its manifest hash was calculated: {file}");
            files.Add(new PreparedPackageFile(
                Path.GetRelativePath(root, file).Replace('\\', '/'),
                fileBytes, hash, info.Extension.ToLowerInvariant()));
        }
        var manifest = new PreparedPackageManifest(
            "PortingStudio.PreparedAssetPackage.v1", new DirectoryInfo(root).Name, DateTimeOffset.UtcNow,
            source, profileName,
            "Prepared asset inventory only — NOT an Xbox 360 executable or certified console package.",
            totalBytes,files.Count,files,
            ["Hashes establish package file identity, not semantic correctness.","Xbox 360 resource encoding, shader conversion, SDK packaging, executable generation and hardware/runtime validation are not performed.","Use only assets and development tools you are authorized to use."]);
        string outputDirectory = Path.GetDirectoryName(output)!;
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Prepared package manifest output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Prepared package manifest output directory");
        string temporary = output + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, manifest, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(temporary, output, false);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
        return manifest;
    }

    public PreparedPackageVerificationResult Verify(
        string preparedRoot,
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(preparedRoot))
            throw new DirectoryNotFoundException(preparedRoot);

        string root = Path.GetFullPath(preparedRoot);
        string manifestFile = Path.GetFullPath(manifestPath);
        if (!IsWithin(root, manifestFile))
            throw new InvalidOperationException("Package manifest must be inside the prepared package folder.");
        if (!File.Exists(manifestFile))
            throw new FileNotFoundException("Package manifest was not found.", manifestFile);
        FileSystemPathSafety.RejectReparsePoints(manifestFile, "Package manifest");
        string[] actualPackageFiles = EnumeratePackageFiles(root, cancellationToken);

        const int maximumFiles = MaximumPackageFiles;
        const long maximumBytes = MaximumPackageBytes;
        var issues = new List<string>();
        PreparedPackageManifest? manifest;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var manifestStream = new FileStream(
                manifestFile, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, FileOptions.SequentialScan);
            if (manifestStream.Length > MaximumManifestBytes)
                return new PreparedPackageVerificationResult(false, 0, ["Manifest exceeds the 64 MiB safety limit."]);
            using JsonDocument manifestDocument = JsonDocument.Parse(
                manifestStream, new JsonDocumentOptions { MaxDepth = 64 });
            RejectDuplicateProperties(manifestDocument.RootElement, "$", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            manifest = manifestDocument.RootElement.Deserialize<PreparedPackageManifest>();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new PreparedPackageVerificationResult(false, 0, [$"Manifest could not be read: {ex.Message}"]);
        }

        if (manifest is null || manifest.Schema != "PortingStudio.PreparedAssetPackage.v1")
            return new PreparedPackageVerificationResult(false, 0, ["Manifest schema is missing or unsupported."]);
        if (manifest.Files is null || manifest.Files.Count > maximumFiles)
            return new PreparedPackageVerificationResult(false, 0, ["Manifest file list is missing or exceeds the supported limit."]);
        if (manifest.FileCount < 0 || manifest.TotalBytes < 0)
            return new PreparedPackageVerificationResult(false, 0, ["Manifest summary contains negative file or byte totals."]);

        long declaredBytes = 0;
        var expectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int verified = 0;

        foreach (PreparedPackageFile? entry in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is null || string.IsNullOrWhiteSpace(entry.RelativePath) ||
                Path.IsPathRooted(entry.RelativePath) ||
                entry.RelativePath.Contains('\\') ||
                entry.RelativePath.Contains(':') ||
                entry.RelativePath.Split('/').Any(part =>
                    part is "" or "." or ".." ||
                    part.EndsWith(' ') || part.EndsWith('.')))
            {
                issues.Add($"Unsafe manifest path: {entry?.RelativePath ?? "<null>"}");
                continue;
            }

            string filePath = Path.GetFullPath(Path.Combine(root, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsWithin(root, filePath) || !expectedPaths.Add(entry.RelativePath))
            {
                issues.Add($"Duplicate or escaping manifest path: {entry.RelativePath}");
                continue;
            }
            string actualExtension = Path.GetExtension(entry.RelativePath).ToLowerInvariant();
            if (entry.SizeBytes < 0 ||
                !string.Equals(entry.Extension, actualExtension, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add($"Invalid size or extension metadata: {entry.RelativePath}");
                continue;
            }

            try
            {
                if (!File.Exists(filePath))
                {
                    issues.Add($"Missing package file: {entry.RelativePath}");
                    continue;
                }
                if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                {
                    issues.Add($"Reparse-point package file: {entry.RelativePath}");
                    continue;
                }

                if (string.IsNullOrEmpty(entry.Sha256) ||
                    entry.Sha256.Length != 64 ||
                    !entry.Sha256.All(Uri.IsHexDigit))
                {
                    issues.Add($"Invalid SHA-256 value: {entry.RelativePath}");
                    continue;
                }

                using var stream = new FileStream(
                    filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 128 * 1024, FileOptions.SequentialScan);
                long actualFileBytes = stream.Length;
                declaredBytes = checked(declaredBytes + actualFileBytes);
                if (declaredBytes > maximumBytes)
                {
                    issues.Add("Package exceeds the 4 GiB verification safety limit.");
                    break;
                }
                if (entry.SizeBytes != actualFileBytes)
                {
                    issues.Add($"Size mismatch: {entry.RelativePath}");
                    continue;
                }

                string actualHash = ComputeSha256(stream, cancellationToken);
                if (stream.Length != actualFileBytes)
                {
                    issues.Add($"File length changed during verification: {entry.RelativePath}");
                    continue;
                }
                if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add($"SHA-256 mismatch: {entry.RelativePath}");
                    continue;
                }
                verified++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException)
            {
                issues.Add($"Could not verify {entry.RelativePath}: {ex.Message}");
            }
        }

        if (manifest.FileCount != manifest.Files.Count || manifest.TotalBytes != declaredBytes)
            issues.Add("Manifest summary totals do not match the verified package contents.");

        var actualPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in actualPackageFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(Path.GetFullPath(path), manifestFile, StringComparison.OrdinalIgnoreCase))
                continue;
            if (actualPaths.Count >= maximumFiles)
            {
                issues.Add($"Package contains more than the {maximumFiles:N0}-file verification limit.");
                break;
            }
            actualPaths.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
        }
        foreach (string unexpected in actualPaths.Except(expectedPaths, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            issues.Add($"Unexpected package file not listed in manifest: {unexpected}");
        }
        foreach (string missing in expectedPaths.Except(actualPaths, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!issues.Any(issue => issue.Contains(missing, StringComparison.OrdinalIgnoreCase)))
                issues.Add($"Manifest entry is not present in package: {missing}");
        }

        return new PreparedPackageVerificationResult(issues.Count == 0 && verified == manifest.Files.Count, verified, issues);
    }

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new JsonException(
                        $"Prepared package manifest contains duplicate property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                RejectDuplicateProperties(item, $"{path}[{index++}]", cancellationToken);
            }
        }
    }

    private static bool PathsOverlap(string a, string b)
    {
        static string Normalize(string value) => Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string x = Normalize(a), y = Normalize(b);
        return string.Equals(x,y,StringComparison.OrdinalIgnoreCase) || x.StartsWith(y+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) || y.StartsWith(x+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
    private static bool IsWithin(string root,string path){string rel=Path.GetRelativePath(root,path);return !Path.IsPathRooted(rel)&&rel!=".."&&!rel.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);}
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
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string[] EnumeratePackageFiles(string root, CancellationToken cancellationToken)
    {
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");
        var pendingDirectories = new Stack<string>();
        var files = new List<string>();
        pendingDirectories.Push(root);
        int scannedEntries = 0;

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                scannedEntries++;
                if (scannedEntries > MaximumScannedEntries)
                    throw new InvalidDataException(
                        $"Prepared package scan exceeds the {MaximumScannedEntries:N0}-entry safety limit.");

                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(
                        $"Prepared package cannot contain symbolic links or reparse points: {entry}");

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Push(entry);
                    continue;
                }

                files.Add(entry);
                if (files.Count > MaximumPackageFiles)
                    throw new InvalidDataException(
                        $"Package exceeds the {MaximumPackageFiles:N0}-file safety limit.");
            }
        }

        return files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
