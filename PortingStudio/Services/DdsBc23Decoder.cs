using System.Threading;
using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record DdsBc23DecodedTexture(
    string SourcePath,
    int Width,
    int Height,
    string SourceFormat,
    byte[] RgbaPixels,
    string Limitations);

/// <summary>
/// CPU decoder for conventional linear BC2/DXT3 and BC3/DXT5 top-mip surfaces.
/// Premultiplied-alpha legacy variants are decoded as stored; no unpremultiplication
/// or Xbox 360 Xenos tiling/endian conversion is performed.
/// </summary>
public sealed class DdsBc23Decoder
{
    private const long MaximumPixels = 64L * 1024 * 1024;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;

    public DdsBc23DecodedTexture DecodeTopMip(string ddsPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(ddsPath);
        string path = Path.GetFullPath(ddsPath);
        FileSystemPathSafety.RejectReparsePoints(path, "DDS texture");
        // Hold a read-only handle across inspection and decoding. On Windows,
        // FileShare.Read prevents a writer or replacement from changing the
        // source between the inspector's metadata pass and this pixel pass.
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (stream.Length > MaximumSourceBytes)
            throw new InvalidDataException("DDS source exceeds the 512 MiB decoder limit.");

        DdsTextureInspectionReport report = new DdsTextureInspector().Inspect(path, cancellationToken);
        bool isBc2 = report.PixelFormat.Contains("BC2", StringComparison.OrdinalIgnoreCase);
        bool isBc3 = report.PixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase);
        if (!report.IsBlockCompressed || (!isBc2 && !isBc3))
            throw new NotSupportedException("The BC2/BC3 decoder accepts only BC2/DXT3 or BC3/DXT5 DDS textures.");
        if (report.ArraySize != 1 || report.IsCubeMap || report.ResourceDimension == "Texture3D")
            throw new NotSupportedException("The BC2/BC3 decoder currently accepts only a single 2D texture surface.");

        long pixelCount = checked((long)report.Width * report.Height);
        if (pixelCount > MaximumPixels)
            throw new InvalidDataException("DDS dimensions exceed the 64-million-pixel decode limit.");

        int blocksWide = checked((report.Width + 3) / 4);
        int blocksHigh = checked((report.Height + 3) / 4);
        long requiredBytes = checked((long)blocksWide * blocksHigh * 16);
        long dataOffset = report.HasDx10Header ? 148 : 128;
        if (requiredBytes > stream.Length - dataOffset)
            throw new InvalidDataException("DDS does not contain a complete top-mip BC2/BC3 payload.");

        byte[] rgba = new byte[checked((int)(pixelCount * 4))];
        stream.Position = dataOffset;
        byte[] block = new byte[16];

        for (int blockY = 0; blockY < blocksHigh; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int blockX = 0; blockX < blocksWide; blockX++)
            {
                if ((blockX & 63) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                stream.ReadExactly(block);
                DecodeBlock(block, rgba, report.Width, report.Height,
                    blockX * 4, blockY * 4, isBc2);
            }
        }

        return new DdsBc23DecodedTexture(
            path, report.Width, report.Height, report.PixelFormat, rgba,
            "Decoded conventional linear BC2/BC3 top-mip blocks to CPU RGBA. Premultiplied legacy variants remain premultiplied. No Xenos tiling, swizzle, endian conversion, mip-tail or Xbox 360-native resource layout is performed.");
    }

    private static void DecodeBlock(
        ReadOnlySpan<byte> block,
        Span<byte> destination,
        int imageWidth,
        int imageHeight,
        int originX,
        int originY,
        bool isBc2)
    {
        Span<byte> alpha = stackalloc byte[16];
        if (isBc2)
        {
            ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(block[..8]);
            for (int i = 0; i < 16; i++)
                alpha[i] = (byte)(((alphaBits >> (i * 4)) & 0xF) * 17);
        }
        else
        {
            DecodeBc3Alpha(block[..8], alpha);
        }

        ReadOnlySpan<byte> colorBlock = block.Slice(8, 8);
        Span<byte> palette = stackalloc byte[16];
        Decode565(BinaryPrimitives.ReadUInt16LittleEndian(colorBlock[..2]), palette[..4]);
        Decode565(BinaryPrimitives.ReadUInt16LittleEndian(colorBlock.Slice(2, 2)), palette.Slice(4, 4));
        Interpolate(palette[..4], palette.Slice(4, 4), palette.Slice(8, 4), 2, 1, 3);
        Interpolate(palette[..4], palette.Slice(4, 4), palette.Slice(12, 4), 1, 2, 3);

        uint colorIndices = BinaryPrimitives.ReadUInt32LittleEndian(colorBlock.Slice(4, 4));
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int px = originX + x;
                int py = originY + y;
                if (px >= imageWidth || py >= imageHeight)
                    continue;

                int pixelIndex = y * 4 + x;
                int paletteIndex = (int)((colorIndices >> (pixelIndex * 2)) & 0x3);
                int source = paletteIndex * 4;
                int target = checked((py * imageWidth + px) * 4);
                palette.Slice(source, 3).CopyTo(destination.Slice(target, 3));
                destination[target + 3] = alpha[pixelIndex];
            }
        }
    }

    private static void DecodeBc3Alpha(ReadOnlySpan<byte> block, Span<byte> alpha)
    {
        byte a0 = block[0];
        byte a1 = block[1];
        Span<byte> palette = stackalloc byte[8];
        palette[0] = a0;
        palette[1] = a1;

        if (a0 > a1)
        {
            for (int i = 2; i < 8; i++)
                palette[i] = (byte)(((8 - i) * a0 + (i - 1) * a1) / 7);
        }
        else
        {
            for (int i = 2; i < 6; i++)
                palette[i] = (byte)(((6 - i) * a0 + (i - 1) * a1) / 5);
            palette[6] = 0;
            palette[7] = 255;
        }

        ulong indices = 0;
        for (int i = 0; i < 6; i++)
            indices |= (ulong)block[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++)
            alpha[i] = palette[(int)((indices >> (i * 3)) & 0x7)];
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
