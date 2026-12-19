using System.Threading;
using System.Buffers.Binary;

namespace PortingStudio.Services;

public sealed record DdsBc45DecodedTexture(
    string SourcePath, int Width, int Height, string SourceFormat, byte[] RgbaPixels, string Limitations);

/// <summary>Decodes conventional linear BC4/BC5 top-mip DDS surfaces. This does not untile or endian-convert Xenos resources.</summary>
public sealed class DdsBc45Decoder
{
    private const long MaximumPixels = 64L * 1024 * 1024;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;

    public DdsBc45DecodedTexture DecodeTopMip(string ddsPath, CancellationToken cancellationToken = default)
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
        if (!info.Exists) throw new FileNotFoundException("DDS texture not found.", path);
        if (info.Length > MaximumSourceBytes) throw new InvalidDataException("DDS source exceeds the 512 MiB decoder limit.");
        DdsTextureInspectionReport report = new DdsTextureInspector().Inspect(path, cancellationToken);
        bool isBc4 = report.PixelFormat.Contains("BC4", StringComparison.OrdinalIgnoreCase);
        bool isBc5 = report.PixelFormat.Contains("BC5", StringComparison.OrdinalIgnoreCase);
        if (!report.IsBlockCompressed || (!isBc4 && !isBc5))
            throw new NotSupportedException("The BC4/BC5 decoder accepts only BC4 or BC5 DDS textures.");
        if (report.PixelFormat.Contains("TYPELESS", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException(
                "Typeless BC4/BC5 DDS data requires an explicit concrete UNORM or SNORM view format before decoding.");
        bool isSigned = report.PixelFormat.Contains("SNORM", StringComparison.OrdinalIgnoreCase);
        if (report.ArraySize != 1 || report.IsCubeMap || report.ResourceDimension == "Texture3D")
            throw new NotSupportedException("The BC4/BC5 decoder currently accepts only a single 2D texture surface.");
        long pixels = checked((long)report.Width * report.Height);
        if (pixels > MaximumPixels) throw new InvalidDataException("DDS dimensions exceed the 64-million-pixel decode limit.");
        int blocksWide = checked((report.Width + 3) / 4);
        int blocksHigh = checked((report.Height + 3) / 4);
        int bytesPerBlock = isBc4 ? 8 : 16;
        long required = checked((long)blocksWide * blocksHigh * bytesPerBlock);
        long dataOffset = report.HasDx10Header ? 148 : 128;
        if (required > info.Length - dataOffset) throw new InvalidDataException("DDS does not contain a complete top-mip BC4/BC5 payload.");

        byte[] rgba = new byte[checked((int)(pixels * 4))];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        stream.Position = dataOffset;
        byte[] block = new byte[bytesPerBlock];
        Span<byte> red = stackalloc byte[16];
        Span<byte> green = stackalloc byte[16];
        for (int by = 0; by < blocksHigh; by++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int bx = 0; bx < blocksWide; bx++)
            {
                if ((bx & 63) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                stream.ReadExactly(block);
            DecodeChannel(block.AsSpan(0, 8), red, isSigned);
            if (isBc5) DecodeChannel(block.AsSpan(8, 8), green, isSigned);
            for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                int px = bx * 4 + x, py = by * 4 + y;
                if (px >= report.Width || py >= report.Height) continue;
                int pixel = y * 4 + x;
                int target = checked((py * report.Width + px) * 4);
                rgba[target] = red[pixel];
                rgba[target + 1] = isBc5 ? green[pixel] : red[pixel];
                rgba[target + 2] = isBc5 ? (byte)255 : red[pixel];
                rgba[target + 3] = 255;
            }
            }
        }
        return new DdsBc45DecodedTexture(path, report.Width, report.Height, report.PixelFormat, rgba,
            "Decoded conventional linear BC4/BC5 top-mip data to CPU RGBA. BC4 is displayed as grayscale; BC5 is displayed as red/green channels with blue=255. No Xenos tiling, swizzle, endian conversion or native resource layout is performed.");
    }

    private static void DecodeChannel(ReadOnlySpan<byte> block, Span<byte> output, bool signed)
    {
        ulong indices = 0;
        for (int i = 0; i < 6; i++) indices |= (ulong)block[2 + i] << (8 * i);
        if (!signed)
        {
            byte a0 = block[0], a1 = block[1];
            Span<byte> palette = stackalloc byte[8];
            palette[0] = a0; palette[1] = a1;
            if (a0 > a1)
            {
                for (int i = 2; i < 8; i++) palette[i] = (byte)(((8 - i) * a0 + (i - 1) * a1) / 7);
            }
            else
            {
                for (int i = 2; i < 6; i++) palette[i] = (byte)(((6 - i) * a0 + (i - 1) * a1) / 5);
                palette[6] = 0; palette[7] = 255;
            }
            for (int i = 0; i < 16; i++) output[i] = palette[(int)((indices >> (i * 3)) & 7)];
            return;
        }

        int s0 = Math.Max(-127, (int)(sbyte)block[0]);
        int s1 = Math.Max(-127, (int)(sbyte)block[1]);
        Span<int> signedPalette = stackalloc int[8];
        signedPalette[0] = s0; signedPalette[1] = s1;
        if (s0 > s1)
        {
            for (int i = 2; i < 8; i++) signedPalette[i] = ((8 - i) * s0 + (i - 1) * s1) / 7;
        }
        else
        {
            for (int i = 2; i < 6; i++) signedPalette[i] = ((6 - i) * s0 + (i - 1) * s1) / 5;
            signedPalette[6] = -127; signedPalette[7] = 127;
        }
        for (int i = 0; i < 16; i++)
        {
            int value = signedPalette[(int)((indices >> (i * 3)) & 7)];
            output[i] = (byte)(((value + 127) * 255 + 127) / 254);
        }
    }
}