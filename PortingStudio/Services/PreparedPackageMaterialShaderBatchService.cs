using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageMaterialShaderItem(
    string SourceObjRelativePath,
    string MaterialLibraryRelativePath,
    string PsmbRelativePath,
    string OutputRelativePath,
    int MatchedSubmeshes,
    int Materials,
    int ShaderFiles,
    int BundledTextures,
    long BundledTextureBytes);

public sealed record PreparedPackageMaterialShaderBatchResult(
    string PackageRoot,
    string OutputRoot,
    int PackagesGenerated,
    IReadOnlyList<PreparedPackageMaterialShaderItem> Items,
    string? ReportPath);

public sealed record PreparedPackageMaterialShaderBatchReport(
    string Schema,
    DateTimeOffset GeneratedUtc,
    int MaterialLibrariesDiscovered,
    int PackagesGenerated,
    IReadOnlyList<PreparedPackageMaterialShaderItem> Items,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Connects prepared OBJ material-library references to their matching PSMB
/// intermediates and generates one verified shader-source package for each
/// library/model pair that actually binds at least one submesh.
/// </summary>
public sealed class PreparedPackageMaterialShaderBatchService
{
    private const string ReportName = "material-shader-batch-report.json";
    private const int MaximumPackages = 256;

    public Task<PreparedPackageMaterialShaderBatchResult> GenerateAsync(
        string packageRoot,
        PreparedPackageMeshConversionResult meshConversion,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Generate(packageRoot, meshConversion, cancellationToken), cancellationToken);

    private static PreparedPackageMaterialShaderBatchResult Generate(
        string packageRoot,
        PreparedPackageMeshConversionResult meshConversion,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentNullException.ThrowIfNull(meshConversion);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package material-shader root");
        string conversionRoot = Path.GetFullPath(meshConversion.PackageRoot);
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(root, conversionRoot, pathComparison))
            throw new InvalidDataException("Mesh-conversion results belong to a different prepared package.");

        PreparedPackageSemanticValidationResult semantic =
            new PreparedPackageSemanticValidator().Validate(root, cancellationToken);
        if (!semantic.IsValid)
            throw new InvalidDataException("Material-shader batch semantic validation failed: " +
                string.Join("; ", semantic.Issues.Take(64)));

        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "MaterialShaders");
        if (File.Exists(outputRoot) || Directory.Exists(outputRoot))
            throw new IOException("Prepared-package material-shader output already exists. Use a fresh package.");

        StringComparer pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var meshItems = meshConversion.Items.ToDictionary(
            item => item.SourceRelativePath.Replace('\\', '/'), pathComparer);
        string stagingRoot = Path.Combine(root,
            ".portingstudio-materialbatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        FileSystemPathSafety.RejectReparsePoints(stagingRoot, "Material-shader batch staging directory");

        try
        {
            var items = new List<PreparedPackageMaterialShaderItem>();
            foreach (PreparedPackageMaterialLibraryReference reference in
                     semantic.MaterialLibraries ?? Array.Empty<PreparedPackageMaterialLibraryReference>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!meshItems.TryGetValue(reference.ObjRelativePath, out PreparedPackageMeshConversionItem? meshItem))
                    throw new InvalidDataException(
                        $"Material library reference has no matching converted OBJ: {reference.ObjRelativePath}");

                string mtlPath = Path.GetFullPath(Path.Combine(root,
                    reference.MaterialLibraryRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                string psmbPath = Path.GetFullPath(Path.Combine(root,
                    meshItem.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                FileSystemPathSafety.RejectReparsePoints(mtlPath, "Material library source");
                FileSystemPathSafety.RejectReparsePoints(psmbPath, "Material pipeline PSMB source");
                if (!File.Exists(mtlPath) || !File.Exists(psmbPath))
                    throw new FileNotFoundException("A material library or its matching converted PSMB is missing.");

                MaterialConversionResult inspected =
                    new MtlMaterialConversionService().Inspect(mtlPath, root, cancellationToken);
                IReadOnlyList<ConvertedMaterialDescription> descriptions =
                    inspected.MaterialDescriptions
                    ?? throw new InvalidDataException("Material inspection returned no material descriptions.");
                var materialNames = new HashSet<string>(
                    descriptions.Select(material => material.Name), StringComparer.OrdinalIgnoreCase);
                IndexedMeshBufferDocument mesh =
                    new IndexedMeshBufferReader().Read(psmbPath, cancellationToken);
                int matchedSubmeshes = mesh.Submeshes.Count(
                    submesh => materialNames.Contains(submesh.MaterialName));
                if (matchedSubmeshes == 0)
                    continue;

                if (items.Count >= MaximumPackages)
                    throw new InvalidDataException(
                        $"Prepared package exceeds the {MaximumPackages} material-shader package limit.");

                string identity = reference.ObjRelativePath + "\n" + reference.MaterialLibraryRelativePath;
                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
                    .ToLowerInvariant()[..12];
                string packageName = SafeSegment(Path.GetFileNameWithoutExtension(reference.ObjRelativePath)) +
                    "__" + SafeSegment(Path.GetFileNameWithoutExtension(reference.MaterialLibraryRelativePath)) +
                    "__" + hash;
                string stagedPackage = Path.Combine(stagingRoot, packageName);
                Xbox360MaterialAssetPipelineResult generated =
                    new Xbox360MaterialAssetPipeline().GenerateAndWrite(
                        mtlPath, psmbPath, stagedPackage, root,
                        cancellationToken: cancellationToken);

                items.Add(new PreparedPackageMaterialShaderItem(
                    reference.ObjRelativePath,
                    reference.MaterialLibraryRelativePath,
                    meshItem.OutputRelativePath,
                    Path.Combine("Xbox360-Preparation", "MaterialShaders", packageName).Replace('\\', '/'),
                    matchedSubmeshes,
                    generated.Materials,
                    generated.ShaderFiles,
                    generated.BundledTextures,
                    generated.BundledTextureBytes));
            }

            if (items.Count == 0)
                return new PreparedPackageMaterialShaderBatchResult(root, outputRoot, 0, items, null);

            var report = new PreparedPackageMaterialShaderBatchReport(
                "PortingStudio.PreparedPackageMaterialShaderBatch.v1",
                DateTimeOffset.UtcNow,
                (semantic.MaterialLibraries ?? Array.Empty<PreparedPackageMaterialLibraryReference>())
                    .Select(reference => reference.MaterialLibraryRelativePath)
                    .Distinct(pathComparer).Count(),
                items.Count,
                items,
                [
                    "Shader outputs are Shader Model 3.0 HLSL source and binding metadata, not XDK-compiled GPU microcode.",
                    "Bundled source textures are preserved unchanged; Xenos tiling, endian conversion and native XPR/XG serialization remain separate stages.",
                    "Each output represents one OBJ/material-library pair; libraries with no matching submesh are intentionally skipped.",
                    "Generated lighting and PBR behavior are documented approximations and require target-renderer review."
                ]);
            string reportPath = Path.Combine(stagingRoot, ReportName);
            using (var stream = new FileStream(
                reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, report, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
                stream.Flush(true);
            }

            string outputParent = Path.GetDirectoryName(outputRoot)!;
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Material-shader output parent");
            Directory.CreateDirectory(outputParent);
            FileSystemPathSafety.RejectReparsePoints(outputParent, "Material-shader output parent");
            if (Directory.Exists(outputRoot) || File.Exists(outputRoot))
                throw new IOException("Material-shader batch output appeared during generation; refusing to overwrite it.");
            Directory.Move(stagingRoot, outputRoot);

            return new PreparedPackageMaterialShaderBatchResult(
                root, outputRoot, items.Count, items, Path.Combine(outputRoot, ReportName));
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingRoot))
                {
                    FileSystemPathSafety.RejectReparsePoints(
                        stagingRoot, "Material-shader batch staging cleanup");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    stagingRoot, "Material-shader batch staging cleanup");
                }
            }
            catch { }
        }
    }

    private static string SafeSegment(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length, 48));
        foreach (char ch in value)
        {
            if (builder.Length >= 48) break;
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
                builder.Append(ch);
            else if (builder.Length == 0 || builder[^1] != '_')
                builder.Append('_');
        }
        string result = builder.ToString().Trim('_');
        return result.Length == 0 ? "asset" : result;
    }
}
