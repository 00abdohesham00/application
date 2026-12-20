using System.Buffers.Binary;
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
    int PackageFiles,
    string? SkeletalInterchangePath = null,
    string? SkeletalPalettePartitionPath = null,
    int SkeletalJoints = 0,
    int SkeletalAnimationClips = 0,
    int SkeletalAnimationTracks = 0,
    int SkeletalAnimationKeyframes = 0,
    string? SemanticValidationReportPath = null,
    int SkeletalInterchangesValidated = 0,
    int SkeletalPalettePartitionsValidated = 0,
    string? SkinnedVertexStreamDirectory = null,
    int SkinnedVertexStreamBatches = 0,
    long SkinnedVertexStreamPayloadBytes = 0,
    int SkinnedVertexStreamPackagesValidated = 0,
    string? StaticVertexStreamDirectory = null,
    int StaticVertexStreamPackagesValidated = 0,
    long StaticVertexStreamPayloadBytes = 0);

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

            const string staticVertexStreamRelativePath = "vertex-streams";
            Xbox360VertexStreamPackageResult staticVertexStreams =
                new Xbox360VertexStreamPackageWriter().Write(
                    Path.Combine(staging, "geometry.psmb"),
                    Path.Combine(staging, staticVertexStreamRelativePath),
                    cancellationToken);
            if (!staticVertexStreams.Verification.IsValid)
                throw new InvalidDataException(
                    "GLB static vertex-stream package failed read-back verification: " +
                    string.Join("; ", staticVertexStreams.Verification.Issues.Take(32)));
            long staticVertexStreamPayloadBytes = staticVertexStreams.Manifest.Submeshes.Sum(submesh =>
                checked(submesh.VertexPayload.SizeBytes + submesh.IndexPayload.SizeBytes));

            MeshCoordinateTransform effectiveTransform = transform ?? new MeshCoordinateTransform();
            GlbSkeletalImportResult? skeletal = null;
            string? skeletalInterchangeRelativePath = null;
            string? skeletalPaletteRelativePath = null;
            string? skeletalMaterialBindingsRelativePath = null;
            string? skinnedVertexStreamRelativePath = null;
            Xbox360SkinnedVertexStreamPackageResult? skinnedStreams = null;
            if (ContainsSkinnedMeshNode(source, cancellationToken))
            {
                skeletal = new GlbSkeletalInterchangeImporter().Import(source, cancellationToken);
                var skeletalTransform = new MeshCoordinateTransform(
                    effectiveTransform.Scale,
                    effectiveTransform.FlipX,
                    effectiveTransform.FlipY,
                    effectiveTransform.FlipZ,
                    FlipTextureV: false);
                CoordinateSystemConversionResult convertedSkeletal =
                    new CoordinateSystemConversionService().Convert(
                        skeletal.Mesh, skeletalTransform, skeletal.Animation, cancellationToken);
                SkeletalMeshValidationReport convertedMeshReport =
                    new SkeletalMeshDataValidator().Validate(convertedSkeletal.Mesh);
                SkeletalAnimationValidationReport? convertedAnimationReport =
                    convertedSkeletal.Animation is null
                        ? null
                        : new SkeletalAnimationDataValidator().Validate(
                            convertedSkeletal.Animation, convertedSkeletal.Mesh.Joints.Count);
                skeletal = skeletal with
                {
                    Mesh = convertedSkeletal.Mesh,
                    Validation = convertedMeshReport,
                    Animation = convertedSkeletal.Animation,
                    AnimationValidation = convertedAnimationReport,
                    Warnings = skeletal.Warnings.Concat(convertedSkeletal.Warnings).ToArray()
                };
                string skeletalDirectory = Path.Combine(staging, "skeletal");
                Directory.CreateDirectory(skeletalDirectory);
                skeletalInterchangeRelativePath = "skeletal/skeleton.psskel.json";
                skeletalPaletteRelativePath = "skeletal/skeleton.pspalette.json";
                new SkeletalInterchangeFileService().Save(
                    Path.Combine(staging, skeletalInterchangeRelativePath),
                    skeletal.Mesh, skeletal.Animation, cancellationToken);
                SkeletalPalettePartitionResult palette = new SkeletalPalettePartitionService().Partition(
                    skeletal.Mesh, cancellationToken: cancellationToken);
                new SkeletalPalettePartitionFileService().Save(
                    Path.Combine(staging, skeletalPaletteRelativePath),
                    Path.GetFileName(source), palette, cancellationToken);
                _ = new SkeletalPalettePartitionFileService().Load(
                    Path.Combine(staging, skeletalPaletteRelativePath), skeletal.Mesh, cancellationToken);
                skinnedVertexStreamRelativePath = "skeletal/skinned-vertex-streams";
                skinnedStreams = new Xbox360SkinnedVertexStreamPackageWriter().Write(
                    Path.Combine(staging, skeletalInterchangeRelativePath),
                    Path.Combine(staging, skeletalPaletteRelativePath),
                    Path.Combine(staging, skinnedVertexStreamRelativePath),
                    cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();

            GlbMaterialTextureExtractionResult materials = new GlbMaterialTextureExtractor().Extract(
                source, Path.Combine(staging, "materials"), cancellationToken);
            if (skeletal is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                skeletalMaterialBindingsRelativePath = "skeletal/material-bindings.json";
                new SkeletalMaterialBindingFileService().Save(
                    Path.Combine(staging, skeletalMaterialBindingsRelativePath),
                    Path.GetFileName(source), sourceHash, materials.ManifestPath,
                    skeletal.PrimitiveMaterialBindings ?? Array.Empty<GlbSkeletalPrimitiveMaterialBinding>(),
                    cancellationToken);
                _ = new SkeletalMaterialBindingFileService().Load(
                    Path.Combine(staging, skeletalMaterialBindingsRelativePath),
                    sourceHash, materials.MaterialsWritten, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();

            string sourceHashAfter = HashFile(source, cancellationToken);
            if (!string.Equals(sourceHash, sourceHashAfter, StringComparison.Ordinal) ||
                new FileInfo(source).Length != sourceLength)
                throw new IOException("GLB source changed while its asset package was being built.");

            var packageInfo = new
            {
                schemaVersion = 2,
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
                staticVertexStreams = new
                {
                    directory = staticVertexStreamRelativePath,
                    manifest = Path.Combine(staticVertexStreamRelativePath,
                        Xbox360VertexStreamPackageWriter.ManifestFileName).Replace('\\', '/'),
                    packagesValidated = staticVertexStreams.Verification.FilesVerified,
                    submeshes = staticVertexStreams.Manifest.SubmeshCount,
                    payloadBytes = staticVertexStreamPayloadBytes
                },
                skeletal = skeletal is null ? null : new
                {
                    schema = SkeletalInterchangeFileService.CurrentSchema,
                    interchange = skeletalInterchangeRelativePath,
                    palettePartition = skeletalPaletteRelativePath,
                    materialBindings = skeletalMaterialBindingsRelativePath,
                    skinnedVertexStreams = skinnedVertexStreamRelativePath,
                    skinnedVertexStreamBatches = skinnedStreams?.Manifest.Batches.Count ?? 0,
                    skinnedVertexStreamStride = Xbox360SkinnedVertexStreamPackageWriter.VertexStride,
                    skinnedVertexStreamPayloadBytes = skinnedStreams?.Verification.PayloadBytes ?? 0,
                    joints = skeletal.Mesh.Joints.Count,
                    weightedVertices = skeletal.Validation.WeightedVertexCount,
                    maximumInfluencesPerVertex = skeletal.Validation.MaximumInfluencesPerVertex,
                    animationClips = skeletal.Animation is null ? 0 : 1,
                    animationTracks = skeletal.AnimationValidation?.TrackCount ?? 0,
                    animationKeyframes = skeletal.AnimationValidation?.KeyframeCount ?? 0,
                    paletteMaximumJoints = 75,
                    coordinateTransform = new
                    {
                        effectiveTransform.Scale,
                        effectiveTransform.FlipX,
                        effectiveTransform.FlipY,
                        effectiveTransform.FlipZ,
                        effectiveTransform.FlipTextureV
                    }
                },
                limitations = new[]
                {
                    "PSMB is an application-defined intermediate, not an Xbox 360-native mesh resource.",
                    "Extracted image files are copied, not pixel-decoded or transcoded.",
                    "PBR metadata is preserved for interchange; shader generation and Xenos texture packing are not performed.",
                    "Static vertex/index streams are application-defined intermediates, not native Xbox 360 fetch declarations or XG/XPR resources.",
                    "When one skinned mesh node is present, neutral skeleton/weights/optional animation, primitive-to-material bindings, a palette-planning sidecar and application-defined skinned vertex/index streams are included; these are not native Xbox 360 skinning or animation resources.",
                    "PS4 encrypted package extraction, proprietary game-resource decoding, executable conversion and runtime validation are not performed."
                }
            };
            File.WriteAllText(
                Path.Combine(staging, "glb-package-info.json"),
                JsonSerializer.Serialize(packageInfo, new JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));

            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageSemanticValidationResult semanticValidation =
                new PreparedPackageSemanticValidator().Validate(staging, cancellationToken);
            if (!semanticValidation.IsValid)
                throw new InvalidDataException(
                    "GLB package semantic validation failed: " +
                    string.Join("; ", semanticValidation.Issues.Take(20)));
            string semanticReportPath = new PreparedPackageSemanticValidationReportExporter().Write(
                staging, semanticValidation, cancellationToken);

            PreparedPackageManifest manifest = new PreparedPackageManifestService().Create(
                staging, Path.Combine(staging, "package-manifest.json"), source,
                "GLB geometry + PBR material/image interchange with semantic dependency and skeletal validation");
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
                manifest.FileCount,
                skeletal is null ? null : Path.Combine(destination, skeletalInterchangeRelativePath!),
                skeletal is null ? null : Path.Combine(destination, skeletalPaletteRelativePath!),
                skeletal?.Mesh.Joints.Count ?? 0,
                skeletal?.Animation is null ? 0 : 1,
                skeletal?.AnimationValidation?.TrackCount ?? 0,
                skeletal?.AnimationValidation?.KeyframeCount ?? 0,
                Path.Combine(destination, Path.GetRelativePath(staging, semanticReportPath)),
                semanticValidation.SkeletalInterchangesChecked,
                semanticValidation.SkeletalPalettePartitionsChecked,
                skinnedStreams is null ? null : Path.Combine(destination, skinnedVertexStreamRelativePath!),
                skinnedStreams?.Manifest.Batches.Count ?? 0,
                skinnedStreams?.Verification.PayloadBytes ?? 0,
                semanticValidation.SkinnedVertexStreamPackagesChecked,
                Path.Combine(destination, staticVertexStreamRelativePath),
                staticVertexStreams.Verification.FilesVerified,
                staticVertexStreamPayloadBytes);
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "GLB asset package staging cleanup"); }
            catch { /* Preserve the original package-build failure. */ }
            throw;
        }
    }

    private static bool ContainsSkinnedMeshNode(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (stream.Length is < 20 or > 512L * 1024 * 1024)
            throw new InvalidDataException("GLB source is outside the supported package-builder size range.");

        Span<byte> header = stackalloc byte[20];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[..4]) != 0x46546C67 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4)) != 2 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4)) != stream.Length)
            throw new InvalidDataException("The source is not a valid GLB 2.0 binary container.");

        int jsonLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4)));
        uint jsonType = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16, 4));
        if (jsonType != 0x4E4F534A || jsonLength <= 0 || jsonLength > 256 * 1024 * 1024 ||
            jsonLength > stream.Length - 20)
            throw new InvalidDataException("GLB JSON chunk is missing or exceeds the supported limit.");

        cancellationToken.ThrowIfCancellationRequested();
        byte[] json = new byte[jsonLength];
        stream.ReadExactly(json);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                json, new JsonDocumentOptions { MaxDepth = 64 });
            if (!document.RootElement.TryGetProperty("nodes", out JsonElement nodes) ||
                nodes.ValueKind != JsonValueKind.Array)
                return false;
            foreach (JsonElement node in nodes.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (node.ValueKind == JsonValueKind.Object &&
                    node.TryGetProperty("mesh", out JsonElement mesh) &&
                    mesh.ValueKind == JsonValueKind.Number &&
                    node.TryGetProperty("skin", out JsonElement skin) &&
                    skin.ValueKind == JsonValueKind.Number)
                    return true;
            }
            return false;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("GLB JSON chunk is malformed.", ex);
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
