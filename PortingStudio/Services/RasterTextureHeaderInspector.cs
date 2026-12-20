using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record RasterTextureHeader(string Format, int Width, int Height);

/// <summary>
/// Reads dimensions from common raster headers without decoding pixel payloads.
/// This is metadata inspection only; it does not validate full image integrity.
/// </summary>
public sealed class RasterTextureHeaderInspector
{
    private const int MaximumDimension = 32768;
    private const long MaximumPixels = 64L * 1024 * 1024;
    private const long MaximumJpegHeaderScanBytes = 4L * 1024 * 1024;

    public RasterTextureHeader Inspect(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string path = Path.GetFullPath(filePath);
        FileSystemPathSafety.RejectReparsePoints(path, "Raster texture");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 8)
            throw new InvalidDataException("Raster file is too short to contain a supported image header.");

        Span<byte> signature = stackalloc byte[8];
        stream.ReadExactly(signature);
        stream.Position = 0;

        if (signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return InspectPng(stream);
        if (signature[0] == (byte)'B' && signature[1] == (byte)'M')
            return InspectBmp(stream);
        if (signature[0] == 0xff && signature[1] == 0xd8)
            return InspectJpeg(stream);
        if (string.Equals(Path.GetExtension(path), ".tga", StringComparison.OrdinalIgnoreCase))
        {
            if (stream.Length < 18)
                throw new InvalidDataException("TGA file is too short to contain its 18-byte image header.");
            return InspectTga(stream);
        }

        throw new NotSupportedException("Supported header-only raster formats are PNG, BMP, JPEG, and supported TGA variants.");
    }

    private static RasterTextureHeader InspectPng(Stream stream)
    {
        Span<byte> header = stackalloc byte[29];
        stream.ReadExactly(header);
        uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
        if (chunkLength != 13 || !header[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("PNG does not begin with a valid 13-byte IHDR chunk.");
        int width = CheckedDimension(BinaryPrimitives.ReadUInt32BigEndian(header[16..20]), "PNG width");
        int height = CheckedDimension(BinaryPrimitives.ReadUInt32BigEndian(header[20..24]), "PNG height");
        byte bitDepth = header[24];
        byte colorType = header[25];
        bool validBitDepth = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            2 => bitDepth is 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            4 => bitDepth is 8 or 16,
            6 => bitDepth is 8 or 16,
            _ => false
        };
        if (!validBitDepth || header[26] != 0 || header[27] != 0 || header[28] > 1)
            throw new InvalidDataException("PNG IHDR bit depth, color type, compression, filter, or interlace method is invalid.");
        ValidatePixels(width, height);
        return new RasterTextureHeader("PNG", width, height);
    }

    private static RasterTextureHeader InspectBmp(Stream stream)
    {
        Span<byte> header = stackalloc byte[54];
        stream.ReadExactly(header);
        uint dibSize = BinaryPrimitives.ReadUInt32LittleEndian(header[14..18]);
        if (dibSize < 40 || stream.Length < 14L + dibSize)
            throw new InvalidDataException("BMP DIB header is unsupported or truncated.");

        int width = BinaryPrimitives.ReadInt32LittleEndian(header[18..22]);
        int signedHeight = BinaryPrimitives.ReadInt32LittleEndian(header[22..26]);
        ushort planes = BinaryPrimitives.ReadUInt16LittleEndian(header[26..28]);
        if (width <= 0 || signedHeight == 0 || signedHeight == int.MinValue || planes != 1)
            throw new InvalidDataException("BMP dimensions or plane count are invalid.");

        int height = Math.Abs(signedHeight);
        ValidatePixels(width, height);
        return new RasterTextureHeader("BMP", width, height);
    }

    private static RasterTextureHeader InspectTga(Stream stream)
    {
        Span<byte> header = stackalloc byte[18];
        stream.ReadExactly(header);

        byte idLength = header[0];
        byte colorMapType = header[1];
        byte imageType = header[2];
        ushort colorMapOrigin = BinaryPrimitives.ReadUInt16LittleEndian(header[3..5]);
        ushort colorMapLength = BinaryPrimitives.ReadUInt16LittleEndian(header[5..7]);
        byte colorMapDepth = header[7];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[12..14]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(header[14..16]);
        byte pixelDepth = header[16];
        byte descriptor = header[17];
        int attributeBits = descriptor & 0x0f;
        long imageIdEnd = checked(18L + idLength);
        if (imageIdEnd > stream.Length)
            throw new InvalidDataException("TGA image ID field is truncated.");

        bool colorMapped = imageType is 1 or 9;
        bool trueColor = imageType is 2 or 10;
        bool grayscale = imageType is 3 or 11;
        if ((!colorMapped && !trueColor && !grayscale) || colorMapType > 1 ||
            (descriptor & 0xc0) != 0)
            throw new NotSupportedException(
                "TGA header uses an unsupported image type, color-map declaration, or reserved descriptor bits.");

        if (colorMapped)
        {
            if (colorMapType != 1 || colorMapLength == 0 ||
                colorMapDepth is not (15 or 16 or 24 or 32) ||
                pixelDepth is not (8 or 16) ||
                (uint)colorMapOrigin + colorMapLength > 65536 ||
                attributeBits > (colorMapDepth == 16 ? 1 : colorMapDepth == 32 ? 8 : 0))
                throw new InvalidDataException("TGA color-mapped image has an invalid palette range, palette depth, or pixel-index depth.");

            long paletteEntryBytes = (colorMapDepth + 7) / 8;
            long paletteBytes = checked((long)colorMapLength * paletteEntryBytes);
            long paletteEnd = checked(18L + idLength + paletteBytes);
            if (paletteEnd > stream.Length)
                throw new InvalidDataException("TGA color map is truncated or extends beyond the file.");
        }
        else if (colorMapType != 0)
        {
            throw new NotSupportedException("TGA true-color and grayscale variants with a declared color map are not supported.");
        }

        bool validDepth = trueColor
            ? pixelDepth is 15 or 16 or 24 or 32
            : grayscale
                ? pixelDepth is 8 or 16
                : pixelDepth is 8 or 16;
        int maximumAttributes = trueColor
            ? pixelDepth == 16 ? 1 : pixelDepth == 32 ? 8 : 0
            : grayscale && pixelDepth == 16 ? 8 : 0;
        if (!validDepth)
            throw new NotSupportedException("TGA image uses an unsupported pixel depth.");
        if (attributeBits > maximumAttributes)
            throw new InvalidDataException("TGA image declares attribute bits that are not present in its pixel depth.");

        ValidatePixels(width, height);
        return new RasterTextureHeader("TGA", width, height);
    }

    private static RasterTextureHeader InspectJpeg(Stream stream)
    {
        long scanned = 2;
        stream.Position = 2;
        Span<byte> lengthBytes = stackalloc byte[2];
        while (stream.Position < stream.Length && scanned < MaximumJpegHeaderScanBytes)
        {
            int prefix = stream.ReadByte();
            scanned++;
            if (prefix < 0)
                break;
            if (prefix != 0xff)
                throw new InvalidDataException("JPEG marker stream is malformed before its frame header.");

            int marker;
            do
            {
                marker = stream.ReadByte();
                scanned++;
            } while (marker == 0xff && scanned < MaximumJpegHeaderScanBytes);

            if (marker < 0 || marker == 0x00)
                throw new InvalidDataException("JPEG marker is invalid.");
            if (marker is 0xd8 or 0xd9 or >= 0xd0 and <= 0xd7)
                continue;
            if (marker == 0xda)
                break;

            stream.ReadExactly(lengthBytes);
            scanned += 2;
            int segmentLength = BinaryPrimitives.ReadUInt16BigEndian(lengthBytes);
            if (segmentLength < 2 || stream.Position + segmentLength - 2 > stream.Length)
                throw new InvalidDataException("JPEG segment length is invalid or truncated.");

            if (IsStartOfFrame(marker))
            {
                if (segmentLength < 8)
                    throw new InvalidDataException("JPEG frame header is truncated.");
                Span<byte> frame = stackalloc byte[6];
                stream.ReadExactly(frame);
                byte samplePrecision = frame[0];
                int height = BinaryPrimitives.ReadUInt16BigEndian(frame[1..3]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(frame[3..5]);
                int componentCount = frame[5];
                if (samplePrecision is not (8 or 12) || componentCount is < 1 or > 4 ||
                    segmentLength != 8 + 3 * componentCount)
                    throw new InvalidDataException("JPEG frame precision, component count, or frame segment length is invalid.");
                ValidatePixels(width, height);
                return new RasterTextureHeader("JPEG", width, height);
            }

            stream.Seek(segmentLength - 2, SeekOrigin.Current);
            scanned += segmentLength - 2;
        }

        throw new InvalidDataException("JPEG dimensions were not found within the bounded header scan.");
    }

    private static bool IsStartOfFrame(int marker) =>
        marker is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7 or
            0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf;

    private static int CheckedDimension(uint value, string name)
    {
        if (value == 0 || value > MaximumDimension)
            throw new InvalidDataException($"{name} must be between 1 and {MaximumDimension}.");
        return (int)value;
    }

    private static void ValidatePixels(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaximumDimension ||
            height > MaximumDimension || (long)width * height > MaximumPixels)
            throw new InvalidDataException($"Raster dimensions {width}x{height} exceed safe inspection limits.");
    }
}
