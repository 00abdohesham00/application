using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record TgaTextureInspectionReport(
    string FilePath,
    int Width,
    int Height,
    int PixelDepth,
    int ImageType,
    bool IsRunLengthEncoded,
    bool HasColorMap,
    int ColorMapEntryDepth,
    int ColorMapLength,
    int PixelCount,
    long PixelDataBytes,
    string PixelLayout,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Validates TGA v1 image headers and walks the complete uncompressed or RLE
/// pixel stream. It does not decode pixels or interpret TGA v2 extension data.
/// </summary>
public sealed class TgaTextureInspector
{
    public const int MaximumDimension = 32768;
    public const long MaximumPixels = 64L * 1024 * 1024;
    public const long MaximumFileBytes = 512L * 1024 * 1024;

    public TgaTextureInspectionReport Inspect(
        string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(filePath);
        FileSystemPathSafety.RejectReparsePoints(path, "TGA texture");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (stream.Length is < 18 or > MaximumFileBytes)
            throw new InvalidDataException("TGA file is outside the supported 18-byte to 512-MiB range.");

        Span<byte> header = stackalloc byte[18];
        stream.ReadExactly(header);
        int idLength = header[0];
        int colorMapType = header[1];
        int imageType = header[2];
        int colorMapFirst = BinaryPrimitives.ReadUInt16LittleEndian(header[3..5]);
        int colorMapLength = BinaryPrimitives.ReadUInt16LittleEndian(header[5..7]);
        int colorMapDepth = header[7];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[12..14]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(header[14..16]);
        int pixelDepth = header[16];
        int descriptor = header[17];

        if (colorMapType is not (0 or 1))
            throw new InvalidDataException("TGA color-map type must be zero or one.");
        bool hasColorMap = colorMapType == 1;
        bool rle = imageType is 9 or 10 or 11;
        int baseType = rle ? imageType - 8 : imageType;
        if (baseType is not (1 or 2 or 3))
            throw new NotSupportedException($"TGA image type {imageType} is not a supported indexed, true-color or grayscale image.");
        if (width is < 1 or > MaximumDimension || height is < 1 or > MaximumDimension)
            throw new InvalidDataException("TGA dimensions are zero or exceed the 32768-pixel limit.");
        long pixelCount = checked((long)width * height);
        if (pixelCount > MaximumPixels)
            throw new InvalidDataException("TGA dimensions exceed the 64-million-pixel limit.");
        if ((descriptor & 0xC0) != 0)
            throw new NotSupportedException("TGA interleaved image ordering is not supported.");
        int attributeBits = descriptor & 0x0F;

        if (baseType == 1)
        {
            if (!hasColorMap || pixelDepth is not (8 or 16) ||
                colorMapLength == 0 || colorMapDepth is not (15 or 16 or 24 or 32))
                throw new InvalidDataException("Indexed TGA requires a non-empty color map, 8/16-bit indices and 15/16/24/32-bit palette entries.");
            if (colorMapFirst + colorMapLength > 65536)
                throw new InvalidDataException("TGA color-map index range exceeds 16-bit addressable indices.");
            int maximumPaletteAttributes = colorMapDepth == 16 ? 1 :
                colorMapDepth == 32 ? 8 : 0;
            if (attributeBits > maximumPaletteAttributes)
                throw new InvalidDataException("Indexed TGA descriptor attribute bits are inconsistent with the color-map entry depth.");
        }
        else
        {
            if (hasColorMap)
                throw new NotSupportedException("Optional color maps on true-color or grayscale TGA images are not supported by the current decoder.");
            if (baseType == 2 && pixelDepth is not (15 or 16 or 24 or 32))
                throw new NotSupportedException($"True-color TGA pixel depth {pixelDepth} is unsupported.");
            if (baseType == 3 && pixelDepth is not (8 or 16))
                throw new NotSupportedException($"Grayscale TGA pixel depth {pixelDepth} is unsupported.");
            int maxAttributes = baseType == 2 && pixelDepth == 16 ? 1 :
                baseType == 2 && pixelDepth == 32 ? 8 :
                baseType == 3 && pixelDepth == 16 ? 8 : 0;
            if (attributeBits > maxAttributes)
                throw new InvalidDataException("TGA descriptor attribute-bit count is inconsistent with its pixel depth.");
        }

        long paletteBytes = hasColorMap
            ? checked((long)colorMapLength * ((colorMapDepth + 7) / 8))
            : 0;
        long pixelOffset = checked(18L + idLength + paletteBytes);
        if (pixelOffset > stream.Length)
            throw new InvalidDataException("TGA image ID or color-map data is truncated.");
        stream.Position = pixelOffset;

        int bytesPerPixel = (pixelDepth + 7) / 8;
        long dataStart = stream.Position;
        long decodedPixels = 0;
        byte[] pixel = new byte[bytesPerPixel];
        byte[] buffer = new byte[64 * 1024];
        if (!rle)
        {
            long required = checked(pixelCount * bytesPerPixel);
            if (required > stream.Length - stream.Position)
                throw new InvalidDataException("TGA uncompressed pixel data is truncated.");
            if (baseType == 1)
            {
                for (long index = 0; index < pixelCount; index++)
                {
                    if ((index & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    ValidatePaletteIndex(stream, pixelDepth, colorMapFirst, colorMapLength);
                }
            }
            else
                SkipExactly(stream, required, buffer, cancellationToken);
            decodedPixels = pixelCount;
        }
        else
        {
            while (decodedPixels < pixelCount)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int packet = stream.ReadByte();
                if (packet < 0)
                    throw new InvalidDataException("TGA RLE packet header is truncated.");
                int count = (packet & 0x7F) + 1;
                if (count > pixelCount - decodedPixels)
                    throw new InvalidDataException("TGA RLE packet expands beyond the declared image dimensions.");
                long bytes = (packet & 0x80) != 0 ? bytesPerPixel : checked((long)count * bytesPerPixel);
                if (bytes > stream.Length - stream.Position)
                    throw new InvalidDataException("TGA RLE packet pixel data is truncated.");
                if ((packet & 0x80) != 0)
                {
                    stream.ReadExactly(pixel);
                    if (baseType == 1)
                        ValidatePaletteIndex(pixel, pixelDepth, colorMapFirst, colorMapLength);
                }
                else if (baseType == 1)
                {
                    for (int index = 0; index < count; index++)
                    {
                        if ((index & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                        ValidatePaletteIndex(stream, pixelDepth, colorMapFirst, colorMapLength);
                    }
                }
                else
                    SkipExactly(stream, bytes, buffer, cancellationToken);
                decodedPixels = checked(decodedPixels + count);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        long consumed = stream.Position - dataStart;
        var warnings = new List<string>
        {
            "TGA pixel stream and header are structurally validated; pixel values are not decoded or visually inspected.",
            "TGA v2 extension/developer areas and color-profile metadata are not interpreted."
        };
        if (stream.Position < stream.Length)
            warnings.Add($"{stream.Length - stream.Position:N0} trailing byte(s) remain after the declared image pixel stream.");
        string layout = baseType switch
        {
            1 => "Indexed",
            2 => "True-color",
            _ => "Grayscale"
        };
        if (rle) layout += " RLE";
        layout += $" {pixelDepth}-bit";
        return new(path, width, height, pixelDepth, imageType, rle, hasColorMap,
            colorMapDepth, colorMapLength, checked((int)pixelCount), consumed, layout, warnings);
    }

    private static void ValidatePaletteIndex(
        Stream stream, int pixelDepth, int firstIndex, int entryCount)
    {
        int value = stream.ReadByte();
        if (value < 0)
            throw new InvalidDataException("TGA indexed pixel data is truncated.");
        if (pixelDepth == 16)
        {
            int high = stream.ReadByte();
            if (high < 0)
                throw new InvalidDataException("TGA 16-bit palette index is truncated.");
            value |= high << 8;
        }
        if (value < firstIndex || value >= firstIndex + entryCount)
            throw new InvalidDataException($"TGA pixel references palette index {value}, outside the declared range {firstIndex}..{firstIndex + entryCount - 1}.");
    }

    private static void ValidatePaletteIndex(
        ReadOnlySpan<byte> pixel, int pixelDepth, int firstIndex, int entryCount)
    {
        int value = pixelDepth == 8
            ? pixel[0]
            : BinaryPrimitives.ReadUInt16LittleEndian(pixel);
        if (value < firstIndex || value >= firstIndex + entryCount)
            throw new InvalidDataException($"TGA pixel references palette index {value}, outside the declared range {firstIndex}..{firstIndex + entryCount - 1}.");
    }

    private static void SkipExactly(Stream stream, long count, byte[] buffer,
        CancellationToken cancellationToken)
    {
        while (count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read == 0)
                throw new EndOfStreamException("TGA pixel data ended unexpectedly.");
            count -= read;
        }
    }
}
