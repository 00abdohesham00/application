using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record TgaDecodedTexture(int Width, int Height, byte[] BgraPixels);

/// <summary>
/// Decodes bounded true-color, grayscale and color-mapped TGA images to BGRA32.
/// Supports raw and RLE packets; source files are read-only.
/// </summary>
public sealed class TgaTextureDecoder
{
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
    private const long MaximumPixels = 64L * 1024 * 1024;

    public TgaDecodedTexture Decode(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(filePath);
        FileSystemPathSafety.RejectReparsePoints(path, "TGA texture");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 18 || stream.Length > MaximumSourceBytes)
            throw new InvalidDataException("TGA source length is outside the supported 18-byte to 512-MiB range.");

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

        bool indexed = imageType is 1 or 9;
        bool trueColor = imageType is 2 or 10;
        bool grayscale = imageType is 3 or 11;
        bool rle = imageType is 9 or 10 or 11;
        if ((!indexed && !trueColor && !grayscale) || colorMapType > 1 || (descriptor & 0xc0) != 0)
            throw new NotSupportedException("TGA image type, color-map declaration or descriptor flags are unsupported.");
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 ||
            (long)width * height > MaximumPixels)
            throw new InvalidDataException("TGA dimensions exceed the 32768-per-axis or 64-Mi-pixel decode limit.");

        int attributeBits = descriptor & 0x0f;
        if (indexed)
        {
            if (colorMapType != 1 || colorMapLength == 0 ||
                colorMapDepth is not (15 or 16 or 24 or 32) ||
                pixelDepth is not (8 or 16) ||
                (uint)colorMapOrigin + colorMapLength > 65536 ||
                attributeBits > (colorMapDepth == 16 ? 1 : colorMapDepth == 32 ? 8 : 0))
                throw new InvalidDataException("TGA indexed image has an invalid palette or pixel-index declaration.");
        }
        else
        {
            if (colorMapType != 0)
                throw new NotSupportedException("TGA true-color/grayscale images with a color map are not supported.");
            bool validDepth = trueColor
                ? pixelDepth is 15 or 16 or 24 or 32
                : pixelDepth is 8 or 16;
            int maximumAttributes = trueColor
                ? pixelDepth == 16 ? 1 : pixelDepth == 32 ? 8 : 0
                : pixelDepth == 16 ? 8 : 0;
            if (!validDepth || attributeBits > maximumAttributes)
                throw new InvalidDataException("TGA pixel depth and attribute-bit count are inconsistent.");
        }

        long imageIdEnd = checked(18L + idLength);
        if (imageIdEnd > stream.Length)
            throw new InvalidDataException("TGA image ID field is truncated.");
        stream.Position = imageIdEnd;
        byte[]? palette = null;
        if (indexed)
        {
            int paletteEntryBytes = (colorMapDepth + 7) / 8;
            int paletteBytes = checked(colorMapLength * paletteEntryBytes);
            if (paletteBytes > stream.Length - stream.Position)
                throw new InvalidDataException("TGA color map is truncated.");
            palette = new byte[checked(colorMapLength * 4)];
            byte[] entry = new byte[paletteEntryBytes];
            for (int i = 0; i < colorMapLength; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadExactly(stream, entry, "TGA color map is truncated.");
                WriteColorMapEntry(entry, colorMapDepth, attributeBits, palette.AsSpan(i * 4, 4));
            }
        }

        byte[] pixels = new byte[checked(width * height * 4)];
        long pixelCount = checked((long)width * height);
        long written = 0;
        Span<byte> encodedPixel = stackalloc byte[4];
        while (written < pixelCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int packetCount = 1;
            bool repeated = false;
            if (rle)
            {
                int packetHeader = stream.ReadByte();
                if (packetHeader < 0)
                    throw new InvalidDataException("TGA RLE stream ended before all image pixels were decoded.");
                packetCount = (packetHeader & 0x7f) + 1;
                repeated = (packetHeader & 0x80) != 0;
                if (packetCount > pixelCount - written)
                    throw new InvalidDataException("TGA RLE packet expands beyond the declared image dimensions.");
            }

            if (repeated)
            {
                ReadAndConvertPixel(stream, indexed, trueColor, pixelDepth, colorMapOrigin,
                    colorMapLength, palette, attributeBits, encodedPixel);
                for (int i = 0; i < packetCount; i++)
                {
                    WritePixel(pixels, written++, width, height, descriptor, encodedPixel);
                }
            }
            else
            {
                for (int i = 0; i < packetCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReadAndConvertPixel(stream, indexed, trueColor, pixelDepth, colorMapOrigin,
                        colorMapLength, palette, attributeBits, encodedPixel);
                    WritePixel(pixels, written++, width, height, descriptor, encodedPixel);
                }
            }
        }

        return new TgaDecodedTexture(width, height, pixels);
    }

    private static void ReadAndConvertPixel(Stream stream, bool indexed, bool trueColor, byte pixelDepth,
        ushort paletteOrigin, ushort paletteLength, byte[]? palette, int attributeBits, Span<byte> bgra)
    {
        if (indexed)
        {
            Span<byte> indexBytes = stackalloc byte[2];
            int indexByteCount = pixelDepth / 8;
            ReadExactly(stream, indexBytes[..indexByteCount], "TGA pixel-index data is truncated.");
            int index = indexByteCount == 1 ? indexBytes[0] : BinaryPrimitives.ReadUInt16LittleEndian(indexBytes);
            int paletteIndex = index - paletteOrigin;
            if (paletteIndex < 0 || paletteIndex >= paletteLength || palette is null)
                throw new InvalidDataException("TGA pixel references an index outside the declared color map.");
            palette.AsSpan(paletteIndex * 4, 4).CopyTo(bgra);
            return;
        }

        if (trueColor)
        {
            switch (pixelDepth)
            {
                case 15:
                case 16:
                    Span<byte> packed = stackalloc byte[2];
                    ReadExactly(stream, packed, "TGA 16-bit pixel data is truncated.");
                    ushort value = BinaryPrimitives.ReadUInt16LittleEndian(packed);
                    bgra[0] = Expand5(value & 0x1f);
                    bgra[1] = Expand5((value >> 5) & 0x1f);
                    bgra[2] = Expand5((value >> 10) & 0x1f);
                    bgra[3] = pixelDepth == 16 && attributeBits == 1 && (value & 0x8000) == 0 ? (byte)0 : (byte)255;
                    return;
                case 24:
                    Span<byte> bgr = stackalloc byte[3];
                    ReadExactly(stream, bgr, "TGA 24-bit pixel data is truncated.");
                    bgra[0] = bgr[0]; bgra[1] = bgr[1]; bgra[2] = bgr[2]; bgra[3] = 255;
                    return;
                case 32:
                    ReadExactly(stream, bgra, "TGA 32-bit pixel data is truncated.");
                    if (attributeBits == 0) bgra[3] = 255;
                    return;
            }
        }

        if (pixelDepth == 8)
        {
            int gray = stream.ReadByte();
            if (gray < 0) throw new InvalidDataException("TGA grayscale pixels are truncated.");
            bgra[0] = bgra[1] = bgra[2] = (byte)gray;
            bgra[3] = 255;
            return;
        }

        Span<byte> grayAlpha = stackalloc byte[2];
        ReadExactly(stream, grayAlpha, "TGA grayscale/alpha pixel data is truncated.");
        bgra[0] = bgra[1] = bgra[2] = grayAlpha[0];
        bgra[3] = attributeBits > 0 ? grayAlpha[1] : (byte)255;
    }

    private static void WriteColorMapEntry(ReadOnlySpan<byte> entry, byte depth, int attributeBits, Span<byte> bgra)
    {
        if (depth is 15 or 16)
        {
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            bgra[0] = Expand5(value & 0x1f);
            bgra[1] = Expand5((value >> 5) & 0x1f);
            bgra[2] = Expand5((value >> 10) & 0x1f);
            bgra[3] = depth == 16 && attributeBits == 1 && (value & 0x8000) == 0
                ? (byte)0 : (byte)255;
            return;
        }

        bgra[0] = entry[0];
        bgra[1] = entry[1];
        bgra[2] = entry[2];
        bgra[3] = depth == 32 && attributeBits > 0 ? entry[3] : (byte)255;
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer, string message)
    {
        try { stream.ReadExactly(buffer); }
        catch (EndOfStreamException ex) { throw new InvalidDataException(message, ex); }
    }

    private static byte Expand5(int value) => (byte)((value << 3) | (value >> 2));

    private static void WritePixel(byte[] destination, long streamPixelIndex, int width, int height,
        byte descriptor, ReadOnlySpan<byte> bgra)
    {
        int x = (int)(streamPixelIndex % width);
        int y = (int)(streamPixelIndex / width);
        if ((descriptor & 0x10) != 0) x = width - 1 - x;
        if ((descriptor & 0x20) == 0) y = height - 1 - y;
        int offset = checked((y * width + x) * 4);
        bgra.CopyTo(destination.AsSpan(offset, 4));
    }
}
