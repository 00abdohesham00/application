using PortingStudio.Models;

namespace PortingStudio.Services;

public sealed record Xbox360TextureBudgetInput(string Name, int Width, int Height, int MipCount = 1);
public sealed record Xbox360AssetBudgetReport(
    string ProfileName,
    long EstimatedMeshBufferBytes,
    long EstimatedTextureRgbaBytes,
    long EstimatedTotalBytes,
    long RecommendedTextureBudgetBytes,
    int VertexCount,
    int TriangleCount,
    IReadOnlyList<string> Warnings,
    string Limitation);

/// <summary>
/// Produces transparent planning estimates for a selected Xbox 360-oriented profile.
/// It is not a hardware allocator, native texture encoder, or compatibility certificate.
/// </summary>
public sealed class Xbox360AssetBudgetEstimator
{
    public Xbox360AssetBudgetReport Estimate(
        CompatibilityProfile profile,
        int vertexCount,
        int triangleCount,
        IEnumerable<Xbox360TextureBudgetInput> textures)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(textures);
        if (vertexCount < 0 || triangleCount < 0)
            throw new ArgumentOutOfRangeException(nameof(vertexCount), "Geometry counts cannot be negative.");

        // PSMB v2 stores position, normal, UV and tangent+handedness (48 bytes/vertex), plus 16-bit triangle indices.
        long meshBytes = checked(checked((long)vertexCount * 48) + checked((long)triangleCount * 3 * 2));
        long textureBytes = 0;
        var warnings = new List<string>();

        if (triangleCount > profile.RecommendedMaxTrianglesPerModel)
            warnings.Add($"Triangle count ({triangleCount:N0}) exceeds the profile planning threshold ({profile.RecommendedMaxTrianglesPerModel:N0}).");

        foreach (Xbox360TextureBudgetInput texture in textures)
        {
            if (string.IsNullOrWhiteSpace(texture.Name))
                throw new InvalidDataException("Texture budget input requires a name.");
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
            if (texture.Width > profile.RecommendedMaxTextureDimension || texture.Height > profile.RecommendedMaxTextureDimension)
                warnings.Add($"Texture '{texture.Name}' ({texture.Width}x{texture.Height}) exceeds the profile planning dimension ({profile.RecommendedMaxTextureDimension}).");

            int width = texture.Width;
            int height = texture.Height;
            long bytes = 0;
            for (int mip = 0; mip < texture.MipCount; mip++)
            {
                bytes = checked(bytes + checked((long)width * height * 4));
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            }
            textureBytes = checked(textureBytes + bytes);
        }

        if (textureBytes > profile.RecommendedTextureMemoryBudgetBytes)
            warnings.Add($"Estimated uncompressed RGBA texture memory ({textureBytes:N0} bytes) exceeds the profile planning budget ({profile.RecommendedTextureMemoryBudgetBytes:N0} bytes).");

        long total = checked(meshBytes + textureBytes);
        return new Xbox360AssetBudgetReport(
            profile.Name, meshBytes, textureBytes, total,
            profile.RecommendedTextureMemoryBudgetBytes, vertexCount, triangleCount, warnings,
            "Planning estimate only. Excludes engine/runtime overhead, alignment, tiling, swizzling, compression, residency, render targets, audio, code and other assets; profile values are not official Xbox 360 limits.");
    }
}
