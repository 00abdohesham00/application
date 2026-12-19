using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record TgaPngConversionReport(
    string SourceFile,
    string OutputFile,
    int Width,
    int Height,
    long OutputBytes,
    string OutputSha256,
    string SourceFormat,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Converts a supported TGA image to a verified RGBA PNG. The source is never
/// modified; output is staged beside the destination and never overwritten.
/// </summary>
public sealed class TgaPngConversionService
{
    public const long MaximumOutputBytes = 512L * 1024 * 1024;

    public TgaPngConversionReport Convert(
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(sourcePath);
        string destination = Path.GetFullPath(outputPath);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("TGA source and PNG destination must be different files.");
        if (!File.Exists(source))
            throw new FileNotFoundException("TGA source image was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "TGA conversion source");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("PNG destination already exists; conversion never overwrites files.");

        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("PNG destination must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "TGA conversion output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "TGA conversion output parent");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("PNG destination appeared while conversion was preparing.");

        TgaTextureInspectionReport inspection =
            new TgaTextureInspector().Inspect(source, cancellationToken);
        TgaDecodedTexture decoded = new TgaTextureDecoder().Decode(source, cancellationToken);
        long expectedBytes = checked((long)decoded.Width * decoded.Height * 4);
        if (decoded.BgraPixels.LongLength != expectedBytes)
            throw new InvalidDataException("TGA decoder returned a BGRA buffer with an unexpected length.");

        byte[] rgba = new byte[decoded.BgraPixels.Length];
        for (int offset = 0; offset < rgba.Length; offset += 4)
        {
            if ((offset & 0x3FFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            rgba[offset] = decoded.BgraPixels[offset + 2];
            rgba[offset + 1] = decoded.BgraPixels[offset + 1];
            rgba[offset + 2] = decoded.BgraPixels[offset];
            rgba[offset + 3] = decoded.BgraPixels[offset + 3];
        }

        string staging = Path.Combine(parent,
            "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.WriteThrough))
            {
                PngRgba32Writer.Write(output, decoded.Width, decoded.Height, rgba, cancellationToken);
                output.Flush(true);
            }

            long outputBytes = new FileInfo(staging).Length;
            if (outputBytes is <= 0 or > MaximumOutputBytes)
                throw new InvalidDataException("Converted PNG exceeds the supported output-size limit.");
            PngStructuralInspectionReport verification =
                new PngStructuralInspector().Inspect(staging, cancellationToken);
            if (verification.Width != decoded.Width || verification.Height != decoded.Height ||
                verification.Warnings.Count != 0)
                throw new InvalidDataException("Converted PNG failed structural read-back verification.");

            string hash;
            using (var input = new FileStream(staging, FileMode.Open, FileAccess.Read, FileShare.Read))
                hash = System.Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("PNG destination appeared while conversion was running.");
            File.Move(staging, destination);

            return new(source, destination, decoded.Width, decoded.Height,
                outputBytes, hash, inspection.PixelLayout, inspection.Warnings);
        }
        catch
        {
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch { /* Preserve the original conversion failure. */ }
            throw;
        }
    }
}
