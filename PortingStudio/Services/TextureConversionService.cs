
using System;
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

        List<string> sources = sourceFiles.ToList();
        var results = new List<TextureConversionResult>();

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
                    () => DecodeSourceTexture(fullSource),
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
                results.Add(new TextureConversionResult(
                    fullSource,
                    target,
                    true,
                    "Converted and decoded successfully.",
                    bitmap.PixelWidth,
                    bitmap.PixelHeight,
                    baseBytes,
                    mipBytes,
                    "Read-back decode and dimensions verified; platform encoding remains unverified."));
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

    private BitmapSource DecodeSourceTexture(string sourcePath)
    {
        string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension == ".ppm")
        {
            PpmInspectionReport ppm = _inspector.Inspect(sourcePath);
            BitmapSource ppmBitmap = BitmapSource.Create(
                ppm.Width, ppm.Height, 96, 96, PixelFormats.Rgb24,
                null, ppm.RgbPixels, checked(ppm.Width * 3));
            ppmBitmap.Freeze();
            return ppmBitmap;
        }

        if (extension == ".tga")
            return DecodeTga(sourcePath);

        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff"))
            throw new NotSupportedException(
                "Supported source textures are PPM, PNG, JPEG, BMP, TIFF and uncompressed TGA (8-bit grayscale or 24/32-bit true color). DDS and compressed/RLE TGA require dedicated decoders.");

        var info = new FileInfo(sourcePath);
        if (info.Length <= 0 || info.Length > 256L * 1024 * 1024)
            throw new InvalidDataException("Raster texture must be between 1 byte and 256 MB.");

        try
        {
            BitmapSource decoded;
            using (var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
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
        catch (Exception ex) when (ex is NotSupportedException or FormatException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidDataException("Raster texture could not be decoded safely.", ex);
        }
    }

    private static BitmapSource DecodeTga(string sourcePath)
    {
        var info = new FileInfo(sourcePath);
        if (info.Length < 18 || info.Length > 256L * 1024 * 1024)
            throw new InvalidDataException("TGA texture must be between 18 bytes and 256 MB.");

        byte[] data = File.ReadAllBytes(sourcePath);
        int idLength = data[0];
        int colorMapType = data[1];
        int imageType = data[2];
        int width = data[12] | data[13] << 8;
        int height = data[14] | data[15] << 8;
        int bitsPerPixel = data[16];
        byte descriptor = data[17];

        if (colorMapType != 0)
            throw new NotSupportedException("Color-mapped TGA files are not supported.");
        if (imageType is not (2 or 3))
            throw new NotSupportedException("Only uncompressed true-color and grayscale TGA images are supported; RLE TGA is not supported.");
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 ||
            (long)width * height > 25_000_000)
            throw new InvalidDataException("TGA dimensions exceed the supported safety limits.");
        if ((imageType == 2 && bitsPerPixel is not (16 or 24 or 32)) ||
            (imageType == 3 && bitsPerPixel != 8))
            throw new NotSupportedException("TGA true-color input must be 16/24/32-bit and grayscale input must be 8-bit.");

        int bytesPerPixel = bitsPerPixel / 8;
        int alphaBits = descriptor & 0x0F;
        if ((descriptor & 0xC0) != 0)
            throw new NotSupportedException("Interleaved TGA scanline layouts are not supported.");
        if ((imageType == 3 && alphaBits != 0) ||
            (imageType == 2 && bitsPerPixel == 16 && alphaBits is not (0 or 1)) ||
            (imageType == 2 && bitsPerPixel == 24 && alphaBits != 0) ||
            (imageType == 2 && bitsPerPixel == 32 && alphaBits is not (0 or 8)))
            throw new InvalidDataException("TGA descriptor alpha-bit metadata does not match the pixel depth.");
        bool hasAlphaChannel = (bytesPerPixel == 2 && alphaBits == 1) || (bytesPerPixel == 4 && alphaBits == 8);
        int pixelStart = checked(18 + idLength);
        long requiredLength = checked((long)pixelStart + (long)width * height * bytesPerPixel);
        if (requiredLength > data.Length)
            throw new InvalidDataException("TGA pixel data is truncated.");

        byte[] bgra = new byte[checked(width * height * 4)];
        bool topOrigin = (descriptor & 0x20) != 0;
        bool rightOrigin = (descriptor & 0x10) != 0;
        int sourceOffset = pixelStart;

        for (int sourceY = 0; sourceY < height; sourceY++)
        {
            int targetY = topOrigin ? sourceY : height - 1 - sourceY;
            for (int sourceX = 0; sourceX < width; sourceX++)
            {
                int targetX = rightOrigin ? width - 1 - sourceX : sourceX;
                int targetOffset = checked((targetY * width + targetX) * 4);
                if (imageType == 3)
                {
                    byte gray = data[sourceOffset++];
                    bgra[targetOffset] = gray;
                    bgra[targetOffset + 1] = gray;
                    bgra[targetOffset + 2] = gray;
                    bgra[targetOffset + 3] = 255;
                }
                else if (bitsPerPixel == 16)
                {
                    ushort pixel = (ushort)(data[sourceOffset] | (data[sourceOffset + 1] << 8));
                    sourceOffset += 2;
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
                    bgra[targetOffset] = data[sourceOffset++];
                    bgra[targetOffset + 1] = data[sourceOffset++];
                    bgra[targetOffset + 2] = data[sourceOffset++];
                    byte sourceAlpha = bytesPerPixel == 4 ? data[sourceOffset++] : (byte)255;
                    bgra[targetOffset + 3] = hasAlphaChannel ? sourceAlpha : (byte)255;
                }
            }
        }

        BitmapSource bitmap = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, bgra, checked(width * 4));
        bitmap.Freeze();
        return bitmap;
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
