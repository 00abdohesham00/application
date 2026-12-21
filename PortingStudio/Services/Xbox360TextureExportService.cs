namespace PortingStudio.Services;

/// <summary>
/// Connects verified Xenos 2D mip descriptors to standard DDS output.
/// The caller must supply trustworthy dimensions, pitches and endian metadata.
/// The resulting file contains linear DDS blocks, not an Xbox 360 XPR resource.
/// </summary>
public static class Xbox360TextureExportService
{
    public static void Export2DToDds(
        string outputPath,
        int width,
        int height,
        Xbox360DdsFormat format,
        IReadOnlyList<Xbox360TextureMip2D> tiledMips,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(tiledMips);
        cancellationToken.ThrowIfCancellationRequested();
        _ = Xbox360DdsWriter.ValidateNewOutputPath(outputPath);
        if (width is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(height));
        if (tiledMips.Count is < 1 or > Xbox360DdsWriter.MaximumMipLevels)
            throw new ArgumentOutOfRangeException(nameof(tiledMips));

        int bytesPerBlock = format switch
        {
            Xbox360DdsFormat.Bc1 or Xbox360DdsFormat.Bc4 => 8,
            Xbox360DdsFormat.Bc2 or Xbox360DdsFormat.Bc3 or Xbox360DdsFormat.Bc5 => 16,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        int maximumLevels = 1;
        int largestDimension = Math.Max(width, height);
        while (largestDimension > 1)
        {
            largestDimension >>= 1;
            maximumLevels++;
        }
        if (tiledMips.Count > maximumLevels)
            throw new InvalidDataException("Tiled mip count exceeds the supplied texture dimensions.");

        var descriptors = new Xbox360TextureMip2D[tiledMips.Count];
        int mipWidth = width;
        int mipHeight = height;
        for (int level = 0; level < descriptors.Length; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TextureMip2D mip = tiledMips[level]
                ?? throw new InvalidDataException($"Tiled mip descriptor {level} is null.");
            int expectedWidthBlocks = Math.Max(1, checked((mipWidth + 3) / 4));
            int expectedHeightBlocks = Math.Max(1, checked((mipHeight + 3) / 4));
            if (mip.WidthBlocks != expectedWidthBlocks ||
                mip.HeightBlocks != expectedHeightBlocks)
                throw new InvalidDataException(
                    $"Tiled mip {level} describes {mip.WidthBlocks}x{mip.HeightBlocks} blocks; expected {expectedWidthBlocks}x{expectedHeightBlocks} for {mipWidth}x{mipHeight} pixels.");
            if (mip.BytesPerBlock != bytesPerBlock)
                throw new InvalidDataException(
                    $"Tiled mip {level} uses {mip.BytesPerBlock}-byte blocks; {format} requires {bytesPerBlock}.");
            descriptors[level] = mip;
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
        }

        IReadOnlyList<byte[]> linearMips = Xbox360TextureUntiler.Untile2DMips(
            descriptors,
            maximumTotalOutputBytes: Xbox360DdsWriter.MaximumPayloadBytes,
            cancellationToken);
        var payloads = new ReadOnlyMemory<byte>[linearMips.Count];
        for (int i = 0; i < payloads.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            payloads[i] = linearMips[i];
        }

        Xbox360DdsWriter.WriteNew(
            outputPath, width, height, format, payloads, cancellationToken);
    }
}
