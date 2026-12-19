using System.Buffers.Binary;
using System.Numerics;

namespace PortingStudio.Services;

public sealed record DdsTextureInspectionReport(
    string FilePath,
    int Width,
    int Height,
    int MipCount,
    string PixelFormat,
    bool IsBlockCompressed,
    long EstimatedPayloadBytes,
    bool HasDx10Header,
    int ArraySize,
    bool IsCubeMap,
    string ResourceDimension,
    string CompatibilityAssessment,
    IReadOnlyList<string> Warnings)
{
    public int Depth { get; init; } = 1;
}

/// <summary>
/// Reads DDS metadata without decoding or modifying the texture. Estimates payload
/// sizes for explicitly recognized formats; this does not implement Xbox 360 Xenos
/// tiling, swizzling, endian conversion, or native texture packing.
/// </summary>
public sealed class DdsTextureInspector
{
    private const int LegacyHeaderLength = 128;
    private const int Dx10HeaderLength = 20;
    private const int MaximumDimension = 32768;
    private const long MaximumPixels = 64L * 1024 * 1024;
    private const long MaximumFileBytes = 512L * 1024 * 1024;

    public DdsTextureInspectionReport Inspect(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string path = Path.GetFullPath(filePath);
        FileSystemPathSafety.RejectReparsePoints(path, "DDS texture");
        cancellationToken.ThrowIfCancellationRequested();
        // Open once, then use this read-locked handle for all size and header
        // checks so the inspected metadata cannot be paired with a different
        // file version after a separate FileInfo lookup.
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        long sourceLength = stream.Length;
        if (sourceLength > MaximumFileBytes)
            throw new InvalidDataException("DDS file exceeds the 512 MiB inspection limit.");
        if (sourceLength < LegacyHeaderLength)
            throw new InvalidDataException("DDS file is shorter than its 128-byte base header.");

        Span<byte> header = stackalloc byte[LegacyHeaderLength];
        stream.ReadExactly(header);
        cancellationToken.ThrowIfCancellationRequested();
        if (!header[..4].SequenceEqual("DDS "u8))
            throw new InvalidDataException("DDS magic signature is missing.");
        if (ReadUInt32(header, 4) != 124)
            throw new InvalidDataException("DDS header size must be 124 bytes.");

        int height = CheckedDimension(ReadUInt32(header, 12), "height");
        int width = CheckedDimension(ReadUInt32(header, 16), "width");
        if ((long)width * height > MaximumPixels)
            throw new InvalidDataException("DDS dimensions exceed the 64-million-pixel inspection limit.");

        uint pixelFormatSize = ReadUInt32(header, 76);
        if (pixelFormatSize != 32)
            throw new InvalidDataException("DDS pixel-format structure size must be 32 bytes.");

        uint pixelFlags = ReadUInt32(header, 80);
        uint fourCc = ReadUInt32(header, 84);
        uint rgbBits = ReadUInt32(header, 88);
        uint declaredMipCount = ReadUInt32(header, 28);
        if (declaredMipCount > 32)
            throw new InvalidDataException("DDS mip count exceeds the 32-level inspection limit.");
        int mipCount = Math.Max(1, checked((int)declaredMipCount));
        bool dx10 = (pixelFlags & 0x4) != 0 && fourCc == FourCc("DX10");
        string format;
        bool compressed;
        int blockBytes = 0;
        int bytesPerPixel = 0;
        long dataOffset = LegacyHeaderLength;
        bool hasDx10 = dx10;
        uint dx10AlphaMode = 0;
        int arraySize = 1;
        bool isCubeMap = false;
        int cubeFaceCount = 1;
        int depth = 1;
        bool isVolumeTexture = false;
        string resourceDimension = "Legacy";

        if (dx10)
        {
            if (sourceLength < LegacyHeaderLength + Dx10HeaderLength)
                throw new InvalidDataException("DDS declares a DX10 header but the extended header is truncated.");
            Span<byte> dx10Header = stackalloc byte[Dx10HeaderLength];
            stream.ReadExactly(dx10Header);
            uint dxgi = ReadUInt32(dx10Header, 0);
            uint dimension = ReadUInt32(dx10Header, 4);
            uint miscFlag = ReadUInt32(dx10Header, 8);
            uint declaredArraySize = ReadUInt32(dx10Header, 12);
            dx10AlphaMode = ReadUInt32(dx10Header, 16);
            if ((dx10AlphaMode & ~0x7u) != 0 || (dx10AlphaMode & 0x7u) > 4)
                throw new InvalidDataException("DDS DX10 alpha-mode metadata contains reserved or unsupported bits.");
            if (declaredArraySize == 0 || declaredArraySize > 2048)
                throw new InvalidDataException("DDS DX10 array size is invalid or exceeds the inspection limit.");
            if (dimension is not (2 or 3 or 4))
                throw new NotSupportedException("DDS DX10 resource dimension is not supported by this inspector.");
            resourceDimension = dimension switch { 2 => "Texture1D", 3 => "Texture2D", _ => "Texture3D" };
            if (dimension == 2 && height != 1)
                throw new InvalidDataException("DDS DX10 1D textures must declare a height of one.");
            isCubeMap = (miscFlag & 0x4) != 0;
            cubeFaceCount = isCubeMap ? 6 : 1;
            if (isCubeMap && dimension != 3)
                throw new InvalidDataException("DDS cube-map flag requires a 2D resource.");
            if (dimension == 4)
            {
                if ((ReadUInt32(header, 8) & 0x00800000) == 0)
                    throw new InvalidDataException("DDS DX10 3D texture is missing the DDSD_DEPTH flag.");
                if (declaredArraySize != 1)
                    throw new InvalidDataException("DDS DX10 3D textures cannot declare an array size greater than one.");
                depth = CheckedDimension(ReadUInt32(header, 24), "depth");
            }
            arraySize = checked((int)declaredArraySize);
            (format, compressed, blockBytes, bytesPerPixel) = MapDxgiFormat(dxgi);
            dataOffset += Dx10HeaderLength;
        }
        else
        {
            (format, compressed, blockBytes, bytesPerPixel) = MapLegacyFormat(pixelFlags, fourCc, rgbBits);
            uint caps2 = ReadUInt32(header, 112);
            isCubeMap = (caps2 & 0x200) != 0; // DDSCAPS2_CUBEMAP
            isVolumeTexture = (caps2 & 0x00200000) != 0; // DDSCAPS2_VOLUME
            if (isCubeMap && isVolumeTexture)
                throw new InvalidDataException("DDS legacy resource cannot be both a cube map and a volume texture.");
            if (isVolumeTexture)
            {
                if ((ReadUInt32(header, 8) & 0x00800000) == 0) // DDSD_DEPTH
                    throw new InvalidDataException("DDS legacy volume texture is missing the DDSD_DEPTH flag.");
                depth = CheckedDimension(ReadUInt32(header, 24), "depth");
                resourceDimension = "Texture3D";
            }
            else
            {
                resourceDimension = "Texture2D";
            }
            if (isCubeMap)
            {
                cubeFaceCount = BitOperations.PopCount(caps2 & 0x0000fc00u);
                if (cubeFaceCount == 0)
                    throw new InvalidDataException("DDS legacy cube-map flag is set but no cube faces are declared.");
            }
        }

        if (resourceDimension == "Texture3D" && (long)width * height * depth > MaximumPixels)
            throw new InvalidDataException("DDS volume dimensions exceed the 64-million-voxel inspection limit.");

        int maximumMipDimension = Math.Max(width, Math.Max(height, depth));
        int maximumMipCount = 1 + (int)Math.Floor(Math.Log2(maximumMipDimension));
        if (mipCount > maximumMipCount)
            throw new InvalidDataException($"DDS mip count ({mipCount}) exceeds the maximum chain length ({maximumMipCount}) for its dimensions.");

        cancellationToken.ThrowIfCancellationRequested();
        long payload = compressed
            ? EstimateBlockPayload(width, height, depth, mipCount, blockBytes, cancellationToken)
            : bytesPerPixel > 0
                ? EstimateLinearPayload(width, height, depth, mipCount, bytesPerPixel, cancellationToken)
                : -1;

        if (payload >= 0) payload = checked(payload * arraySize * cubeFaceCount);

        var warnings = new List<string>();
        if (!dx10 && isCubeMap && cubeFaceCount != 6)
            warnings.Add($"Legacy DDS cube map declares only {cubeFaceCount} of 6 faces; payload estimate includes only the declared faces.");
        if (format.Contains("_TYPELESS", StringComparison.Ordinal))
            warnings.Add("The DXGI format is typeless; a concrete resource/view interpretation is required before decoding or conversion.");
        if (dx10 && (dx10AlphaMode & 0x7u) == 2)
            warnings.Add("DDS declares premultiplied alpha. The built-in preview preserves the stored premultiplied RGB values and does not unpremultiply them.");
        if (dx10 && (dx10AlphaMode & 0x7u) == 3)
            warnings.Add("DDS declares opaque alpha. The built-in preview forces output alpha to fully opaque, regardless of stored alpha-channel values.");
        if (dx10 && (dx10AlphaMode & 0x7u) == 4)
            warnings.Add("DDS declares custom alpha semantics. The built-in preview does not interpret the custom alpha mode.");
        if (format.Contains("FLOAT", StringComparison.Ordinal))
            warnings.Add("Floating-point DDS values are recognized for metadata and preview; the built-in RGBA preview clamps finite channel values to [0, 1] and maps non-finite values to zero. HDR range is not preserved.");
        if (format.Contains("BC6H", StringComparison.Ordinal) || format.Contains("BC7", StringComparison.Ordinal))
            warnings.Add("BC6H/BC7 metadata and payload sizing are recognized, but pixel decoding is not currently supported by the built-in DDS preview converter.");
        if (payload < 0)
            warnings.Add("Pixel format is not recognized by this inspector; payload size is unknown.");
        else if (payload > sourceLength - dataOffset)
            warnings.Add($"Declared texture payload estimate ({payload:N0} bytes) exceeds the remaining file data ({sourceLength - dataOffset:N0} bytes).");

        string assessment = compressed
            ? "Recognized DDS compression metadata only. Xbox 360 Xenos tiling/swizzling and endian layout are not validated."
            : bytesPerPixel > 0
                ? "Recognized linear pixel layout only. Xbox 360 Xenos tiling/swizzling and endian layout are not validated."
                : "Unknown pixel layout; no platform compatibility conclusion can be made.";

        cancellationToken.ThrowIfCancellationRequested();
        return new DdsTextureInspectionReport(path, width, height, mipCount, format,
            compressed, payload, hasDx10, arraySize, isCubeMap, resourceDimension, assessment, warnings)
        {
            Depth = depth
        };
    }

    private static (string Name, bool Compressed, int BlockBytes, int BytesPerPixel) MapLegacyFormat(uint flags, uint fourCc, uint rgbBits)
    {
        if ((flags & 0x4) != 0)
        {
            string code = FourCcString(fourCc);
            return code switch
            {
                "DXT1" => ("BC1/DXT1", true, 8, 0),
                "DXT2" => ("BC2/DXT2 (premultiplied alpha)", true, 16, 0),
                "DXT3" => ("BC2/DXT3", true, 16, 0),
                "DXT4" => ("BC3/DXT4 (premultiplied alpha)", true, 16, 0),
                "DXT5" => ("BC3/DXT5", true, 16, 0),
                "ATI1" or "BC4U" => ("BC4_UNORM", true, 8, 0),
                "BC4S" => ("BC4_SNORM", true, 8, 0),
                "ATI2" or "BC5U" => ("BC5_UNORM", true, 16, 0),
                "BC5S" => ("BC5_SNORM", true, 16, 0),
                _ => ($"FourCC {code}", false, 0, 0)
            };
        }
        if ((flags & 0x40) != 0 && rgbBits == 32)
            return ("RGBA/BGRA 32-bit (channel masks recorded in source header)", false, 0, 4);
        if ((flags & 0x40) != 0 && rgbBits == 24)
            return ("RGB 24-bit (channel masks recorded in source header)", false, 0, 3);
        if ((flags & 0x40) != 0 && rgbBits == 16)
            return ("RGB 16-bit (channel masks recorded in source header)", false, 0, 2);
        return ("Unknown legacy DDS format", false, 0, 0);
    }

    private static (string Name, bool Compressed, int BlockBytes, int BytesPerPixel) MapDxgiFormat(uint format) => format switch
    {
        10 => ("DXGI R16G16B16A16_FLOAT", false, 0, 8),
        34 => ("DXGI R16G16_FLOAT", false, 0, 4),
        54 => ("DXGI R16_FLOAT", false, 0, 2),
        11 => ("DXGI R16G16B16A16_UNORM", false, 0, 8),
        24 => ("DXGI R10G10B10A2_UNORM", false, 0, 4),
        28 => ("DXGI R8G8B8A8_UNORM", false, 0, 4),
        29 => ("DXGI R8G8B8A8_UNORM_SRGB", false, 0, 4),
        35 => ("DXGI R16G16_UNORM", false, 0, 4),
        49 => ("DXGI R8G8_UNORM", false, 0, 2),
        56 => ("DXGI R16_UNORM", false, 0, 2),
        61 => ("DXGI R8_UNORM", false, 0, 1),
        85 => ("DXGI B5G6R5_UNORM", false, 0, 2),
        86 => ("DXGI B5G5R5A1_UNORM", false, 0, 2),
        87 => ("DXGI B8G8R8A8_UNORM", false, 0, 4),
        91 => ("DXGI B8G8R8A8_UNORM_SRGB", false, 0, 4),
        88 => ("DXGI B8G8R8X8_UNORM", false, 0, 4),
        93 => ("DXGI B8G8R8X8_UNORM_SRGB", false, 0, 4),
        70 => ("DXGI BC1_TYPELESS", true, 8, 0),
        71 => ("DXGI BC1_UNORM", true, 8, 0),
        72 => ("DXGI BC1_UNORM_SRGB", true, 8, 0),
        73 => ("DXGI BC2_TYPELESS", true, 16, 0),
        74 => ("DXGI BC2_UNORM", true, 16, 0),
        75 => ("DXGI BC2_UNORM_SRGB", true, 16, 0),
        76 => ("DXGI BC3_TYPELESS", true, 16, 0),
        77 => ("DXGI BC3_UNORM", true, 16, 0),
        78 => ("DXGI BC3_UNORM_SRGB", true, 16, 0),
        79 => ("DXGI BC4_TYPELESS", true, 8, 0),
        80 => ("DXGI BC4_UNORM", true, 8, 0),
        81 => ("DXGI BC4_SNORM", true, 8, 0),
        82 => ("DXGI BC5_TYPELESS", true, 16, 0),
        83 => ("DXGI BC5_UNORM", true, 16, 0),
        84 => ("DXGI BC5_SNORM", true, 16, 0),
        94 => ("DXGI BC6H_TYPELESS", true, 16, 0),
        95 => ("DXGI BC6H_UF16", true, 16, 0),
        96 => ("DXGI BC6H_SF16", true, 16, 0),
        97 => ("DXGI BC7_TYPELESS", true, 16, 0),
        98 => ("DXGI BC7_UNORM", true, 16, 0),
        99 => ("DXGI BC7_UNORM_SRGB", true, 16, 0),
        _ => ($"Unknown DXGI format {format}", false, 0, 0)
    };

    private static long EstimateBlockPayload(int width, int height, int depth, int mipCount, int blockBytes, CancellationToken cancellationToken)
    {
        long total = 0;
        for (int mip = 0; mip < mipCount; mip++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long blocksWide = Math.Max(1, (width + 3L) / 4);
            long blocksHigh = Math.Max(1, (height + 3L) / 4);
            total = checked(total + checked(blocksWide * blocksHigh * depth * blockBytes));
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }
        return total;
    }

    private static long EstimateLinearPayload(int width, int height, int depth, int mipCount, int bytesPerPixel, CancellationToken cancellationToken)
    {
        long total = 0;
        for (int mip = 0; mip < mipCount; mip++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total = checked(total + checked((long)width * height * depth * bytesPerPixel));
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }
        return total;
    }

    private static int CheckedDimension(uint value, string name)
    {
        if (value == 0 || value > MaximumDimension)
            throw new InvalidDataException($"DDS {name} must be between 1 and {MaximumDimension}.");
        return (int)value;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));

    private static uint FourCc(string value) =>
        (uint)value[0] | ((uint)value[1] << 8) | ((uint)value[2] << 16) | ((uint)value[3] << 24);

    private static string FourCcString(uint value) =>
        new([(char)(value & 0xff), (char)((value >> 8) & 0xff), (char)((value >> 16) & 0xff), (char)((value >> 24) & 0xff)]);
}
