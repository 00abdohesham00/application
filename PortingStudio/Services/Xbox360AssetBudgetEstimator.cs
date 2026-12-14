using PortingStudio.Models;

namespace PortingStudio.Services;

public sealed record Xbox360TextureBudgetInput(string Name, int Width, int Height, int MipCount = 1);
public sealed record Xbox360TextureBudgetItem(
    string Name,
    long EstimatedRgbaBytes,
    IReadOnlyList<long> MipBytes,
    bool ExceedsDimensionThreshold,
    int RecommendedWidth = 0,
    int RecommendedHeight = 0,
    int RecommendedMipCount = 0,
    long EstimatedRgbaBytesAtRecommendedSize = 0);
public sealed record Xbox360AssetBudgetReport(
    string ProfileName,
    long EstimatedMeshBufferBytes,
    long EstimatedTextureRgbaBytes,
    long EstimatedTotalBytes,
    long RecommendedTextureBudgetBytes,
    int VertexCount,
    int TriangleCount,
    IReadOnlyList<string> Warnings,
    string Limitation,
    IReadOnlyList<Xbox360TextureBudgetItem>? TextureBreakdown = null,
    long EstimatedTextureRgbaBytesAtRecommendedSizes = 0,
    long EstimatedPotentialTextureSavingsBytes = 0);

/// <summary>
/// Produces transparent planning estimates for a selected Xbox 360-oriented profile.
/// It is not a hardware allocator, native texture encoder, or compatibility certificate.
/// </summary>
public sealed class Xbox360AssetBudgetEstimator
{
    private const int MaximumTextures = 4_096;

    public Xbox360AssetBudgetReport Estimate(
        CompatibilityProfile profile,
        int vertexCount,
        int triangleCount,
        IEnumerable<Xbox360TextureBudgetInput> textures,
        int? largestModelTriangleCount = null,
        CancellationToken cancellationToken = default,
        int? largestModelVertexCount = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(textures);
        if (string.IsNullOrWhiteSpace(profile.Name) ||
            profile.RecommendedMaxTextureDimension <= 0 ||
            profile.RecommendedTextureMemoryBudgetBytes <= 0 ||
            profile.RecommendedMaxTrianglesPerModel <= 0)
            throw new InvalidDataException("The selected planning profile contains invalid name or budget thresholds.");
        if (vertexCount < 0 || triangleCount < 0 || largestModelTriangleCount < 0 || largestModelVertexCount < 0)
            throw new ArgumentOutOfRangeException(nameof(vertexCount), "Geometry counts cannot be negative.");

        // PSMB v2 stores position, normal, UV and tangent+handedness (48 bytes/vertex), plus 16-bit triangle indices.
        long meshBytes = checked(checked((long)vertexCount * 48) + checked((long)triangleCount * 3 * 2));
        long textureBytes = 0;
        var warnings = new List<string>();
        var textureBreakdown = new List<Xbox360TextureBudgetItem>();

        int thresholdTriangleCount = largestModelTriangleCount ?? triangleCount;
        int thresholdVertexCount = largestModelVertexCount ?? vertexCount;
        if (thresholdVertexCount > ushort.MaxValue)
            warnings.Add($"Largest mesh vertex count ({thresholdVertexCount:N0}) exceeds the 16-bit index addressable range and the PSMB v2 submesh limit of 65,535 vertices; partition the mesh into 16-bit-safe submeshes.");
        if (triangleCount > 0 && vertexCount < 3)
            warnings.Add("Triangle count is non-zero but fewer than three vertices were supplied; the geometry inventory is inconsistent.");
        if (thresholdTriangleCount > profile.RecommendedMaxTrianglesPerModel)
            warnings.Add($"Largest model triangle count ({thresholdTriangleCount:N0}) exceeds the profile planning threshold ({profile.RecommendedMaxTrianglesPerModel:N0}).");

        foreach (Xbox360TextureBudgetInput texture in textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (textureBreakdown.Count >= MaximumTextures)
                throw new InvalidDataException($"Texture budget input exceeds the {MaximumTextures:N0}-texture planning limit.");
            if (texture is null)
                throw new InvalidDataException("Texture budget input contains a null entry.");
            if (string.IsNullOrWhiteSpace(texture.Name) || texture.Name.Length > 4_096)
                throw new InvalidDataException("Texture budget input requires a non-empty name no longer than 4,096 characters.");
            if (texture.Width <= 0 || texture.Height <= 0 || texture.Width > 32768 || texture.Height > 32768)
                throw new InvalidDataException($"Texture '{texture.Name}' has invalid dimensions.");
            if (texture.MipCount < 1 || texture.MipCount > 32)
                throw new InvalidDataException($"Texture '{texture.Name}' has an invalid mip count.");
            int maximumMipCount = 1;
            for (int mipDimension = Math.Max(texture.Width, texture.Height);
                 mipDimension > 1;
                 mipDimension >>= 1)
                maximumMipCount++;
            if (texture.MipCount > maximumMipCount)
                throw new InvalidDataException(
                    $"Texture '{texture.Name}' requests {texture.MipCount} mip levels, but {texture.Width}x{texture.Height} can contain at most {maximumMipCount}.");

            bool exceedsDimension = texture.Width > profile.RecommendedMaxTextureDimension ||
                texture.Height > profile.RecommendedMaxTextureDimension;
            if (exceedsDimension)
                warnings.Add($"Texture '{texture.Name}' ({texture.Width}x{texture.Height}) exceeds the profile planning dimension ({profile.RecommendedMaxTextureDimension}).");

            int width = texture.Width;
            int height = texture.Height;
            long bytes = 0;
            var mipBytes = new List<long>(texture.MipCount);
            for (int mip = 0; mip < texture.MipCount; mip++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long mipSize = checked(checked((long)width * height) * 4);
                bytes = checked(bytes + mipSize);
                mipBytes.Add(mipSize);
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            }
            int recommendedWidth = texture.Width;
            int recommendedHeight = texture.Height;
            if (exceedsDimension)
            {
                double scale = (double)profile.RecommendedMaxTextureDimension /
                    Math.Max(texture.Width, texture.Height);
                recommendedWidth = Math.Max(1, (int)Math.Floor(texture.Width * scale));
                recommendedHeight = Math.Max(1, (int)Math.Floor(texture.Height * scale));
            }

            int recommendedMipCount = Math.Min(texture.MipCount, 1 +
                (int)Math.Floor(Math.Log2(Math.Max(recommendedWidth, recommendedHeight))));
            long recommendedBytes = 0;
            int recommendedMipWidth = recommendedWidth;
            int recommendedMipHeight = recommendedHeight;
            for (int mip = 0; mip < recommendedMipCount; mip++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                recommendedBytes = checked(recommendedBytes +
                    checked(checked((long)recommendedMipWidth * recommendedMipHeight) * 4));
                recommendedMipWidth = Math.Max(1, recommendedMipWidth / 2);
                recommendedMipHeight = Math.Max(1, recommendedMipHeight / 2);
            }

            textureBytes = checked(textureBytes + bytes);
            if (exceedsDimension)
                warnings.Add($"Texture '{texture.Name}' could be downscaled to approximately {recommendedWidth}x{recommendedHeight}; the estimated RGBA8 mip payload would be {recommendedBytes:N0} bytes instead of {bytes:N0} bytes. This is a planning suggestion, not a converted texture.");
            textureBreakdown.Add(new(
                texture.Name, bytes, mipBytes, exceedsDimension,
                recommendedWidth, recommendedHeight, recommendedMipCount, recommendedBytes));
        }

        if (textureBytes > profile.RecommendedTextureMemoryBudgetBytes)
            warnings.Add($"Estimated uncompressed RGBA texture memory ({textureBytes:N0} bytes) exceeds the profile planning budget ({profile.RecommendedTextureMemoryBudgetBytes:N0} bytes).");

        cancellationToken.ThrowIfCancellationRequested();
        long recommendedTextureBytes = textureBreakdown.Aggregate(
            0L, (sum, item) => checked(sum + item.EstimatedRgbaBytesAtRecommendedSize));
        long potentialTextureSavings = checked(textureBytes - recommendedTextureBytes);
        long total = checked(meshBytes + textureBytes);
        return new Xbox360AssetBudgetReport(
            profile.Name, meshBytes, textureBytes, total,
            profile.RecommendedTextureMemoryBudgetBytes, vertexCount, triangleCount, warnings,
            "Planning estimate only. Excludes engine/runtime overhead, alignment, tiling, swizzling, compression, residency, render targets, audio, code and other assets; profile values are not official Xbox 360 limits.",
            textureBreakdown, recommendedTextureBytes, potentialTextureSavings);
    }
}
