using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesTextureSheetExtractionResult(
    string SourceFile,
    int Version,
    int EntriesExtracted,
    int AtlasWidth,
    int AtlasHeight,
    long AtlasBytes,
    string AtlasSha256,
    string OutputDirectory,
    string AtlasPath,
    string MetadataPath,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<TtGamesTextureSheetEntry> Entries);

/// <summary>
/// Extracts the embedded DDS atlas and crop metadata from a supported TT Games
/// TSH v4/v5 file. Output is staged, read-back checked and never overwrites.
/// </summary>
public sealed class TtGamesTextureSheetExtractionService
{
    public const string AtlasFileName = "atlas.dds";
    public const string MetadataFileName = "texture-sheet.json";

    public TtGamesTextureSheetExtractionResult Extract(
        string sourcePath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
            throw new FileNotFoundException("TT Games TSH source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "TT Games TSH source");

        byte[] sourceBytes;
        using (var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            if (input.Length is <= 0 or > TtGamesTextureSheetReader.MaximumFileBytes)
                throw new InvalidDataException("TSH source must be between 1 byte and 512 MiB.");
            long sourceLength = input.Length;
            sourceBytes = new byte[checked((int)sourceLength)];
            int bytesRead = 0;
            while (bytesRead < sourceBytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int requested = Math.Min(128 * 1024, sourceBytes.Length - bytesRead);
                int read = input.Read(sourceBytes, bytesRead, requested);
                if (read == 0)
                    throw new EndOfStreamException(
                        "TSH source ended before its declared file length was read.");
                bytesRead = checked(bytesRead + read);
            }
            if (input.Length != sourceLength || bytesRead != sourceBytes.Length)
                throw new IOException("TSH source length changed while extraction was reading it.");
            cancellationToken.ThrowIfCancellationRequested();
        }

        TtGamesTextureSheetDocument document =
            new TtGamesTextureSheetReader().Read(sourceBytes, cancellationToken);
        string destination = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("TSH extraction destination already exists; existing files are never overwritten.");
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("TSH extraction destination must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "TSH extraction output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "TSH extraction output parent");

        string staging = Path.Combine(parent, "." + Path.GetFileName(destination) +
            "." + Guid.NewGuid().ToString("N") + ".partial");
        Directory.CreateDirectory(staging);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string atlasPath = Path.Combine(staging, AtlasFileName);
            using (var output = new FileStream(
                atlasPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.WriteThrough))
            {
                output.Write(document.AtlasDdsBytes);
                output.Flush(true);
            }

            DdsTextureInspectionReport inspection =
                new DdsTextureInspector().Inspect(atlasPath, cancellationToken);
            if (inspection.Width != document.AtlasWidth ||
                inspection.Height != document.AtlasHeight)
                throw new InvalidDataException("Extracted DDS atlas dimensions disagree with the TSH header inspection.");
            long ddsDataOffset = inspection.HasDx10Header ? 148 : 128;
            long availablePayloadBytes = new FileInfo(atlasPath).Length - ddsDataOffset;
            if (inspection.EstimatedPayloadBytes >= 0 &&
                inspection.EstimatedPayloadBytes != availablePayloadBytes)
                throw new InvalidDataException(
                    inspection.EstimatedPayloadBytes > availablePayloadBytes
                        ? $"Embedded DDS atlas payload is truncated: expected {inspection.EstimatedPayloadBytes:N0} bytes after its header, found {availablePayloadBytes:N0}."
                        : $"Embedded DDS atlas has {availablePayloadBytes - inspection.EstimatedPayloadBytes:N0} unexpected trailing byte(s) after its declared mip/array payload.");

            string atlasHash = Convert.ToHexString(SHA256.HashData(document.AtlasDdsBytes)).ToLowerInvariant();
            byte[] writtenAtlas = File.ReadAllBytes(atlasPath);
            if (!writtenAtlas.AsSpan().SequenceEqual(document.AtlasDdsBytes) ||
                !string.Equals(
                    Convert.ToHexString(SHA256.HashData(writtenAtlas)).ToLowerInvariant(),
                    atlasHash, StringComparison.Ordinal))
                throw new InvalidDataException("Extracted DDS atlas failed byte-for-byte read-back verification.");

            var metadata = new
            {
                schemaVersion = 1,
                format = "tt-games-nutexturesheet-v4-v5",
                sourceFile = Path.GetFileName(source),
                sourceBytes = sourceBytes.LongLength,
                sourceSha256 = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant(),
                version = document.Version,
                hasVectorTag = document.HasVectorTag,
                atlasFile = AtlasFileName,
                atlasWidth = document.AtlasWidth,
                atlasHeight = document.AtlasHeight,
                atlasBytes = document.AtlasDdsBytes.LongLength,
                atlasSha256 = atlasHash,
                entries = document.Entries,
                limitations = document.Warnings
            };
            string metadataPath = Path.Combine(staging, MetadataFileName);
            using (var output = new FileStream(
                metadataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(output, metadata, new JsonSerializerOptions { WriteIndented = true });
                output.Flush(true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("TSH extraction destination appeared while extraction was running.");
            Directory.Move(staging, destination);

            return new(
                Path.GetFileName(source), document.Version, document.Entries.Count,
                document.AtlasWidth, document.AtlasHeight,
                document.AtlasDdsBytes.LongLength, atlasHash,
                destination,
                Path.Combine(destination, AtlasFileName),
                Path.Combine(destination, MetadataFileName),
                document.Warnings,
                document.Entries);
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "TT Games texture-sheet staging cleanup"); }
            catch { /* Preserve the original extraction failure. */ }
            throw;
        }
    }
}
