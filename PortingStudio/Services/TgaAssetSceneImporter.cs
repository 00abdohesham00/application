using System.Security.Cryptography;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record TgaAssetSceneImportResult(
    AssetScene Scene,
    TextureAsset Texture,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Decodes supported TGA pixels into a typed BGRA8 AssetScene texture without
/// guessing source color-space or alpha semantics.
/// </summary>
public sealed class TgaAssetSceneImporter
{
    private const long MaximumSourceBytes = 512L * 1024 * 1024;

    public TgaAssetSceneImportResult ImportToAssetScene(
        string tgaPath,
        string logicalArchivePath,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tgaPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalArchivePath);
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(tgaPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("TGA source was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "TGA AssetScene source");

        byte[] sourceBytes;
        using (var source = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                   128 * 1024, FileOptions.SequentialScan))
        {
            if (source.Length is < 18 or > MaximumSourceBytes)
                throw new InvalidDataException($"TGA source must be between 18 bytes and {MaximumSourceBytes:N0} bytes.");
            sourceBytes = new byte[checked((int)source.Length)];
            source.ReadExactly(sourceBytes);
        }
        cancellationToken.ThrowIfCancellationRequested();
        string sourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();

        TgaTextureInspectionReport inspection = new TgaTextureInspector().Inspect(fullPath, cancellationToken);
        TgaDecodedTexture decoded = new TgaTextureDecoder().Decode(fullPath, cancellationToken);
        if (decoded.Width != inspection.Width || decoded.Height != inspection.Height)
            throw new InvalidDataException("TGA decoder dimensions disagree with structural inspection.");

        using (var sourceCheck = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                   128 * 1024, FileOptions.SequentialScan))
        {
            string currentHash = Convert.ToHexString(SHA256.HashData(sourceCheck)).ToLowerInvariant();
            if (!string.Equals(sourceHash, currentHash, StringComparison.Ordinal))
                throw new IOException("TGA source changed while it was being inspected and decoded.");
        }

        long expectedBytes = checked((long)decoded.Width * decoded.Height * 4);
        if (decoded.BgraPixels.LongLength != expectedBytes)
            throw new InvalidDataException("Decoded TGA pixel buffer length does not match its dimensions.");

        string name = Path.GetFileNameWithoutExtension(fullPath);
        string textureId = AssetIds.Create("texture", logicalArchivePath, sourceHash);
        var warnings = inspection.Warnings.ToList();
        warnings.Add("Decoded pixels are stored as BGRA8. Source color-space metadata is not interpreted; ColorSpace.Unknown is preserved.");
        warnings.Add("Alpha bytes are retained, but straight/premultiplied/cutout semantics are not inferred; AlphaMode.Unknown is preserved.");
        warnings.Add("Only the base image is imported; no mip chain is synthesized.");
        var provenance = new Provenance
        {
            Source = new SourceRef("tga:" + sourceHash[..16], logicalArchivePath, 0, sourceBytes.LongLength, sourceHash),
            GameProfileId = gameProfileId,
            Decoder = new DecoderInfo(nameof(TgaTextureDecoder), "1", ConfidenceLevel.Hypothesis),
            Steps = new[]
            {
                new ConversionStep("tga-to-assetscene-bgra8",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["sourceFormat"] = "TGA",
                        ["decodedFormat"] = "BGRA8",
                        ["width"] = decoded.Width.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["height"] = decoded.Height.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["mipGeneration"] = "not-performed",
                        ["colorSpaceInference"] = "not-performed",
                        ["alphaSemanticInference"] = "not-performed"
                    }, "1", sourceHash, null)
            },
            Warnings = warnings.Select(message => new AssetWarning("TGA-ASSETSCENE", message)).ToArray()
        };

        var texture = new TextureAsset(
            textureId, name, provenance, SurfaceKind.Texture2D, TextureFormat.Bgra8,
            ColorSpace.Unknown, AlphaMode.Unknown, MemoryLayout.Linear,
            decoded.Width, decoded.Height, 1, 1,
            new[] { new MipLevel(0, decoded.Width, decoded.Height, 1, 0, expectedBytes) },
            decoded.BgraPixels);
        var scene = new AssetScene
        {
            Name = name,
            GameProfileId = gameProfileId,
            Textures = new[] { texture }
        };
        ValidationReport validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException("Imported TGA AssetScene failed validation: " +
                string.Join("; ", validation.Findings.Where(item => item.Severity == Severity.Error)
                    .Select(item => $"{item.RuleId} at {item.Location}: {item.Message}")));

        return new TgaAssetSceneImportResult(scene, texture, warnings.AsReadOnly());
    }
}
