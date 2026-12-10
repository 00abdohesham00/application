namespace PortingStudio.Services;

public enum TextureStorageFormat
{
    Rgba8,
    Rgb8,
    Bc1,
    Bc2,
    Bc3,
    Bc4,
    Bc5
}

public sealed record TextureStorageEstimateInput(
    string Name,
    int Width,
    int Height,
    int MipCount,
    TextureStorageFormat Format);

public sealed record TextureMipStorageEstimate(
    int Level,
    int Width,
    int Height,
    long LinearPayloadBytes);

public sealed record TextureStorageEstimate(
    string Name,
    TextureStorageFormat Format,
    IReadOnlyList<TextureMipStorageEstimate> Mips,
    long TotalLinearPayloadBytes,
    string Limitation);

/// <summary>
/// Estimates conventional linear image/block payload sizes. This is deliberately
/// not an Xbox 360 Xenos allocation calculator: it excludes tiled addressing,
/// row/pitch alignment, endian transforms, packed mip tails and native headers.
/// </summary>
public sealed class TextureStorageEstimator
{
    public TextureStorageEstimate Estimate(TextureStorageEstimateInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new InvalidDataException("Texture estimate requires a name.");
        if (input.Width is < 1 or > 32768 || input.Height is < 1 or > 32768)
            throw new InvalidDataException("Texture dimensions must be between 1 and 32,768.");
        if (!Enum.IsDefined(input.Format))
            throw new InvalidDataException("Texture format is not supported by the storage estimator.");

        int maximumMipCount = 1;
        for (int w = input.Width, h = input.Height; w > 1 || h > 1; maximumMipCount++)
        {
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        if (input.MipCount < 1 || input.MipCount > maximumMipCount)
            throw new InvalidDataException($"Mip count must be between 1 and {maximumMipCount} for this texture.");

        (int blockWidth, int blockHeight, int bytesPerBlock) = input.Format switch
        {
            TextureStorageFormat.Rgba8 => (1, 1, 4),
            TextureStorageFormat.Rgb8 => (1, 1, 3),
            TextureStorageFormat.Bc1 or TextureStorageFormat.Bc4 => (4, 4, 8),
            TextureStorageFormat.Bc2 or TextureStorageFormat.Bc3 or TextureStorageFormat.Bc5 => (4, 4, 16),
            _ => throw new NotSupportedException($"Texture format {input.Format} is not supported.")
        };

        var mips = new List<TextureMipStorageEstimate>(input.MipCount);
        long total = 0;
        int width = input.Width;
        int height = input.Height;
        for (int level = 0; level < input.MipCount; level++)
        {
            long blocksWide = checked(((long)width + blockWidth - 1) / blockWidth);
            long blocksHigh = checked(((long)height + blockHeight - 1) / blockHeight);
            long bytes = checked(checked(blocksWide * blocksHigh) * bytesPerBlock);
            total = checked(total + bytes);
            mips.Add(new TextureMipStorageEstimate(level, width, height, bytes));
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }

        return new TextureStorageEstimate(
            input.Name,
            input.Format,
            mips,
            total,
            "Linear payload estimate only. Excludes Xenos tiling, pitch/alignment, endian conversion, packed mip tails, arrays/cubes/volumes, native headers and runtime allocation.");
    }
}
