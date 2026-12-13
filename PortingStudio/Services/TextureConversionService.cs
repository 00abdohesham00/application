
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
/// Converts PPM, supported DDS surfaces, PNG, BMP, JPEG and TIFF textures into common image formats.
/// Source files are never modified.
/// </summary>
public sealed class TextureConversionService
{
    private readonly PpmTextureInspector _inspector = new();
    private const long MaxSourceFileBytes = 512L * 1024 * 1024;
    private const long MaxDecodedPixels = 64L * 1024 * 1024;
    private const int MaxBatchSources = 4096;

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

        // Enumerate caller-provided selections cooperatively: a lazy or very large
        // sequence must not block cancellation before conversion even begins.
        var sources = new List<string>();
        using (IEnumerator<string> sourceEnumerator = sourceFiles.GetEnumerator())
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!sourceEnumerator.MoveNext())
                    break;
                if (sources.Count >= MaxBatchSources)
                    throw new InvalidDataException(
                        $"Texture conversion batches cannot exceed {MaxBatchSources:N0} source files.");
                sources.Add(sourceEnumerator.Current);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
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

                var sourceInfo = new FileInfo(fullSource);
                if (sourceInfo.Length > MaxSourceFileBytes)
                    throw new InvalidDataException($"Texture source exceeds the {MaxSourceFileBytes / (1024 * 1024)} MiB safety limit.");

                string sourceExtension = Path.GetExtension(fullSource).ToLowerInvariant();
                if (sourceExtension is not (".ppm" or ".dds" or ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff"))
                    throw new NotSupportedException("Supported source textures are PPM, selected linear DXGI R8/RG8/R16/RGB565/RGB5551/R10G10B10A2/RGBA8/BGRA8 and BC1/BC2/BC3/BC4/BC5 DDS, PNG, BMP, JPEG and TIFF.");

                BitmapSource bitmap = await Task.Run(
                    () => LoadSourceBitmap(fullSource, sourceExtension, cancellationToken),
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

                // Saving an image is not cancellable through WPF's encoder API. Observe a
                // cancellation requested during Save before treating the output as complete.
                cancellationToken.ThrowIfCancellationRequested();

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
            catch (OperationCanceledException)
            {
                // Cancellation is a batch-level control signal, not an ordinary failed
                // texture. Remove any incomplete output created by this iteration and
                // propagate cancellation so callers can stop the batch immediately.
                if (outputCreated && !string.IsNullOrWhiteSpace(target))
                {
                    try
                    {
                        if (File.Exists(target))
                            File.Delete(target);
                    }
                    catch
                    {
                        // Preserve the cancellation signal if cleanup itself fails.
                    }
                }

                throw;
            }
            catch (Exception ex) when (
                ex is IOException or
                FormatException or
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

    private BitmapSource LoadSourceBitmap(string path, string extension, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (extension == ".dds")
        {
            DdsTextureInspectionReport dds = new DdsTextureInspector().Inspect(path, cancellationToken);
            if (dds.ArraySize != 1 || dds.IsCubeMap || dds.ResourceDimension == "Texture3D")
                throw new NotSupportedException("DDS conversion currently supports only a single 2D texture surface.");
            if (dds.Width <= 0 || dds.Height <= 0 ||
                (long)dds.Width * dds.Height > MaxDecodedPixels)
                throw new InvalidDataException(
                    $"DDS dimensions exceed the supported decoded-pixel limit of {MaxDecodedPixels:N0} pixels.");
            byte[] rgba;
            int ddsWidth;
            int ddsHeight;
            if (dds.PixelFormat.StartsWith("DXGI R8", StringComparison.OrdinalIgnoreCase) ||
                dds.PixelFormat.StartsWith("DXGI R16", StringComparison.OrdinalIgnoreCase) ||
                dds.PixelFormat.StartsWith("DXGI B8G8R8A8", StringComparison.OrdinalIgnoreCase) ||
                dds.PixelFormat.StartsWith("DXGI R10G10B10A2", StringComparison.OrdinalIgnoreCase) ||
                dds.PixelFormat.StartsWith("DXGI B5G6R5", StringComparison.OrdinalIgnoreCase) ||
                dds.PixelFormat.StartsWith("DXGI B5G5R5A1", StringComparison.OrdinalIgnoreCase))
            {
                DdsLinearDecodedTexture decoded = new DdsLinearDecoder().DecodeTopMip(path, cancellationToken);
                rgba = decoded.RgbaPixels;
                ddsWidth = decoded.Width;
                ddsHeight = decoded.Height;
            }
            else if (dds.PixelFormat.Contains("BC1", StringComparison.OrdinalIgnoreCase))
            {
                DdsDecodedTexture decoded = new DdsBc1Decoder().DecodeTopMip(path, cancellationToken);
                rgba = decoded.RgbaPixels;
                ddsWidth = decoded.Width;
                ddsHeight = decoded.Height;
            }
            else if (dds.PixelFormat.Contains("BC2", StringComparison.OrdinalIgnoreCase) ||
                     dds.PixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase))
            {
                DdsBc23DecodedTexture decoded = new DdsBc23Decoder().DecodeTopMip(path, cancellationToken);
                rgba = decoded.RgbaPixels;
                ddsWidth = decoded.Width;
                ddsHeight = decoded.Height;
            }
            else if (dds.PixelFormat.Contains("BC4", StringComparison.OrdinalIgnoreCase) ||
                     dds.PixelFormat.Contains("BC5", StringComparison.OrdinalIgnoreCase))
            {
                DdsBc45DecodedTexture decoded = new DdsBc45Decoder().DecodeTopMip(path, cancellationToken);
                rgba = decoded.RgbaPixels;
                ddsWidth = decoded.Width;
                ddsHeight = decoded.Height;
            }
            else
            {
                throw new NotSupportedException("DDS image conversion currently supports BC1, BC2, BC3, BC4/BC5 UNORM or SNORM, and selected linear DXGI R8/RG8/RGB565/RGB5551/R10G10B10A2/RGBA8/BGRA8 formats for a single 2D surface. BC6H/BC7, floating-point DDS formats, arrays, cube maps, volumes, and Xbox 360 Xenos-native layouts are not supported by this decoder.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            long expectedRgbaBytes = checked((long)ddsWidth * ddsHeight * 4);
            if (ddsWidth <= 0 || ddsHeight <= 0 ||
                (long)ddsWidth * ddsHeight > MaxDecodedPixels ||
                rgba.LongLength != expectedRgbaBytes)
                throw new InvalidDataException("DDS decoder returned dimensions or pixel data outside the supported bounds.");

            // The decoders return a fresh RGBA buffer. Convert it in place for WPF's
            // BGRA pixel format instead of allocating a second full-size image buffer.
            for (int i = 0; i < rgba.Length; i += 4)
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);

            var ddsBitmap = BitmapSource.Create(
                ddsWidth, ddsHeight, 96, 96, PixelFormats.Bgra32, null,
                rgba, checked(ddsWidth * 4));
            ddsBitmap.Freeze();
            return ddsBitmap;
        }

        if (extension == ".ppm")
        {
            PpmInspectionReport ppm = _inspector.Inspect(path);
            cancellationToken.ThrowIfCancellationRequested();
            if (ppm.Width <= 0 || ppm.Height <= 0 ||
                (long)ppm.Width * ppm.Height > MaxDecodedPixels ||
                ppm.RgbPixels.LongLength != checked((long)ppm.Width * ppm.Height * 3))
                throw new InvalidDataException("PPM decoder returned dimensions or pixel data outside the supported bounds.");
            var ppmBitmap = BitmapSource.Create(
                ppm.Width, ppm.Height, 96, 96, PixelFormats.Rgb24, null,
                ppm.RgbPixels, checked(ppm.Width * 3));
            ppmBitmap.Freeze();
            return ppmBitmap;
        }

        // Inspect dimensions before asking WPF to fully decode pixel data. This
        // prevents decompression-bomb images from allocating unbounded buffers.
        using var metadataStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        BitmapDecoder metadataDecoder = BitmapDecoder.Create(
            metadataStream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.None);
        if (metadataDecoder.Frames.Count == 0)
            throw new InvalidDataException("Texture contains no decodable image frames.");

        BitmapFrame metadataFrame = metadataDecoder.Frames[0];
        int width = metadataFrame.PixelWidth;
        int height = metadataFrame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > MaxDecodedPixels)
            throw new InvalidDataException($"Texture dimensions exceed the supported decoded-pixel limit of {MaxDecodedPixels:N0} pixels.");

        cancellationToken.ThrowIfCancellationRequested();
        metadataStream.Position = 0;
        BitmapDecoder decoder = BitmapDecoder.Create(
            metadataStream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0)
            throw new InvalidDataException("Texture contains no decodable image frames.");

        BitmapSource bitmap = decoder.Frames[0];
        if (bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            throw new InvalidDataException("Texture dimensions changed during decoding.");
        bitmap.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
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
