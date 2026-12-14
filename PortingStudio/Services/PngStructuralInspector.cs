using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

public sealed record PngStructuralInspectionReport(
    string SourcePath,
    long FileLength,
    uint Width,
    uint Height,
    byte BitDepth,
    byte ColorType,
    byte InterlaceMethod,
    long IdatPayloadBytes,
    int ChunkCount,
    IReadOnlyList<string> ChunkTypes,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Bounded, read-only PNG chunk and CRC inspection. It does not inflate IDAT,
/// decode pixels, or certify visual correctness.
/// </summary>
public sealed class PngStructuralInspector
{
    private const long MaximumFileBytes = 1024L * 1024 * 1024;
    private const uint MaximumChunkBytes = 256u * 1024 * 1024;
    private const int MaximumChunks = 100_000;
    private const uint MaximumDimension = 32_768;
    private const ulong MaximumPixels = 268_435_456;
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly uint[] CrcTable = CreateCrcTable();

    public PngStructuralInspectionReport Inspect(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        string path = Path.GetFullPath(filePath);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("PNG file was not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "PNG source");
        if (info.Length < 8 || info.Length > MaximumFileBytes)
            throw new InvalidDataException("PNG size is outside the supported 8-byte to 1 GiB inspection range.");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 8 || stream.Length > MaximumFileBytes)
            throw new InvalidDataException("PNG size changed or exceeds the supported inspection range.");

        Span<byte> signature = stackalloc byte[8];
        stream.ReadExactly(signature);
        if (!signature.SequenceEqual(Signature))
            throw new InvalidDataException("PNG signature is invalid.");

        bool seenHeader = false;
        bool seenPalette = false;
        bool seenImageData = false;
        bool imageDataEnded = false;
        bool seenEnd = false;
        uint width = 0, height = 0;
        byte bitDepth = 0, colorType = 0, interlace = 0;
        long idatBytes = 0;
        int chunkCount = 0;
        var chunks = new List<string>();
        var warnings = new List<string>();
        byte[] buffer = new byte[64 * 1024];
        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> crcBytes = stackalloc byte[4];

        while (stream.Position < stream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seenEnd)
                throw new InvalidDataException("PNG contains trailing bytes after IEND.");
            if (++chunkCount > MaximumChunks)
                throw new InvalidDataException($"PNG exceeds the {MaximumChunks} chunk safety limit.");
            if (stream.Length - stream.Position < 12)
                throw new InvalidDataException("PNG ends with a truncated chunk header or CRC.");

            stream.ReadExactly(chunkHeader);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader);
            ReadOnlySpan<byte> typeBytes = chunkHeader[4..8];
            string type = ValidateChunkType(typeBytes);

            if (length > MaximumChunkBytes)
                throw new InvalidDataException($"PNG chunk {type} exceeds the 256 MiB chunk safety limit.");
            if (length > stream.Length - stream.Position - 4)
                throw new InvalidDataException($"PNG chunk {type} extends beyond the file bounds.");

            if (!seenHeader && type != "IHDR")
                throw new InvalidDataException("PNG IHDR must be the first chunk.");
            if (type == "IHDR")
            {
                if (seenHeader || chunkCount != 1 || length != 13)
                    throw new InvalidDataException("PNG must contain exactly one 13-byte IHDR as its first chunk.");
            }
            else if (type == "PLTE")
            {
                if (seenPalette || seenImageData || length is < 3 or > 768 || length % 3 != 0)
                    throw new InvalidDataException("PNG PLTE must be unique, precede IDAT, and contain 1–256 RGB entries.");
                if (colorType is 0 or 4)
                    throw new InvalidDataException("PNG grayscale color types must not contain PLTE.");
            }
            else if (type == "IDAT")
            {
                if (!seenHeader)
                    throw new InvalidDataException("PNG IDAT appears before IHDR.");
                if (imageDataEnded)
                    throw new InvalidDataException("PNG IDAT chunks must be consecutive.");
                seenImageData = true;
                idatBytes = checked(idatBytes + length);
            }
            else
            {
                if (seenImageData)
                    imageDataEnded = true;
                if (type == "IEND")
                {
                    if (!seenImageData || length != 0)
                        throw new InvalidDataException("PNG IEND must follow image data and have zero length.");
                }
                else if (type != "IHDR" && type != "PLTE")
                {
                    bool critical = typeBytes[0] is >= (byte)'A' and <= (byte)'Z';
                    if (critical)
                        throw new InvalidDataException($"PNG contains an unsupported critical chunk: {type}.");
                    warnings.Add($"Ancillary PNG chunk {type} was CRC-checked but not interpreted.");
                }
            }

            chunks.Add(type);
            uint crc = 0xffffffffu;
            crc = UpdateCrc(crc, typeBytes);
            byte[]? captured = type switch
            {
                "IHDR" => new byte[13],
                "PLTE" => new byte[checked((int)length)],
                _ => null
            };

            uint remaining = length;
            int capturedOffset = 0;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = (int)Math.Min((uint)buffer.Length, remaining);
                stream.ReadExactly(buffer.AsSpan(0, count));
                ReadOnlySpan<byte> block = buffer.AsSpan(0, count);
                crc = UpdateCrc(crc, block);
                if (captured is not null)
                {
                    block.CopyTo(captured.AsSpan(capturedOffset));
                    capturedOffset += count;
                }
                remaining -= (uint)count;
            }

            stream.ReadExactly(crcBytes);
            uint storedCrc = BinaryPrimitives.ReadUInt32BigEndian(crcBytes);
            uint computedCrc = crc ^ 0xffffffffu;
            if (storedCrc != computedCrc)
                throw new InvalidDataException($"PNG chunk {type} has an invalid CRC.");

            if (type == "IHDR")
            {
                byte[] headerData = captured ?? throw new InvalidDataException("PNG IHDR payload capture is unavailable.");
                width = BinaryPrimitives.ReadUInt32BigEndian(headerData.AsSpan(0, 4));
                height = BinaryPrimitives.ReadUInt32BigEndian(headerData.AsSpan(4, 4));
                bitDepth = headerData[8];
                colorType = headerData[9];
                byte compression = headerData[10];
                byte filter = headerData[11];
                interlace = headerData[12];

                if (width == 0 || height == 0 || width > MaximumDimension || height > MaximumDimension ||
                    (ulong)width * height > MaximumPixels)
                    throw new InvalidDataException("PNG dimensions are zero or exceed the configured inspection limits.");
                if (!IsValidBitDepth(colorType, bitDepth))
                    throw new InvalidDataException($"PNG bit depth {bitDepth} is invalid for color type {colorType}.");
                if (compression != 0 || filter != 0 || interlace > 1)
                    throw new InvalidDataException("PNG IHDR uses an unsupported compression, filter, or interlace method.");
                seenHeader = true;
            }
            else if (type == "PLTE")
            {
                uint entries = length / 3;
                if (colorType == 3 && entries > (1u << bitDepth))
                    throw new InvalidDataException("Indexed PNG palette contains more entries than its bit depth permits.");
                seenPalette = true;
            }
            else if (type == "IEND")
            {
                seenEnd = true;
                if (stream.Position != stream.Length)
                    throw new InvalidDataException("PNG contains trailing bytes after IEND.");
            }
        }

        if (!seenHeader || !seenImageData || !seenEnd || idatBytes == 0)
            throw new InvalidDataException("PNG must contain IHDR, non-empty IDAT data, and IEND chunks.");
        if (colorType == 3 && !seenPalette)
            throw new InvalidDataException("Indexed PNG color type 3 requires a PLTE chunk.");

        return new PngStructuralInspectionReport(
            path, stream.Length, width, height, bitDepth, colorType, interlace,
            idatBytes, chunkCount, chunks.AsReadOnly(), warnings.AsReadOnly());
    }

    private static string ValidateChunkType(ReadOnlySpan<byte> type)
    {
        for (int i = 0; i < type.Length; i++)
        {
            byte value = type[i];
            if (value is not (>= (byte)'A' and <= (byte)'Z') and
                not (>= (byte)'a' and <= (byte)'z'))
                throw new InvalidDataException("PNG chunk type must contain four ASCII letters.");
        }
        if (type[2] is >= (byte)'a' and <= (byte)'z')
            throw new InvalidDataException("PNG chunk type uses the reserved lowercase third-letter bit.");
        return Encoding.ASCII.GetString(type);
    }

    private static bool IsValidBitDepth(byte colorType, byte bitDepth) =>
        colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            2 => bitDepth is 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            4 => bitDepth is 8 or 16,
            6 => bitDepth is 8 or 16,
            _ => false
        };

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
            crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xedb88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
}
