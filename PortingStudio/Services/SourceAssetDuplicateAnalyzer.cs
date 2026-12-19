using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record SourceAssetDuplicateFile(string Path, long SizeBytes);

public sealed record SourceAssetDuplicateGroup(
    string Sha256,
    long SizeBytes,
    IReadOnlyList<SourceAssetDuplicateFile> Files);

public sealed record SourceAssetDuplicateAuditReport(
    int FilesHashed,
    long BytesHashed,
    IReadOnlyList<SourceAssetDuplicateGroup> DuplicateGroups,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Finds byte-identical source assets using bounded, streaming SHA-256.
/// This is an inventory aid only: it never deletes, renames, or rewrites files.
/// </summary>
public sealed class SourceAssetDuplicateAnalyzer
{
    private const int MaximumFiles = 100_000;
    private const long MaximumFileBytes = 2L * 1024 * 1024 * 1024;
    private const long MaximumAggregateBytes = 16L * 1024 * 1024 * 1024;
    private const int BufferSize = 1024 * 1024;

    public SourceAssetDuplicateAuditReport Analyze(
        IEnumerable<string> filePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        var byHash = new Dictionary<string, List<SourceAssetDuplicateFile>>(
            StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var seenPaths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        int processedFiles = 0;
        int filesHashed = 0;
        long bytesHashed = 0;

        foreach (string path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (processedFiles >= MaximumFiles)
                throw new InvalidDataException($"Duplicate audit exceeds the {MaximumFiles:N0}-file limit.");
            processedFiles++;

            try
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(path);
                string fullPath = Path.GetFullPath(path);
                if (!seenPaths.Add(fullPath))
                {
                    warnings.Add($"Skipped repeated source path '{Path.GetFileName(fullPath)}' in duplicate audit input.");
                    continue;
                }
                if (!File.Exists(fullPath))
                    throw new FileNotFoundException("Source asset was not found.", fullPath);
                FileSystemPathSafety.RejectReparsePoints(fullPath, "Duplicate-audit source asset");

                var info = new FileInfo(fullPath);
                info.Refresh();
                if (!info.Exists)
                    throw new FileNotFoundException("Source asset disappeared before hashing.", fullPath);
                if (info.Length > MaximumFileBytes)
                    throw new InvalidDataException($"File exceeds the {MaximumFileBytes:N0}-byte per-file hashing limit.");
                long nextTotal = checked(bytesHashed + info.Length);
                if (nextTotal > MaximumAggregateBytes)
                    throw new InvalidDataException($"Duplicate audit exceeds the {MaximumAggregateBytes:N0}-byte aggregate hashing limit.");

                string hash;
                using (var stream = new FileStream(
                    fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    BufferSize, FileOptions.SequentialScan))
                using (var sha = SHA256.Create())
                {
                    byte[] buffer = new byte[BufferSize];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        sha.TransformBlock(buffer, 0, read, buffer, 0);
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    hash = Convert.ToHexString(sha.Hash!);
                    if (stream.Length != info.Length)
                        throw new IOException("File length changed while it was being hashed.");
                }

                bytesHashed = nextTotal;
                filesHashed++;
                if (!byHash.TryGetValue(hash, out List<SourceAssetDuplicateFile>? group))
                {
                    group = new List<SourceAssetDuplicateFile>();
                    byHash.Add(hash, group);
                }
                group.Add(new SourceAssetDuplicateFile(fullPath, info.Length));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException or ArgumentException or
                                       NotSupportedException or OverflowException or InvalidDataException)
            {
                string displayName;
                try { displayName = Path.GetFileName(path); }
                catch { displayName = "<invalid path>"; }
                warnings.Add($"Could not hash '{displayName}': {ex.Message}");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var duplicates = byHash
            .Where(pair => pair.Value.Count > 1)
            .Select(pair => new SourceAssetDuplicateGroup(
                pair.Key,
                pair.Value[0].SizeBytes,
                pair.Value.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderBy(group => group.Sha256, StringComparer.Ordinal)
            .ToArray();

        return new SourceAssetDuplicateAuditReport(
            filesHashed, bytesHashed, duplicates, warnings);
    }
}
