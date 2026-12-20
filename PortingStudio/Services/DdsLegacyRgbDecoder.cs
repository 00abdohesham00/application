using System.Buffers.Binary;
using System.Numerics;

namespace PortingStudio.Services;

public sealed record DdsLegacyRgbDecodedTexture(
    int Width,
    int Height,
    byte[] RgbaPixels,
    string SourceFormat);

/// <summary>
/// Decodes the top mip of a conventional legacy DDS RGB surface using its
/// explicit channel masks. It does not decode compressed or Xenos-tiled data.
/// </summary>
public sealed class DdsLegacyRgbDecoder
{
    private const int HeaderLength = 128;
    private const long MaximumFileBytes = 512L * 1024 * 1024;
    private const long MaximumPixels = 64L * 1024 * 1024;

    public DdsLegacyRgbDecodedTexture DecodeTopMip(
        string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(filePath);
        FileSystemPathSafety.RejectReparsePoints(path, "Legacy DDS texture");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (stream.Length is < HeaderLength or > MaximumFileBytes)
            throw new InvalidDataException("Legacy DDS file is outside the supported size range.");

        Span<byte> header = stackalloc byte[HeaderLength];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("DDS "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]) != 124 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[76..80]) != 32)
            throw new InvalidDataException("Legacy DDS base header is malformed.");
        uint pixelFlags = BinaryPrimitives.ReadUInt32LittleEndian(header[80..84]);
        if ((pixelFlags & 0x40) == 0 || (pixelFlags & 0x4) != 0)
            throw new NotSupportedException("Legacy DDS decoder requires an uncompressed RGB pixel layout.");
        uint fourCc = BinaryPrimitives.ReadUInt32LittleEndian(header[84..88]);
        if (fourCc != 0)
            throw new InvalidDataException("Legacy RGB DDS must not declare a FourCC compression format.");

        int width = CheckedDimension(BinaryPrimitives.ReadUInt32LittleEndian(header[16..20]), "width");
        int height = CheckedDimension(BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]), "height");
        long pixels = checked((long)width * height);
        if (pixels > MaximumPixels)
            throw new InvalidDataException("Legacy DDS dimensions exceed the 64-million-pixel decode limit.");

        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(header[88..92]);
        if (bits is not (16 or 24 or 32))
            throw new NotSupportedException($"Legacy DDS RGB bit depth {bits} is not supported.");
        int bytesPerPixel = checked((int)bits / 8);
        uint redMask = BinaryPrimitives.ReadUInt32LittleEndian(header[92..96]);
        uint greenMask = BinaryPrimitives.ReadUInt32LittleEndian(header[96..100]);
        uint blueMask = BinaryPrimitives.ReadUInt32LittleEndian(header[100..104]);
        uint alphaMask = BinaryPrimitives.ReadUInt32LittleEndian(header[104..108]);
        uint validBitsMask = bits == 32 ? uint.MaxValue : (1u << checked((int)bits)) - 1u;
        if (redMask == 0 || greenMask == 0 || blueMask == 0 ||
            ((redMask | greenMask | blueMask | alphaMask) & ~validBitsMask) != 0 ||
            !IsValidMask(redMask) || !IsValidMask(greenMask) || !IsValidMask(blueMask) ||
            (alphaMask != 0 && !IsValidMask(alphaMask)) ||
            (redMask & greenMask) != 0 || (redMask & blueMask) != 0 ||
            (greenMask & blueMask) != 0 ||
            (alphaMask & (redMask | greenMask | blueMask)) != 0)
            throw new InvalidDataException("Legacy DDS channel masks are empty, overlapping, non-contiguous or outside the pixel bit depth.");

        int rowBytes = checked(width * bytesPerPixel);
        uint declaredPitch = BinaryPrimitives.ReadUInt32LittleEndian(header[20..24]);
        bool hasPitch = (BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]) & 0x8) != 0;
        if (hasPitch && (declaredPitch < rowBytes || declaredPitch > rowBytes + 1_048_576u))
            throw new InvalidDataException("Legacy DDS row pitch is invalid or exceeds the supported padding limit.");
        int rowPitch = hasPitch ? checked((int)declaredPitch) : rowBytes;
        long requiredBytes = checked((long)rowPitch * height);
        if (requiredBytes > stream.Length - HeaderLength)
            throw new InvalidDataException("Legacy DDS top-mip pixel payload is truncated.");

        byte[] rgba = new byte[checked((int)pixels * 4)];
        byte[] row = new byte[rowPitch];
        stream.Position = HeaderLength;
        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(row);
            for (int x = 0; x < width; x++)
            {
                int source = checked(x * bytesPerPixel);
                uint packed = bytesPerPixel switch
                {
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2)),
                    3 => (uint)(row[source] | (row[source + 1] << 8) | (row[source + 2] << 16)),
                    4 => BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(source, 4)),
                    _ => throw new InvalidOperationException("Unexpected legacy DDS pixel width.")
                };
                int target = checked((y * width + x) * 4);
                rgba[target] = ExtractChannel(packed, redMask);
                rgba[target + 1] = ExtractChannel(packed, greenMask);
                rgba[target + 2] = ExtractChannel(packed, blueMask);
                rgba[target + 3] = alphaMask == 0 ? (byte)255 : ExtractChannel(packed, alphaMask);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        string format = $"Legacy DDS RGB{bits} (R:{redMask:X8} G:{greenMask:X8} B:{blueMask:X8} A:{alphaMask:X8})";
        return new(width, height, rgba, format);
    }

    private static bool IsValidMask(uint mask)
    {
        if (mask == 0) return false;
        uint normalized = mask >> BitOperations.TrailingZeroCount(mask);
        return (normalized & (normalized + 1)) == 0;
    }

    private static byte ExtractChannel(uint packed, uint mask)
    {
        if (mask == 0) return 255;
        int shift = BitOperations.TrailingZeroCount(mask);
        uint maximum = mask >> shift;
        uint value = (packed & mask) >> shift;
        return checked((byte)((value * 255UL + maximum / 2UL) / maximum));
    }

    private static int CheckedDimension(uint value, string name)
    {
        if (value is 0 or > 32768)
            throw new InvalidDataException($"Legacy DDS {name} must be between 1 and 32768.");
        return (int)value;
    }
}
