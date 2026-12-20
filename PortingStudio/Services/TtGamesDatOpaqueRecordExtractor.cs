using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDatExtractedRecord(
    uint Index,
    string FileName,
    ulong PayloadOffset,
    uint StoredSize,
    uint UnpackedSize,
    bool IsCompressed,
    string Sha256,
    string Interpretation);

public sealed record TtGamesDatOpaqueExtractionReport(
    string SourceFile,
    long SourceLength,
    int RecordsWritten,
    long BytesWritten,
    string OutputDirectory,
    IReadOnlyList<TtGamesDatExtractedRecord> Records,
    string Limitation);

/// <summary>
/// Copies bounded CC4 physical-record byte ranges without decoding or
/// decompressing them. Output is explicitly an opaque byte inventory.
/// </summary>
public sealed class TtGamesDatOpaqueRecordExtractor
{
    public const int MaximumRecords = 100_000;
    public const uint MaximumRecordBytes = 512 * 1024 * 1024;
    public const long MaximumTotalBytes = 2L * 1024 * 1024 * 1024;
    private const int CopyBufferBytes = 128 * 1024;

    public TtGamesDatOpaqueExtractionReport Extract(
        string datPath,
        IReadOnlyList<TtGamesDatPhysicalRecord> records,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datPath);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        if (records.Count == 0)
            throw new InvalidDataException("No physical records were supplied for extraction.");
        if (records.Count > MaximumRecords)
            throw new InvalidDataException($"Record count exceeds the {MaximumRecords:N0}-record extraction limit.");

        string source = Path.GetFullPath(datPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("DAT source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "DAT source");

        string destination = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Output directory already exists; extraction never overwrites existing content.");
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("Output directory must have a verifiable parent directory.");
        // Inspect all existing ancestors before creation: checking only after
        // CreateDirectory could already have traversed a linked parent.
        FileSystemPathSafety.RejectReparsePoints(parent, "Extraction output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "Extraction output parent");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Output directory appeared before extraction could begin.");

        var indexes = new HashSet<uint>();
        long requestedBytes = 0;
        foreach (TtGamesDatPhysicalRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!indexes.Add(record.Index))
                throw new InvalidDataException($"Duplicate physical record index {record.Index} was supplied.");
            if (!record.IsWithinDatBounds)
                throw new InvalidDataException($"Physical record {record.Index} was previously marked outside DAT bounds.");
            if (record.StoredSize > MaximumRecordBytes)
                throw new InvalidDataException($"Physical record {record.Index} exceeds the {MaximumRecordBytes:N0}-byte per-record limit.");
            requestedBytes = checked(requestedBytes + record.StoredSize);
            if (requestedBytes > MaximumTotalBytes)
                throw new InvalidDataException($"Requested stored bytes exceed the {MaximumTotalBytes:N0}-byte extraction limit.");
        }

        string staging = Path.Combine(parent, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.partial");
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "Opaque extraction staging directory");
        try
        {
            using var input = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                CopyBufferBytes, FileOptions.SequentialScan);
            long sourceLength = input.Length;
            var extracted = new List<TtGamesDatExtractedRecord>(records.Count);
            long bytesWritten = 0;

            foreach (TtGamesDatPhysicalRecord record in records.OrderBy(item => item.Index))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ulong end = checked(record.PayloadOffset + record.StoredSize);
                if (record.PayloadOffset > (ulong)sourceLength || end > (ulong)sourceLength)
                    throw new InvalidDataException($"Physical record {record.Index} no longer fits within the opened DAT source.");

                string fileName = $"record-{record.Index:D8}.bin";
                string outputPath = Path.Combine(staging, fileName);
                input.Position = checked((long)record.PayloadOffset);
                using var output = new FileStream(
                    outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    CopyBufferBytes, FileOptions.SequentialScan);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[CopyBufferBytes];
                uint remaining = record.StoredSize;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int requested = (int)Math.Min((uint)buffer.Length, remaining);
                    int read = input.Read(buffer, 0, requested);
                    if (read == 0)
                        throw new EndOfStreamException($"DAT source ended while copying physical record {record.Index}.");
                    output.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                    remaining -= checked((uint)read);
                }
                output.Flush(flushToDisk: true);
                string sha256 = Convert.ToHexString(hash.GetHashAndReset());
                bytesWritten = checked(bytesWritten + record.StoredSize);
                extracted.Add(new TtGamesDatExtractedRecord(
                    record.Index, fileName, record.PayloadOffset, record.StoredSize,
                    record.UnpackedSize, record.IsCompressed, sha256,
                    "Opaque stored bytes copied verbatim; no decompression, decoding, or asset identification was performed."));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var manifest = new
            {
                format = "tt-games-cc4-opaque-record-inventory",
                sourceFile = Path.GetFileName(source),
                sourceLength,
                recordsWritten = extracted.Count,
                bytesWritten,
                interpretation = "These files are raw stored byte ranges selected from a research-derived CC4 physical table. They are not confirmed decoded assets.",
                records = extracted
            };
            string manifestPath = Path.Combine(staging, "manifest.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            cancellationToken.ThrowIfCancellationRequested();

            // Verify the staged files and manifest from disk before publishing.
            // This catches short writes, altered bytes, missing files, and
            // unexpected binary outputs while the destination is still private.
            TtGamesDatOpaqueVerificationReport verification =
                new TtGamesDatOpaqueExtractionVerifier().Verify(staging, cancellationToken);
            if (!verification.IsValid)
                throw new InvalidDataException(
                    "The staged TT Games opaque-record extraction failed read-back verification: " +
                    string.Join("; ", verification.Issues.Take(8)));

            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("Output directory appeared during extraction; existing content was not overwritten.");
            Directory.Move(staging, destination);

            return new TtGamesDatOpaqueExtractionReport(
                Path.GetFileName(source), sourceLength, extracted.Count, bytesWritten,
                destination, extracted.AsReadOnly(),
                "Opaque stored byte ranges only. No decompression is performed and records are not identified as game assets.");
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "TT Games opaque-record staging cleanup"); }
            catch { /* Preserve the original extraction/cancellation exception. */ }
            throw;
        }
    }
}
