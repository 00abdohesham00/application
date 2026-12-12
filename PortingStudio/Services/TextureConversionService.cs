
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Security;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PortingStudio.Models;

namespace PortingStudio.Services;

public sealed record TextureConversionResult(
    string Source,
    string Output,
    bool Success,
    string Message,
    int Width = 0,
    int Height = 0,
    long EstimatedRgbaBytes = 0,
    long EstimatedRgbaMipChainBytes = 0,
    string Validation = "Not validated");

/// <summary>
/// Converts PPM and WPF-supported raster textures into common image formats.
/// Source files are never modified.
/// </summary>
public sealed class TextureConversionService
{
    private const int MaximumBatchSources = 10_000;
    private readonly PpmTextureInspector _inspector = new();

    public async Task<IReadOnlyList<TextureConversionResult>> ConvertBatchAsync(
        IEnumerable<string> sourceFiles,
        string outputDirectory,
        string sourceRoot,
        string format,
        int? maximumDimension = null,
        int jpegQuality = 90,
        IProgress<(int Completed, int Total, string Current)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceFiles);
        cancellationToken.ThrowIfCancellationRequested();
        var sources = new List<string?>();
        foreach (string? source in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sources.Count >= MaximumBatchSources)
                throw new InvalidDataException(
                    $"Texture batch exceeds the {MaximumBatchSources:N0}-source limit.");
            sources.Add(source);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(format);

        string root = Path.GetFullPath(sourceRoot);
        string output = Path.GetFullPath(outputDirectory);

        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException(root);

        if (HasReparsePointInPath(root))
        {
            throw new InvalidOperationException(
                "The source project path cannot contain symbolic links or reparse points.");
        }

        if (maximumDimension is <= 0 or > 32768)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumDimension),
                "Maximum dimension must be between 1 and 32768.");
        }

        if (PathsOverlap(root, output))
        {
            throw new InvalidOperationException(
                "Choose an output folder completely separate from the source project.");
        }

        string extension = format.Trim().ToUpperInvariant() switch
        {
            "PNG" => ".png",
            "BMP" => ".bmp",
            "JPEG" or "JPG" => ".jpg",
            "TIFF" or "TIF" => ".tif",
            _ => throw new NotSupportedException(
                "Choose PNG, BMP, JPEG or TIFF.")
        };

        if (HasReparsePointInPath(output))
        {
            throw new InvalidOperationException(
                "The output path cannot contain symbolic links or reparse points.");
        }

        Directory.CreateDirectory(output);

        if (HasReparsePointInPath(output))
        {
            throw new InvalidOperationException(
                "The output path cannot contain symbolic links or reparse points.");
        }

        var results = new List<TextureConversionResult>(sources.Count);

        int completed = 0;

        foreach (string? source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string sourcePath = source ?? string.Empty;
            string fullSource = sourcePath;
            string target = string.Empty;
            bool outputCreated = false;

            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath))
                {
                    throw new ArgumentException(
                        "Source filename cannot be empty.");
                }

                fullSource = Path.GetFullPath(sourcePath);

                if (!File.Exists(fullSource))
                {
                    throw new FileNotFoundException(
                        "Source texture not found.",
                        fullSource);
                }

                if (!IsInside(root, fullSource))
                {
                    throw new InvalidOperationException(
                        "Texture source is outside the selected project directory.");
                }

                if (HasReparsePointInPath(fullSource))
                {
                    throw new InvalidOperationException(
                        "Symbolic-link texture sources are not accepted.");
                }

                BitmapSource bitmap = await Task.Run(
                    () => DecodeSourceTexture(fullSource, cancellationToken),
                    cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                if (maximumDimension.HasValue &&
                    Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) >
                    maximumDimension.Value)
                {
                    double scale = maximumDimension.Value /
                        (double)Math.Max(
                            bitmap.PixelWidth,
                            bitmap.PixelHeight);

                    var transformed = new TransformedBitmap(
                        bitmap,
                        new ScaleTransform(scale, scale));

                    transformed.Freeze();
                    bitmap = transformed;
                }

                BitmapEncoder encoder = extension switch
                {
                    ".png" => new PngBitmapEncoder(),
                    ".bmp" => new BmpBitmapEncoder(),
                    ".jpg" => new JpegBitmapEncoder
                    {
                        QualityLevel = Math.Clamp(jpegQuality, 1, 100)
                    },
                    ".tif" => new TiffBitmapEncoder(),
                    _ => throw new NotSupportedException(
                        "The selected image encoder is not supported.")
                };

                encoder.Frames.Add(BitmapFrame.Create(bitmap));

                cancellationToken.ThrowIfCancellationRequested();

                (target, FileStream outputStream) = CreateUniqueOutput(
                    output,
                    Path.GetFileNameWithoutExtension(fullSource),
                    extension);

                outputCreated = true;

                using (outputStream)
                {
                    encoder.Save(outputStream);
                }

                // Decode the emitted file again: a successful encoder call alone is not
                // sufficient evidence that the saved image can be read back.
                BitmapDecoder verificationDecoder;
                using (var verificationStream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    verificationDecoder = BitmapDecoder.Create(
                        verificationStream,
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    if (verificationDecoder.Frames.Count == 0 ||
                        verificationDecoder.Frames[0].PixelWidth != bitmap.PixelWidth ||
                        verificationDecoder.Frames[0].PixelHeight != bitmap.PixelHeight)
                        throw new InvalidDataException("Converted image failed dimension/read-back validation.");
                }

                long baseBytes = checked((long)bitmap.PixelWidth * bitmap.PixelHeight * 4);
                long mipBytes = EstimateRgbaMipChain(bitmap.PixelWidth, bitmap.PixelHeight);
                bool isDdsSource = Path.GetExtension(fullSource).Equals(".dds", StringComparison.OrdinalIgnoreCase);
                results.Add(new TextureConversionResult(
                    fullSource,
                    target,
                    true,
                    isDdsSource
                        ? "Converted the DDS base mip level; source mip levels were not carried into the raster output."
                        : "Converted and decoded successfully.",
                    bitmap.PixelWidth,
                    bitmap.PixelHeight,
                    baseBytes,
                    mipBytes,
                    isDdsSource
                        ? "Read-back decode and dimensions verified; only the base mip was emitted, and Xbox 360 tiling/swizzling remains unverified."
                        : "Read-back decode and dimensions verified; platform encoding remains unverified."));
            }
            catch (Exception ex) when (
                ex is IOException or
                UnauthorizedAccessException or
                InvalidDataException or
                NotSupportedException or
                ArgumentException or
                OverflowException or
                InvalidOperationException or
                SecurityException)
            {
                // Delete only an output file created by this conversion.
                if (outputCreated && !string.IsNullOrWhiteSpace(target))
                {
                    try
                    {
                        if (File.Exists(target))
                            File.Delete(target);
                    }
                    catch
                    {
                        // Preserve the original conversion error.
                    }
                }

                results.Add(new TextureConversionResult(
                    fullSource,
                    string.Empty,
                    false,
                    ex.Message));
            }

            completed++;

            progress?.Report((
                completed,
                sources.Count,
                Path.GetFileName(sourcePath) ?? string.Empty));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var log = new StringBuilder();

        log.AppendLine(
            $"Porting Studio texture conversion - {DateTimeOffset.Now:O}");

        log.AppendLine($"Format: {format}");
        log.AppendLine($"Source root: {root}");
        log.AppendLine($"Output folder: {output}");
        log.AppendLine($"Total: {results.Count}");
        log.AppendLine($"Successful: {results.Count(r => r.Success)}");
        log.AppendLine($"Failed: {results.Count(r => !r.Success)}");
        log.AppendLine();

        foreach (TextureConversionResult result in results)
        {
            log.AppendLine(
                $"{(result.Success ? "SUCCESS" : "FAILED")} | " +
                $"{result.Source} | {result.Output} | {result.Message} | " +
                $"{result.Width}x{result.Height} | RGBA base {result.EstimatedRgbaBytes} bytes | " +
                $"RGBA mip chain {result.EstimatedRgbaMipChainBytes} bytes | {result.Validation}");
        }

        await WriteLogAtomicallyAsync(
            output,
            log.ToString(),
            cancellationToken).ConfigureAwait(false);

        return results;
    }

    private BitmapSource DecodeSourceTexture(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension == ".ppm")
        {
            PpmInspectionReport ppm = _inspector.Inspect(sourcePath, cancellationToken);
            BitmapSource ppmBitmap = BitmapSource.Create(
                ppm.Width, ppm.Height, 96, 96, PixelFormats.Rgb24,
                null, ppm.RgbPixels, checked(ppm.Width * 3));
            ppmBitmap.Freeze();
            return ppmBitmap;
        }

        if (extension == ".tga")
            return DecodeTga(sourcePath, cancellationToken);

        if (extension == ".dds")
            return DecodeDds(sourcePath, cancellationToken);

        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff"))
            throw new NotSupportedException(
                "Supported source textures are PPM, PNG, JPEG, BMP, TIFF, uncompressed/RLE TGA, legacy DXT1-DXT5 and signed/unsigned BC5/ATI2 DDS, plus DX10 BC1/BC2/BC3/BC5. DDS arrays, cubemaps, volume textures, other DXGI formats and Xbox-specific swizzling are not supported.");

        try
        {
            BitmapSource decoded;
            using (var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length <= 0 || stream.Length > 256L * 1024 * 1024)
                    throw new InvalidDataException("Raster texture must be between 1 byte and 256 MB.");

                BitmapDecoder decoder = BitmapDecoder.Create(
                    stream,
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0)
                    throw new InvalidDataException("Raster texture contains no image frames.");
                if (decoder.Frames.Count > 1)
                    throw new NotSupportedException("Multi-frame raster textures are not supported yet; no frames were silently discarded. Export the intended frame or sequence explicitly.");
                decoded = decoder.Frames[0];
                decoded.Freeze();
            }

            if (decoded.PixelWidth <= 0 || decoded.PixelHeight <= 0 ||
                decoded.PixelWidth > 32768 || decoded.PixelHeight > 32768 ||
                (long)decoded.PixelWidth * decoded.PixelHeight > 25_000_000)
                throw new InvalidDataException("Raster texture dimensions exceed the supported safety limits.");

            var converted = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            return converted;
        }
        catch (InvalidDataException) { throw; }
        catch (NotSupportedException) { throw; }
        catch (Exception ex) when (ex is FormatException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidDataException("Raster texture could not be decoded safely.", ex);
        }
    }

    private static BitmapSource DecodeDds(string sourcePath, CancellationToken cancellationToken)
    {
        const int ddsHeaderBytes = 128;
        const uint ddsdDepth = 0x00800000;
        const uint ddsCapsComplex = 0x00000008;
        const uint ddsCapsMipMap = 0x00400000;
        const uint ddsCaps2CubeMapAndFaces = 0x0000FE00;
        const uint ddsCaps2Volume = 0x00200000;

        byte[] data;
        using (var sourceStream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (sourceStream.Length < ddsHeaderBytes || sourceStream.Length > 256L * 1024 * 1024)
                throw new InvalidDataException("DDS file must be between 128 bytes and 256 MB.");

            data = new byte[checked((int)sourceStream.Length)];
            ReadExactlyWithCancellation(sourceStream, data, cancellationToken);
        }
        if (!data.AsSpan(0, 4).SequenceEqual("DDS "u8))
            throw new InvalidDataException("DDS magic is invalid.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)) != 124 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(76, 4)) != 32)
            throw new InvalidDataException("DDS header or pixel-format structure size is invalid.");

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
        int height = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12, 4)));
        int width = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16, 4)));
        uint depth = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24, 4));
        uint mipCountValue = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28, 4));
        uint pixelFormatFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80, 4));
        uint fourCc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(84, 4));
        uint caps = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(108, 4));
        uint caps2 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(112, 4));

        if ((flags & 0x1007) != 0x1007 || (pixelFormatFlags & 0x4) == 0)
            throw new InvalidDataException("DDS is missing required dimensions or a FourCC compressed pixel format.");
        if ((caps & 0x00001000) == 0)
            throw new InvalidDataException("DDS texture capability flag is missing.");
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 ||
            (long)width * height > 25_000_000)
            throw new InvalidDataException("DDS dimensions exceed the supported safety limits.");
        if (fourCc == 0x584F4258) // XBOX
        {
            if (data.Length < ddsHeaderBytes + 36)
                throw new InvalidDataException("Xbox DDS extension header is truncated.");
            string xboxHeader = XboxDdsExtension.Describe(data.AsSpan(ddsHeaderBytes, XboxDdsExtension.Size));
            throw new NotSupportedException(
                $"Xbox-specific DDS header detected ({xboxHeader}). Its platform-specific tile mode and swizzled payload require a decoder matched to the target Xbox graphics platform and XDK/GDK generation; this converter will not treat it as linear DXT data.");
        }
        if ((caps2 & (ddsCaps2CubeMapAndFaces | ddsCaps2Volume)) != 0 ||
            (flags & ddsdDepth) != 0 || depth > 1)
            throw new NotSupportedException("DDS cubemaps and volume textures are not supported by the current 2D decoder.");

        int headerBytes = ddsHeaderBytes;
        string format;
        int blockBytes;
        if (fourCc == 0x30315844) // DX10
        {
            if (data.Length < ddsHeaderBytes + 20)
                throw new InvalidDataException("DDS DX10 extended header is truncated.");
            ReadOnlySpan<byte> dx10 = data.AsSpan(ddsHeaderBytes, 20);
            uint dxgiFormat = BinaryPrimitives.ReadUInt32LittleEndian(dx10[..4]);
            uint resourceDimension = BinaryPrimitives.ReadUInt32LittleEndian(dx10[4..8]);
            uint miscFlag = BinaryPrimitives.ReadUInt32LittleEndian(dx10[8..12]);
            uint arraySize = BinaryPrimitives.ReadUInt32LittleEndian(dx10[12..16]);
            uint miscFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(dx10[16..20]);
            if (resourceDimension != 3)
                throw new NotSupportedException("DDS DX10 resource dimension must be TEXTURE2D for the current decoder.");
            if (arraySize != 1)
                throw new NotSupportedException("DDS DX10 texture arrays are not supported by the current 2D decoder.");
            if ((miscFlag & ~0x4u) != 0)
                throw new InvalidDataException("DDS DX10 miscFlag contains reserved or unsupported bits.");
            if ((miscFlag & 0x4) != 0)
                throw new NotSupportedException("DDS DX10 cubemaps are not supported by the current 2D decoder.");
            if ((miscFlags2 & ~0x7u) != 0 || (miscFlags2 & 0x7u) > 4)
                throw new InvalidDataException("DDS DX10 alpha-mode metadata contains invalid or reserved bits.");

            (format, blockBytes) = dxgiFormat switch
            {
                71 or 72 => ("DXT1", 8),
                74 or 75 => ("DXT3", 16),
                77 or 78 => ("DXT5", 16),
                80 => ("BC4U", 8),
                81 => ("BC4S", 8),
                83 => ("ATI2", 16),
                84 => ("BC5S", 16),
                _ => throw new NotSupportedException(
                    $"DDS DX10 DXGI format {dxgiFormat} is not decoded; supported DX10 formats are BC1, BC2, BC3, BC4 and BC5.")
            };
            headerBytes += 20;
        }
        else
        {
            format = Encoding.ASCII.GetString(data, 84, 4);
            blockBytes = format switch
            {
                "DXT1" => 8,
                "DXT2" or "DXT3" or "DXT4" or "DXT5" or "ATI2" or "BC5U" or "BC5S" => 16,
                _ => throw new NotSupportedException($"DDS FourCC '{format}' is not supported; supported formats are DXT1-DXT5 and BC5/ATI2.")
            };
        }

        bool declaresMipCount = (flags & 0x00020000) != 0;
        if ((declaresMipCount && mipCountValue == 0) || (!declaresMipCount && mipCountValue > 1))
            throw new InvalidDataException("DDS mip-count field conflicts with its header flags.");
        uint mipCount = declaresMipCount ? mipCountValue : 1;
        int maximumMipCount = 1;
        for (int dimension = Math.Max(width, height); dimension > 1; dimension >>= 1)
            maximumMipCount++;
        if (mipCount < 1 || mipCount > maximumMipCount)
            throw new InvalidDataException("DDS mip count exceeds the dimensions' possible mip chain.");
        if (mipCount > 1 && ((caps & (ddsCapsComplex | ddsCapsMipMap)) != (ddsCapsComplex | ddsCapsMipMap)))
            throw new InvalidDataException("DDS mip chain is declared without the required complex/mipmap capability flags.");

        long requiredLength = headerBytes;
        int mipWidth = width;
        int mipHeight = height;
        for (uint level = 0; level < mipCount; level++)
        {
            long blocksWide = Math.Max(1, (mipWidth + 3L) / 4);
            long blocksHigh = Math.Max(1, (mipHeight + 3L) / 4);
            requiredLength = checked(requiredLength + blocksWide * blocksHigh * blockBytes);
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
        }

        if (requiredLength > data.Length)
            throw new InvalidDataException("DDS compressed mip payload is truncated.");

        byte[] bgra = new byte[checked(width * height * 4)];
        int blocksWideBase = (width + 3) / 4;
        int blocksHighBase = (height + 3) / 4;
        int sourceOffset = headerBytes;
        Span<byte> bc4Channel = stackalloc byte[16];
        Span<byte> bc5RedChannel = stackalloc byte[16];
        Span<byte> bc5GreenChannel = stackalloc byte[16];
        Span<byte> alphaPalette = stackalloc byte[8];
        var dxtPalette = new (byte R, byte G, byte B, byte A)[4];

        for (int blockY = 0; blockY < blocksHighBase; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int blockX = 0; blockX < blocksWideBase; blockX++)
            {
                if ((blockX & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (format is "BC4U" or "BC4S")
                {
                    DecodeBc4Channel(data.AsSpan(sourceOffset, 8), format == "BC4S", bc4Channel);
                    for (int pixelY = 0; pixelY < 4; pixelY++)
                    {
                        for (int pixelX = 0; pixelX < 4; pixelX++)
                        {
                            int x = blockX * 4 + pixelX;
                            int y = blockY * 4 + pixelY;
                            if (x >= width || y >= height)
                                continue;

                            byte value = bc4Channel[pixelY * 4 + pixelX];
                            int target = checked((y * width + x) * 4);
                            bgra[target] = value;
                            bgra[target + 1] = value;
                            bgra[target + 2] = value;
                            bgra[target + 3] = 255;
                        }
                    }

                    sourceOffset += blockBytes;
                    continue;
                }

                if (format is "ATI2" or "BC5U" or "BC5S")
                {
                    bool signedBc5 = format == "BC5S";
                    DecodeBc4Channel(data.AsSpan(sourceOffset, 8), signedBc5, bc5RedChannel);
                    DecodeBc4Channel(data.AsSpan(sourceOffset + 8, 8), signedBc5, bc5GreenChannel);

                    for (int pixelY = 0; pixelY < 4; pixelY++)
                    {
                        for (int pixelX = 0; pixelX < 4; pixelX++)
                        {
                            int x = blockX * 4 + pixelX;
                            int y = blockY * 4 + pixelY;
                            if (x >= width || y >= height)
                                continue;

                            int pixelIndex = pixelY * 4 + pixelX;
                            int target = checked((y * width + x) * 4);
                            bgra[target] = 0;
                            bgra[target + 1] = bc5GreenChannel[pixelIndex];
                            bgra[target + 2] = bc5RedChannel[pixelIndex];
                            bgra[target + 3] = 255;
                        }
                    }

                    sourceOffset += blockBytes;
                    continue;
                }

                int colorOffset = sourceOffset + (format == "DXT1" ? 0 : 8);
                ulong alphaBits = 0;
                alphaPalette.Clear();

                if (format is "DXT2" or "DXT3")
                {
                    alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(sourceOffset, 8));
                }
                else if (format is "DXT4" or "DXT5")
                {
                    byte alpha0 = data[sourceOffset];
                    byte alpha1 = data[sourceOffset + 1];
                    alphaPalette[0] = alpha0;
                    alphaPalette[1] = alpha1;

                    if (alpha0 > alpha1)
                    {
                        for (int i = 1; i <= 6; i++)
                            alphaPalette[i + 1] = (byte)(((7 - i) * alpha0 + i * alpha1) / 7);
                    }
                    else
                    {
                        for (int i = 1; i <= 4; i++)
                            alphaPalette[i + 1] = (byte)(((5 - i) * alpha0 + i * alpha1) / 5);
                        alphaPalette[6] = 0;
                        alphaPalette[7] = 255;
                    }

                    alphaBits = 0;
                    for (int i = 0; i < 6; i++)
                        alphaBits |= (ulong)data[sourceOffset + 2 + i] << (8 * i);
                }

                ushort color0 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(colorOffset, 2));
                ushort color1 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(colorOffset + 2, 2));
                uint colorIndices = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(colorOffset + 4, 4));

                dxtPalette[0] = Decode565(color0, 255);
                dxtPalette[1] = Decode565(color1, 255);
                bool fourColorMode = format != "DXT1" || color0 > color1;

                if (fourColorMode)
                {
                    dxtPalette[2] = InterpolateColor(dxtPalette[0], dxtPalette[1], 2, 1, 3);
                    dxtPalette[3] = InterpolateColor(dxtPalette[0], dxtPalette[1], 1, 2, 3);
                }
                else
                {
                    dxtPalette[2] = InterpolateColor(dxtPalette[0], dxtPalette[1], 1, 1, 2);
                    dxtPalette[3] = (0, 0, 0, 0);
                }

                for (int pixelY = 0; pixelY < 4; pixelY++)
                {
                    for (int pixelX = 0; pixelX < 4; pixelX++)
                    {
                        int x = blockX * 4 + pixelX;
                        int y = blockY * 4 + pixelY;
                        if (x >= width || y >= height)
                            continue;

                        int pixelIndex = pixelY * 4 + pixelX;
                        int colorIndex = (int)((colorIndices >> (pixelIndex * 2)) & 0x3);
                        var color = dxtPalette[colorIndex];
                        byte alpha = color.A;

                        if (format is "DXT2" or "DXT3")
                        {
                            alpha = (byte)(((alphaBits >> (pixelIndex * 4)) & 0xF) * 17);
                        }
                        else if (format is "DXT4" or "DXT5")
                        {
                            int alphaIndex = (int)((alphaBits >> (pixelIndex * 3)) & 0x7);
                            alpha = alphaPalette[alphaIndex];
                        }

                        if (format is "DXT2" or "DXT4")
                        {
                            // DXT2/DXT4 store premultiplied color channels.
                            color = alpha == 0
                                ? ((byte)0, (byte)0, (byte)0, color.A)
                                : (
                                    (byte)Math.Min(255, (color.R * 255 + alpha / 2) / alpha),
                                    (byte)Math.Min(255, (color.G * 255 + alpha / 2) / alpha),
                                    (byte)Math.Min(255, (color.B * 255 + alpha / 2) / alpha),
                                    color.A);
                        }

                        int target = checked((y * width + x) * 4);
                        bgra[target] = color.B;
                        bgra[target + 1] = color.G;
                        bgra[target + 2] = color.R;
                        bgra[target + 3] = alpha;
                    }
                }

                sourceOffset += blockBytes;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        BitmapSource bitmap = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, bgra, checked(width * 4));
        bitmap.Freeze();
        return bitmap;

        static void DecodeBc4Channel(ReadOnlySpan<byte> block, bool signed, Span<byte> decoded)
        {
            int endpoint0 = signed ? (sbyte)block[0] : block[0];
            int endpoint1 = signed ? (sbyte)block[1] : block[1];
            if (signed)
            {
                endpoint0 = Math.Max(-127, endpoint0);
                endpoint1 = Math.Max(-127, endpoint1);
            }

            Span<int> palette = stackalloc int[8];
            palette[0] = endpoint0;
            palette[1] = endpoint1;
            if (endpoint0 > endpoint1)
            {
                for (int i = 1; i <= 6; i++)
                    palette[i + 1] = ((7 - i) * endpoint0 + i * endpoint1) / 7;
            }
            else
            {
                for (int i = 1; i <= 4; i++)
                    palette[i + 1] = ((5 - i) * endpoint0 + i * endpoint1) / 5;
                palette[6] = signed ? -127 : 0;
                palette[7] = signed ? 127 : 255;
            }

            ulong indices = 0;
            for (int i = 0; i < 6; i++)
                indices |= (ulong)block[2 + i] << (8 * i);

            for (int pixel = 0; pixel < 16; pixel++)
            {
                int paletteIndex = (int)((indices >> (pixel * 3)) & 0x7);
                int value = palette[paletteIndex];
                decoded[pixel] = signed
                    ? (byte)Math.Clamp((int)Math.Round((value + 127) * 255.0 / 254.0, MidpointRounding.AwayFromZero), 0, 255)
                    : (byte)value;
            }

        }

        static (byte R, byte G, byte B, byte A) Decode565(ushort value, byte alpha)
        {
            int red = (value >> 11) & 0x1F;
            int green = (value >> 5) & 0x3F;
            int blue = value & 0x1F;
            return (
                (byte)((red << 3) | (red >> 2)),
                (byte)((green << 2) | (green >> 4)),
                (byte)((blue << 3) | (blue >> 2)),
                alpha);
        }

        static (byte R, byte G, byte B, byte A) InterpolateColor(
            (byte R, byte G, byte B, byte A) first,
            (byte R, byte G, byte B, byte A) second,
            int firstWeight,
            int secondWeight,
            int divisor) =>
            (
                (byte)((first.R * firstWeight + second.R * secondWeight) / divisor),
                (byte)((first.G * firstWeight + second.G * secondWeight) / divisor),
                (byte)((first.B * firstWeight + second.B * secondWeight) / divisor),
                255);
    }

    private static BitmapSource DecodeTga(string sourcePath, CancellationToken cancellationToken)
    {
        byte[] data;
        using (var sourceStream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (sourceStream.Length < 18 || sourceStream.Length > 256L * 1024 * 1024)
                throw new InvalidDataException("TGA texture must be between 18 bytes and 256 MB.");

            data = new byte[checked((int)sourceStream.Length)];
            sourceStream.ReadExactly(data);
        }
        int idLength = data[0];
        int colorMapType = data[1];
        int imageType = data[2];
        int width = data[12] | data[13] << 8;
        int height = data[14] | data[15] << 8;
        int bitsPerPixel = data[16];
        byte descriptor = data[17];

        if (colorMapType != 0)
            throw new NotSupportedException("Color-mapped TGA files are not supported.");
        if (imageType is not (2 or 3 or 10 or 11))
            throw new NotSupportedException("TGA image type must be uncompressed or RLE true-color/grayscale.");
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 ||
            (long)width * height > 25_000_000)
            throw new InvalidDataException("TGA dimensions exceed the supported safety limits.");
        bool trueColor = imageType is 2 or 10;
        bool grayscale = imageType is 3 or 11;
        bool rle = imageType is 10 or 11;
        if ((trueColor && bitsPerPixel is not (16 or 24 or 32)) ||
            (grayscale && bitsPerPixel is not (8 or 16)))
            throw new NotSupportedException("TGA true-color input must be 16/24/32-bit and grayscale input must be 8-bit grayscale or 16-bit grayscale-alpha.");

        int bytesPerPixel = bitsPerPixel / 8;
        int alphaBits = descriptor & 0x0F;
        if ((descriptor & 0xC0) != 0)
            throw new NotSupportedException("Interleaved TGA scanline layouts are not supported.");
        if ((grayscale && ((bitsPerPixel == 8 && alphaBits != 0) || (bitsPerPixel == 16 && alphaBits != 8))) ||
            (trueColor && bitsPerPixel == 16 && alphaBits is not (0 or 1)) ||
            (trueColor && bitsPerPixel == 24 && alphaBits != 0) ||
            (trueColor && bitsPerPixel == 32 && alphaBits is not (0 or 8)))
            throw new InvalidDataException("TGA descriptor alpha-bit metadata does not match the pixel depth.");
        bool hasAlphaChannel =
            (trueColor && ((bytesPerPixel == 2 && alphaBits == 1) || (bytesPerPixel == 4 && alphaBits == 8))) ||
            (grayscale && bitsPerPixel == 16 && alphaBits == 8);
        int pixelStart = checked(18 + idLength);
        int totalPixels = checked(width * height);
        byte[] bgra = new byte[checked(totalPixels * 4)];
        bool topOrigin = (descriptor & 0x20) != 0;
        bool rightOrigin = (descriptor & 0x10) != 0;
        int sourceOffset = pixelStart;

        void WritePixel(int pixelIndex, int pixelOffset)
        {
            int sourceY = pixelIndex / width;
            int sourceX = pixelIndex % width;
            int targetY = topOrigin ? sourceY : height - 1 - sourceY;
            int targetX = rightOrigin ? width - 1 - sourceX : sourceX;
            int targetOffset = checked((targetY * width + targetX) * 4);

            if (grayscale)
            {
                byte gray = data[pixelOffset];
                bgra[targetOffset] = gray;
                bgra[targetOffset + 1] = gray;
                bgra[targetOffset + 2] = gray;
                bgra[targetOffset + 3] = hasAlphaChannel ? data[pixelOffset + 1] : (byte)255;
            }
            else if (bitsPerPixel == 16)
            {
                ushort pixel = (ushort)(data[pixelOffset] | (data[pixelOffset + 1] << 8));
                byte blue5 = (byte)(pixel & 0x1F);
                byte green5 = (byte)((pixel >> 5) & 0x1F);
                byte red5 = (byte)((pixel >> 10) & 0x1F);
                bgra[targetOffset] = (byte)((blue5 << 3) | (blue5 >> 2));
                bgra[targetOffset + 1] = (byte)((green5 << 3) | (green5 >> 2));
                bgra[targetOffset + 2] = (byte)((red5 << 3) | (red5 >> 2));
                bgra[targetOffset + 3] = hasAlphaChannel && (pixel & 0x8000) == 0
                    ? (byte)0
                    : (byte)255;
            }
            else
            {
                bgra[targetOffset] = data[pixelOffset];
                bgra[targetOffset + 1] = data[pixelOffset + 1];
                bgra[targetOffset + 2] = data[pixelOffset + 2];
                byte sourceAlpha = bytesPerPixel == 4 ? data[pixelOffset + 3] : (byte)255;
                bgra[targetOffset + 3] = hasAlphaChannel ? sourceAlpha : (byte)255;
            }
        }

        if (!rle)
        {
            long requiredLength = checked((long)pixelStart + (long)totalPixels * bytesPerPixel);
            if (requiredLength > data.Length)
                throw new InvalidDataException("TGA pixel data is truncated.");

            for (int pixelIndex = 0; pixelIndex < totalPixels; pixelIndex++)
            {
                if ((pixelIndex & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                WritePixel(pixelIndex, sourceOffset);
                sourceOffset += bytesPerPixel;
            }
        }
        else
        {
            int decodedPixels = 0;
            while (decodedPixels < totalPixels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sourceOffset >= data.Length)
                    throw new InvalidDataException("TGA RLE packet header is truncated.");

                byte packetHeader = data[sourceOffset++];
                int packetPixels = (packetHeader & 0x7F) + 1;
                if (packetPixels > totalPixels - decodedPixels)
                    throw new InvalidDataException("TGA RLE packet expands beyond the declared image dimensions.");

                if ((packetHeader & 0x80) != 0)
                {
                    if (sourceOffset > data.Length - bytesPerPixel)
                        throw new InvalidDataException("TGA RLE run-packet pixel is truncated.");

                    for (int i = 0; i < packetPixels; i++)
                        WritePixel(decodedPixels++, sourceOffset);
                    sourceOffset += bytesPerPixel;
                }
                else
                {
                    long packetEnd = checked((long)sourceOffset + (long)packetPixels * bytesPerPixel);
                    if (packetEnd > data.Length)
                        throw new InvalidDataException("TGA RLE raw-packet pixel data is truncated.");

                    for (int i = 0; i < packetPixels; i++)
                    {
                        WritePixel(decodedPixels++, sourceOffset);
                        sourceOffset += bytesPerPixel;
                    }
                }
            }
        }

        BitmapSource bitmap = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, bgra, checked(width * 4));
        bitmap.Freeze();
        return bitmap;
    }

    private static void ReadExactlyWithCancellation(
        Stream source,
        byte[] destination,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(destination, offset,
                Math.Min(128 * 1024, destination.Length - offset));
            if (read == 0)
                throw new EndOfStreamException("Texture file ended unexpectedly while being read.");
            offset += read;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static long EstimateRgbaMipChain(int width, int height)
    {
        long total = 0;
        int w = width, h = height;
        while (true)
        {
            total = checked(total + (long)w * h * 4);
            if (w == 1 && h == 1) break;
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        return total;
    }

    private static (string Path, FileStream Stream) CreateUniqueOutput(
        string directory,
        string name,
        string extension)
    {
        for (int i = 0; i < 10000; i++)
        {
            string fileName = i == 0
                ? name + extension
                : $"{name}_{i}{extension}";

            string candidate = Path.Combine(directory, fileName);

            try
            {
                var stream = new FileStream(
                    candidate,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None);

                return (candidate, stream);
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // Another file or conversion already claimed this name.
                // Try the next unique name.
            }
        }

        throw new IOException(
            "Could not create a unique output filename.");
    }

    private static async Task WriteLogAtomicallyAsync(
        string outputDirectory,
        string content,
        CancellationToken cancellationToken)
    {
        string logPath = Path.Combine(
            outputDirectory,
            "texture-conversion.log");

        if (HasReparsePointInPath(logPath))
        {
            throw new IOException(
                "The conversion log path cannot be a symbolic link or reparse point.");
        }

        string temporaryPath = Path.Combine(
            outputDirectory,
            $".texture-conversion-{Guid.NewGuid():N}.tmp");

        try
        {
            await File.WriteAllTextAsync(
                temporaryPath,
                content,
                new UTF8Encoding(false),
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            if (HasReparsePointInPath(logPath))
            {
                throw new IOException(
                    "The conversion log path cannot be a symbolic link or reparse point.");
            }

            File.Move(
                temporaryPath,
                logPath,
                overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Do not hide the original log-writing error.
            }
        }
    }

    private static bool PathsOverlap(string first, string second)
    {
        return IsInside(first, second) ||
               IsInside(second, first);
    }

    private static bool IsInside(string parent, string candidate)
    {
        string relative = Path.GetRelativePath(parent, candidate);

        return relative == "." ||
               (!Path.IsPathRooted(relative) &&
                relative != ".." &&
                !relative.StartsWith(
                    ".." + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal) &&
                !relative.StartsWith(
                    ".." + Path.AltDirectorySeparatorChar,
                    StringComparison.Ordinal));
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);

        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;

        if (PathExists(current) && IsReparsePoint(current))
            return true;

        string relative = fullPath[root.Length..];

        string[] segments = relative.Split(
            new[]
            {
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar
            },
            StringSplitOptions.RemoveEmptyEntries);

        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);

            if (PathExists(current) && IsReparsePoint(current))
                return true;
        }

        return false;
    }

    private static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            // Treat inaccessible paths as unsafe.
            return true;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) &
                    FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }
}
