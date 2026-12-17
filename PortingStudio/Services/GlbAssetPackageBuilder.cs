using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbAssetPackageBuildResult(
    string SourcePath,
    string PackageDirectory,
    string MeshPath,
    string MaterialsDirectory,
    string MaterialsMtlPath,
    string MaterialsMtlReportPath,
    string PackageManifestPath,
    string SourceSha256,
    int MeshInstances,
    int Primitives,
    int Vertices,
    int Triangles,
    int Materials,
    int Images,
    long PackageBytes,
    int PackageFiles);

/// <summary>
/// Builds one transactional GLB interchange package containing a validated PSMB
/// geometry intermediate, extracted material/image data and a hash inventory.
/// The package is not an Xbox 360-native resource set or executable.
/// </summary>
public sealed class GlbAssetPackageBuilder
{
    public GlbAssetPackageBuildResult Build(
        string glbPath,
        string outputDirectory,
        MeshCoordinateTransform? transform = null,
        IndexedMeshExportOptions? meshOptions = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(glbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        string source = Path.GetFullPath(glbPath);
        string destination = Path.GetFullPath(outputDirectory);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("GLB asset package output already exists; choose a new folder.");
        FileSystemPathSafety.RejectReparsePoints(source, "GLB package source");
        FileSystemPathSafety.RejectReparsePoints(destination, "GLB package output");
        var sourceInfo = new FileInfo(source);
        if (!sourceInfo.Exists) throw new FileNotFoundException("GLB source was not found.", source);
        if (sourceInfo.Length is < 20 or > 512L * 1024 * 1024)
            throw new InvalidDataException("GLB source is outside the supported 20-byte to 512-MiB range.");

        string parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Package output parent directory could not be determined.");
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB package output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB package output parent");
        string staging = Path.Combine(parent, ".glb-package-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "GLB package staging directory");

        try
        {
            string sourceHash = HashFile(source, cancellationToken);
            long sourceLength = new FileInfo(source).Length;
            if (sourceLength != sourceInfo.Length)
                throw new IOException("GLB source length changed before package preparation began.");
            GlbToPsmbConversionResult geometry = new GlbToPsmbConversionService().Convert(
                source, Path.Combine(staging, "geometry.psmb"), transform, meshOptions, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            GlbMaterialTextureExtractionResult materials = new GlbMaterialTextureExtractor().Extract(
                source, Path.Combine(staging, "materials"), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            string sourceHashAfter = HashFile(source, cancellationToken);
            if (!string.Equals(sourceHash, sourceHashAfter, StringComparison.Ordinal) ||
                new FileInfo(source).Length != sourceLength)
                throw new IOException("GLB source changed while its asset package was being built.");

            var packageInfo = new
            {
                schemaVersion = 1,
                sourceFile = Path.GetFileName(source),
                sourceLengthBytes = sourceLength,
                sourceSha256 = sourceHash,
                geometry = new
                {
                    geometry.MeshExport.IsValid,
                    meshInstances = geometry.GeometryImport.MeshesImported,
                    primitives = geometry.GeometryImport.PrimitivesImported,
                    vertices = geometry.MeshExport.Export.VertexCount,
                    triangles = geometry.MeshExport.Export.TriangleCount,
                    output = "geometry.psmb",
                    audit = "geometry.psmb.json"
                },
                materials = new
                {
                    count = materials.MaterialsWritten,
                    imageCount = materials.Images.Count,
                    directory = "materials",
                    manifest = "materials/materials.json",
                    mtl = "materials/materials.mtl",
                    mtlReport = "materials/materials-mtl-report.json"
                },
                limitations = new[]
                {
                    "PSMB is an application-defined intermediate, not an Xbox 360-native mesh resource.",
                    "Extracted image files are copied, not pixel-decoded or transcoded.",
                    "PBR metadata is preserved for interchange; shader generation and Xenos texture packing are not performed.",
                    "PS4 encrypted package extraction, proprietary game-resource decoding, executable conversion and runtime validation are not performed."
                }
            };
            File.WriteAllText(
                Path.Combine(staging, "glb-package-info.json"),
                JsonSerializer.Serialize(packageInfo, new JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));

            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageManifest manifest = new PreparedPackageManifestService().Create(
                staging, Path.Combine(staging, "package-manifest.json"), source,
                "GLB geometry + PBR material/image interchange");
            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("GLB asset package output was created by another process during preparation.");
            Directory.Move(staging, destination);

            return new GlbAssetPackageBuildResult(
                source, destination,
                Path.Combine(destination, "geometry.psmb"),
                Path.Combine(destination, "materials"),
                Path.Combine(destination, "materials", "materials.mtl"),
                Path.Combine(destination, "materials", "materials-mtl-report.json"),
                Path.Combine(destination, "package-manifest.json"),
                sourceHash,
                geometry.GeometryImport.MeshesImported,
                geometry.GeometryImport.PrimitivesImported,
                geometry.MeshExport.Export.VertexCount,
                geometry.MeshExport.Export.TriangleCount,
                materials.MaterialsWritten,
                materials.Images.Count,
                manifest.TotalBytes,
                manifest.FileCount);
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch { /* Preserve the original package-build failure. */ }
            throw;
        }
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
