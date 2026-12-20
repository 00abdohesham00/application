using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDatDecodedRecord(
    uint Index,
    string FileName,
    ulong PayloadOffset,
    uint StoredSize,
    uint UnpackedSize,
    string Compression,
    int ChunksDecoded,
    string StoredSha256,
    string OutputSha256,
    IReadOnlyList<TtGamesDatLogicalFile>? LogicalFiles = null);

public sealed record TtGamesDatDecodedExtractionReport(
    string SourceFile,
    long SourceLength,
    int RecordsWritten,
    long StoredBytesRead,
    long UnpackedBytesWritten,
    string OutputDirectory,
    IReadOnlyList<TtGamesDatDecodedRecord> Records,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Extracts and decompresses bounded TT Games CC4 physical records into
/// numbered decoded byte streams. It does not resolve game filenames or
/// identify the decoded payloads as specific asset formats.
/// </summary>
public sealed class TtGamesDatDecodedRecordExtractor
{
    public const int MaximumRecords = 100_000;
    public const uint MaximumRecordBytes = 512 * 1024 * 1024;
    public const long MaximumTotalBytes = 2L * 1024 * 1024 * 1024;
    private const int ReadBufferBytes = 128 * 1024;

    public TtGamesDatDecodedExtractionReport Extract(
        string datPath,
        IReadOnlyList<TtGamesDatPhysicalRecord> records,
        string outputDirectory,
        CancellationToken cancellationToken = default,
        IReadOnlyList<TtGamesDatLogicalFile>? logicalFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datPath);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        if (records.Count is < 1 or > MaximumRecords)
            throw new InvalidDataException($"Decoded extraction requires 1–{MaximumRecords:N0} physical records.");

        string source = Path.GetFullPath(datPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("DAT source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "DAT source");

        string destination = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Decoded extraction output already exists; existing content is never overwritten.");
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("Decoded extraction output must have a verifiable parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Decoded extraction output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "Decoded extraction output parent");

        if (logicalFiles is { Count: > MaximumRecords })
            throw new InvalidDataException($"Logical filename map exceeds the {MaximumRecords:N0}-entry extraction limit.");
        var logicalByPhysical = (logicalFiles ?? Array.Empty<TtGamesDatLogicalFile>())
            .Where(item => item.HasResolvedName && !string.IsNullOrWhiteSpace(item.ArchivePath))
            .GroupBy(item => item.PhysicalRecordIndex)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<TtGamesDatLogicalFile>)group
                    .OrderBy(item => item.LogicalIndex)
                    .ThenBy(item => item.ArchivePath, StringComparer.Ordinal)
                    .ToArray());

        var indexes = new HashSet<uint>();
        long requestedStoredBytes = 0;
        long requestedUnpackedBytes = 0;
        foreach (TtGamesDatPhysicalRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!indexes.Add(record.Index))
                throw new InvalidDataException($"Duplicate physical record index {record.Index} was supplied.");
            if (!record.IsWithinDatBounds)
                throw new InvalidDataException($"Physical record {record.Index} was not validated as within DAT bounds.");
            if (record.StoredSize > MaximumRecordBytes || record.UnpackedSize > MaximumRecordBytes)
                throw new InvalidDataException($"Physical record {record.Index} exceeds the {MaximumRecordBytes:N0}-byte per-record limit.");
            requestedStoredBytes = checked(requestedStoredBytes + record.StoredSize);
            requestedUnpackedBytes = checked(requestedUnpackedBytes + record.UnpackedSize);
            if (requestedStoredBytes > MaximumTotalBytes || requestedUnpackedBytes > MaximumTotalBytes)
                throw new InvalidDataException($"Requested decoded extraction exceeds the {MaximumTotalBytes:N0}-byte aggregate budget.");
        }

        string staging = Path.Combine(parent,
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.partial");
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "Decoded DAT extraction staging directory");
        try
        {
            using var input = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                ReadBufferBytes, FileOptions.RandomAccess);
            long sourceLength = input.Length;
            var extracted = new List<TtGamesDatDecodedRecord>(records.Count);
            long storedBytesRead = 0;
            long unpackedBytesWritten = 0;

            foreach (TtGamesDatPhysicalRecord record in records.OrderBy(item => item.Index))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ulong end = checked(record.PayloadOffset + record.StoredSize);
                if (record.PayloadOffset > (ulong)sourceLength || end > (ulong)sourceLength)
                    throw new InvalidDataException($"Physical record {record.Index} no longer fits within the opened DAT source.");

                byte[] stored = new byte[checked((int)record.StoredSize)];
                input.Position = checked((long)record.PayloadOffset);
                int offset = 0;
                while (offset < stored.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int requested = Math.Min(ReadBufferBytes, stored.Length - offset);
                    int read = input.Read(stored, offset, requested);
                    if (read == 0)
                        throw new EndOfStreamException($"DAT source ended while reading physical record {record.Index}.");
                    offset += read;
                }

                string storedHash = Convert.ToHexString(SHA256.HashData(stored)).ToLowerInvariant();
                TtGamesDatRecordDecompressionReport decoded =
                    new TtGamesDatRecordDecompressor().Decompress(record, stored, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                string fileName = $"record-{record.Index:D8}.decoded.bin";
                string outputPath = Path.Combine(staging, fileName);
                using (var output = new FileStream(
                    outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    ReadBufferBytes, FileOptions.WriteThrough))
                {
                    output.Write(decoded.Data);
                    output.Flush(true);
                }

                string outputHash;
                using (var verification = new FileStream(
                    outputPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    ReadBufferBytes, FileOptions.SequentialScan))
                {
                    outputHash = Convert.ToHexString(SHA256.HashData(verification)).ToLowerInvariant();
                }
                string expectedOutputHash =
                    Convert.ToHexString(SHA256.HashData(decoded.Data)).ToLowerInvariant();
                if (!string.Equals(outputHash, expectedOutputHash, StringComparison.Ordinal))
                    throw new InvalidDataException($"Decoded output for record {record.Index} failed read-back SHA-256 verification.");

                storedBytesRead = checked(storedBytesRead + record.StoredSize);
                unpackedBytesWritten = checked(unpackedBytesWritten + decoded.UnpackedBytes);
                if (unpackedBytesWritten > MaximumTotalBytes)
                    throw new InvalidDataException("Decoded output exceeded the aggregate extraction budget.");

                logicalByPhysical.TryGetValue(record.Index, out IReadOnlyList<TtGamesDatLogicalFile>? mappedNames);
                extracted.Add(new(
                    record.Index, fileName, record.PayloadOffset,
                    record.StoredSize, record.UnpackedSize,
                    decoded.Compression, decoded.ChunksDecoded,
                    storedHash, outputHash, mappedNames ?? Array.Empty<TtGamesDatLogicalFile>()));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var manifest = new
            {
                schemaVersion = 1,
                format = "tt-games-cc4-decoded-record-inventory",
                sourceFile = Path.GetFileName(source),
                sourceLength,
                recordsWritten = extracted.Count,
                storedBytesRead,
                unpackedBytesWritten,
                interpretation = "Supported record compression was decoded into byte streams. Resolved CC4 logical-name mappings, when available, are preserved as research-derived hints; they are not verified original filesystem paths and payloads are not yet identified as specific asset formats.",
                records = extracted
            };
            string manifestPath = Path.Combine(staging, "manifest.json");
            using (var manifestStream = new FileStream(
                manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(manifestStream, manifest,
                    new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
                manifestStream.Flush(true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("Decoded extraction destination appeared while extraction was running.");
            Directory.Move(staging, destination);

            return new(
                Path.GetFileName(source), sourceLength,
                extracted.Count, storedBytesRead, unpackedBytesWritten,
                destination, extracted.AsReadOnly(),
                new[]
                {
                    "Output files contain decompressed record payloads; any logical paths in the manifest are research-derived name-table mapping hints, not verified original filesystem paths.",
                    logicalByPhysical.Count == 0
                        ? "No resolved logical filename map was supplied; records retain numeric physical identifiers only."
                        : $"Attached {logicalByPhysical.Sum(item => item.Value.Count):N0} resolved logical-name mapping hint(s) to decoded physical records.",
                    "Only LZ2K, DFLT raw-DEFLATE, ZLIB and equal-size raw chunks are supported.",
                    "Unsupported codecs, encrypted content and game-specific asset decoding are not handled."
                });
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "TT Games decoded-record staging cleanup"); }
            catch { /* Preserve the original extraction failure. */ }
            throw;
        }
    }
}
