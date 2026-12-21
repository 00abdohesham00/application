using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageFile(string RelativePath, long SizeBytes, string Sha256, string Extension);
public sealed record PreparedPackageManifest(string Schema, string PackageName, DateTimeOffset CreatedUtc, string SourceProject, string ValidationProfile, string PackageStatus, long TotalBytes, int FileCount, IReadOnlyList<PreparedPackageFile> Files, IReadOnlyList<string> Limitations);
public sealed record PreparedPackageVerificationResult(bool IsValid, int VerifiedFiles, int MissingFiles, int UnexpectedFiles, int ModifiedFiles, IReadOnlyList<string> Issues);

/// <summary>Creates a reproducible inventory/checksum manifest for a prepared asset folder; it does not create an executable console build.</summary>
public sealed class PreparedPackageManifestService
{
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
        if (PathsOverlap(root, source)) throw new InvalidOperationException("Prepared package folder must be separate from the original source project.");
        if (File.Exists(output)) throw new IOException("Manifest output already exists; choose a new filename.");
        if (!IsWithin(root, output)) throw new InvalidOperationException("Package manifest must be written inside the prepared package folder.");
        ValidatePackageTree(root, cancellationToken);
        const int maximumPackageFiles = 1_000_000;
        var files = new List<PreparedPackageFile>();
        long totalBytes = 0;
        foreach (string file in EnumeratePackageFiles(root, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(Path.GetFullPath(file), output, PathComparison)) continue;
            if (files.Count >= maximumPackageFiles)
                throw new InvalidDataException("Prepared package exceeds the 1,000,000-file manifest limit.");
            string relativePath = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!IsSafePackageRelativePath(relativePath))
                throw new InvalidDataException($"Prepared package contains a non-portable file path: '{relativePath}'.");
            var info = new FileInfo(file);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException($"Reparse-point file is not accepted: {file}");
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            long sizeBytes = stream.Length;
            string hash = HashStream(stream, cancellationToken);
            if (stream.Length != sizeBytes)
                throw new IOException($"Package file changed while its manifest hash was being calculated: {file}");
            totalBytes = checked(totalBytes + sizeBytes);
            files.Add(new PreparedPackageFile(relativePath, sizeBytes, hash, info.Extension.ToLowerInvariant()));
        }
        cancellationToken.ThrowIfCancellationRequested();
        var manifest = new PreparedPackageManifest(
            "PortingStudio.PreparedAssetPackage.v1", new DirectoryInfo(root).Name, DateTimeOffset.UtcNow,
            source, profileName,
            "Prepared asset inventory only — NOT an Xbox 360 executable or certified console package.",
            totalBytes,files.Count,files.OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.RelativePath, StringComparer.Ordinal).ToArray(),
            ["Hashes establish package file identity, not semantic correctness.","Xbox 360 resource encoding, shader conversion, SDK packaging, executable generation and hardware/runtime validation are not performed.","Use only assets and development tools you are authorized to use."]);
        string outputDirectory = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(outputDirectory);
        string temporaryOutput = Path.Combine(outputDirectory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryOutput, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, manifest, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryOutput, output, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryOutput)) File.Delete(temporaryOutput);
        }
        return manifest;
    }

    /// <summary>Verifies a prepared package against its inventory manifest without modifying files.</summary>
    public PreparedPackageVerificationResult Verify(
        string preparedRoot,
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(preparedRoot)) throw new DirectoryNotFoundException(preparedRoot);
        string root = Path.GetFullPath(preparedRoot);
        string manifest = Path.GetFullPath(manifestPath);
        if (!IsWithin(root, manifest)) throw new InvalidOperationException("Package manifest must be inside the prepared package folder.");
        if (!File.Exists(manifest)) throw new FileNotFoundException("Package manifest was not found.", manifest);
        ValidatePackageTree(root, cancellationToken);
        if ((File.GetAttributes(manifest) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Package manifest cannot be a symbolic link or reparse point.");
        PreparedPackageManifest data;
        try
        {
            using var manifestStream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (manifestStream.Length > 16L * 1024 * 1024)
                throw new InvalidDataException("Package manifest exceeds the 16 MB verification limit.");
            data = JsonSerializer.Deserialize<PreparedPackageManifest>(manifestStream)
                ?? throw new InvalidDataException("Package manifest is empty.");
        }
        catch (JsonException ex) { throw new InvalidDataException("Package manifest JSON is invalid.", ex); }

        if (data.Schema != "PortingStudio.PreparedAssetPackage.v1")
            throw new InvalidDataException("Package manifest schema is unsupported.");
        const int maximumPackageFiles = 1_000_000;
        if (data.Files is null || data.FileCount != data.Files.Count || data.TotalBytes < 0)
            throw new InvalidDataException("Package manifest inventory totals are inconsistent.");
        if (data.Files.Count > maximumPackageFiles)
            throw new InvalidDataException("Package manifest exceeds the 1,000,000-file verification limit.");
        if (string.IsNullOrWhiteSpace(data.PackageName) ||
            string.IsNullOrWhiteSpace(data.SourceProject) ||
            string.IsNullOrWhiteSpace(data.ValidationProfile) ||
            string.IsNullOrWhiteSpace(data.PackageStatus))
            throw new InvalidDataException("Package manifest is missing required descriptive metadata.");

        if (data.CreatedUtc == default || data.CreatedUtc.Offset != TimeSpan.Zero)
            throw new InvalidDataException("Package manifest creation timestamp is missing, invalid or not UTC.");
        if (data.PackageName.Length > 1024 || data.SourceProject.Length > 4096 ||
            data.ValidationProfile.Length > 1024 || data.PackageStatus.Length > 2048)
            throw new InvalidDataException("Package manifest descriptive metadata exceeds the supported bounds.");
        if (data.Limitations is null || data.Limitations.Count is < 1 or > 32 ||
            data.Limitations.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 1024))
            throw new InvalidDataException("Package manifest limitations are missing or exceed the supported bounds.");

        var issues = new List<string>();
        int omittedIssues = 0;
        var expected = new Dictionary<string, PreparedPackageFile>(PathComparer);
        foreach (PreparedPackageFile item in data.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item is null || item.RelativePath is null || item.Sha256 is null)
                throw new InvalidDataException("Manifest contains a null file entry or required field.");
            string relative = item.RelativePath.Replace('/', Path.DirectorySeparatorChar);
            if (!IsSafePackageRelativePath(item.RelativePath))
                throw new InvalidDataException($"Manifest contains an unsafe or non-portable relative path: '{item.RelativePath}'.");
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (!IsWithin(root, full)) throw new InvalidDataException($"Manifest path escapes package root: '{item.RelativePath}'.");
            if (string.Equals(item.RelativePath, Path.GetRelativePath(root, manifest).Replace('\\', '/'), PathComparison))
                throw new InvalidDataException("Manifest cannot list itself as a package payload file.");
            if (!expected.TryAdd(item.RelativePath, item))
                throw new InvalidDataException($"Manifest contains duplicate paths: '{item.RelativePath}'.");
            string expectedExtension = Path.GetExtension(item.RelativePath).ToLowerInvariant();
            if (item.SizeBytes < 0 || item.Sha256.Length != 64 || !item.Sha256.All(Uri.IsHexDigit) ||
                item.Extension is null ||
                !string.Equals(item.Extension, expectedExtension, StringComparison.Ordinal))
                throw new InvalidDataException($"Manifest metadata is invalid or inconsistent for '{item.RelativePath}'.");
        }

        int verified = 0, missing = 0, modified = 0, unexpected = 0;
        foreach (var pair in expected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string full = Path.GetFullPath(Path.Combine(root, pair.Key.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(full)) { missing++; RecordIssue(issues, ref omittedIssues, $"Missing file: {pair.Key}"); continue; }
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Package contains a reparse-point file: {pair.Key}");
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            long actualSize = stream.Length;
            if (actualSize != pair.Value.SizeBytes) { modified++; RecordIssue(issues, ref omittedIssues, $"Size mismatch: {pair.Key}"); continue; }
            string hash = HashStream(stream, cancellationToken);
            if (stream.Length != actualSize)
                throw new IOException($"Package file changed while it was being verified: {pair.Key}");
            if (!string.Equals(hash, pair.Value.Sha256, StringComparison.OrdinalIgnoreCase))
            { modified++; RecordIssue(issues, ref omittedIssues, $"SHA-256 mismatch: {pair.Key}"); }
            else verified++;
        }

        var actual = new HashSet<string>(PathComparer);
        string manifestRelativePath = Path.GetRelativePath(root, manifest).Replace('\\', '/');
        foreach (string file in EnumeratePackageFiles(root, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativePath = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (string.Equals(relativePath, manifestRelativePath, PathComparison))
                continue;
            if (actual.Count >= maximumPackageFiles)
                throw new InvalidDataException("Prepared package exceeds the 1,000,000-file verification limit.");
            actual.Add(relativePath);
        }
        foreach (string path in actual)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!expected.ContainsKey(path)) { unexpected++; RecordIssue(issues, ref omittedIssues, $"Unexpected file: {path}"); }
        }

        long manifestTotal = 0;
        foreach (PreparedPackageFile item in data.Files) manifestTotal = checked(manifestTotal + item.SizeBytes);
        if (manifestTotal != data.TotalBytes)
            RecordIssue(issues, ref omittedIssues, "Manifest total byte count does not match its file entries.");
        if (omittedIssues > 0)
            issues.Add("Additional issues omitted: " + omittedIssues.ToString("N0") + " more issue(s) were detected.");
        bool valid = issues.Count == 0 && verified == data.FileCount;
        return new PreparedPackageVerificationResult(valid, verified, missing, unexpected, modified, issues);
    }

    private const int MaximumReportedIssues = 10_000;

    private static void RecordIssue(
        List<string> issues,
        ref int omittedIssues,
        string issue)
    {
        if (issues.Count < MaximumReportedIssues - 1)
            issues.Add(issue);
        else
            omittedIssues++;
    }

    private static string HashStream(Stream stream, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int bytesRead;
        while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, bytesRead);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsSafePackageRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
            path.StartsWith("/", StringComparison.Ordinal) ||
            path.Contains('\\') || path.Contains(':') || path.Contains('\0'))
            return false;

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or ".." ||
                segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.Any(character =>
                    character < 32 || character is '<' or '>' or '"' or '|' or '?' or '*'))
                return false;

            string deviceName = segment.Split('.')[0].TrimEnd(' ', '.');
            if (deviceName.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
                deviceName.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                deviceName.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
                deviceName.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                (deviceName.Length == 4 &&
                 (deviceName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                  deviceName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                 deviceName[3] is >= '1' and <= '9'))
                return false;
        }

        return true;
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static bool PathsOverlap(string a, string b)
    {
        static string Normalize(string value) => Path.GetFullPath(value)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string x = Normalize(a), y = Normalize(b);
        return x.Equals(y, PathComparison) ||
               x.StartsWith(y + Path.DirectorySeparatorChar, PathComparison) ||
               y.StartsWith(x + Path.DirectorySeparatorChar, PathComparison);
    }
    private static bool IsWithin(string root,string path){string rel=Path.GetRelativePath(root,path);return !Path.IsPathRooted(rel)&&rel!=".."&&!rel.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);}
    private const int MaximumPackageTreeEntries = 2_000_000;

    private static void ValidatePackageTree(string root, CancellationToken cancellationToken)
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Prepared package root cannot be a symbolic link or reparse point.");

        foreach (string _ in EnumeratePackageFiles(root, cancellationToken))
        {
        }
    }

    private static IEnumerable<string> EnumeratePackageFiles(
        string root,
        CancellationToken cancellationToken)
    {
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);
        int visitedEntries = 0;

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();

            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                visitedEntries++;
                if (visitedEntries > MaximumPackageTreeEntries)
                    throw new InvalidDataException(
                        "Prepared package exceeds the 2,000,000-entry traversal limit.");

                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(
                        $"Prepared package cannot contain symbolic links or reparse points: {entry}");

                if ((attributes & FileAttributes.Directory) != 0)
                    pendingDirectories.Push(entry);
                else
                    yield return entry;
            }
        }
    }
}
