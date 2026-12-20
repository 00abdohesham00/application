using System.Buffers.Binary;

namespace PortingStudio.Services;

public enum SourceAssetKind
{
    Unknown,
    Ps4Package,
    Ps4ParamSfo,
    DdsTexture,
    Ktx2Texture,
    BmpTexture,
    TiffTexture,
    PngTexture,
    JpegTexture,
    WaveAudio,
    OggAudio,
    ZipArchive,
    GltfBinary,
    PsmbIntermediateMesh,
    ObjMeshCandidate,
    MtlMaterialCandidate,
    TtGamesDatCandidate,
    TtGamesHdrCandidate,
    GameSpecificBinaryCandidate,
    TgaTexture,
    TtGamesGhGResourceCandidate
}

public enum SourceAssetEvidence
{
    Unknown,
    SignatureVerified,
    SignatureExtensionMismatch,
    ExtensionCandidate,
    MalformedSignature
}

public sealed record SourceAssetClassification(
    string FileName,
    string Extension,
    long SizeBytes,
    SourceAssetKind Kind,
    string FormatId,
    SourceAssetEvidence Evidence,
    string Assessment,
    string RelativePath = "")
{
    public bool HasVerifiedFormatSignature =>
        Evidence is SourceAssetEvidence.SignatureVerified or
            SourceAssetEvidence.SignatureExtensionMismatch;
}

/// <summary>
/// Performs bounded, read-only identification of extracted source files.
/// A filename extension is only a candidate hint; only recognized content
/// signatures are reported as verified formats. This class does not decrypt,
/// decompress, extract, or decode proprietary game resources.
/// </summary>
public sealed class SourceAssetClassifier
{
    private const int MaximumSignatureBytes = 80 + (32 * 24);

    public SourceAssetClassification Classify(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Source asset file was not found.", fullPath);

        FileSystemPathSafety.RejectReparsePoints(fullPath, "Source asset");

        string extension = Path.GetExtension(fullPath).ToLowerInvariant();
        byte[] prefix = new byte[MaximumSignatureBytes];
        int bytesRead = 0;
        long fileLength;
        // Use the opened read-locked handle for both signature bytes and reported
        // size. A separate FileInfo lookup could describe another file version.
        using (var stream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            MaximumSignatureBytes, FileOptions.SequentialScan))
        {
            fileLength = stream.Length;
            while (bytesRead < prefix.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = stream.Read(prefix, bytesRead, prefix.Length - bytesRead);
                if (read == 0) break;
                bytesRead += read;
            }
            if (stream.Length != fileLength)
                throw new IOException("Source asset length changed during signature inspection.");
        }
        cancellationToken.ThrowIfCancellationRequested();

        ReadOnlySpan<byte> header = prefix.AsSpan(0, bytesRead);
        SignatureMatch? signature = MatchSignature(header, fileLength);
        if (signature is not null)
        {
            bool extensionMatches = signature.Extensions.Contains(extension,
                StringComparer.OrdinalIgnoreCase);
            SourceAssetEvidence evidence = extensionMatches
                ? SourceAssetEvidence.SignatureVerified
                : SourceAssetEvidence.SignatureExtensionMismatch;
            string assessment = extensionMatches
                ? $"Content signature identifies {signature.FormatId}. The extension is consistent with the detected format."
                : $"Content signature identifies {signature.FormatId}, but extension '{extension}' is not one of its expected extensions ({string.Join(", ", signature.Extensions)}). Trust the signature for triage; do not rename or decode automatically.";
            return new SourceAssetClassification(
                Path.GetFileName(fullPath), extension, fileLength,
                signature.Kind, signature.FormatId, evidence, assessment);
        }

        if (LooksLikeTruncatedKnownSignature(header, fileLength))
        {
            return new SourceAssetClassification(
                Path.GetFileName(fullPath), extension, fileLength,
                SourceAssetKind.Unknown, "malformed-or-truncated",
                SourceAssetEvidence.MalformedSignature,
                "The file begins with a known format signature but is too short or has invalid fixed header fields. It is not accepted as a valid instance of that format.");
        }

        (SourceAssetKind Kind, string FormatId, string Description)? candidate =
            CandidateFromExtension(extension);
        if (candidate is { } value)
        {
            return new SourceAssetClassification(
                Path.GetFileName(fullPath), extension, fileLength,
                value.Kind, value.FormatId, SourceAssetEvidence.ExtensionCandidate,
                $"Extension suggests {value.Description}, but no identifying content signature was verified. Treat this as an unverified candidate and run a format-specific inspector before decoding.");
        }

        return new SourceAssetClassification(
            Path.GetFileName(fullPath), extension, fileLength,
            SourceAssetKind.Unknown, "unknown",
            SourceAssetEvidence.Unknown,
            "No supported content signature or recognized candidate extension was found. The format remains unknown.");
    }

    public SourceAssetInventoryReport ClassifyFiles(
        IEnumerable<string> filePaths,
        CancellationToken cancellationToken = default) =>
        ClassifyFiles(filePaths, rootPath: null, cancellationToken: cancellationToken);

    public SourceAssetInventoryReport ClassifyFiles(
        IEnumerable<string> filePaths,
        string? rootPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        string? normalizedRoot = string.IsNullOrWhiteSpace(rootPath)
            ? null
            : Path.GetFullPath(rootPath);
        if (normalizedRoot is not null)
        {
            if (!Directory.Exists(normalizedRoot))
                throw new DirectoryNotFoundException($"Inventory root does not exist: {normalizedRoot}");
            FileSystemPathSafety.RejectReparsePoints(normalizedRoot, "Source asset inventory root");
        }
        const int maximumFiles = 100_000;
        const long maximumAggregateBytes = 4L * 1024 * 1024 * 1024 * 1024;
        var results = new List<SourceAssetClassification>();
        var counts = new Dictionary<SourceAssetKind, int>();
        var warnings = new List<string>();
        var seenPaths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long totalBytes = 0;
        int processedFiles = 0;

        foreach (string path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (processedFiles >= maximumFiles)
                throw new InvalidDataException(
                    $"Source asset inventory exceeds the {maximumFiles:N0}-file limit.");
            processedFiles++;

            SourceAssetClassification? result = null;
            try
            {
                string fullPath = Path.GetFullPath(path);
                if (!seenPaths.Add(fullPath))
                {
                    warnings.Add($"Skipped repeated source path '{Path.GetFileName(fullPath)}' in inventory input.");
                    continue;
                }

                string? relativePath = null;
                if (normalizedRoot is not null)
                {
                    relativePath = Path.GetRelativePath(normalizedRoot, fullPath);
                    if (Path.IsPathRooted(relativePath) ||
                        relativePath.Equals("..", StringComparison.Ordinal) ||
                        relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                        relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                    {
                        warnings.Add($"Skipped source asset outside the selected inventory root: {Path.GetFileName(path)}");
                        continue;
                    }
                }

                result = Classify(path, cancellationToken);
                if (relativePath is not null)
                {
                    result = result with
                    {
                        RelativePath = relativePath.Replace(Path.DirectorySeparatorChar, '/')
                            .Replace(Path.AltDirectorySeparatorChar, '/')
                    };
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                string displayName;
                try { displayName = Path.GetFileName(path); }
                catch (ArgumentException) { displayName = "<invalid path>"; }
                warnings.Add($"Could not classify '{displayName}': {ex.Message}");
            }

            if (result is null)
                continue;

            totalBytes = checked(totalBytes + result.SizeBytes);
            if (totalBytes > maximumAggregateBytes)
                throw new InvalidDataException(
                    $"Source asset inventory exceeds the {maximumAggregateBytes:N0}-byte aggregate size limit.");

            results.Add(result);
            counts[result.Kind] = counts.GetValueOrDefault(result.Kind) + 1;
        }

        cancellationToken.ThrowIfCancellationRequested();
        results.Sort((left, right) =>
        {
            string leftKey = string.IsNullOrWhiteSpace(left.RelativePath)
                ? left.FileName
                : left.RelativePath;
            string rightKey = string.IsNullOrWhiteSpace(right.RelativePath)
                ? right.FileName
                : right.RelativePath;
            return StringComparer.OrdinalIgnoreCase.Compare(leftKey, rightKey);
        });

        return new SourceAssetInventoryReport(
            results.Count, totalBytes, results,
            new System.Collections.ObjectModel.ReadOnlyDictionary<SourceAssetKind, int>(counts),
            warnings);
    }

    private static SignatureMatch? MatchSignature(ReadOnlySpan<byte> data, long fileLength)
    {
        if (data.Length >= 4 && data[..4].SequenceEqual(new byte[] { 0x7f, (byte)'C', (byte)'N', (byte)'T' }))
            return new(SourceAssetKind.Ps4Package, "ps4-pkg-header", new[] { ".pkg" });

        if (data.Length >= 4 && data[..4].SequenceEqual(new byte[] { 0, (byte)'P', (byte)'S', (byte)'F' }))
            return new(SourceAssetKind.Ps4ParamSfo, "param-sfo", new[] { ".sfo" });

        if (data.Length >= 8 && data[..4].SequenceEqual("DDS "u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)) == 124 &&
            fileLength >= 128)
            return new(SourceAssetKind.DdsTexture, "dds", new[] { ".dds" });

        ReadOnlySpan<byte> ktx2 = new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };
        if (data.Length >= ktx2.Length && data[..ktx2.Length].SequenceEqual(ktx2) &&
            IsValidKtx2Header(data, fileLength))
            return new(SourceAssetKind.Ktx2Texture, "ktx2", new[] { ".ktx2" });

        if (data.Length >= 26 && data[0] == 0x42 && data[1] == 0x4D)
        {
            uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(2, 4));
            uint pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(10, 4));
            uint dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(14, 4));
            if (declaredSize >= 26 && declaredSize <= fileLength &&
                dibHeaderSize >= 12 && dibHeaderSize <= declaredSize - 14 &&
                pixelOffset >= 14 + dibHeaderSize && pixelOffset <= declaredSize)
                return new(SourceAssetKind.BmpTexture, "bmp", new[] { ".bmp" });
        }

        if (IsTiffByteOrderAndMagic(data) && IsValidTiffHeader(data, fileLength))
        {
            bool bigTiff = IsBigTiff(data);
            IReadOnlyList<string> extensions = bigTiff
                ? new[] { ".tif", ".tiff", ".btf", ".tf8" }
                : new[] { ".tif", ".tiff" };
            return new(SourceAssetKind.TiffTexture,
                bigTiff ? "bigtiff" : "tiff", extensions);
        }

        ReadOnlySpan<byte> png = new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a };
        if (data.Length >= png.Length && data[..png.Length].SequenceEqual(png) &&
            IsValidPngHeader(data, fileLength))
            return new(SourceAssetKind.PngTexture, "png", new[] { ".png" });

        if (data.Length >= 3 && data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff &&
            IsValidJpegFrameHeader(data, fileLength))
            return new(SourceAssetKind.JpegTexture, "jpeg", new[] { ".jpg", ".jpeg" });

        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) &&
            data.Slice(8, 4).SequenceEqual("WAVE"u8))
            return new(SourceAssetKind.WaveAudio, "wave-riff", new[] { ".wav" });

        if (data.Length >= 4 && data[..4].SequenceEqual("OggS"u8))
            return new(SourceAssetKind.OggAudio, "ogg", new[] { ".ogg" });

        if (data.Length >= 4 && data[0] == (byte)'P' && data[1] == (byte)'K' &&
            ((data[2] == 3 && data[3] == 4) ||
             (data[2] == 5 && data[3] == 6) ||
             (data[2] == 7 && data[3] == 8)))
            return new(SourceAssetKind.ZipArchive, "zip", new[] { ".zip" });

        if (data.Length >= 12 && data[..4].SequenceEqual("glTF"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)) == 2 &&
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4)) == fileLength)
            return new(SourceAssetKind.GltfBinary, "glb-2", new[] { ".glb" });

        if (data.Length >= 12 && data[..4].SequenceEqual("PSMB"u8) &&
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2)) is 1 or 2)
            return new(SourceAssetKind.PsmbIntermediateMesh, "porting-studio-psmb", new[] { ".psmb" });

        return null;
    }

    private static bool IsValidJpegFrameHeader(ReadOnlySpan<byte> data, long fileLength)
    {
        // Require a complete Start Of Frame segment before claiming a JPEG
        // signature is verified. The SOI marker alone is common in truncated
        // files and does not establish image dimensions or component layout.
        if (data.Length < 4 || fileLength < 4 || data[0] != 0xff || data[1] != 0xd8)
            return false;

        int offset = 2;
        while (offset < data.Length)
        {
            if (data[offset] != 0xff)
                return false;
            while (offset < data.Length && data[offset] == 0xff)
                offset++;
            if (offset >= data.Length)
                return false;

            byte marker = data[offset++];
            if (marker == 0xd9 || marker == 0xda)
                return false;
            if (marker == 0x01 || marker is >= 0xd0 and <= 0xd7)
                continue;
            if (offset + 2 > data.Length)
                return false;

            int segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            if (segmentLength < 2 || segmentLength > data.Length - offset ||
                segmentLength > fileLength - offset)
                return false;

            bool isStartOfFrame = marker is >= 0xc0 and <= 0xcf &&
                marker is not (0xc4 or 0xc8 or 0xcc);
            if (isStartOfFrame)
            {
                if (segmentLength < 8)
                    return false;
                byte precision = data[offset + 2];
                ushort height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 3, 2));
                ushort width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 5, 2));
                byte components = data[offset + 7];
                return precision is >= 2 and <= 16 &&
                    width > 0 && height > 0 &&
                    (ulong)width * height <= 268_435_456 &&
                    components is >= 1 and <= 4 &&
                    segmentLength == 8 + (3 * components);
            }

            offset += segmentLength;
        }

        return false;
    }

    private static bool IsValidPngHeader(ReadOnlySpan<byte> data, long fileLength)
    {
        // The PNG signature alone is not enough to classify a truncated file as
        // a verified image. Validate the complete fixed IHDR envelope before
        // treating the content as a PNG signature match.
        if (data.Length < 33 || fileLength < 33 ||
            BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4)) != 13 ||
            !data.Slice(12, 4).SequenceEqual("IHDR"u8))
            return false;

        uint width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
        byte bitDepth = data[24];
        byte colorType = data[25];
        byte compression = data[26];
        byte filter = data[27];
        byte interlace = data[28];
        uint expectedIhdrCrc = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(29, 4));
        uint actualIhdrCrc = ComputePngCrc32(data.Slice(12, 17));
        bool validBitDepth = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            2 => bitDepth is 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            4 => bitDepth is 8 or 16,
            6 => bitDepth is 8 or 16,
            _ => false
        };
        return width is > 0 and <= 32_768 &&
            height is > 0 and <= 32_768 &&
            (ulong)width * height <= 268_435_456 &&
            validBitDepth && compression == 0 && filter == 0 && interlace <= 1 &&
            actualIhdrCrc == expectedIhdrCrc;
    }

    private static uint ComputePngCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB8_8320 : crc >> 1;
        }
        return ~crc;
    }

    private static bool IsTiffByteOrderAndMagic(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return false;
        bool littleEndian = data[0] == 0x49 && data[1] == 0x49;
        bool bigEndian = data[0] == 0x4D && data[1] == 0x4D;
        if (!littleEndian && !bigEndian)
            return false;
        ushort magic = littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(2, 2));
        return magic is 42 or 43;
    }

    private static bool IsBigTiff(ReadOnlySpan<byte> data) =>
        data.Length >= 4 &&
        ((data[0] == 0x49 && data[1] == 0x49 && data[2] == 43 && data[3] == 0) ||
         (data[0] == 0x4D && data[1] == 0x4D && data[2] == 0 && data[3] == 43));

    private static bool IsValidTiffHeader(ReadOnlySpan<byte> data, long fileLength)
    {
        if (data.Length < 8 || fileLength < 8 || !IsTiffByteOrderAndMagic(data))
            return false;

        bool littleEndian = data[0] == 0x49;
        if (IsBigTiff(data))
        {
            if (data.Length < 16 || fileLength < 16)
                return false;
            ushort offsetSize = littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(4, 2));
            ushort reserved = littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(6, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(6, 2));
            ulong firstIfd = littleEndian
                ? BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(8, 8))
                : BinaryPrimitives.ReadUInt64BigEndian(data.Slice(8, 8));
            return offsetSize == 8 && reserved == 0 &&
                (firstIfd == 0 || (firstIfd >= 16 && firstIfd <= (ulong)fileLength - 8));
        }

        uint firstClassicIfd = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
        return firstClassicIfd == 0 ||
            (firstClassicIfd >= 8 && firstClassicIfd <= (ulong)fileLength - 2);
    }
    private static bool IsValidKtx2Header(ReadOnlySpan<byte> data, long fileLength)
    {
        const int headerLength = 80;
        const int levelIndexEntryLength = 24;
        if (data.Length < headerLength || fileLength < headerLength)
            return false;

        uint typeSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4));
        uint pixelWidth = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4));
        uint pixelHeight = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(24, 4));
        uint pixelDepth = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(28, 4));
        uint layerCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(32, 4));
        uint faceCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(36, 4));
        uint levelCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(40, 4));
        uint supercompressionScheme = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(44, 4));
        uint dfdOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(48, 4));
        uint dfdLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(52, 4));
        uint kvdOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(56, 4));
        uint kvdLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(60, 4));
        ulong sgdOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(64, 8));
        ulong sgdLength = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(72, 8));

        if (typeSize is not (1 or 2 or 4) || pixelWidth == 0 ||
            faceCount is not (1 or 6) || levelCount > 32 || dfdLength == 0 ||
            (pixelDepth != 0 && (pixelHeight == 0 || layerCount != 0 || faceCount != 1)) ||
            (faceCount == 6 && (pixelHeight == 0 || pixelDepth != 0 || pixelWidth != pixelHeight)) ||
            (kvdLength == 0 && kvdOffset != 0) ||
            (sgdLength == 0 && sgdOffset != 0))
            return false;

        int effectiveLevelCount = levelCount == 0 ? 1 : (int)levelCount;
        uint largestDimension = Math.Max(pixelWidth, Math.Max(pixelHeight, pixelDepth));
        int maximumMipLevels = 1;
        while (largestDimension > 1)
        {
            largestDimension >>= 1;
            maximumMipLevels++;
        }
        if (effectiveLevelCount > maximumMipLevels)
            return false;
        ulong levelIndexEnd = (ulong)headerLength + ((ulong)effectiveLevelCount * levelIndexEntryLength);
        if (levelIndexEnd > (ulong)fileLength || data.Length < (int)levelIndexEnd)
            return false;

        static bool RangeFits(ulong offset, ulong length, long total) =>
            offset <= (ulong)total && length <= (ulong)total - offset;

        static bool Overlaps(ulong aOffset, ulong aLength, ulong bOffset, ulong bLength) =>
            aLength != 0 && bLength != 0 && aOffset < bOffset + bLength && bOffset < aOffset + aLength;

        if ((dfdOffset & 3) != 0 || dfdOffset < levelIndexEnd ||
            !RangeFits(dfdOffset, dfdLength, fileLength))
            return false;
        if (kvdLength != 0 && ((kvdOffset & 3) != 0 || kvdOffset < levelIndexEnd ||
            !RangeFits(kvdOffset, kvdLength, fileLength)))
            return false;
        if (sgdLength != 0 && ((sgdOffset & 7) != 0 || sgdOffset < levelIndexEnd ||
            !RangeFits(sgdOffset, sgdLength, fileLength)))
            return false;
        if (Overlaps(dfdOffset, dfdLength, kvdOffset, kvdLength) ||
            Overlaps(dfdOffset, dfdLength, sgdOffset, sgdLength) ||
            Overlaps(kvdOffset, kvdLength, sgdOffset, sgdLength))
            return false;

        for (int level = 0; level < effectiveLevelCount; level++)
        {
            int entryOffset = headerLength + (level * levelIndexEntryLength);
            ulong byteOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(entryOffset, 8));
            ulong byteLength = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(entryOffset + 8, 8));
            ulong uncompressedLength = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(entryOffset + 16, 8));
            if (byteLength == 0 || uncompressedLength == 0 ||
                (supercompressionScheme == 0 && (byteOffset & 3) != 0) ||
                (supercompressionScheme == 0 && uncompressedLength != byteLength) ||
                byteOffset < levelIndexEnd || !RangeFits(byteOffset, byteLength, fileLength) ||
                Overlaps(byteOffset, byteLength, dfdOffset, dfdLength) ||
                Overlaps(byteOffset, byteLength, kvdOffset, kvdLength) ||
                Overlaps(byteOffset, byteLength, sgdOffset, sgdLength))
                return false;
            for (int previous = 0; previous < level; previous++)
            {
                int previousOffset = headerLength + (previous * levelIndexEntryLength);
                ulong previousStart = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(previousOffset, 8));
                ulong previousLength = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(previousOffset + 8, 8));
                if (Overlaps(byteOffset, byteLength, previousStart, previousLength))
                    return false;
            }
        }

        return true;
    }

    private static bool LooksLikeTruncatedKnownSignature(ReadOnlySpan<byte> data, long fileLength)
    {
        ReadOnlySpan<byte> ktx2 = new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };
        if (data.Length >= ktx2.Length && data[..ktx2.Length].SequenceEqual(ktx2))
            return !IsValidKtx2Header(data, fileLength);
        ReadOnlySpan<byte> png = new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a };
        if (data.Length >= png.Length && data[..png.Length].SequenceEqual(png))
            return !IsValidPngHeader(data, fileLength);
        if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D)
        {
            if (data.Length < 26 || fileLength < 26)
                return true;
            uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(2, 4));
            uint pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(10, 4));
            uint dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(14, 4));
            return declaredSize < 26 || declaredSize > fileLength ||
                dibHeaderSize < 12 || dibHeaderSize > declaredSize - 14 ||
                pixelOffset < 14 + dibHeaderSize || pixelOffset > declaredSize;
        }
        if (data.Length >= 2 &&
            ((data[0] == 0x49 && data[1] == 0x49) ||
             (data[0] == 0x4D && data[1] == 0x4D)))
        {
            if (data.Length < 4)
                return true;
            if (IsTiffByteOrderAndMagic(data))
                return !IsValidTiffHeader(data, fileLength);
        }
        if (data.Length >= 4 && data[..4].SequenceEqual("DDS "u8))
            return data.Length < 8 || fileLength < 128 ||
                (data.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)) != 124);
        if (data.Length >= 4 && data[..4].SequenceEqual("glTF"u8))
            return data.Length < 12 || fileLength < 12;
        if (data.Length >= 4 && data[..4].SequenceEqual("RIFF"u8))
            return data.Length < 12 || !data.Slice(8, 4).SequenceEqual("WAVE"u8);
        return false;
    }

    private static (SourceAssetKind Kind, string FormatId, string Description)? CandidateFromExtension(string extension) =>
        extension switch
        {
            ".obj" => (SourceAssetKind.ObjMeshCandidate, "wavefront-obj-candidate", "Wavefront OBJ mesh text"),
            ".mtl" => (SourceAssetKind.MtlMaterialCandidate, "wavefront-mtl-candidate", "Wavefront MTL material text"),
            ".dat" => (SourceAssetKind.TtGamesDatCandidate, "ttgames-dat-candidate", "TT Games DAT archive candidate"),
            ".hdr" => (SourceAssetKind.TtGamesHdrCandidate, "ttgames-hdr-candidate", "TT Games HDR companion candidate"),
            ".ghg" or ".gsc" =>
                (SourceAssetKind.TtGamesGhGResourceCandidate, "ttgames-ghg-gsc-candidate", "TT Games GHG/GSC model-resource container"),
            ".tsh" or ".an4" or ".cu3" or ".cd" or ".apj" =>
                (SourceAssetKind.GameSpecificBinaryCandidate, "ttgames-game-resource-candidate", "game-specific TT Games resource"),
            ".pkg" => (SourceAssetKind.Ps4Package, "ps4-pkg-candidate", "PlayStation 4 package"),
            ".sfo" => (SourceAssetKind.Ps4ParamSfo, "param-sfo-candidate", "PARAM.SFO metadata"),
            ".dds" => (SourceAssetKind.DdsTexture, "dds-candidate", "DDS texture"),
            ".ktx2" => (SourceAssetKind.Ktx2Texture, "ktx2-candidate", "KTX2 texture"),
            ".bmp" => (SourceAssetKind.BmpTexture, "bmp-candidate", "BMP image"),
            ".tga" => (SourceAssetKind.TgaTexture, "tga-candidate", "TGA image"),
            ".tif" or ".tiff" or ".btf" or ".tf8" => (SourceAssetKind.TiffTexture, "tiff-candidate", "TIFF or BigTIFF image"),
            ".png" => (SourceAssetKind.PngTexture, "png-candidate", "PNG image"),
            ".jpg" or ".jpeg" => (SourceAssetKind.JpegTexture, "jpeg-candidate", "JPEG image"),
            ".wav" => (SourceAssetKind.WaveAudio, "wave-candidate", "WAVE audio"),
            ".ogg" => (SourceAssetKind.OggAudio, "ogg-candidate", "Ogg audio"),
            ".zip" => (SourceAssetKind.ZipArchive, "zip-candidate", "ZIP archive"),
            ".glb" => (SourceAssetKind.GltfBinary, "glb-candidate", "binary glTF model"),
            ".psmb" => (SourceAssetKind.PsmbIntermediateMesh, "psmb-candidate", "Porting Studio intermediate mesh buffer"),
            _ => null
        };

    private sealed record SignatureMatch(
        SourceAssetKind Kind,
        string FormatId,
        IReadOnlyList<string> Extensions);
}

public sealed record SourceAssetInventoryReport(
    int FilesClassified,
    long TotalBytes,
    IReadOnlyList<SourceAssetClassification> Files,
    IReadOnlyDictionary<SourceAssetKind, int> KindCounts,
    IReadOnlyList<string> Warnings);
