using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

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
            byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true });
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
