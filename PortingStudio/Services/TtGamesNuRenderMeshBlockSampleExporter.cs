using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesNuRenderMeshBlockSampleEntry(
    int Index,
    uint Version,
    long MarkerOffset,
    uint DeclaredOuterSize,
    long SampleOffset,
    long SampleLength,
    long TrailingBytes,
    string ArchiveEntry,
    string Sha256,
    IReadOnlyList<string> Warnings);

public sealed record TtGamesNuRenderMeshBlockSampleSummary(
    string OutputPath,
    int SampleCount,
    long SampleBytes,
    string SourceSha256,
    IReadOnlyList<TtGamesNuRenderMeshBlockSampleEntry> Samples,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Packages bounded candidate HSEM/NuRenderMesh byte ranges for external format
/// validation. The outer-size boundary is provisional; the archive is evidence
/// capture, not a decoded model or a claim that the candidate is a valid chunk.
/// </summary>
public static class TtGamesNuRenderMeshBlockSampleExporter
{
    public const long MaximumSampleBlockBytes = 64L * 1024 * 1024;
    public const long MaximumTotalSampleBytes = 128L * 1024 * 1024;
    public const int MaximumSamples = 64;
    private const int CopyBufferBytes = 128 * 1024;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true
    };

    private sealed record SampleRange(
        int Index,
        TtGamesNuRenderMeshBlockSummary Block,
        long Offset,
        long Length,
        string ArchiveEntry);

    private sealed record SampleManifest(
        string Schema,
        string SourceFile,
        long SourceBytes,
        string SourceSha256,
        string RangeInterpretation,
        IReadOnlyList<TtGamesNuRenderMeshBlockSampleEntry> Samples,
        IReadOnlyList<string> ExportWarnings,
        IReadOnlyList<string> InventoryWarnings);

    public static TtGamesNuRenderMeshBlockSampleSummary Export(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        string sourceFullPath = Path.GetFullPath(sourcePath);
        string outputFullPath = Path.GetFullPath(outputPath);
        if (!Path.GetFileName(sourceFullPath).Equals(
                inventory.SourceFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "The selected source filename does not match the file used for the inventory.");
        if (sourceFullPath.Equals(outputFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A candidate sample archive cannot overwrite its source file.");
        if (!Path.GetExtension(sourceFullPath).Equals(".ghg", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(sourceFullPath).Equals(".gsc", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Candidate HSEM sample export accepts only .GHG or .GSC files.");
        if (!Path.GetExtension(outputFullPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Candidate HSEM sample destination must be a .zip archive.");
        if (inventory.SourceBytes is <= 0 or > TtGamesGhGChunkInventoryReader.MaximumFileBytes ||
            string.IsNullOrWhiteSpace(inventory.SourceSha256) ||
            inventory.SourceSha256.Length != 64 ||
            !inventory.SourceSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Inventory source size or SHA-256 metadata is invalid.");
        if (inventory.NuRenderMeshBlocks.Count == 0)
            throw new InvalidOperationException(
                "No bounded NuRenderMesh candidate blocks are available. Enable the optional NuRenderMesh parser and inspect again.");

        FileSystemPathSafety.RejectReparsePoints(sourceFullPath, "TT Games GHG/GSC source");
        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new InvalidDataException("Candidate sample archive has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "HSEM sample output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "HSEM sample output directory");
        FileSystemPathSafety.RejectReparsePoints(outputFullPath, "HSEM sample output archive");

        var warnings = new List<string>();
        List<SampleRange> ranges = BuildRanges(inventory, warnings);
        if (ranges.Count == 0)
            throw new InvalidOperationException(
                "No candidate HSEM ranges fit the sample-export limits. See the inventory warnings for oversized or overlapping candidates.");

        long totalBytes = 0;
        foreach (SampleRange range in ranges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (range.Offset < 0 || range.Length <= 0 ||
                range.Offset > inventory.SourceBytes ||
                range.Length > inventory.SourceBytes - range.Offset)
                throw new InvalidDataException(
                    $"Candidate range '{range.ArchiveEntry}' is outside the inventoried source.");
            totalBytes = checked(totalBytes + range.Length);
            if (totalBytes > MaximumTotalSampleBytes)
                throw new InvalidDataException(
                    $"Candidate samples total {totalBytes:N0} bytes, exceeding the {MaximumTotalSampleBytes:N0}-byte archive limit.");
        }

        string temporaryPath = Path.Combine(
            outputDirectory, $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            var exported = new List<TtGamesNuRenderMeshBlockSampleEntry>(ranges.Count);
            using (var source = new FileStream(
                sourceFullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                CopyBufferBytes, FileOptions.RandomAccess))
            {
                if (source.Length != inventory.SourceBytes)
                    throw new InvalidDataException(
                        "Source file length changed after the GHG/GSC inventory was created.");

                string actualSourceHash = Convert.ToHexString(SHA256.HashData(source));
                if (!actualSourceHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Source file SHA-256 changed after the GHG/GSC inventory was created.");
                source.Position = 0;

                using (var archiveFile = new FileStream(
                    temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    CopyBufferBytes, FileOptions.SequentialScan))
                using (var archive = new ZipArchive(archiveFile, ZipArchiveMode.Create, leaveOpen: false))
                {
                    byte[] buffer = new byte[CopyBufferBytes];
                    foreach (SampleRange range in ranges)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        source.Position = range.Offset;
                        ZipArchiveEntry entry = archive.CreateEntry(
                            range.ArchiveEntry, CompressionLevel.NoCompression);
                        string sampleHash;
                        using (Stream destination = entry.Open())
                        using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                        {
                            long remaining = range.Length;
                            while (remaining > 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                int requested = (int)Math.Min(buffer.Length, remaining);
                                int read = source.Read(buffer, 0, requested);
                                if (read == 0)
                                    throw new EndOfStreamException(
                                        $"Source ended while exporting '{range.ArchiveEntry}'.");
                                destination.Write(buffer, 0, read);
                                hash.AppendData(buffer, 0, read);
                                remaining -= read;
                            }
                            sampleHash = Convert.ToHexString(hash.GetHashAndReset());
                        }

                        exported.Add(new TtGamesNuRenderMeshBlockSampleEntry(
                            range.Index,
                            range.Block.Version,
                            range.Block.MarkerOffset,
                            range.Block.OuterBlockSize,
                            range.Offset,
                            range.Length,
                            range.Block.TrailingBytes,
                            range.ArchiveEntry,
                            sampleHash,
                            range.Block.Warnings));
                    }

                    var manifest = new SampleManifest(
                        "ttgames-hsem-candidate-samples.v1",
                        inventory.SourceFile,
                        inventory.SourceBytes,
                        inventory.SourceSha256,
                        "Each .bin contains the four-byte preceding size word plus the provisional outer-size range. This boundary is a parser hypothesis, not a verified TT Games chunk boundary.",
                        exported.AsReadOnly(),
                        warnings.AsReadOnly(),
                        inventory.Warnings);
                    ZipArchiveEntry manifestEntry = archive.CreateEntry(
                        "manifest.json", CompressionLevel.Optimal);
                    using (Stream manifestStream = manifestEntry.Open())
                        JsonSerializer.Serialize(manifestStream, manifest, ManifestJsonOptions);

                    ZipArchiveEntry structureEntry = archive.CreateEntry(
                        "inventory.json", CompressionLevel.Optimal);
                    using Stream structureStream = structureEntry.Open();
                    JsonSerializer.Serialize(structureStream, inventory, ManifestJsonOptions);
                }

                if (source.Length != inventory.SourceBytes)
                    throw new IOException("Source file length changed during candidate sample export.");
                source.Position = 0;
                string finalSourceHash = Convert.ToHexString(SHA256.HashData(source));
                if (!finalSourceHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Source file content changed during candidate sample export.");
            }

            VerifyArchive(temporaryPath, exported, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputFullPath, overwrite: true);
            return new TtGamesNuRenderMeshBlockSampleSummary(
                outputFullPath, exported.Count, totalBytes,
                inventory.SourceSha256, exported.AsReadOnly(), warnings.AsReadOnly());
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static List<SampleRange> BuildRanges(
        TtGamesGhGChunkInventory inventory,
        List<string> warnings)
    {
        var ranges = new List<SampleRange>();
        int candidateCount = Math.Min(inventory.NuRenderMeshBlocks.Count, MaximumSamples);
        if (inventory.NuRenderMeshBlocks.Count > candidateCount)
            warnings.Add(
                $"{inventory.NuRenderMeshBlocks.Count - candidateCount:N0} additional candidate block(s) were omitted by the {MaximumSamples}-sample limit.");

        for (int index = 0; index < candidateCount; index++)
        {
            TtGamesNuRenderMeshBlockSummary block = inventory.NuRenderMeshBlocks[index];
            if (block.MarkerOffset < 4 || block.OuterBlockSize < 12)
            {
                warnings.Add($"Candidate {index} at 0x{block.MarkerOffset:X} has no valid preceding size word or minimum outer extent and was skipped.");
                continue;
            }

            long offset = block.MarkerOffset - 4;
            long length = checked((long)block.OuterBlockSize + 4);
            if (length > MaximumSampleBlockBytes)
            {
                warnings.Add($"Candidate {index} at 0x{block.MarkerOffset:X} is {length:N0} bytes and exceeds the {MaximumSampleBlockBytes:N0}-byte per-sample limit.");
                continue;
            }
            if (offset > inventory.SourceBytes || length > inventory.SourceBytes - offset)
            {
                warnings.Add($"Candidate {index} at 0x{block.MarkerOffset:X} extends beyond the inventoried source and was skipped.");
                continue;
            }

            string name =
                $"candidate-{index:D3}-hsem-v{block.Version:X}-at-{block.MarkerOffset:X}.bin";
            ranges.Add(new SampleRange(index, block, offset, length, name));
        }

        ranges.Sort((left, right) => left.Offset.CompareTo(right.Offset));
        var nonOverlapping = new List<SampleRange>(ranges.Count);
        long previousEnd = -1;
        foreach (SampleRange range in ranges)
        {
            if (previousEnd >= 0 && range.Offset < previousEnd)
            {
                warnings.Add(
                    $"Candidate {range.Index} at 0x{range.Block.MarkerOffset:X} overlaps an earlier candidate range and was skipped.");
                continue;
            }
            nonOverlapping.Add(range);
            previousEnd = checked(range.Offset + range.Length);
        }
        return nonOverlapping;
    }

    private static void VerifyArchive(
        string archivePath,
        IReadOnlyList<TtGamesNuRenderMeshBlockSampleEntry> expectedSamples,
        CancellationToken cancellationToken)
    {
        var expectedByName = expectedSamples.ToDictionary(
            item => item.ArchiveEntry, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool manifestFound = false;
        bool inventoryFound = false;
        byte[] buffer = new byte[CopyBufferBytes];

        using var archiveFile = new FileStream(
            archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            CopyBufferBytes, FileOptions.SequentialScan);
        using var archive = new ZipArchive(archiveFile, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count != expectedSamples.Count + 2)
            throw new InvalidDataException("Candidate HSEM sample archive has an unexpected entry count.");

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.FullName) ||
                entry.FullName.EndsWith("/", StringComparison.Ordinal))
                throw new InvalidDataException("Candidate HSEM sample archive contains an empty or directory entry.");
            if (!seen.Add(entry.FullName))
                throw new InvalidDataException($"Candidate HSEM sample archive contains duplicate entry '{entry.FullName}'.");

            if (entry.FullName.Equals("manifest.json", StringComparison.Ordinal))
            {
                manifestFound = true;
                continue;
            }
            if (entry.FullName.Equals("inventory.json", StringComparison.Ordinal))
            {
                inventoryFound = true;
                continue;
            }
            if (!expectedByName.TryGetValue(entry.FullName, out TtGamesNuRenderMeshBlockSampleEntry? expected))
                throw new InvalidDataException($"Candidate HSEM sample archive contains unexpected entry '{entry.FullName}'.");
            if (entry.Length != expected.SampleLength)
                throw new InvalidDataException($"Candidate sample '{entry.FullName}' has an unexpected length.");

            using Stream input = entry.Open();
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = input.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                hash.AppendData(buffer, 0, read);
            }
            string actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!actualHash.Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Candidate sample '{entry.FullName}' failed SHA-256 read-back verification.");
        }

        if (!manifestFound || !inventoryFound)
            throw new InvalidDataException("Candidate HSEM sample archive is missing manifest.json or inventory.json.");
    }
}
