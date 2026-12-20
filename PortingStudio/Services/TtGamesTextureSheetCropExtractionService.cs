using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesTextureSheetExtractedCrop(
    int EntryIndex,
    uint NameHash,
    string FileName,
    int Width,
    int Height,
    long FileBytes,
    string Sha256)
{
    public float MinU { get; init; }
    public float MinV { get; init; }
    public float MaxU { get; init; }
    public float MaxV { get; init; }
    public int TrimTop { get; init; }
    public int TrimBottom { get; init; }
    public int TrimRight { get; init; }
    public int TrimLeft { get; init; }
    public string CompressionFourCc { get; init; } = string.Empty;
}

public sealed record TtGamesTextureSheetCropExtractionReport(
    string AtlasFile,
    string OutputDirectory,
    int CropsWritten,
    long TotalPixelsWritten,
    long TotalBytesWritten,
    string SourceFormat,
    IReadOnlyList<TtGamesTextureSheetExtractedCrop> Crops,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Decodes a supported conventional DDS atlas and exports each validated TSH
/// crop as a standalone RGBA PNG. This does not decode Xenos-tiled GPU memory.
/// </summary>
public sealed class TtGamesTextureSheetCropExtractionService
{
    public const int MaximumCropEntries = 4096;
    public const long MaximumTotalCropPixels = 64L * 1024 * 1024;
    public const long MaximumTotalOutputBytes = 512L * 1024 * 1024;

    public TtGamesTextureSheetCropExtractionReport Extract(
        string atlasDdsPath,
        IReadOnlyList<TtGamesTextureSheetEntry> entries,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(atlasDdsPath);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        if (entries.Count is < 1 or > MaximumCropEntries)
            throw new InvalidDataException($"TSH crop count must be between 1 and {MaximumCropEntries:N0}.");
        var entryIndices = new HashSet<int>();
        foreach (TtGamesTextureSheetEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Index < 0 || entry.Index >= TtGamesTextureSheetReader.MaximumEntries ||
                !entryIndices.Add(entry.Index))
                throw new InvalidDataException($"TSH crop entry index {entry.Index} is invalid or duplicated.");
            if (!float.IsFinite(entry.MinU) || !float.IsFinite(entry.MinV) ||
                !float.IsFinite(entry.MaxU) || !float.IsFinite(entry.MaxV) ||
                entry.MinU < 0 || entry.MinV < 0 || entry.MaxU > 1 || entry.MaxV > 1 ||
                entry.MinU > entry.MaxU || entry.MinV > entry.MaxV)
                throw new InvalidDataException($"TSH crop entry {entry.Index} has invalid normalized UV bounds.");
            if (entry.CompressionFourCc is null || entry.CompressionFourCc.Length != 4 ||
                entry.CompressionFourCc.Any(character => character < 0x20 || character > 0x7E))
                throw new InvalidDataException($"TSH crop entry {entry.Index} has an invalid compression FourCC.");
        }

        string atlasPath = Path.GetFullPath(atlasDdsPath);
        if (!File.Exists(atlasPath))
            throw new FileNotFoundException("TSH DDS atlas was not found.", atlasPath);
        FileSystemPathSafety.RejectReparsePoints(atlasPath, "TSH DDS atlas");

        // Hold a read-only handle with read sharing only for the full operation.
        // This prevents a concurrent writer or path replacement from changing the
        // atlas between inspection, hashing and pixel decoding.
        using var atlasReadLock = new FileStream(
            atlasPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        DdsTextureInspectionReport inspection =
            new DdsTextureInspector().Inspect(atlasPath, cancellationToken);
        if (inspection.ResourceDimension != "Texture2D" || inspection.ArraySize != 1 ||
            inspection.IsCubeMap)
            throw new NotSupportedException("TSH crop extraction supports only a single 2D DDS atlas.");
        long dataOffset = inspection.HasDx10Header ? 148 : 128;
        long availablePayloadBytes = atlasReadLock.Length - dataOffset;
        if (inspection.EstimatedPayloadBytes >= 0 &&
            inspection.EstimatedPayloadBytes > availablePayloadBytes)
            throw new InvalidDataException("DDS atlas payload is truncated and cannot be cropped safely.");

        atlasReadLock.Position = 0;
        string atlasSha256 = Convert.ToHexString(SHA256.HashData(atlasReadLock)).ToLowerInvariant();
        atlasReadLock.Position = 0;

        long totalPixels = 0;
        foreach (TtGamesTextureSheetEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Index < 0 || entry.Width is 0 or > 8192 || entry.Height is 0 or > 8192 ||
                entry.MinX > inspection.Width || entry.MinY > inspection.Height ||
                (ulong)entry.MinX + entry.Width > (uint)inspection.Width ||
                (ulong)entry.MinY + entry.Height > (uint)inspection.Height)
                throw new InvalidDataException($"TSH entry {entry.Index} has a crop rectangle outside the decoded atlas.");
            totalPixels = checked(totalPixels + (long)entry.Width * entry.Height);
            if (totalPixels > MaximumTotalCropPixels)
                throw new InvalidDataException($"TSH crops exceed the {MaximumTotalCropPixels:N0}-pixel aggregate extraction limit.");
        }

        (byte[] rgba, string sourceFormat) = DecodeAtlas(atlasPath, inspection, cancellationToken);
        long expectedRgbaBytes = checked((long)inspection.Width * inspection.Height * 4);
        if (rgba.LongLength != expectedRgbaBytes)
            throw new InvalidDataException("DDS decoder returned an RGBA buffer with an unexpected length.");

        string destination = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("TSH crop output directory already exists; files are never overwritten.");
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("TSH crop output directory must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "TSH crop output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "TSH crop output parent");

        string staging = Path.Combine(parent, "." + Path.GetFileName(destination) +
            "." + Guid.NewGuid().ToString("N") + ".partial");
        Directory.CreateDirectory(staging);
        try
        {
            var crops = new List<TtGamesTextureSheetExtractedCrop>(entries.Count);
            long totalBytes = 0;
            foreach (TtGamesTextureSheetEntry entry in entries.OrderBy(item => item.Index))
            {
                cancellationToken.ThrowIfCancellationRequested();
                int width = checked((int)entry.Width);
                int height = checked((int)entry.Height);
                byte[] cropPixels = new byte[checked(width * height * 4)];
                int sourceStride = checked(inspection.Width * 4);
                int cropStride = checked(width * 4);
                for (int y = 0; y < height; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int sourceOffset = checked(((int)entry.MinY + y) * sourceStride + (int)entry.MinX * 4);
                    int targetOffset = checked(y * cropStride);
                    rgba.AsSpan(sourceOffset, cropStride).CopyTo(cropPixels.AsSpan(targetOffset, cropStride));
                }

                string fileName = $"entry-{entry.Index:D5}-{entry.NameHash:X8}.png";
                string outputPath = Path.Combine(staging, fileName);
                using (var output = new FileStream(
                    outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    64 * 1024, FileOptions.WriteThrough))
                {
                    PngRgba32Writer.Write(output, width, height, cropPixels, cancellationToken);
                    output.Flush(true);
                }

                PngStructuralInspectionReport png =
                    new PngStructuralInspector().Inspect(outputPath, cancellationToken);
                if (png.Width != width || png.Height != height || png.Warnings.Count != 0)
                    throw new InvalidDataException($"Extracted TSH crop {entry.Index} failed PNG structure verification.");

                long fileBytes = new FileInfo(outputPath).Length;
                totalBytes = checked(totalBytes + fileBytes);
                if (totalBytes > MaximumTotalOutputBytes)
                    throw new InvalidDataException($"TSH crop output exceeds the {MaximumTotalOutputBytes:N0}-byte aggregate output limit.");
                string hash;
                using (var input = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();

                crops.Add(new TtGamesTextureSheetExtractedCrop(
                    entry.Index, entry.NameHash, fileName,
                    width, height, fileBytes, hash)
                {
                    MinU = entry.MinU,
                    MinV = entry.MinV,
                    MaxU = entry.MaxU,
                    MaxV = entry.MaxV,
                    TrimTop = entry.TrimTop,
                    TrimBottom = entry.TrimBottom,
                    TrimRight = entry.TrimRight,
                    TrimLeft = entry.TrimLeft,
                    CompressionFourCc = entry.CompressionFourCc
                });
            }

            var manifest = new
            {
                schemaVersion = 1,
                format = "tt-games-tsh-crop-png-extraction",
                atlasFile = Path.GetFileName(atlasPath),
                atlasSha256,
                atlasWidth = inspection.Width,
                atlasHeight = inspection.Height,
                atlasFormat = sourceFormat,
                cropsWritten = crops.Count,
                totalPixelsWritten = totalPixels,
                totalBytesWritten = totalBytes,
                limitations = new[]
                {
                    "PNG crops are decoded from the conventional DDS atlas top mip; original compressed blocks are not preserved in the PNGs.",
                    "TSH UV and trim metadata is copied into each crop record; original table metadata remains in texture-sheet.json.",
                    "This does not decode Xenos-tiled memory or create native Xbox 360 texture resources."
                },
                crops
            };
            string manifestPath = Path.Combine(staging, "crops-manifest.json");
            using (var output = new FileStream(
                manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(output, manifest, new JsonSerializerOptions { WriteIndented = true });
                output.Flush(true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("TSH crop output directory appeared while extraction was running.");
            Directory.Move(staging, destination);

            return new(
                Path.GetFileName(atlasPath), destination, crops.Count,
                totalPixels, totalBytes, sourceFormat, crops.AsReadOnly(),
                new[]
                {
                    "PNG crops are decoded from the conventional DDS top mip; compressed source blocks are not preserved.",
                    "Original UV, crop and trim metadata remains in the parent texture-sheet.json file.",
                    "This is not Xenos untile/endian conversion or native Xbox 360 texture output."
                });
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "TT Games texture-sheet crop staging cleanup"); }
            catch { /* Preserve the original crop extraction exception. */ }
            throw;
        }
    }

    private static (byte[] Pixels, string Format) DecodeAtlas(
        string atlasPath,
        DdsTextureInspectionReport inspection,
        CancellationToken cancellationToken)
    {
        string format = inspection.PixelFormat;
        if (format.Contains("BC1", StringComparison.OrdinalIgnoreCase) ||
            format.Contains("DXT1", StringComparison.OrdinalIgnoreCase))
        {
            DdsDecodedTexture decoded = new DdsBc1Decoder().DecodeTopMip(atlasPath, cancellationToken);
            return (decoded.RgbaPixels, decoded.SourceFormat);
        }
        if (format.Contains("BC2", StringComparison.OrdinalIgnoreCase) ||
            format.Contains("BC3", StringComparison.OrdinalIgnoreCase) ||
            format.Contains("DXT3", StringComparison.OrdinalIgnoreCase) ||
            format.Contains("DXT5", StringComparison.OrdinalIgnoreCase))
        {
            DdsBc23DecodedTexture decoded = new DdsBc23Decoder().DecodeTopMip(atlasPath, cancellationToken);
            return (decoded.RgbaPixels, decoded.SourceFormat);
        }
        if (format.Contains("BC4", StringComparison.OrdinalIgnoreCase) ||
            format.Contains("BC5", StringComparison.OrdinalIgnoreCase))
        {
            DdsBc45DecodedTexture decoded = new DdsBc45Decoder().DecodeTopMip(atlasPath, cancellationToken);
            return (decoded.RgbaPixels, decoded.SourceFormat);
        }
        if (inspection.HasDx10Header)
        {
            DdsLinearDecodedTexture decoded = new DdsLinearDecoder().DecodeTopMip(atlasPath, cancellationToken);
            return (decoded.RgbaPixels, decoded.SourceFormat);
        }
        if (!inspection.IsBlockCompressed && format.Contains("RGB", StringComparison.OrdinalIgnoreCase))
        {
            DdsLegacyRgbDecodedTexture decoded =
                new DdsLegacyRgbDecoder().DecodeTopMip(atlasPath, cancellationToken);
            return (decoded.RgbaPixels, decoded.SourceFormat);
        }
        throw new NotSupportedException(
            $"TSH atlas format '{format}' has no supported conventional top-mip decoder for PNG crop extraction.");
    }
}
