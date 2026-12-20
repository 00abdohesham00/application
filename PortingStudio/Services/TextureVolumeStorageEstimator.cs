namespace PortingStudio.Services;

public sealed record TextureVolumeStorageEstimateInput(
    string Name,
    int Width,
    int Height,
    int Depth,
    int MipCount,
    TextureStorageFormat Format);

public sealed record TextureVolumeMipStorageEstimate(
    int Level,
    int Width,
    int Height,
    int Depth,
    long LinearPayloadBytes);

public sealed record TextureVolumeStorageEstimate(
    string Name,
    TextureStorageFormat Format,
    IReadOnlyList<TextureVolumeMipStorageEstimate> Mips,
    long TotalLinearPayloadBytes,
    string Limitation);

/// <summary>
/// Estimates tightly packed linear payload sizes for conventional 3D texture
/// volumes. It is not an Xbox 360 Xenos allocation calculator and does not
/// model macro-tiling, pitch padding, endian transforms or packed mip tails.
/// </summary>
public sealed class TextureVolumeStorageEstimator
{
    private const int MaximumDimension = 8192;
    private const long MaximumPayloadBytes = 512L * 1024 * 1024;

    public TextureVolumeStorageEstimate Estimate(TextureVolumeStorageEstimateInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new InvalidDataException("Texture volume estimate requires a name.");
        if (input.Width is < 1 or > MaximumDimension ||
            input.Height is < 1 or > MaximumDimension ||
            input.Depth is < 1 or > MaximumDimension)
            throw new InvalidDataException(
                $"Texture volume dimensions must be between 1 and {MaximumDimension}.");
        if (!Enum.IsDefined(input.Format))
            throw new InvalidDataException("Texture volume format is not supported.");

        int maximumMipCount = 1;
        for (int width = input.Width, height = input.Height, depth = input.Depth;
             width > 1 || height > 1 || depth > 1;
             maximumMipCount++)
        {
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            depth = Math.Max(1, depth / 2);
        }
        if (input.MipCount < 1 || input.MipCount > maximumMipCount)
            throw new InvalidDataException(
                $"Mip count must be between 1 and {maximumMipCount} for this volume.");

        (int blockWidth, int blockHeight, int bytesPerBlock) = input.Format switch
        {
            TextureStorageFormat.Rgba8 => (1, 1, 4),
            TextureStorageFormat.Rgb8 => (1, 1, 3),
            TextureStorageFormat.Bc1 or TextureStorageFormat.Bc4 => (4, 4, 8),
            TextureStorageFormat.Bc2 or TextureStorageFormat.Bc3 or TextureStorageFormat.Bc5 => (4, 4, 16),
            _ => throw new NotSupportedException($"Texture format {input.Format} is not supported.")
        };

        var mips = new List<TextureVolumeMipStorageEstimate>(input.MipCount);
        long total = 0;
        int mipWidth = input.Width, mipHeight = input.Height, mipDepth = input.Depth;
        for (int level = 0; level < input.MipCount; level++)
        {
            long blocksWide = checked(((long)mipWidth + blockWidth - 1) / blockWidth);
            long blocksHigh = checked(((long)mipHeight + blockHeight - 1) / blockHeight);
            long bytes = checked(checked(blocksWide * blocksHigh) * mipDepth * bytesPerBlock);
            total = checked(total + bytes);
            if (total > MaximumPayloadBytes)
                throw new InvalidDataException(
                    "Texture volume linear payload exceeds the 512 MiB estimation safety limit.");
            mips.Add(new TextureVolumeMipStorageEstimate(
                level, mipWidth, mipHeight, mipDepth, bytes));
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
            mipDepth = Math.Max(1, mipDepth / 2);
        }

        return new TextureVolumeStorageEstimate(
            input.Name,
            input.Format,
            mips,
            total,
            "Linear 3D volume payload estimate only. Excludes Xenos 3D macro-tiling, pitch/alignment, endian conversion, packed mip tails, native headers, arrays/cubes and runtime allocation.");
    }
}
