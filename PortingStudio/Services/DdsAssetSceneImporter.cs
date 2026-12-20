using System.Security.Cryptography;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record DdsAssetSceneImportResult(
    AssetScene Scene,
    TextureAsset Texture,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Preserves a bounded, single-surface DDS mip chain as a linear compressed
/// AssetScene texture. It does not decode pixels or infer unknown color/alpha
/// semantics. Unsupported signed BC variants, arrays, cubes and volume textures
/// are rejected rather than silently normalized.
/// </summary>
public sealed class DdsAssetSceneImporter
{
    private const long MaximumSourceFileBytes = 160L * 1024 * 1024;
    private const int MaximumMipLevels = 16;

    public DdsAssetSceneImportResult ImportToAssetScene(
        string ddsPath,
        string logicalArchivePath,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ddsPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalArchivePath);
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(ddsPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("DDS source was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "DDS AssetScene source");
        long sourceLength = new FileInfo(fullPath).Length;
        if (sourceLength is < 128 or > MaximumSourceFileBytes)
            throw new InvalidDataException($"DDS source must be between 128 bytes and {MaximumSourceFileBytes:N0} bytes.");

        byte[] sourceBytes = File.ReadAllBytes(fullPath);
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceBytes.LongLength != sourceLength)
            throw new IOException("DDS source length changed while it was being read.");
        string sourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();

        DdsTextureInspectionReport inspection = new DdsTextureInspector().Inspect(fullPath, cancellationToken);
        using (var sourceCheck = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                   64 * 1024, FileOptions.SequentialScan))
        {
            string hashAfterInspection = Convert.ToHexString(SHA256.HashData(sourceCheck)).ToLowerInvariant();
            if (!string.Equals(sourceHash, hashAfterInspection, StringComparison.Ordinal))
                throw new IOException("DDS source changed while its metadata and mip chain were being imported.");
        }
        if (inspection.ResourceDimension != "Texture2D" || inspection.Depth != 1 ||
            inspection.ArraySize != 1 || inspection.IsCubeMap)
            throw new NotSupportedException("Only one non-cubemap, non-array 2D DDS texture can be imported into the current AssetScene texture contract.");
        if (inspection.MipCount is < 1 or > MaximumMipLevels)
            throw new NotSupportedException($"DDS mip count must be between 1 and {MaximumMipLevels}.");

        TextureFormat format = MapTextureFormat(inspection.PixelFormat);
        ColorSpace colorSpace = MapColorSpace(inspection.PixelFormat);
        AlphaMode alphaMode = MapAlphaMode(inspection.PixelFormat, format);
        int dataOffset = inspection.HasDx10Header ? 148 : 128;
        if (sourceBytes.Length < dataOffset)
            throw new InvalidDataException("DDS source is shorter than its declared header.");

        var mips = new List<MipLevel>(inspection.MipCount);
        long expectedPayloadLength = 0;
        int mipWidth = inspection.Width;
        int mipHeight = inspection.Height;
        for (int level = 0; level < inspection.MipCount; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long length = TextureMath.MipBytes(format, mipWidth, mipHeight, 1);
            if (length <= 0)
                throw new InvalidDataException($"DDS mip {level} has an invalid or overflowing payload size.");
            mips.Add(new MipLevel(level, mipWidth, mipHeight, 1, expectedPayloadLength, length));
            expectedPayloadLength = checked(expectedPayloadLength + length);
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
        }

        long actualPayloadLength = sourceBytes.LongLength - dataOffset;
        if (actualPayloadLength != expectedPayloadLength)
            throw new InvalidDataException(
                $"DDS mip payload length mismatch: expected {expectedPayloadLength:N0} bytes from the declared format/mip chain, found {actualPayloadLength:N0} bytes after the header.");
        if (inspection.EstimatedPayloadBytes != expectedPayloadLength)
            throw new InvalidDataException(
                $"DDS inspector payload estimate ({inspection.EstimatedPayloadBytes:N0}) disagrees with AssetScene block sizing ({expectedPayloadLength:N0}).");

        byte[] payload = sourceBytes.AsSpan(dataOffset).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        string name = Path.GetFileNameWithoutExtension(fullPath);
        string textureId = AssetIds.Create("texture", logicalArchivePath, sourceHash);
        var warnings = inspection.Warnings.ToList();
        if (colorSpace == ColorSpace.Unknown)
            warnings.Add("DDS source does not declare an unambiguous linear/sRGB color space; AssetScene preserves ColorSpace.Unknown.");
        if (alphaMode == AlphaMode.Unknown)
            warnings.Add("DDS source does not declare an unambiguous alpha interpretation; AssetScene preserves AlphaMode.Unknown.");
        warnings.Add("Compressed DDS blocks are preserved byte-for-byte as a linear mip chain; no pixel decoding or PS4/Xenos tiling is performed.");

        var sourceRef = new SourceRef("dds:" + sourceHash[..16], logicalArchivePath, 0, sourceLength, sourceHash);
        var provenance = new Provenance
        {
            Source = sourceRef,
            GameProfileId = gameProfileId,
            Decoder = new DecoderInfo(nameof(DdsTextureInspector), "1", ConfidenceLevel.Hypothesis),
            Steps = new[]
            {
                new ConversionStep("dds-to-assetscene-texture",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["sourceFormat"] = inspection.PixelFormat,
                        ["mipCount"] = inspection.MipCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["payloadLayout"] = "linear-compressed-blocks",
                        ["pixelDecode"] = "not-performed"
                    }, "1", sourceHash, null)
            },
            Warnings = warnings.Select(message => new AssetWarning("DDS-ASSETSCENE", message)).ToArray()
        };

        var texture = new TextureAsset(
            textureId, name, provenance, SurfaceKind.Texture2D, format, colorSpace,
            alphaMode, MemoryLayout.Linear, inspection.Width, inspection.Height, 1, 1,
            mips.AsReadOnly(), payload);
        var scene = new AssetScene
        {
            Name = name,
            GameProfileId = gameProfileId,
            Textures = new[] { texture }
        };
        ValidationReport validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("Imported DDS AssetScene failed validation: " +
                string.Join("; ", validation.Findings.Where(item => item.Severity == Severity.Error)
                    .Select(item => $"{item.RuleId} at {item.Location}: {item.Message}")));

        return new DdsAssetSceneImportResult(scene, texture, warnings.AsReadOnly());
    }

    private static TextureFormat MapTextureFormat(string pixelFormat)
    {
        if (pixelFormat.Contains("SNORM", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Signed-normalized BC4/BC5 DDS variants are not representable without losing signedness in the current AssetScene texture format enum.");
        if (pixelFormat.Contains("BC1", StringComparison.OrdinalIgnoreCase)) return TextureFormat.Bc1;
        if (pixelFormat.Contains("BC2", StringComparison.OrdinalIgnoreCase)) return TextureFormat.Bc2;
        if (pixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase)) return TextureFormat.Bc3;
        if (pixelFormat.Contains("BC4", StringComparison.OrdinalIgnoreCase)) return TextureFormat.Bc4;
        if (pixelFormat.Contains("BC5", StringComparison.OrdinalIgnoreCase)) return TextureFormat.Bc5;
        if (pixelFormat.Contains("BC6H", StringComparison.OrdinalIgnoreCase)) return TextureFormat.Bc6h;
        if (pixelFormat.Contains("BC7", StringComparison.OrdinalIgnoreCase)) return TextureFormat.Bc7;
        throw new NotSupportedException($"DDS pixel format '{pixelFormat}' is not a supported compressed AssetScene format.");
    }

    private static ColorSpace MapColorSpace(string pixelFormat)
    {
        if (pixelFormat.Contains("TYPELESS", StringComparison.OrdinalIgnoreCase))
            return ColorSpace.Unknown;
        if (pixelFormat.Contains("_SRGB", StringComparison.OrdinalIgnoreCase))
            return ColorSpace.Srgb;
        if (pixelFormat.StartsWith("DXGI ", StringComparison.OrdinalIgnoreCase))
            return ColorSpace.Linear;
        return ColorSpace.Unknown;
    }

    private static AlphaMode MapAlphaMode(string pixelFormat, TextureFormat format)
    {
        if (pixelFormat.Contains("premultiplied", StringComparison.OrdinalIgnoreCase))
            return AlphaMode.Premultiplied;
        if (format is TextureFormat.Bc4 or TextureFormat.Bc5 or TextureFormat.Bc6h)
            return AlphaMode.None;
        return AlphaMode.Unknown;
    }
}
