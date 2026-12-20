using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesRawPayloadExportEntry(
    string Parser, string Kind, string Id, long MarkerOffset,
    long SourceOffset, long Length, uint? ElementCount, int? Stride,
    string ArchiveEntry, string Sha256);

public sealed record TtGamesRawPayloadExportSummary(
    string OutputPath, int PayloadCount, long PayloadBytes,
    string SourceSha256, IReadOnlyList<TtGamesRawPayloadExportEntry> Payloads);

/// <summary>
/// Exports only the bounded raw buffer ranges identified by the opt-in TT Games
/// structural readers. It does not decode, reinterpret, or convert payload bytes.
/// </summary>
public static class TtGamesMeshAfRawPayloadExporter
{
    public const long MaximumExportBytes = 512L * 1024 * 1024;
    public const int MaximumPayloadEntries = 100_000;
    private const int CopyBufferBytes = 128 * 1024;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true
    };

    public static TtGamesRawPayloadExportSummary Export(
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
            throw new InvalidDataException("The raw-payload archive cannot overwrite its source file.");
        if (!Path.GetExtension(sourceFullPath).Equals(".ghg", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(sourceFullPath).Equals(".gsc", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Raw payload export accepts only .GHG or .GSC source files.");
        if (!Path.GetExtension(outputFullPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Raw payload export destination must be a .zip archive.");

        FileSystemPathSafety.RejectReparsePoints(sourceFullPath, "TT Games GHG/GSC source");
        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new InvalidDataException("Output archive has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Raw-payload output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Raw-payload output directory");
        FileSystemPathSafety.RejectReparsePoints(outputFullPath, "Raw-payload output archive");

        if (inventory.SourceBytes is <= 0 or > TtGamesGhGChunkInventoryReader.MaximumFileBytes ||
            string.IsNullOrWhiteSpace(inventory.SourceSha256))
            throw new InvalidDataException("Inventory source size or SHA-256 metadata is invalid.");

        List<PayloadRange> ranges = BuildRanges(inventory);
        if (ranges.Count == 0)
            throw new InvalidOperationException(
                "No parsed vertex, index, or relative-position payload ranges are available to export.");
        if (ranges.Count > MaximumPayloadEntries)
            throw new InvalidDataException(
                $"Raw payload entry count {ranges.Count:N0} exceeds the {MaximumPayloadEntries:N0} limit.");

        long totalBytes = 0;
        foreach (PayloadRange range in ranges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (range.Offset < 0 || range.Length <= 0 ||
                range.Offset > inventory.SourceBytes ||
                range.Length > inventory.SourceBytes - range.Offset)
                throw new InvalidDataException(
                    $"Payload range '{range.ArchiveEntry}' begins at 0x{range.Offset:X} with length {range.Length:N0}, outside the inventoried source.");
            totalBytes = checked(totalBytes + range.Length);
            if (totalBytes > MaximumExportBytes)
                throw new InvalidDataException(
                    $"Selected raw payloads total {totalBytes:N0} bytes, exceeding the {MaximumExportBytes:N0}-byte export limit.");
        }

        string temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            var exported = new List<TtGamesRawPayloadExportEntry>(ranges.Count);
            using (var source = new FileStream(
                sourceFullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                CopyBufferBytes, FileOptions.RandomAccess))
            {
                if (source.Length != inventory.SourceBytes)
                    throw new InvalidDataException(
                        "Source file length changed after the structure inventory was created.");

                string actualSourceHash = Convert.ToHexString(SHA256.HashData(source));
                if (!actualSourceHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "Source file SHA-256 changed after the structure inventory was created.");
                source.Position = 0;

                using (var archiveFile = new FileStream(
                    temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    CopyBufferBytes, FileOptions.SequentialScan))
                using (var archive = new ZipArchive(archiveFile, ZipArchiveMode.Create, leaveOpen: false))
                {
                    byte[] buffer = new byte[CopyBufferBytes];
                    foreach (PayloadRange range in ranges)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        source.Position = range.Offset;
                        ZipArchiveEntry entry = archive.CreateEntry(
                            range.ArchiveEntry, CompressionLevel.NoCompression);
                        string payloadSha256;
                        using (Stream destination = entry.Open())
                        using (IncrementalHash payloadHash =
                            IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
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
                                payloadHash.AppendData(buffer, 0, read);
                                remaining -= read;
                            }
                            payloadSha256 = Convert.ToHexString(payloadHash.GetHashAndReset());
                        }

                        exported.Add(new TtGamesRawPayloadExportEntry(
                            range.Parser, range.Kind, range.Id, range.MarkerOffset,
                            range.Offset, range.Length, range.ElementCount, range.Stride,
                            range.ArchiveEntry, payloadSha256));
                    }

                    var manifest = new RawPayloadManifest(
                        "ttgames-mesh-raw-payloads.v1",
                        inventory.SourceFile,
                        inventory.SourceBytes,
                        inventory.SourceSha256,
                        "Raw byte ranges only. No vertex/index decoding, topology inference, geometry conversion, or retail-format certification is performed.",
                        exported.AsReadOnly(),
                        inventory.Warnings);
                    ZipArchiveEntry manifestEntry = archive.CreateEntry(
                        "manifest.json", CompressionLevel.Optimal);
                    using (Stream manifestStream = manifestEntry.Open())
                    {
                        JsonSerializer.Serialize(manifestStream, manifest, ManifestJsonOptions);
                    }

                    ZipArchiveEntry structureEntry = archive.CreateEntry(
                        "structure.json", CompressionLevel.Optimal);
                    using Stream structureStream = structureEntry.Open();
                    JsonSerializer.Serialize(structureStream, inventory, ManifestJsonOptions);
                }

                if (source.Length != inventory.SourceBytes)
                    throw new IOException("Source file length changed during raw-payload export.");
                source.Position = 0;
                string finalSourceHash = Convert.ToHexString(SHA256.HashData(source));
                if (!finalSourceHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Source file content changed during raw-payload export.");
            }

            VerifyArchive(temporaryPath, exported, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputFullPath, overwrite: true);
            return new TtGamesRawPayloadExportSummary(
                outputFullPath, exported.Count, totalBytes,
                inventory.SourceSha256, exported.AsReadOnly());
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void VerifyArchive(
        string archivePath,
        IReadOnlyList<TtGamesRawPayloadExportEntry> expectedPayloads,
        CancellationToken cancellationToken)
    {
        var expectedByName = expectedPayloads.ToDictionary(
            item => item.ArchiveEntry, StringComparer.Ordinal);
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        bool manifestFound = false;
        bool structureFound = false;
        byte[] buffer = new byte[CopyBufferBytes];

        using var archiveFile = new FileStream(
            archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            CopyBufferBytes, FileOptions.SequentialScan);
        using var archive = new ZipArchive(archiveFile, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count != expectedPayloads.Count + 2)
            throw new InvalidDataException(
                "Raw-payload archive read-back found an unexpected entry count.");

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.FullName) || entry.FullName.EndsWith("/", StringComparison.Ordinal))
                throw new InvalidDataException("Raw-payload archive contains an empty or directory entry.");
            if (!seenNames.Add(entry.FullName))
                throw new InvalidDataException(
                    $"Raw-payload archive contains duplicate entry '{entry.FullName}'.");

            bool isManifest = entry.FullName.Equals("manifest.json", StringComparison.Ordinal);
            bool isStructure = entry.FullName.Equals("structure.json", StringComparison.Ordinal);
            TtGamesRawPayloadExportEntry? expected = null;
            if (isManifest)
            {
                if (manifestFound)
                    throw new InvalidDataException("Raw-payload archive contains duplicate manifest.json entries.");
                manifestFound = true;
            }
            else if (isStructure)
            {
                if (structureFound)
                    throw new InvalidDataException("Raw-payload archive contains duplicate structure.json entries.");
                structureFound = true;
            }
            else if (!expectedByName.TryGetValue(entry.FullName, out expected))
            {
                throw new InvalidDataException(
                    $"Raw-payload archive contains unexpected entry '{entry.FullName}'.");
            }

            using Stream payloadStream = entry.Open();
            using IncrementalHash? hash = isManifest || isStructure
                ? null
                : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long bytesRead = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = payloadStream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                bytesRead = checked(bytesRead + read);
                hash?.AppendData(buffer, 0, read);
            }

            if (bytesRead != entry.Length || bytesRead == 0)
                throw new InvalidDataException(
                    $"Raw-payload archive entry '{entry.FullName}' has an invalid or empty read-back length.");
            if (!isManifest && !isStructure)
            {
                if (expected is null)
                    throw new InvalidDataException(
                        $"Raw-payload archive entry '{entry.FullName}' has no expected source-range metadata.");
                if (bytesRead != expected.Length)
                    throw new InvalidDataException(
                        $"Raw-payload archive entry '{entry.FullName}' length does not match its source range.");
                string actualHash = Convert.ToHexString(hash!.GetHashAndReset());
                if (!actualHash.Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        $"Raw-payload archive entry '{entry.FullName}' failed its SHA-256 read-back check.");
            }
        }

        if (!manifestFound || !structureFound ||
            expectedPayloads.Any(item => !seenNames.Contains(item.ArchiveEntry)))
            throw new InvalidDataException(
                "Raw-payload archive read-back is missing the manifest, structure, or an expected payload entry.");
    }

    private static List<PayloadRange> BuildRanges(TtGamesGhGChunkInventory inventory)
    {
        var ranges = new List<PayloadRange>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (TtGamesNuRenderMeshBlockSummary block in inventory.NuRenderMeshBlocks)
        {
            string marker = block.MarkerOffset.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
            foreach (TtGamesNuVertexBufferSummary buffer in block.VertexBuffers)
                Add("NuRenderMesh", "vertex-buffer", buffer.Index.ToString(), block.MarkerOffset,
                    buffer.DataOffset, buffer.DataLength,
                    $"nu-render-mesh-{marker}-vertex-buffer-{buffer.Index:D4}.bin",
                    buffer.VertexCount, buffer.Stride);
            foreach (TtGamesNuIndexBufferSummary buffer in block.IndexBuffers)
                Add("NuRenderMesh", "index-buffer", buffer.Index.ToString(), block.MarkerOffset,
                    buffer.DataOffset, buffer.DataLength,
                    $"nu-render-mesh-{marker}-index-buffer-{buffer.Index:D4}.bin",
                    buffer.IndexCount);
        }

        foreach (TtGamesLegacyDx11MeshAfObservation observation in inventory.LegacyDx11MeshAfBlocks)
        {
            if (observation.Summary is not { } summary)
                continue;
            string marker = summary.MarkerOffset.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
            foreach (TtGamesDx11MeshAfVertexList buffer in summary.VertexLists)
                Add("LegacyDX11MESHAF", "vertex-list", buffer.Id.ToString(), summary.MarkerOffset,
                    buffer.DataOffset, buffer.DataLength,
                    $"dx11-mesh-af-{marker}-vertex-list-{buffer.Id:D5}.bin",
                    buffer.VertexCount, buffer.Stride);
            foreach (TtGamesDx11MeshAfIndexList buffer in summary.IndexLists)
                Add("LegacyDX11MESHAF", "index-list", buffer.Id.ToString(), summary.MarkerOffset,
                    buffer.DataOffset, buffer.DataLength,
                    $"dx11-mesh-af-{marker}-index-list-{buffer.Id:D5}.bin",
                    buffer.IndexCount);
            foreach (TtGamesDx11MeshAfPart part in summary.Parts)
            {
                if (part.UnknownByteRegionLength > 0)
                    Add("LegacyDX11MESHAF", "opaque-part-byte-region", part.Index.ToString(),
                        summary.MarkerOffset, part.UnknownByteRegionOffset, part.UnknownByteRegionLength,
                        $"dx11-mesh-af-{marker}-part-{part.Index:D5}-opaque-byte-region.bin");
                if (part.RelativePositionLength > 0)
                    Add("LegacyDX11MESHAF", "relative-position-region", part.Index.ToString(),
                        summary.MarkerOffset, part.RelativePositionOffset, part.RelativePositionLength,
                        $"dx11-mesh-af-{marker}-part-{part.Index:D5}-relative-position.bin");
            }
        }

        foreach (TtGamesNxgMeshAfObservation observation in inventory.NxgMeshAfBlocks)
        {
            if (observation.Summary is not { } summary)
                continue;
            string marker = summary.MarkerOffset.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
            foreach (TtGamesNxgMeshAfVertexList buffer in summary.VertexLists)
                Add("NXGMESHAF", "vertex-list", buffer.Id.ToString(), summary.MarkerOffset,
                    buffer.DataOffset, buffer.DataLength,
                    $"nxg-mesh-af-{marker}-vertex-list-{buffer.Id:D5}.bin",
                    buffer.VertexCount, buffer.Stride);
            foreach (TtGamesNxgMeshAfIndexList buffer in summary.IndexLists)
                Add("NXGMESHAF", "index-list", buffer.Id.ToString(), summary.MarkerOffset,
                    buffer.DataOffset, buffer.DataLength,
                    $"nxg-mesh-af-{marker}-index-list-{buffer.Id:D5}.bin",
                    buffer.IndexCount);
            foreach (TtGamesNxgMeshAfPart part in summary.Parts)
            {
                if (part.UnknownByteRegionLength > 0)
                    Add("NXGMESHAF", "opaque-part-byte-region", part.Index.ToString(),
                        summary.MarkerOffset, part.UnknownByteRegionOffset, part.UnknownByteRegionLength,
                        $"nxg-mesh-af-{marker}-part-{part.Index:D5}-opaque-byte-region.bin");
                if (part.RelativePositionLength > 0)
                    Add("NXGMESHAF", "relative-position-region", part.Index.ToString(),
                        summary.MarkerOffset, part.RelativePositionOffset, part.RelativePositionLength,
                        $"nxg-mesh-af-{marker}-part-{part.Index:D5}-relative-position.bin");
            }
        }

        return ranges;

        void Add(
            string parser, string kind, string id, long markerOffset,
            long offset, long length, string archiveEntry,
            uint? elementCount = null, int? stride = null)
        {
            if (length <= 0)
                return;
            if (!names.Add(archiveEntry))
                throw new InvalidDataException($"Duplicate raw-payload archive entry '{archiveEntry}'.");
            ranges.Add(new PayloadRange(
                parser, kind, id, markerOffset, offset, length, elementCount, stride, archiveEntry));
        }
    }

    private sealed record PayloadRange(
        string Parser, string Kind, string Id, long MarkerOffset,
        long Offset, long Length, uint? ElementCount, int? Stride, string ArchiveEntry);

    private sealed record RawPayloadManifest(
        string Schema, string SourceFile, long SourceBytes, string SourceSha256,
        string Limitations, IReadOnlyList<TtGamesRawPayloadExportEntry> Payloads,
        IReadOnlyList<string> Warnings);
}
