using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record DdsLinearDecodedTexture(
    int Width,
    int Height,
    byte[] RgbaPixels,
    string SourceFormat);

/// <summary>
/// Decodes the top mip of single-surface linear DXGI color DDS textures.
/// Floating-point preview values are clamped to [0, 1]; HDR range is not preserved.
/// This is a linear CPU image decoder, not an Xbox 360 texture-layout decoder.
/// </summary>
public sealed class DdsLinearDecoder
{
    private const int HeaderLength = 148;
    private const long MaximumFileBytes = 512L * 1024 * 1024;
    private const long MaximumPixels = 64L * 1024 * 1024;

    public DdsLinearDecodedTexture DecodeTopMip(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string path = Path.GetFullPath(filePath);
        FileSystemPathSafety.RejectReparsePoints(path, "DDS texture");
        // Prevent the file from being replaced between the metadata and pixel passes.
        using var sourceLock = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("DDS texture not found.", path);
        if (info.Length > MaximumFileBytes)
            throw new InvalidDataException("DDS file exceeds the 512 MiB decoding limit.");
        if (info.Length < HeaderLength)
            throw new InvalidDataException("DX10 DDS file is shorter than its extended header.");

        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[HeaderLength];
        stream.ReadExactly(header);
        cancellationToken.ThrowIfCancellationRequested();
        if (!header[..4].SequenceEqual("DDS "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]) != 124 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[76..80]) != 32 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[84..88]) != FourCc("DX10"))
            throw new InvalidDataException("DDS does not contain a valid DX10 header.");

        int height = CheckedDimension(BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]), "height");
        int width = CheckedDimension(BinaryPrimitives.ReadUInt32LittleEndian(header[16..20]), "width");
        long pixels = checked((long)width * height);
        if (pixels > MaximumPixels)
            throw new InvalidDataException("DDS dimensions exceed the 64-million-pixel decode limit.");

        uint dxgiFormat = BinaryPrimitives.ReadUInt32LittleEndian(header[128..132]);
        bool sourceIsBgra = dxgiFormat is 87 or 88 or 91 or 93;
        int sourceBytesPerPixel = dxgiFormat switch
        {
            61 => 1,
            49 or 54 or 56 or 85 or 86 => 2,
            35 or 24 or 28 or 29 or 34 or 87 or 88 or 91 or 93 => 4,
            10 or 11 => 8,
            _ => throw new NotSupportedException($"DXGI format {dxgiFormat} is not a supported linear R8/RG8/R16/half-float/packed-RGB/RGBA8/BGRA8 format.")
        };
        string format = dxgiFormat switch
        {
            28 => "DXGI R8G8B8A8_UNORM",
            29 => "DXGI R8G8B8A8_UNORM_SRGB",
            24 => "DXGI R10G10B10A2_UNORM",
            10 => "DXGI R16G16B16A16_FLOAT",
            34 => "DXGI R16G16_FLOAT",
            54 => "DXGI R16_FLOAT",
            11 => "DXGI R16G16B16A16_UNORM",
            35 => "DXGI R16G16_UNORM",
            49 => "DXGI R8G8_UNORM",
            56 => "DXGI R16_UNORM",
            61 => "DXGI R8_UNORM",
            85 => "DXGI B5G6R5_UNORM",
            86 => "DXGI B5G5R5A1_UNORM",
            87 => "DXGI B8G8R8A8_UNORM",
            88 => "DXGI B8G8R8X8_UNORM",
            91 => "DXGI B8G8R8A8_UNORM_SRGB",
            93 => "DXGI B8G8R8X8_UNORM_SRGB",
            _ => throw new NotSupportedException($"DXGI format {dxgiFormat} is not supported.")
        };

        uint dimension = BinaryPrimitives.ReadUInt32LittleEndian(header[132..136]);
        uint miscFlag = BinaryPrimitives.ReadUInt32LittleEndian(header[136..140]);
        uint arraySize = BinaryPrimitives.ReadUInt32LittleEndian(header[140..144]);
        uint alphaMode = BinaryPrimitives.ReadUInt32LittleEndian(header[144..148]);
        if (dimension != 3 || arraySize != 1 || (miscFlag & 0x4) != 0)
            throw new NotSupportedException("Linear DDS decoding supports only one non-cube 2D texture surface.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[24..28]) > 1)
            throw new InvalidDataException("A DX10 2D texture cannot declare a depth greater than one.");
        if ((alphaMode & ~0x7u) != 0 || (alphaMode & 0x7u) > 4)
            throw new InvalidDataException("DDS DX10 alpha-mode metadata contains reserved or unsupported bits.");
        uint declaredMipCount = BinaryPrimitives.ReadUInt32LittleEndian(header[28..32]);
        if (declaredMipCount > 32)
            throw new InvalidDataException("DDS mip count exceeds the 32-level decoding limit.");
        int mipCount = Math.Max(1, checked((int)declaredMipCount));
        int maximumMipCount = 1;
        for (int dimensionSize = Math.Max(width, height);
             dimensionSize > 1;
             dimensionSize >>= 1)
            maximumMipCount++;
        if (mipCount > maximumMipCount)
            throw new InvalidDataException(
                $"DDS mip count ({mipCount}) exceeds the maximum chain length ({maximumMipCount}) for its dimensions.");

        int rowBytes = checked(width * sourceBytesPerPixel);
        uint declaredPitch = BinaryPrimitives.ReadUInt32LittleEndian(header[20..24]);
        if (declaredPitch != 0 &&
            (declaredPitch < (uint)rowBytes || declaredPitch > (uint)(rowBytes + 1_048_576)))
            throw new InvalidDataException("DDS row pitch is invalid or exceeds the supported padding limit.");
        int rowPitch = declaredPitch == 0 ? rowBytes : (int)declaredPitch;

        long requiredBytes = checked((long)rowPitch * height);
        if (requiredBytes > stream.Length - HeaderLength)
            throw new InvalidDataException("DDS top-mip pixel payload is truncated.");

        byte[] rgba = new byte[checked((int)pixels * 4)];
        byte[] row = new byte[rowPitch];
        stream.Position = HeaderLength;
        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(row);
            for (int x = 0; x < width; x++)
            {
                int source = x * sourceBytesPerPixel;
                int target = y * checked(width * 4) + x * 4;
                if (dxgiFormat == 10)
                {
                    rgba[target] = ScaleHalfToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2)));
                    rgba[target + 1] = ScaleHalfToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 2, 2)));
                    rgba[target + 2] = ScaleHalfToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 4, 2)));
                    rgba[target + 3] = ScaleHalfToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 6, 2)));
                }
                else if (dxgiFormat == 34)
                {
                    rgba[target] = ScaleHalfToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2)));
                    rgba[target + 1] = ScaleHalfToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 2, 2)));
                    rgba[target + 2] = 0;
                    rgba[target + 3] = 255;
                }
                else if (dxgiFormat == 54)
                {
                    byte value = ScaleHalfToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2)));
                    rgba[target] = value;
                    rgba[target + 1] = value;
                    rgba[target + 2] = value;
                    rgba[target + 3] = 255;
                }
                else if (dxgiFormat == 11)
                {
                    rgba[target] = ScaleToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2)), ushort.MaxValue);
                    rgba[target + 1] = ScaleToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 2, 2)), ushort.MaxValue);
                    rgba[target + 2] = ScaleToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 4, 2)), ushort.MaxValue);
                    rgba[target + 3] = ScaleToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 6, 2)), ushort.MaxValue);
                }
                else if (dxgiFormat == 35)
                {
                    rgba[target] = ScaleToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2)), ushort.MaxValue);
                    rgba[target + 1] = ScaleToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source + 2, 2)), ushort.MaxValue);
                    rgba[target + 2] = 0;
                    rgba[target + 3] = 255;
                }
                else if (dxgiFormat == 56)
                {
                    byte value = ScaleToByte(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2)), ushort.MaxValue);
                    rgba[target] = value;
                    rgba[target + 1] = value;
                    rgba[target + 2] = value;
                    rgba[target + 3] = 255;
                }
                else if (sourceBytesPerPixel == 1)
                {
                    byte value = row[source];
                    rgba[target] = value;
                    rgba[target + 1] = value;
                    rgba[target + 2] = value;
                    rgba[target + 3] = 255;
                }
                else if (dxgiFormat == 49)
                {
                    rgba[target] = row[source];
                    rgba[target + 1] = row[source + 1];
                    rgba[target + 2] = 0;
                    rgba[target + 3] = 255;
                }
                else if (dxgiFormat == 85)
                {
                    ushort packed = BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2));
                    rgba[target] = ScaleToByte((uint)((packed >> 11) & 0x1F), 0x1F);
                    rgba[target + 1] = ScaleToByte((uint)((packed >> 5) & 0x3F), 0x3F);
                    rgba[target + 2] = ScaleToByte((uint)(packed & 0x1F), 0x1F);
                    rgba[target + 3] = 255;
                }
                else if (dxgiFormat == 86)
                {
                    ushort packed = BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(source, 2));
                    rgba[target] = ScaleToByte((uint)(packed & 0x1F), 0x1F);
                    rgba[target + 1] = ScaleToByte((uint)((packed >> 5) & 0x1F), 0x1F);
                    rgba[target + 2] = ScaleToByte((uint)((packed >> 10) & 0x1F), 0x1F);
                    rgba[target + 3] = (packed & 0x8000) != 0 ? (byte)255 : (byte)0;
                }
                else if (dxgiFormat == 24)
                {
                    uint packed = BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(source, 4));
                    rgba[target] = ScaleToByte(packed & 0x3FF, 0x3FF);
                    rgba[target + 1] = ScaleToByte((packed >> 10) & 0x3FF, 0x3FF);
                    rgba[target + 2] = ScaleToByte((packed >> 20) & 0x3FF, 0x3FF);
                    rgba[target + 3] = ScaleToByte((packed >> 30) & 0x3, 0x3);
                }
                else if (sourceIsBgra)
                {
                    rgba[target] = row[source + 2];
                    rgba[target + 1] = row[source + 1];
                    rgba[target + 2] = row[source];
                    rgba[target + 3] = dxgiFormat is 88 or 93 ? (byte)255 : row[source + 3];
                }
                else
                {
                    rgba[target] = row[source];
                    rgba[target + 1] = row[source + 1];
                    rgba[target + 2] = row[source + 2];
                    rgba[target + 3] = row[source + 3];
                }
                if ((alphaMode & 0x7u) == 3)
                    rgba[target + 3] = 255;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new DdsLinearDecodedTexture(width, height, rgba, format);
    }

    private static byte ScaleToByte(uint value, uint maximum) =>
        checked((byte)((value * 255u + maximum / 2u) / maximum));

    private static byte ScaleHalfToByte(ushort bits)
    {
        float value = (float)BitConverter.UInt16BitsToHalf(bits);
        if (!float.IsFinite(value))
            return 0;
        return checked((byte)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f));
    }

    private static int CheckedDimension(uint value, string name)
    {
        if (value is 0 or > 32768)
            throw new InvalidDataException($"DDS {name} must be between 1 and 32768.");
        return (int)value;
    }

    private static uint FourCc(string value) =>
        (uint)value[0] | ((uint)value[1] << 8) | ((uint)value[2] << 16) | ((uint)value[3] << 24);
}
