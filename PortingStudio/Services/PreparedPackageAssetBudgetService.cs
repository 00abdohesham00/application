using System.Text.Json;
using PortingStudio.Models;

namespace PortingStudio.Services;

public sealed record PreparedPackageAssetBudgetReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    string PackageRootName,
    string ProfileName,
    int TextureCount,
    int SkippedTextureCount,
    Xbox360AssetBudgetReport Budget,
    IReadOnlyList<string> SkippedTextures,
    IReadOnlyList<string> Limitations);

public sealed record PreparedPackageAssetBudgetResult(
    string OutputPath,
    PreparedPackageAssetBudgetReport Report);

/// <summary>
/// Builds a bounded, reparse-point-safe, explicitly partial memory-planning report
/// from supported texture headers. It does not estimate native Xenos allocation.
/// </summary>
public sealed class PreparedPackageAssetBudgetService
{
    private const int MaximumTextureFiles = 4_096;
    private const int MaximumScannedEntries = 250_000;
    private static readonly HashSet<string> RasterExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".bmp", ".jpg", ".jpeg", ".tif", ".tiff", ".tga", ".webp"
    };

    private static string[] EnumerateTextureCandidates(string root, CancellationToken cancellationToken)
    {
        var pendingDirectories = new Stack<string>();
        var candidates = new List<string>();
        pendingDirectories.Push(root);
        int scannedEntries = 0;

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "Prepared package inventory directory");

            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                scannedEntries++;
                if (scannedEntries > MaximumScannedEntries)
                    throw new InvalidDataException(
                        $"Prepared package inventory exceeds the {MaximumScannedEntries:N0}-entry scan limit.");

                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(
                        $"Prepared package inventory refuses symbolic links or reparse points: {Path.GetRelativePath(root, entry)}");

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    string relativeDirectory = Path.GetRelativePath(root, entry);
                    if (!string.Equals(relativeDirectory, "Xbox360-Preparation",
                            StringComparison.OrdinalIgnoreCase) &&
                        !relativeDirectory.StartsWith(
                            "Xbox360-Preparation" + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase))
                        pendingDirectories.Push(entry);
                    continue;
                }

                string extension = Path.GetExtension(entry);
                if (extension.Equals(".dds", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase) ||
                    RasterExtensions.Contains(extension))
                {
                    candidates.Add(entry);
                    if (candidates.Count > MaximumTextureFiles)
                        throw new InvalidDataException(
                            $"Prepared package contains more than {MaximumTextureFiles:N0} texture candidates.");
                }
            }
        }

        return candidates.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public PreparedPackageAssetBudgetResult CreateAndWrite(
        string packageRoot,
        PreparedPackageMeshConversionResult meshConversion,
        CompatibilityProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentNullException.ThrowIfNull(meshConversion);
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        var candidates = EnumerateTextureCandidates(root, cancellationToken);
        if (candidates.Length > MaximumTextureFiles)
            throw new InvalidDataException($"Prepared package contains more than {MaximumTextureFiles:N0} texture candidates.");

        var inputs = new List<Xbox360TextureBudgetInput>();
        var skipped = new List<string>();
        var ddsInspector = new DdsTextureInspector();
        var ppmInspector = new PpmTextureInspector();
        var rasterInspector = new RasterTextureHeaderInspector();

        foreach (string path in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(path, "Prepared package texture");
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            string extension = Path.GetExtension(path);
            try
            {
                if (extension.Equals(".dds", StringComparison.OrdinalIgnoreCase))
                {
                    DdsTextureInspectionReport texture = ddsInspector.Inspect(path);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (texture.ResourceDimension is not ("Texture2D" or "Legacy") ||
                        texture.ArraySize != 1 || texture.IsCubeMap)
                    {
                        skipped.Add($"{relative}: {texture.ResourceDimension}, array, or cube resources are not included in the current 2D estimate.");
                        continue;
                    }

                    inputs.Add(new Xbox360TextureBudgetInput(
                        relative, texture.Width, texture.Height, texture.MipCount));
                }
                else if (extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase))
                {
                    var texture = ppmInspector.Inspect(path);
                    cancellationToken.ThrowIfCancellationRequested();
                    inputs.Add(new Xbox360TextureBudgetInput(relative, texture.Width, texture.Height));
                }
                else if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                         extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
                         extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                         extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                         extension.Equals(".tga", StringComparison.OrdinalIgnoreCase))
                {
                    RasterTextureHeader texture = rasterInspector.Inspect(path);
                    cancellationToken.ThrowIfCancellationRequested();
                    inputs.Add(new Xbox360TextureBudgetInput(relative, texture.Width, texture.Height));
                }
                else
                {
                    skipped.Add($"{relative}: {extension.ToUpperInvariant()} dimensions are not yet decoded by the budget inventory.");
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or OverflowException)
            {
                skipped.Add($"{relative}: inspection failed ({ex.Message})");
            }
        }

        int largestModelTriangleCount = meshConversion.Items.Count == 0
            ? 0
            : meshConversion.Items.Max(item => item.Triangles);
        int largestModelVertexCount = meshConversion.Items.Count == 0
            ? 0
            : meshConversion.Items.Max(item => item.Vertices);
        Xbox360AssetBudgetReport budget = new Xbox360AssetBudgetEstimator().Estimate(
            profile, meshConversion.TotalVertices, meshConversion.TotalTriangles, inputs,
            largestModelTriangleCount, cancellationToken, largestModelVertexCount);

        cancellationToken.ThrowIfCancellationRequested();
        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "AssetBudget");
        Directory.CreateDirectory(outputRoot);
        FileSystemPathSafety.RejectReparsePoints(outputRoot, "Asset budget output folder");
        string outputPath = Path.Combine(outputRoot, "asset-budget-report.json");
        if (File.Exists(outputPath))
            throw new IOException("Asset budget report already exists; use a fresh prepared package.");

        var report = new PreparedPackageAssetBudgetReport(
            "PortingStudio.PreparedPackageAssetBudget.v1",
            DateTimeOffset.UtcNow,
            new DirectoryInfo(root).Name,
            profile.Name,
            inputs.Count,
            skipped.Count,
            budget,
            skipped,
            [
                "DDS, PPM, PNG, BMP, JPEG, and supported uncompressed/RLE true-color or grayscale TGA dimensions are measured; TIFF, WebP, color-mapped TGA, and other unsupported formats are listed as skipped.",
                "DDS arrays, cube maps, and 3D textures are listed as skipped rather than flattened into an inaccurate 2D estimate.",
                "Texture memory is estimated as uncompressed RGBA8 mip payload, not source-format or native Xenos allocation.",
                budget.Limitation,
                "Mesh memory is an engine-neutral PSMB v2 buffer estimate; it is not a prediction of runtime GPU allocation."
            ]);

        string temporary = outputPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, outputPath, false);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }

        return new PreparedPackageAssetBudgetResult(outputPath, report);
    }
}
