using System.Threading;
using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record DdsDecodedTexture(
    string SourcePath,
    int Width,
    int Height,
    string SourceFormat,
    byte[] RgbaPixels,
    string Limitations);

/// <summary>
/// CPU decoder for the top mip of a conventional, linear BC1/DXT1 DDS surface.
/// This does not untile or endian-convert Xbox 360 Xenos texture memory.
/// </summary>
public sealed class DdsBc1Decoder
{
    private const long MaximumPixels = 64L * 1024 * 1024;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;

    public DdsDecodedTexture DecodeTopMip(string ddsPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(ddsPath);
        string path = Path.GetFullPath(ddsPath);
        FileSystemPathSafety.RejectReparsePoints(path, "DDS texture");
        // Keep the source read-locked across inspection and the later pixel pass.
        using var sourceLock = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("DDS texture not found.", path);
        if (info.Length > MaximumSourceBytes)
            throw new InvalidDataException("DDS source exceeds the 512 MiB decoder limit.");

        DdsTextureInspectionReport report = new DdsTextureInspector().Inspect(path, cancellationToken);
        if (!report.IsBlockCompressed ||
            !(report.PixelFormat.Equals("BC1/DXT1", StringComparison.OrdinalIgnoreCase) ||
              report.PixelFormat.Equals("DXGI BC1", StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException("The BC1 decoder accepts only legacy DXT1 or DXGI BC1 textures.");
        if (report.ArraySize != 1 || report.IsCubeMap || report.ResourceDimension == "Texture3D")
            throw new NotSupportedException("The BC1 decoder currently accepts only a single 2D texture surface.");

        long pixelCount = checked((long)report.Width * report.Height);
        if (pixelCount > MaximumPixels)
            throw new InvalidDataException("DDS dimensions exceed the 64-million-pixel decode limit.");

        int blocksWide = checked((report.Width + 3) / 4);
        int blocksHigh = checked((report.Height + 3) / 4);
        long blockCount = checked((long)blocksWide * blocksHigh);
        long requiredBytes = checked(blockCount * 8);
        long dataOffset = report.HasDx10Header ? 148 : 128;
        if (requiredBytes > info.Length - dataOffset)
            throw new InvalidDataException("DDS does not contain a complete top-mip BC1 payload.");

        byte[] rgba = new byte[checked((int)(pixelCount * 4))];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        stream.Position = dataOffset;
        byte[] block = new byte[8];

        for (int blockY = 0; blockY < blocksHigh; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int blockX = 0; blockX < blocksWide; blockX++)
            {
                if ((blockX & 63) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                stream.ReadExactly(block);
                DecodeBlock(block, rgba, report.Width, report.Height, blockX * 4, blockY * 4);
            }
        }

        return new DdsDecodedTexture(
            path,
            report.Width,
            report.Height,
            report.PixelFormat,
            rgba,
            "Decoded conventional BC1 top-mip blocks to CPU RGBA. No Xenos tiling, swizzle, endian conversion, mip-tail or Xbox 360-native resource layout is performed.");
    }

    private static void DecodeBlock(
        ReadOnlySpan<byte> block,
        Span<byte> destination,
        int imageWidth,
        int imageHeight,
        int originX,
        int originY)
    {
        ushort color0 = BinaryPrimitives.ReadUInt16LittleEndian(block[..2]);
        ushort color1 = BinaryPrimitives.ReadUInt16LittleEndian(block.Slice(2, 2));
        uint indices = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(4, 4));

        Span<byte> palette = stackalloc byte[16];
        Decode565(color0, palette[..4]);
        Decode565(color1, palette.Slice(4, 4));

        if (color0 > color1)
        {
            Interpolate(palette.Slice(0, 4), palette.Slice(4, 4), palette.Slice(8, 4), 2, 1, 3);
            Interpolate(palette.Slice(0, 4), palette.Slice(4, 4), palette.Slice(12, 4), 1, 2, 3);
            palette[11] = 255;
            palette[15] = 255;
        }
        else
        {
            Interpolate(palette.Slice(0, 4), palette.Slice(4, 4), palette.Slice(8, 4), 1, 1, 2);
            palette[11] = 255;
            palette[12] = 0;
            palette[13] = 0;
            palette[14] = 0;
            palette[15] = 0;
        }

        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int px = originX + x;
                int py = originY + y;
                if (px >= imageWidth || py >= imageHeight)
                    continue;

                int paletteIndex = (int)((indices >> (2 * (y * 4 + x))) & 0x3);
                int source = paletteIndex * 4;
                int target = checked((py * imageWidth + px) * 4);
                palette.Slice(source, 4).CopyTo(destination.Slice(target, 4));
            }
        }
    }

    private static void Decode565(ushort value, Span<byte> color)
    {
        int red = (value >> 11) & 0x1F;
        int green = (value >> 5) & 0x3F;
        int blue = value & 0x1F;
        color[0] = (byte)((red << 3) | (red >> 2));
        color[1] = (byte)((green << 2) | (green >> 4));
        color[2] = (byte)((blue << 3) | (blue >> 2));
        color[3] = 255;
    }

    private static void Interpolate(
        ReadOnlySpan<byte> first,
        ReadOnlySpan<byte> second,
        Span<byte> output,
        int firstWeight,
        int secondWeight,
        int divisor)
    {
        for (int channel = 0; channel < 3; channel++)
            output[channel] = (byte)((first[channel] * firstWeight + second[channel] * secondWeight) / divisor);
        output[3] = 255;
    }
}
