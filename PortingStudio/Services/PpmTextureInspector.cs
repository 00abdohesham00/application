
using System;
using System.Globalization;
using System.IO;
using System.Text;
using PortingStudio.Models;

namespace PortingStudio.Services;

public sealed class PpmTextureInspector
{
    private const int MaximumDimension = 32768;
    private const long MaximumPixelCount = 25_000_000;
    private const long MaximumFileSize = 256L * 1024 * 1024;

    // RGB has 2^24 possible colors. One bit per color requires 2 MiB.
    private const int ColorBitsetSize = 1 << 21;

    public PpmInspectionReport Inspect(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);

        if (!string.Equals(
                Path.GetExtension(fullPath),
                ".ppm",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                "Only PPM files are supported by this inspector.");
        }

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                "PPM texture file was not found.",
                fullPath);
        }

        if (HasReparsePointInPath(fullPath))
        {
            throw new IOException(
                "Symbolic links and reparse-point paths cannot be inspected.");
        }

        byte[] fileBytes = ReadFileSafely(fullPath, cancellationToken);

        if (fileBytes.Length < 3)
        {
            throw new InvalidDataException(
                "The PPM file is too small to contain a valid header.");
        }

        string magic = Encoding.ASCII.GetString(
            fileBytes, 0, 2);

        return magic switch
        {
            "P3" => InspectAscii(fullPath, fileBytes, cancellationToken),
            "P6" => InspectBinary(fullPath, fileBytes, cancellationToken),
            _ => throw new InvalidDataException(
                $"Unsupported PPM encoding '{magic}'. Supported formats are P3 and P6.")
        };
    }

    private static byte[] ReadFileSafely(string filePath, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

        if (stream.Length < 3)
        {
            throw new InvalidDataException(
                "The PPM file is too small to contain a valid header.");
        }

        if (stream.Length > MaximumFileSize)
        {
            throw new InvalidDataException(
                $"PPM file exceeds the maximum supported size of " +
                $"{MaximumFileSize / (1024 * 1024)} MB.");
        }

        if (stream.Length > int.MaxValue)
        {
            throw new InvalidDataException(
                "PPM file is too large to inspect.");
        }

        byte[] data = new byte[(int)stream.Length];

        int totalRead = 0;

        while (totalRead < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(
                data,
                totalRead,
                data.Length - totalRead);

            if (read == 0)
            {
                throw new EndOfStreamException(
                    "The PPM file changed or ended unexpectedly while being read.");
            }

            totalRead += read;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return data;
    }

    private static PpmInspectionReport InspectAscii(
        string filePath,
        byte[] fileBytes,
        CancellationToken cancellationToken)
    {
        int position = 0;

        string magic = ReadHeaderToken(fileBytes, ref position);
        string widthToken = ReadHeaderToken(fileBytes, ref position);
        string heightToken = ReadHeaderToken(fileBytes, ref position);
        string maximumToken = ReadHeaderToken(fileBytes, ref position);

        if (magic != "P3")
        {
            throw new InvalidDataException(
                "The ASCII PPM magic identifier is invalid.");
        }

        int width = ParsePositiveInteger(widthToken, "width");
        int height = ParsePositiveInteger(heightToken, "height");
        int maxValue = ParseMaximumValue(maximumToken);

        ValidateDimensions(width, height);

        int sampleCount = checked(
            (int)(width * (long)height * 3));

        byte[] pixels = new byte[sampleCount];

        for (int i = 0; i < sampleCount; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadAsciiInteger(
                    fileBytes,
                    ref position,
                    out int value) ||
                value < 0 ||
                value > maxValue)
            {
                throw new InvalidDataException(
                    $"Invalid color value at pixel data position {i + 1}. " +
                    $"Values must be between 0 and {maxValue}.");
            }

            pixels[i] = ScaleToByte(value, maxValue);
        }

        SkipWhitespaceAndComments(fileBytes, ref position);

        if (position != fileBytes.Length)
        {
            throw new InvalidDataException(
                "The P3 PPM file contains unexpected data after its pixel values.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return CreateReport(
            filePath, width, height, maxValue, pixels, cancellationToken);
    }

    private static PpmInspectionReport InspectBinary(
        string filePath,
        byte[] fileBytes,
        CancellationToken cancellationToken)
    {
        int position = 0;

        string magic = ReadHeaderToken(fileBytes, ref position);
        string widthToken = ReadHeaderToken(fileBytes, ref position);
        string heightToken = ReadHeaderToken(fileBytes, ref position);
        string maximumToken = ReadHeaderToken(fileBytes, ref position);

        if (magic != "P6")
        {
            throw new InvalidDataException(
                "The binary PPM magic identifier is invalid.");
        }

        int width = ParsePositiveInteger(widthToken, "width");
        int height = ParsePositiveInteger(heightToken, "height");
        int maxValue = ParseMaximumValue(maximumToken);

        ValidateDimensions(width, height);

        int bytesPerSample = maxValue < 256 ? 1 : 2;

        int sampleCount = checked(
            (int)(width * (long)height * 3));

        int requiredBytes = checked(
            sampleCount * bytesPerSample);

        int availableBytes = fileBytes.Length - position;

        if (availableBytes != requiredBytes)
        {
            throw new InvalidDataException(
                $"Incorrect P6 pixel data length. Expected exactly " +
                $"{requiredBytes} bytes but found {availableBytes}.");
        }

        byte[] pixels = new byte[sampleCount];

        for (int i = 0; i < sampleCount; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            int value;

            if (bytesPerSample == 1)
            {
                value = fileBytes[position++];
            }
            else
            {
                // P6 samples above 255 use two-byte big-endian values.
                value = (fileBytes[position] << 8) |
                        fileBytes[position + 1];

                position += 2;
            }

            if (value > maxValue)
            {
                throw new InvalidDataException(
                    $"Pixel sample {i + 1} exceeds the declared maximum " +
                    $"color value of {maxValue}.");
            }

            pixels[i] = ScaleToByte(value, maxValue);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return CreateReport(
            filePath, width, height, maxValue, pixels, cancellationToken);
    }

    private static string ReadHeaderToken(
        byte[] data,
        ref int position)
    {
        SkipWhitespaceAndComments(data, ref position);

        int start = position;

        while (position < data.Length &&
               !IsWhitespace(data[position]) &&
               data[position] != (byte)'#')
        {
            if (data[position] > 127)
            {
                throw new InvalidDataException(
                    "The PPM header contains a non-ASCII character.");
            }

            position++;
        }

        if (position == start)
        {
            throw new InvalidDataException(
                "The PPM header contains a missing or invalid value.");
        }

        string token = Encoding.ASCII.GetString(
            data,
            start,
            position - start);

        // Consume the token separator. For CRLF, consume both bytes.
        if (position < data.Length &&
            IsWhitespace(data[position]))
        {
            byte separator = data[position++];

            if (separator == (byte)'\r' &&
                position < data.Length &&
                data[position] == (byte)'\n')
            {
                position++;
            }
        }

        return token;
    }

    private static bool TryReadAsciiInteger(
        byte[] data,
        ref int position,
        out int result)
    {
        result = 0;

        SkipWhitespaceAndComments(data, ref position);

        if (position >= data.Length)
            return false;

        int start = position;

        while (position < data.Length &&
               data[position] >= (byte)'0' &&
               data[position] <= (byte)'9')
        {
            int digit = data[position] - (byte)'0';

            if (result > (int.MaxValue - digit) / 10)
                return false;

            result = result * 10 + digit;
            position++;
        }

        if (position == start)
            return false;

        if (position < data.Length &&
            !IsWhitespace(data[position]) &&
            data[position] != (byte)'#')
        {
            return false;
        }

        return true;
    }

    private static void SkipWhitespaceAndComments(
        byte[] data,
        ref int position)
    {
        while (position < data.Length)
        {
            if (IsWhitespace(data[position]))
            {
                position++;
                continue;
            }

            if (data[position] == (byte)'#')
            {
                while (position < data.Length &&
                       data[position] != (byte)'\n' &&
                       data[position] != (byte)'\r')
                {
                    position++;
                }

                continue;
            }

            break;
        }
    }

    private static bool IsWhitespace(byte value)
    {
        return value is
            (byte)' ' or
            (byte)'\t' or
            (byte)'\r' or
            (byte)'\n' or
            (byte)'\f' or
            (byte)'\v';
    }

    private static int ParsePositiveInteger(
        string value,
        string fieldName)
    {
        if (!int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int result) ||
            result <= 0)
        {
            throw new InvalidDataException(
                $"The PPM {fieldName} is invalid.");
        }

        return result;
    }

    private static int ParseMaximumValue(string value)
    {
        if (!int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int maxValue) ||
            maxValue < 1 ||
            maxValue > 65535)
        {
            throw new InvalidDataException(
                "PPM maximum color value must be between 1 and 65535.");
        }

        return maxValue;
    }

    private static void ValidateDimensions(
        int width,
        int height)
    {
        if (width > MaximumDimension ||
            height > MaximumDimension ||
            width * (long)height > MaximumPixelCount)
        {
            throw new InvalidDataException(
                $"The texture dimensions {width} × {height} exceed " +
                "the safe inspection limits.");
        }
    }

    private static byte ScaleToByte(
        int value,
        int maxValue)
    {
        return (byte)(
            (value * 255L + maxValue / 2) / maxValue);
    }

    private static PpmInspectionReport CreateReport(
        string filePath,
        int width,
        int height,
        int maxValue,
        byte[] pixels,
        CancellationToken cancellationToken)
    {
        byte[] seenColors = new byte[ColorBitsetSize];
        int uniqueColors = 0;

        for (int i = 0; i < pixels.Length; i += 3)
        {
            if ((i & 12_287) == 0) cancellationToken.ThrowIfCancellationRequested();
            int color =
                (pixels[i] << 16) |
                (pixels[i + 1] << 8) |
                pixels[i + 2];

            int byteIndex = color >> 3;
            int bitMask = 1 << (color & 7);

            if ((seenColors[byteIndex] & bitMask) == 0)
            {
                seenColors[byteIndex] |= (byte)bitMask;
                uniqueColors++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new PpmInspectionReport
        {
            FilePath = filePath,
            Width = width,
            Height = height,
            MaxColorValue = maxValue,
            UniqueColors = uniqueColors,
            RgbPixels = pixels
        };
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);

        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;

        string relative = fullPath[root.Length..];

        string[] segments = relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries);

        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);

            if (File.Exists(current) || Directory.Exists(current))
            {
                if (IsReparsePoint(current))
                    return true;
            }
        }

        return false;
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
