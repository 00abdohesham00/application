using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDecodedAssetFinding(
    uint RecordIndex,
    string FileName,
    long Length,
    string Sha256,
    string DetectedFormat,
    string SuggestedExtension,
    string Confidence,
    string Assessment,
    ulong? SourcePayloadOffset = null,
    uint? SourceStoredSize = null,
    uint? SourceUnpackedSize = null,
    string? SourceCompression = null,
    int? SourceChunksDecoded = null,
    string? SourceStoredSha256 = null,
    bool SourceManifestVerified = false,
    IReadOnlyList<TtGamesDatLogicalFile>? SourceLogicalFiles = null);

public sealed record TtGamesDecodedAssetCategorySummary(
    string DetectedFormat,
    string SuggestedExtension,
    string Confidence,
    int Files,
    long Bytes);

public sealed record TtGamesDecodedAssetInventoryReport(
    string SourceDirectory,
    int FilesInspected,
    long BytesInspected,
    int RecognizedFiles,
    int UnknownFiles,
    string ReportPath,
    IReadOnlyList<TtGamesDecodedAssetFinding> Findings,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<TtGamesDecodedAssetCategorySummary> Categories);

/// <summary>
/// Identifies common asset/container signatures in already-decoded TT Games DAT
/// records. This is conservative triage only: it never renames or rewrites source
/// files and does not claim that an unknown payload is corrupt.
/// </summary>
public sealed class TtGamesDecodedAssetIdentifier
{
    public const int MaximumFiles = 100_000;
    public const long MaximumAggregateBytes = 2L * 1024 * 1024 * 1024;
    public const int MaximumSignatureBytes = 64 * 1024;
    public const string ReportFileName = "asset-identification.json";

    public TtGamesDecodedAssetInventoryReport Identify(
        string decodedDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(decodedDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(decodedDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Decoded-record directory was not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Decoded-record directory");

        var discoveredFiles = new List<string>();
        foreach (string candidate in Directory.EnumerateFiles(root, "record-*.decoded.bin", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            discoveredFiles.Add(candidate);
            if (discoveredFiles.Count > MaximumFiles)
                throw new InvalidDataException($"Decoded asset identification exceeds {MaximumFiles:N0} files.");
        }
        discoveredFiles.Sort(StringComparer.OrdinalIgnoreCase);
        string[] files = discoveredFiles.ToArray();

        var manifestWarnings = new List<string>();
        IReadOnlyDictionary<uint, DecodedManifestEntry> manifest =
            ReadDecodedManifest(root, manifestWarnings, cancellationToken);
        var matchedManifestIndexes = new HashSet<uint>();
        long total = 0;
        var findings = new List<TtGamesDecodedAssetFinding>(files.Length);
        foreach (string path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(path, "Decoded record");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            long length = stream.Length;
            total = checked(total + length);
            if (length <= 0)
                throw new InvalidDataException($"Decoded record is empty: {Path.GetFileName(path)}");
            if (total > MaximumAggregateBytes)
                throw new InvalidDataException($"Decoded asset identification exceeds the {MaximumAggregateBytes:N0}-byte aggregate limit.");

            byte[] prefix = new byte[checked((int)Math.Min(length, MaximumSignatureBytes))];
            stream.ReadExactly(prefix);
            string hash = ComputeSha256(stream, cancellationToken);
            var detected = Detect(prefix, length);
            if (detected.Format == "glTF binary")
                detected = ValidateGlbChunkLayout(stream, length, detected, cancellationToken);
            else if (detected.Format == "PNG image")
                detected = ValidatePng(path, detected, cancellationToken);
            else if (detected.Format == "DirectDraw Surface")
                detected = ValidateDds(path, detected, cancellationToken);
            else if (detected.Format == "TT Games NuResource candidate")
                detected = ValidateTsh(path, detected, cancellationToken);
            else if (detected.Format == "TGA image candidate")
                detected = ValidateTga(path, detected, cancellationToken);
            uint index = ParseIndex(Path.GetFileName(path));
            if (manifest.TryGetValue(index, out DecodedManifestEntry? source) && source is not null)
            {
                matchedManifestIndexes.Add(index);
                bool verified = string.Equals(source.FileName, Path.GetFileName(path), StringComparison.Ordinal) &&
                    source.UnpackedSize == length &&
                    string.Equals(source.OutputSha256, hash, StringComparison.OrdinalIgnoreCase);
                if (!verified)
                    manifestWarnings.Add($"Record {index} does not match its decoded extraction manifest size/hash; source provenance was withheld.");
                findings.Add(new(index, Path.GetFileName(path), length, hash,
                    detected.Format, detected.Extension, detected.Confidence, detected.Assessment,
                    verified ? source.PayloadOffset : null, verified ? source.StoredSize : null,
                    verified ? source.UnpackedSize : null, verified ? source.Compression : null,
                    verified ? source.ChunksDecoded : null, verified ? source.StoredSha256 : null,
                    verified, verified ? source.LogicalFiles : null));
            }
            else
                findings.Add(new(index, Path.GetFileName(path), length, hash,
                    detected.Format, detected.Extension, detected.Confidence, detected.Assessment));
        }

        int missingManifestFiles = manifest.Keys.Count(index => !matchedManifestIndexes.Contains(index));
        if (missingManifestFiles > 0)
            manifestWarnings.Add($"{missingManifestFiles:N0} decoded manifest record(s) have no matching numbered output file in this directory.");

        IReadOnlyList<TtGamesDecodedAssetCategorySummary> categories = findings
            .GroupBy(item => item.DetectedFormat, StringComparer.Ordinal)
            .Select(group => new TtGamesDecodedAssetCategorySummary(
                group.Key,
                group.First().SuggestedExtension,
                group.Select(item => item.Confidence).Distinct(StringComparer.Ordinal).Count() == 1
                    ? group.First().Confidence
                    : "mixed",
                group.Count(),
                group.Sum(item => item.Length)))
            .OrderByDescending(item => item.Files)
            .ThenBy(item => item.DetectedFormat, StringComparer.Ordinal)
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        string reportPath = Path.Combine(root, ReportFileName);
        string temporary = Path.Combine(root, $".{ReportFileName}.{Guid.NewGuid():N}.partial");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(output, new
                {
                    schemaVersion = 1,
                    format = "tt-games-decoded-asset-identification",
                    sourceDirectory = Path.GetFileName(root),
                    filesInspected = findings.Count,
                    bytesInspected = total,
                    recognizedFiles = findings.Count(item => item.DetectedFormat != "Unknown"),
                    unknownFiles = findings.Count(item => item.DetectedFormat == "Unknown"),
                    decodedManifestMatches = findings.Count(item => item.SourceManifestVerified),
                    logicalFilenameHints = findings.Sum(item => item.SourceLogicalFiles?.Count ?? 0),
                    categories,
                    interpretation = "Signature triage plus full structural checks for DDS, PNG, GLB and supported TT Games TSH records. Verified decoded-manifest entries preserve DAT source offsets and codec/hash provenance; original game paths and runtime compatibility are not established.",
                    findings
                }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                output.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, reportPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            throw;
        }

        int recognized = findings.Count(item => item.DetectedFormat != "Unknown");
        return new(root, findings.Count, total, recognized, findings.Count - recognized,
            reportPath, findings.AsReadOnly(), new[]
            {
                "Recognized signatures are followed by format-specific structural validation where implemented; pixel decoding and runtime compatibility are not certified.",
                "Unknown records remain unchanged; no original filenames or directory structure are inferred.",
                "DDS, GLB, PNG, JPEG, ZIP and other containers require their dedicated validators before conversion."
            }.Concat(manifestWarnings).ToArray(), categories);
    }

    private sealed record DecodedManifestEntry(
        uint Index, string FileName, ulong PayloadOffset, uint StoredSize, uint UnpackedSize,
        string Compression, int ChunksDecoded, string StoredSha256, string OutputSha256,
        IReadOnlyList<TtGamesDatLogicalFile> LogicalFiles);

    private static IReadOnlyDictionary<uint, DecodedManifestEntry> ReadDecodedManifest(
        string root, List<string> warnings, CancellationToken cancellationToken)
    {
        string path = Path.Combine(root, "manifest.json");
        if (!File.Exists(path))
        {
            warnings.Add("No decoded-record manifest.json was found; source DAT offsets, stored hashes and codec provenance are unavailable.");
            return new Dictionary<uint, DecodedManifestEntry>();
        }
        try
        {
            FileSystemPathSafety.RejectReparsePoints(path, "Decoded-record manifest");
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > 64L * 1024 * 1024)
                throw new InvalidDataException("Decoded-record manifest is empty or exceeds the 64 MiB safety limit.");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement rootElement = document.RootElement;
            if (rootElement.GetProperty("format").GetString() != "tt-games-cc4-decoded-record-inventory" ||
                rootElement.GetProperty("schemaVersion").GetInt32() != 1)
                throw new InvalidDataException("Decoded-record manifest format or schema version is unsupported.");
            long sourceLength = rootElement.GetProperty("sourceLength").GetInt64();
            if (sourceLength <= 0)
                throw new InvalidDataException("Decoded-record manifest source length is invalid.");
            JsonElement records = rootElement.GetProperty("records");
            if (records.ValueKind != JsonValueKind.Array || records.GetArrayLength() > MaximumFiles)
                throw new InvalidDataException("Decoded-record manifest has an invalid records array.");
            var result = new Dictionary<uint, DecodedManifestEntry>();
            foreach (JsonElement item in records.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = new DecodedManifestEntry(
                    item.GetProperty("index").GetUInt32(),
                    item.GetProperty("fileName").GetString() ?? string.Empty,
                    item.GetProperty("payloadOffset").GetUInt64(),
                    item.GetProperty("storedSize").GetUInt32(),
                    item.GetProperty("unpackedSize").GetUInt32(),
                    item.GetProperty("compression").GetString() ?? string.Empty,
                    item.GetProperty("chunksDecoded").GetInt32(),
                    item.GetProperty("storedSha256").GetString() ?? string.Empty,
                    item.GetProperty("outputSha256").GetString() ?? string.Empty,
                    ReadLogicalNameHints(item, item.GetProperty("index").GetUInt32()));
                if (entry.FileName != $"record-{entry.Index:D8}.decoded.bin" ||
                    entry.StoredSize == 0 || entry.UnpackedSize == 0 ||
                    entry.PayloadOffset > (ulong)sourceLength ||
                    entry.StoredSize > (ulong)sourceLength - entry.PayloadOffset ||
                    entry.Compression.Length is < 1 or > 64 || entry.ChunksDecoded < 0 ||
                    !IsSha256(entry.StoredSha256) || !IsSha256(entry.OutputSha256) ||
                    !result.TryAdd(entry.Index, entry))
                    throw new InvalidDataException($"Decoded-record manifest entry {entry.Index} is malformed or duplicated.");
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                   InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            warnings.Add($"Decoded-record manifest could not be trusted; source provenance was withheld: {ex.Message}");
            return new Dictionary<uint, DecodedManifestEntry>();
        }
    }

    private static IReadOnlyList<TtGamesDatLogicalFile> ReadLogicalNameHints(
        JsonElement record, uint physicalRecordIndex)
    {
        if (!record.TryGetProperty("logicalFiles", out JsonElement logicalFiles))
            return Array.Empty<TtGamesDatLogicalFile>();
        if (logicalFiles.ValueKind != JsonValueKind.Array || logicalFiles.GetArrayLength() > 4096)
            throw new InvalidDataException($"Decoded record {physicalRecordIndex} has an invalid logical filename hint array.");
        var result = new List<TtGamesDatLogicalFile>(logicalFiles.GetArrayLength());
        foreach (JsonElement item in logicalFiles.EnumerateArray())
        {
            uint logicalIndex = item.GetProperty("logicalIndex").GetUInt32();
            string archivePath = item.GetProperty("archivePath").GetString() ?? string.Empty;
            uint mappedPhysicalIndex = item.GetProperty("physicalRecordIndex").GetUInt32();
            bool resolved = item.GetProperty("hasResolvedName").GetBoolean();
            string mappingMethod = item.GetProperty("mappingMethod").GetString() ?? string.Empty;
            if (!resolved || mappedPhysicalIndex != physicalRecordIndex ||
                archivePath.Length is < 1 or > 1024 ||
                mappingMethod.Length is < 1 or > 128 ||
                archivePath.Any(character => character < 32))
                throw new InvalidDataException($"Decoded record {physicalRecordIndex} contains an invalid logical filename hint.");
            result.Add(new(logicalIndex, archivePath, mappedPhysicalIndex, true, mappingMethod));
        }
        return result.AsReadOnly();
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    private static (string Format, string Extension, string Confidence, string Assessment) ValidateDds(
        string path,
        (string Format, string Extension, string Confidence, string Assessment) detected,
        CancellationToken cancellationToken)
    {
        try
        {
            DdsTextureInspectionReport report =
                new DdsTextureInspector().Inspect(path, cancellationToken);
            string? payloadWarning = report.Warnings.FirstOrDefault(warning =>
                warning.Contains("payload estimate", StringComparison.OrdinalIgnoreCase) &&
                warning.Contains("exceeds the remaining file data", StringComparison.OrdinalIgnoreCase));
            if (payloadWarning is not null)
                return ("Malformed DDS candidate", ".bin", "low",
                    $"DDS header is readable but its declared {report.PixelFormat} payload is truncated: {payloadWarning}");
            return ("DDS (structurally validated)", ".dds", "high",
                $"DDS {report.Width}×{report.Height}, {report.PixelFormat}, {report.MipCount} mip level(s), " +
                $"{report.ResourceDimension}, and {report.ArraySize} array slice(s) passed metadata/payload-bound checks. " +
                "Texture pixel decoding and Xbox 360 Xenos layout are separate steps.");
        }
        catch (InvalidDataException ex)
        {
            return ("Malformed DDS candidate", ".bin", "low",
                $"DDS signature is present but full header inspection failed: {ex.Message}");
        }
        catch (NotSupportedException ex)
        {
            return ("Unsupported DDS candidate", ".bin", "low",
                $"DDS header uses a resource layout unsupported by the structural inspector: {ex.Message}");
        }
    }

    private static (string Format, string Extension, string Confidence, string Assessment) ValidatePng(
        string path,
        (string Format, string Extension, string Confidence, string Assessment) detected,
        CancellationToken cancellationToken)
    {
        try
        {
            PngStructuralInspectionReport report =
                new PngStructuralInspector().Inspect(path, cancellationToken);
            return ("PNG image (structurally validated)", ".png", "high",
                $"PNG chunk order, dimensions ({report.Width}×{report.Height}), {report.ChunkCount} chunk(s), and every chunk CRC are valid. Pixel decompression and visual correctness are not certified.");
        }
        catch (InvalidDataException ex)
        {
            return ("Malformed PNG candidate", ".bin", "low",
                $"PNG signature is present but full chunk/CRC inspection failed: {ex.Message}");
        }
    }

    private static (string Format, string Extension, string Confidence, string Assessment) ValidateTsh(
        string path,
        (string Format, string Extension, string Confidence, string Assessment) detected,
        CancellationToken cancellationToken)
    {
        if (!ContainsTshMarker(path, cancellationToken))
            return detected;
        try
        {
            TtGamesTextureSheetDocument document =
                new TtGamesTextureSheetReader().Read(path, cancellationToken);
            return ($"TT Games NuTextureSheet v{document.Version}", ".tsh", "high",
                $"NuTextureSheet v{document.Version} table, {document.Entries.Count:N0} crop entries, atlas dimensions ({document.AtlasWidth}×{document.AtlasHeight}), UV bounds, crop rectangles and embedded DDS header passed structural validation. Atlas pixel decoding is a separate step.");
        }
        catch (InvalidDataException ex)
        {
            return ("Malformed TT Games NuTextureSheet candidate", ".bin", "low",
                $"CC4/HSER resource contains an HSXT marker but TSH structural validation failed: {ex.Message}");
        }
        catch (NotSupportedException ex)
        {
            return ("Unsupported TT Games NuTextureSheet candidate", ".bin", "low",
                $"CC4/HSER resource contains an HSXT marker but its TSH variant is unsupported: {ex.Message}");
        }
    }

    private static (string Format, string Extension, string Confidence, string Assessment) ValidateTga(
        string path,
        (string Format, string Extension, string Confidence, string Assessment) detected,
        CancellationToken cancellationToken)
    {
        try
        {
            TgaTextureInspectionReport report =
                new TgaTextureInspector().Inspect(path, cancellationToken);
            return ("TGA image (structurally validated)", ".tga", "high",
                $"TGA {report.Width}×{report.Height}, {report.PixelLayout}, {report.PixelCount:N0} pixels; " +
                $"the complete {(report.IsRunLengthEncoded ? "RLE" : "uncompressed")} pixel stream passed bounds validation. " +
                "Pixel decoding and visual correctness are not certified.");
        }
        catch (InvalidDataException ex)
        {
            return ("Malformed TGA candidate", ".bin", "low",
                $"TGA-like header is present but full header/pixel-stream inspection failed: {ex.Message}");
        }
        catch (NotSupportedException ex)
        {
            return ("Unsupported TGA candidate", ".bin", "low",
                $"TGA-like header is present but its image layout is unsupported: {ex.Message}");
        }
    }

    private const int MaximumNuResourceMarkerSearchBytes = 16 * 1024 * 1024;

    private static bool ContainsTshMarker(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        byte[] buffer = new byte[64 * 1024 + 3];
        int carry = 0;
        int scanned = 0;
        while (scanned < MaximumNuResourceMarkerSearchBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int requested = Math.Min(buffer.Length - carry,
                MaximumNuResourceMarkerSearchBytes - scanned);
            int read = stream.Read(buffer, carry, requested);
            if (read == 0)
                return false;
            int available = carry + read;
            if (buffer.AsSpan(0, available).IndexOf("HSXT"u8) >= 0)
                return true;
            carry = Math.Min(3, available);
            buffer.AsSpan(available - carry, carry).CopyTo(buffer);
            scanned += read;
        }
        return false;
    }

    private static (string Format, string Extension, string Confidence, string Assessment) Detect(
        ReadOnlySpan<byte> data, long length)
    {
        if (data.Length >= 16 && data.Slice(8, 4).SequenceEqual(".CC4"u8) &&
            data.Slice(12, 4).SequenceEqual("0TAD"u8))
            return ("TT Games CC4 DAT/HDR metadata", ".cc4", "high", "CC4/0TAD metadata signature found; inspect the companion DAT/HDR structure before extraction.");
        if (data.Length >= 20 && data.Slice(4, 4).SequenceEqual(".CC4"u8) &&
            data.IndexOf("HSERHSER"u8) >= 0)
            return ("TT Games NuResource candidate", ".cc4", "high", "CC4 plus paired HSER resource-header signatures found; use a title/resource-specific parser before interpreting payloads.");
        if (data.Length >= 4 && data[..4].SequenceEqual("DDS "u8))
            return AssessDds(data, length);
        if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return ("PNG image", ".png", "high", "PNG signature found; image decoding and dimensions are not yet validated.");
        if (data.Length >= 3 && data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff)
            return ("JPEG image", ".jpg", "high", "JPEG signature found; image decoding is not yet validated.");
        if (data.Length >= 4 && data[..4].SequenceEqual("glTF"u8))
            return AssessGlb(data, length);
        if (data.Length >= 4 && data[..4].SequenceEqual("PK\u0003\u0004"u8))
            return ("ZIP archive", ".zip", "high", "ZIP local-file header found; archive inventory and extraction safeguards are required.");
        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
            return ("WebP image", ".webp", "high", "RIFF/WEBP signature found; decoding is not provided by this identifier.");
        if (data.Length >= 12 && data[..12].SequenceEqual(new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A }))
            return ("KTX2 texture", ".ktx2", "high", "KTX2 signature found; format and level index need a dedicated validator.");
        if (data.Length >= 18 && (data[2] is 2 or 3 or 10 or 11) &&
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(12, 2)) is > 0 and <= 32768 && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(14, 2)) is > 0 and <= 32768 &&
            data[16] is 8 or 16 or 24 or 32)
            return ("TGA image candidate", ".tga", "medium", "TGA header fields are plausible; TGA has no fixed magic signature, so verify dimensions and pixel layout.");
        if (data.Length >= 4 && data[..4].SequenceEqual("OggS"u8))
            return ("Ogg media container", ".ogg", "high", "Ogg capture pattern found; stream codec and validity are not inspected.");
        if (data.Length >= 4 && data[..4].SequenceEqual("fLaC"u8))
            return ("FLAC audio", ".flac", "high", "FLAC signature found; metadata and frames are not inspected.");
        if (LooksLikeText(data))
        {
            string text = Encoding.UTF8.GetString(data);
            if (text.Contains("\nv ", StringComparison.Ordinal) || text.StartsWith("v ", StringComparison.Ordinal))
                return ("Wavefront OBJ candidate", ".obj", "medium", "Text resembles Wavefront OBJ geometry; full-file syntax and referenced materials need validation.");
            if (text.Contains("newmtl ", StringComparison.Ordinal))
                return ("Wavefront MTL candidate", ".mtl", "medium", "Text resembles Wavefront MTL materials; texture paths and material semantics need validation.");
            if (text.TrimStart().StartsWith("{", StringComparison.Ordinal) &&
                text.Contains("\"asset\"", StringComparison.Ordinal))
                return ("glTF JSON candidate", ".gltf", "medium", "JSON resembles glTF; schema, buffers and external dependencies need validation.");
        }
        return ("Unknown", ".bin", "none", $"No supported signature was recognized in the first {data.Length:N0} bytes of a {length:N0}-byte record.");
    }

    private static (string Format, string Extension, string Confidence, string Assessment) ValidateGlbChunkLayout(
        FileStream stream,
        long actualLength,
        (string Format, string Extension, string Confidence, string Assessment) detected,
        CancellationToken cancellationToken)
    {
        stream.Position = 0;
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        uint declaredLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
        if (declaredLength != actualLength)
            return ("Malformed GLB candidate", ".bin", "low", "GLB declared length changed or does not match the opened file length.");

        Span<byte> chunkHeader = stackalloc byte[8];
        int chunkCount = 0;
        bool firstChunk = true;
        while (stream.Position < actualLength)
        {
            if ((chunkCount & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (++chunkCount > 100_000)
                return ("Malformed GLB candidate", ".bin", "low", "GLB contains more than 100,000 chunks.");
            long remaining = actualLength - stream.Position;
            if (remaining < chunkHeader.Length)
                return ("Malformed GLB candidate", ".bin", "low", "GLB ends inside a chunk header.");
            stream.ReadExactly(chunkHeader);
            uint chunkLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader);
            if ((chunkLength & 3) != 0 || chunkLength > actualLength - stream.Position)
                return ("Malformed GLB candidate", ".bin", "low", "A GLB chunk is misaligned or extends beyond the declared file length.");
            if (firstChunk && (!chunkHeader.Slice(4, 4).SequenceEqual("JSON"u8) || chunkLength < 4))
                return ("Malformed GLB candidate", ".bin", "low", "GLB first chunk is not a valid JSON chunk.");
            firstChunk = false;
            stream.Position = checked(stream.Position + chunkLength);
        }

        if (firstChunk)
            return ("Malformed GLB candidate", ".bin", "low", "GLB contains no JSON chunk.");
        return (detected.Format, detected.Extension, detected.Confidence,
            detected.Assessment + " All chunk headers and payload bounds were walked against the full file length.");
    }

    private static (string Format, string Extension, string Confidence, string Assessment) AssessGlb(
        ReadOnlySpan<byte> data, long actualLength)
    {
        if (data.Length < 12)
            return ("Malformed GLB candidate", ".bin", "low", "GLB magic is present but the 12-byte header is truncated.");
        uint version = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        uint declaredLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4));
        if (version != 2)
            return ("Unsupported glTF binary candidate", ".bin", "low", $"GLB magic is present but version {version} is not GLB v2.");
        if (declaredLength != actualLength || declaredLength < 20)
            return ("Malformed GLB candidate", ".bin", "low",
                $"GLB v2 header declares {declaredLength:N0} bytes, but the file contains {actualLength:N0} bytes or is too short for a chunk header.");

        if (data.Length < 20)
            return ("GLB v2 (header only)", ".glb", "medium",
                "GLB v2 header length matches the file, but the first chunk header is beyond the inspected signature window.");
        uint firstChunkLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12, 4));
        if (!data.Slice(16, 4).SequenceEqual("JSON"u8) ||
            firstChunkLength < 4 || (firstChunkLength & 3) != 0 ||
            (ulong)firstChunkLength > (ulong)declaredLength - 20)
            return ("Malformed GLB candidate", ".bin", "low",
                "GLB v2 must begin with a four-byte-aligned JSON chunk contained within the declared file length.");

        if (firstChunkLength <= data.Length - 20)
        {
            ReadOnlySpan<byte> json = data.Slice(20, checked((int)firstChunkLength));
            while (!json.IsEmpty && (json[^1] == 0 || json[^1] == 0x20))
                json = json[..^1];
            try
            {
                using JsonDocument document = JsonDocument.Parse(json.ToArray());
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("asset", out JsonElement asset) ||
                    asset.ValueKind != JsonValueKind.Object ||
                    !asset.TryGetProperty("version", out JsonElement assetVersion) ||
                    assetVersion.ValueKind != JsonValueKind.String ||
                    !assetVersion.GetString()!.StartsWith("2.", StringComparison.Ordinal))
                    return ("Malformed GLB candidate", ".bin", "low",
                        "GLB JSON chunk is valid JSON but does not contain a glTF 2.x asset.version declaration.");
            }
            catch (JsonException)
            {
                return ("Malformed GLB candidate", ".bin", "low", "GLB first JSON chunk is not valid JSON.");
            }
            return ("glTF binary", ".glb", "high",
                "GLB v2 header, declared file length, first JSON chunk bounds and glTF 2.x asset declaration are consistent. Binary chunk/dependency semantics still require the full GLB validator.");
        }

        return ("glTF binary", ".glb", "medium",
            "GLB v2 header, exact file length and first JSON chunk bounds are consistent; JSON content exceeds the signature window and was not parsed here.");
    }

    private static (string Format, string Extension, string Confidence, string Assessment) AssessDds(
        ReadOnlySpan<byte> data, long actualLength)
    {
        if (data.Length < 128 || actualLength < 128)
            return ("Malformed DDS candidate", ".bin", "low", "DDS magic is present but the 128-byte base header is truncated.");
        uint headerSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        uint height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12, 4));
        uint width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4));
        uint pixelFormatSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(76, 4));
        uint pixelFlags = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(80, 4));
        const uint knownPixelLayoutFlags = 0x4 | 0x40 | 0x20000 | 0x2;
        if (headerSize != 124 || pixelFormatSize != 32 ||
            width is 0 or > 32768 || height is 0 or > 32768 ||
            (pixelFlags & knownPixelLayoutFlags) == 0)
            return ("Malformed DDS candidate", ".bin", "low",
                "DDS magic is present but the base header size, pixel-format size, dimensions or pixel-layout flags are invalid.");
        bool dx10 = data.Slice(84, 4).SequenceEqual("DX10"u8);
        if (dx10 && actualLength < 148)
            return ("Malformed DDS candidate", ".bin", "low", "DDS DX10 FourCC is present but the 20-byte DX10 extension header is truncated.");
        if (dx10 && data.Length < 148)
            return ("DDS DX10 (header window incomplete)", ".dds", "medium",
                "DDS base header is plausible and the DX10 extension is within the file, but beyond the inspected signature window.");
        return ("DirectDraw Surface", ".dds", "high",
            $"DDS base header is structurally plausible ({width}×{height}); pixel payload, mip chain, array/cube layout and format support still require the DDS/Xenos validators.");
    }

    private static string ComputeSha256(FileStream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static bool LooksLikeText(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Contains((byte)0)) return false;
        int printable = 0;
        foreach (byte value in data)
            if (value is 9 or 10 or 13 || value >= 32) printable++;
        return printable * 100L / data.Length >= 90;
    }

    private static uint ParseIndex(string fileName)
    {
        const string prefix = "record-";
        const string suffix = ".decoded.bin";
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal) ||
            !fileName.EndsWith(suffix, StringComparison.Ordinal) ||
            !uint.TryParse(fileName.AsSpan(prefix.Length, fileName.Length - prefix.Length - suffix.Length),
                out uint index))
            throw new InvalidDataException($"Decoded record filename is not in the expected indexed form: {fileName}");
        return index;
    }

}
