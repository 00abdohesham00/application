using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record ZipArchiveCandidateExportFile(string ArchivePath, string OutputPath, long Bytes, string Sha256, string Evidence);
public sealed record ZipArchiveCandidateExportManifest(string Schema, DateTimeOffset CreatedUtc, string SourceArchiveSha256, int ExportedFileCount, long ExportedBytes, IReadOnlyList<ZipArchiveCandidateExportFile> Files);

/// <summary>
/// Exports only inventoried, extension-classified ZIP candidates to a new directory.
/// This copies decompressed entry bytes; it does not validate asset formats or signatures.
/// </summary>
public sealed class ZipArchiveCandidateExportService
{
    public const string ManifestSchema = "porting-studio.zip-candidate-export.v1";
    public const long MaximumExportBytes = 2L * 1024 * 1024 * 1024;

    public ZipArchiveCandidateExportManifest ExportCandidates(string archivePath, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string archiveFullPath = Path.GetFullPath(archivePath);
        string destination = Path.GetFullPath(destinationDirectory);
        string parent = Path.GetDirectoryName(destination) ?? throw new InvalidOperationException("Export destination has no parent directory.");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Export destination parent directory must already exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "ZIP candidate export parent");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("ZIP candidate export destination already exists; exports never merge with or overwrite existing files.");
        if (string.Equals(archiveFullPath, destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Export destination cannot be the source archive.");
        FileSystemPathSafety.RejectReparsePoints(archiveFullPath, "ZIP archive");

        ZipArchiveInventoryReport inventory = new ZipArchiveInventoryService().Inspect(archiveFullPath, cancellationToken);
        if (!inventory.IsSafeToExtractAsListed)
            throw new InvalidDataException("Archive failed conservative path, link, duplicate, conflict, or expansion checks; candidate export is blocked.");
        if (inventory.AssetCandidates.Count == 0)
            throw new InvalidDataException("Archive contains no recognized extension-only asset candidates to export.");
        if (inventory.AssetCandidates.Any(item => item.DeclaredBytes > ZipArchiveInventoryService.MaximumEntryUncompressedBytes))
            throw new InvalidDataException("At least one candidate exceeds the per-entry export size limit.");
        long declaredCandidateBytes = inventory.AssetCandidates.Aggregate(0L, (total, item) => checked(total + item.DeclaredBytes));
        if (declaredCandidateBytes > MaximumExportBytes)
            throw new InvalidDataException($"Candidate export exceeds the {MaximumExportBytes:N0}-byte aggregate export limit.");

        string staging = Path.Combine(parent, ".PortingStudio-ZipCandidates-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "ZIP candidate export staging directory");
        var exported = new List<ZipArchiveCandidateExportFile>(inventory.AssetCandidates.Count);
        long exportedBytes = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = new FileStream(archiveFullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.RandomAccess);
            string initialHash = ComputeSha256(source, cancellationToken);
            if (source.Length != inventory.ArchiveBytes)
                throw new IOException("Source archive changed after inventory; candidate export was cancelled.");
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            var entriesByPath = zip.Entries.ToDictionary(entry => entry.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
            foreach (ZipArchiveAssetCandidate candidate in inventory.AssetCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entriesByPath.TryGetValue(candidate.ArchivePath, out ZipArchiveEntry? entry))
                    throw new InvalidDataException($"Inventoried candidate disappeared from the archive: {candidate.ArchivePath}");
                if (entry.Length != candidate.DeclaredBytes || entry.Length > ZipArchiveInventoryService.MaximumEntryUncompressedBytes)
                    throw new InvalidDataException($"Candidate size changed or exceeds policy: {candidate.ArchivePath}");

                string relative = candidate.ArchivePath.Replace('/', Path.DirectorySeparatorChar);
                string outputPath = Path.GetFullPath(Path.Combine(staging, relative));
                string stagingPrefix = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                if (!outputPath.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Candidate path escapes the staging directory: {candidate.ArchivePath}");
                string outputParent = Path.GetDirectoryName(outputPath) ?? staging;
                Directory.CreateDirectory(outputParent);
                FileSystemPathSafety.RejectReparsePoints(outputParent, "ZIP candidate export output directory");
                using Stream input = entry.Open();
                using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.WriteThrough);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[128 * 1024];
                long fileBytes = 0;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    fileBytes = checked(fileBytes + read);
                    exportedBytes = checked(exportedBytes + read);
                    if (fileBytes > candidate.DeclaredBytes || fileBytes > ZipArchiveInventoryService.MaximumEntryUncompressedBytes ||
                        exportedBytes > MaximumExportBytes)
                        throw new InvalidDataException($"Decompressed candidate exceeded its declared or configured size limit: {candidate.ArchivePath}");
                    output.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                }
                output.Flush(flushToDisk: true);
                if (fileBytes != candidate.DeclaredBytes)
                    throw new InvalidDataException($"Decompressed candidate length did not match its central-directory declaration: {candidate.ArchivePath}");
                exported.Add(new ZipArchiveCandidateExportFile(candidate.ArchivePath,
                    Path.GetRelativePath(staging, outputPath).Replace(Path.DirectorySeparatorChar, '/'),
                    fileBytes, Convert.ToHexString(hash.GetHashAndReset()),
                    "Bytes copied from a ZIP entry after path and size checks. Extension-only classification; file signature and asset semantics were not verified."));
            }

            string finalHash = ComputeSha256(source, cancellationToken);
            if (!string.Equals(initialHash, finalHash, StringComparison.Ordinal))
                throw new IOException("Source archive fingerprint changed during candidate export; staged output was discarded.");
            var manifest = new ZipArchiveCandidateExportManifest(ManifestSchema, DateTimeOffset.UtcNow,
                finalHash, exported.Count, exportedBytes, exported);
            byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            string manifestPath = Path.Combine(staging, "candidate-export-manifest.json");
            using (var manifestStream = new FileStream(manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.WriteThrough))
            {
                manifestStream.Write(manifestBytes);
                manifestStream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            return manifest;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    public ZipArchiveCandidateExportManifest VerifyExport(string exportDirectory, string sourceArchivePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceArchivePath);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(exportDirectory);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("ZIP candidate export directory was not found.");
        FileSystemPathSafety.RejectReparsePoints(root, "ZIP candidate export directory");
        string source = Path.GetFullPath(sourceArchivePath);
        FileSystemPathSafety.RejectReparsePoints(source, "ZIP source archive");

        string manifestPath = Path.Combine(root, "candidate-export-manifest.json");
        if (!File.Exists(manifestPath)) throw new FileNotFoundException("Candidate export manifest was not found.", manifestPath);
        FileSystemPathSafety.RejectReparsePoints(manifestPath, "ZIP candidate export manifest");
        using var manifestStream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (manifestStream.Length <= 0 || manifestStream.Length > 64L * 1024 * 1024)
            throw new InvalidDataException("Candidate export manifest has an invalid size.");
        using JsonDocument json = JsonDocument.Parse(manifestStream, new JsonDocumentOptions { MaxDepth = 64 });
        RejectDuplicateProperties(json.RootElement);
        manifestStream.Position = 0;
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 64
        };
        ZipArchiveCandidateExportManifest? manifest = JsonSerializer.Deserialize<ZipArchiveCandidateExportManifest>(manifestStream, options);
        if (manifest is null || manifest.Schema != ManifestSchema || manifest.Files is null ||
            manifest.ExportedFileCount <= 0 || manifest.ExportedFileCount != manifest.Files.Count ||
            manifest.Files.Count > ZipArchiveInventoryService.MaximumEntries ||
            manifest.ExportedBytes < 0 || manifest.ExportedBytes > MaximumExportBytes ||
            string.IsNullOrWhiteSpace(manifest.SourceArchiveSha256) || manifest.SourceArchiveSha256.Length != 64 ||
            !manifest.SourceArchiveSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Candidate export manifest failed schema or structural validation.");

        // Keep a read-only handle open for the entire source-to-export comparison.
        // FileShare.Read prevents concurrent writers or replacement while verification runs.
        using var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.RandomAccess);
        string sourceHash = ComputeSha256(sourceStream, cancellationToken);
        if (!string.Equals(sourceHash, manifest.SourceArchiveSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Candidate export source archive SHA-256 does not match the selected archive.");

        // The manifest and its per-file hashes are integrity metadata, not a
        // signature. Rebind every exported file to the actual entry bytes in
        // the fingerprinted source archive so a rewritten manifest cannot
        // bless substituted candidate content.
        ZipArchiveInventoryReport sourceInventory =
            new ZipArchiveInventoryService().Inspect(source, cancellationToken);
        if (!sourceInventory.IsSafeToExtractAsListed)
            throw new InvalidDataException("Source archive no longer passes conservative inventory checks.");
        var sourceCandidates = sourceInventory.AssetCandidates.ToDictionary(
            item => item.ArchivePath, StringComparer.OrdinalIgnoreCase);
        if (sourceCandidates.Count != manifest.Files.Count)
            throw new InvalidDataException("Candidate export manifest does not contain exactly the source archive's inventoried asset candidates.");
        long sourceCandidateBytes = sourceCandidates.Values.Aggregate(
            0L, (total, item) => checked(total + item.DeclaredBytes));
        if (sourceCandidateBytes > MaximumExportBytes)
            throw new InvalidDataException($"Source archive candidate payloads exceed the {MaximumExportBytes:N0}-byte verification limit.");

        using var sourceZip = new ZipArchive(sourceStream, ZipArchiveMode.Read, leaveOpen: true);
        var sourceEntries = sourceZip.Entries.ToDictionary(
            item => item.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var expectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var verifiedArchivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long verifiedBytes = 0;
        foreach (ZipArchiveCandidateExportFile item in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item is null) throw new InvalidDataException("Candidate export manifest contains a null file record.");
            if (string.IsNullOrWhiteSpace(item.ArchivePath) ||
                !sourceCandidates.TryGetValue(item.ArchivePath, out ZipArchiveAssetCandidate? sourceCandidate) ||
                !string.Equals(item.OutputPath, sourceCandidate.ArchivePath, StringComparison.Ordinal))
                throw new InvalidDataException("Candidate export manifest contains an unrecognized source path or a remapped output path.");
            if (!verifiedArchivePaths.Add(item.ArchivePath))
                throw new InvalidDataException("Candidate export manifest contains duplicate source archive paths.");
            if (item.Bytes != sourceCandidate.DeclaredBytes)
                throw new InvalidDataException($"Candidate export byte count does not match the source archive declaration: {item.ArchivePath}");
            if (string.IsNullOrWhiteSpace(item.OutputPath) || item.OutputPath.Contains('\\') ||
                Path.IsPathRooted(item.OutputPath) || item.OutputPath.Split('/').Any(part => part is "" or "." or ".." || part.Contains(':')))
                throw new InvalidDataException("Candidate export manifest contains an unsafe output path.");
            string fullPath = Path.GetFullPath(Path.Combine(root, item.OutputPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !expectedPaths.Add(item.OutputPath))
                throw new InvalidDataException("Candidate export manifest contains an escaping or duplicate output path.");
            if (!File.Exists(fullPath)) throw new FileNotFoundException("An exported candidate file is missing.", fullPath);
            FileSystemPathSafety.RejectReparsePoints(fullPath, "Exported ZIP candidate");
            using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
            if (file.Length != item.Bytes || item.Bytes < 0 || string.IsNullOrWhiteSpace(item.Sha256) ||
                item.Sha256.Length != 64 || !item.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Exported candidate size or manifest hash metadata is invalid: {item.OutputPath}");
            string actualHash = ComputeSha256(file, cancellationToken);
            if (!string.Equals(actualHash, item.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Exported candidate SHA-256 mismatch: {item.OutputPath}");
            if (!sourceEntries.TryGetValue(item.ArchivePath, out ZipArchiveEntry? sourceEntry))
                throw new InvalidDataException($"Source archive candidate entry is missing: {item.ArchivePath}");
            using Stream entryStream = sourceEntry.Open();
            string sourceEntryHash = ComputeSha256Forward(entryStream, cancellationToken);
            if (!string.Equals(actualHash, sourceEntryHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Exported candidate bytes do not match the fingerprinted source archive entry: {item.ArchivePath}");
            verifiedBytes = checked(verifiedBytes + item.Bytes);
        }
        if (verifiedArchivePaths.Count != sourceCandidates.Count ||
            verifiedBytes != manifest.ExportedBytes)
            throw new InvalidDataException("Candidate export manifest aggregate paths or byte count do not match the source archive.");

        var actualPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);
        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string currentDirectory = pendingDirectories.Pop();
            foreach (string directory in Directory.EnumerateDirectories(currentDirectory))
            {
                FileSystemPathSafety.RejectReparsePoints(directory, "Candidate export subdirectory");
                pendingDirectories.Push(directory);
            }
            foreach (string filePath in Directory.EnumerateFiles(currentDirectory))
            {
                FileSystemPathSafety.RejectReparsePoints(filePath, "Candidate export file");
                string relative = Path.GetRelativePath(root, filePath).Replace(Path.DirectorySeparatorChar, '/');
                if (!string.Equals(relative, "candidate-export-manifest.json", StringComparison.OrdinalIgnoreCase))
                    actualPaths.Add(relative);
            }
        }
        if (!actualPaths.SetEquals(expectedPaths))
            throw new InvalidDataException("Candidate export directory contains missing or unlisted files.");
        return manifest;
    }

    private static string ComputeSha256Forward(Stream stream, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException($"Duplicate JSON property '{property.Name}' in candidate export manifest.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }

    private static string ComputeSha256(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return ComputeSha256(stream, cancellationToken);
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
