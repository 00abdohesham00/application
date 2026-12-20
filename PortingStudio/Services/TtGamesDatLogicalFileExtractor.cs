using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDatLogicalExtractionItem(
    uint LogicalIndex,
    string ArchivePath,
    uint PhysicalRecordIndex,
    string MappingMethod,
    string Compression,
    long StoredBytes,
    long UnpackedBytes,
    string Sha256);

public sealed record TtGamesDatLogicalExtractionReport(
    string SourceFile,
    string OutputDirectory,
    int FilesWritten,
    int UnresolvedNamesSkipped,
    int UnresolvedMappingsSkipped,
    long StoredBytesRead,
    long UnpackedBytesWritten,
    IReadOnlyList<TtGamesDatLogicalExtractionItem> Files,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Reconstructs a conservative subset of logical CC4 paths from an inspected
/// name-to-physical-record map. Only entries with resolved names are written;
/// fallback/unresolved names are reported rather than guessed.
/// </summary>
public sealed class TtGamesDatLogicalFileExtractor
{
    public const int MaximumFiles = 100_000;
    public const uint MaximumRecordBytes = 512 * 1024 * 1024;
    public const long MaximumAggregateBytes = 2L * 1024 * 1024 * 1024;
    private const int BufferBytes = 128 * 1024;

    public TtGamesDatLogicalExtractionReport Extract(
        string datPath,
        IReadOnlyList<TtGamesDatLogicalFile> logicalFiles,
        IReadOnlyList<TtGamesDatPhysicalRecord> physicalRecords,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datPath);
        ArgumentNullException.ThrowIfNull(logicalFiles);
        ArgumentNullException.ThrowIfNull(physicalRecords);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        if (logicalFiles.Count is < 1 or > MaximumFiles)
            throw new InvalidDataException($"Logical extraction requires 1–{MaximumFiles:N0} name entries.");
        string source = Path.GetFullPath(datPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("DAT source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "DAT source");

        if (physicalRecords.Count > MaximumFiles)
            throw new InvalidDataException($"Physical record inventory exceeds {MaximumFiles:N0} entries.");
        var records = new Dictionary<uint, TtGamesDatPhysicalRecord>(physicalRecords.Count);
        foreach (TtGamesDatPhysicalRecord record in physicalRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!records.TryAdd(record.Index, record))
                throw new InvalidDataException($"Physical record index {record.Index} is duplicated.");
        }

        var selected = new List<(TtGamesDatLogicalFile Logical, TtGamesDatPhysicalRecord Physical, string RelativePath)>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int unresolved = 0;
        int unresolvedMappings = 0;
        foreach (TtGamesDatLogicalFile logical in logicalFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!logical.HasResolvedName)
            {
                unresolved++;
                continue;
            }
            if (logical.MappingMethod is not ("chunk2-index-hint" or "name-crc"))
            {
                unresolvedMappings++;
                continue;
            }
            if (!records.TryGetValue(logical.PhysicalRecordIndex, out TtGamesDatPhysicalRecord? physical))
                throw new InvalidDataException($"Logical file '{logical.ArchivePath}' references missing physical record {logical.PhysicalRecordIndex}.");
            if (!physical.IsWithinDatBounds)
                throw new InvalidDataException($"Logical file '{logical.ArchivePath}' references a physical record outside DAT bounds.");
            if (physical.StoredSize > MaximumRecordBytes || physical.UnpackedSize > MaximumRecordBytes)
                throw new InvalidDataException($"Logical file '{logical.ArchivePath}' exceeds the per-record extraction limit.");
            string relative = ValidateArchivePath(logical.ArchivePath);
            if (!paths.Add(relative))
                throw new InvalidDataException($"Multiple logical entries resolve to the same output path '{relative}'.");
            selected.Add((logical, physical, relative));
        }
        if (selected.Count == 0)
            throw new InvalidDataException("No logical files with resolved archive paths and valid physical-record mappings were available.");

        long requestedStored = 0;
        long requestedUnpacked = 0;
        foreach (var item in selected)
        {
            requestedStored = checked(requestedStored + item.Physical.StoredSize);
            requestedUnpacked = checked(requestedUnpacked + item.Physical.UnpackedSize);
            if (requestedStored > MaximumAggregateBytes || requestedUnpacked > MaximumAggregateBytes)
                throw new InvalidDataException($"Logical extraction exceeds the {MaximumAggregateBytes:N0}-byte aggregate budget.");
        }

        string destination = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Logical extraction output already exists; existing content is never overwritten.");
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("Logical extraction output must have a verifiable parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Logical extraction output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "Logical extraction output parent");

        string staging = Path.Combine(parent, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.partial");
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "Logical extraction staging directory");
        try
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                BufferBytes, FileOptions.RandomAccess);
            long sourceLength = input.Length;
            var written = new List<TtGamesDatLogicalExtractionItem>(selected.Count);
            long storedTotal = 0;
            long unpackedTotal = 0;

            foreach (var item in selected.OrderBy(value => value.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                TtGamesDatPhysicalRecord physical = item.Physical;
                ulong end = checked(physical.PayloadOffset + physical.StoredSize);
                if (physical.PayloadOffset > (ulong)sourceLength || end > (ulong)sourceLength)
                    throw new InvalidDataException($"Physical record {physical.Index} no longer fits within the opened DAT source.");

                byte[] stored = new byte[checked((int)physical.StoredSize)];
                input.Position = checked((long)physical.PayloadOffset);
                int storedBytesRead = 0;
                while (storedBytesRead < stored.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int requested = Math.Min(BufferBytes, stored.Length - storedBytesRead);
                    int read = input.Read(stored, storedBytesRead, requested);
                    if (read == 0)
                        throw new EndOfStreamException(
                            $"DAT source ended while reading logical file '{item.RelativePath}' " +
                            $"from physical record {physical.Index}.");
                    storedBytesRead = checked(storedBytesRead + read);
                }
                cancellationToken.ThrowIfCancellationRequested();
                TtGamesDatRecordDecompressionReport decoded =
                    new TtGamesDatRecordDecompressor().Decompress(physical, stored, cancellationToken);
                if (decoded.Data.LongLength != physical.UnpackedSize)
                    throw new InvalidDataException($"Logical file '{item.RelativePath}' decoded to an unexpected byte count.");

                string outputPath = Path.GetFullPath(Path.Combine(staging,
                    item.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                string stagingPrefix = staging.EndsWith(Path.DirectorySeparatorChar)
                    ? staging : staging + Path.DirectorySeparatorChar;
                if (!outputPath.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Logical archive path escaped the output directory: {item.Logical.ArchivePath}");

                string? directory = Path.GetDirectoryName(outputPath);
                if (string.IsNullOrWhiteSpace(directory))
                    throw new InvalidDataException("Logical output path has no parent directory.");
                Directory.CreateDirectory(directory);
                FileSystemPathSafety.RejectReparsePoints(directory, "Logical extraction output directory");
                using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, BufferBytes, FileOptions.WriteThrough))
                {
                    output.Write(decoded.Data);
                    output.Flush(true);
                }

                string hash;
                using (var verify = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    BufferBytes, FileOptions.SequentialScan))
                    hash = ComputeSha256(verify, cancellationToken);
                string expected = Convert.ToHexString(SHA256.HashData(decoded.Data)).ToLowerInvariant();
                if (!string.Equals(hash, expected, StringComparison.Ordinal))
                    throw new InvalidDataException($"Logical output '{item.RelativePath}' failed read-back SHA-256 verification.");

                storedTotal = checked(storedTotal + physical.StoredSize);
                unpackedTotal = checked(unpackedTotal + decoded.UnpackedBytes);
                written.Add(new(item.Logical.LogicalIndex, item.RelativePath,
                    physical.Index, item.Logical.MappingMethod, decoded.Compression,
                    physical.StoredSize, decoded.UnpackedBytes, hash));
            }

            cancellationToken.ThrowIfCancellationRequested();
            using (var manifest = new FileStream(Path.Combine(staging, "logical-extraction-manifest.json"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(manifest, new
                {
                    schemaVersion = 1,
                    format = "tt-games-cc4-logical-extraction",
                    sourceFile = Path.GetFileName(source),
                    sourceLength,
                    filesWritten = written.Count,
                    unresolvedNamesSkipped = unresolved,
                    unresolvedMappingsSkipped = unresolvedMappings,
                    storedBytesRead = storedTotal,
                    unpackedBytesWritten = unpackedTotal,
                    interpretation = "Paths are reconstructed from the inspected CC4 logical-name map. Mapping assumptions are not validated against a real title sample; output files are decoded payloads, not certified game assets.",
                    files = written
                }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                manifest.Flush(true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("Logical extraction destination appeared while extraction was running.");
            Directory.Move(staging, destination);
            return new(Path.GetFileName(source), destination, written.Count, unresolved,
                unresolvedMappings, storedTotal, unpackedTotal, written.AsReadOnly(),
                new[]
                {
                    "Only named entries with a chunk2-index-hint or name-crc physical mapping were extracted; unresolved names and fallback mappings were skipped.",
                    "CC4 logical-to-physical mapping is research-derived and requires validation against authorized title-specific samples.",
                    "Encrypted PS4 PKG content and unsupported TT Games codecs are not decrypted or decoded.",
                    "Decoded payload signatures are not interpreted by this extraction step."
                });
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "TT Games logical-file staging cleanup"); } catch { }
            throw;
        }
    }

    private static string ComputeSha256(FileStream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static bool IsReservedWindowsDeviceName(string segment)
    {
        string stem = segment.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            return true;
        if (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                                 stem.StartsWith("LPT", StringComparison.Ordinal)))
        {
            char suffix = stem[3];
            if (suffix is >= '1' and <= '9' or '¹' or '²' or '³')
                return true;
        }
        return false;
    }

    private static string ValidateArchivePath(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || archivePath.Length > 1024 ||
            Path.IsPathRooted(archivePath) || archivePath.StartsWith('/') ||
            archivePath.StartsWith('\\') || archivePath.Contains(':'))
            throw new InvalidDataException("Logical archive path is empty, rooted, too long or contains a drive prefix.");

        string normalized = archivePath.Replace('\\', '/');
        string[] segments = normalized.Split('/');
        if (segments.Length is < 1 or > 32)
            throw new InvalidDataException("Logical archive path exceeds the 32-segment limit.");
        foreach (string segment in segments)
        {
            if (segment.Length is < 1 or > 255 || segment is "." or ".." ||
                segment.EndsWith(' ') || segment.EndsWith('.') ||
                IsReservedWindowsDeviceName(segment) ||
                segment.Any(character => character < 32 || "<>:\"|?*".Contains(character)))
                throw new InvalidDataException($"Logical archive path contains an unsafe segment: '{segment}'.");
        }
        return string.Join('/', segments);
    }
}
