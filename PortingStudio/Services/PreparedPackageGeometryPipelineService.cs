namespace PortingStudio.Services;

public sealed record PreparedPackageGeometryPipelineResult(
    string PackageRoot,
    PreparedPackageMeshConversionResult MeshConversion,
    PreparedPackageAssetSceneBatchResult AssetScenes,
    PreparedPackageAssetSceneXenosTextureResult AssetSceneXenosTextures,
    PreparedPackageAssetSceneXenosBlockTextureResult AssetSceneXenosBlockTextures,
    PreparedPackageMaterialShaderBatchResult MaterialShaders,
    PreparedPackageDdsTextureBatchResult Textures,
    PreparedPackageTgaTextureBatchResult TgaTextures,
    PreparedPackageVertexStreamBatchResult VertexStreams,
    PreparedPackageSkeletalIntegrationResult? SkeletalAssets,
    Xbox360PreparedPackageReadinessReport Readiness,
    DateTimeOffset CompletedUtc);

/// <summary>
/// Runs the prepared-package geometry/texture path and can optionally add
/// validated skeletal interchange, palette, skinning and animation streams.
/// Every published stage is reconciled by the aggregate readiness audit.
/// Outputs remain application-defined intermediates, not native Xbox 360 resources.
/// </summary>
public sealed class PreparedPackageGeometryPipelineService
{
    public async Task<PreparedPackageGeometryPipelineResult> ConvertAsync(
        string packageRoot,
        CancellationToken cancellationToken = default,
        Xbox360TextureEndianMode? tgaEndianMode = null,
        string? skeletalInterchangePath = null,
        int maximumPaletteJoints = 75,
        MeshCoordinateTransform? skeletalCoordinateTransform = null,
        Xbox360TextureEndianMode? assetSceneTextureEndianMode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "Geometry pipeline package root");

        // Validate the complete source dependency graph before publishing any
        // geometry output. This catches missing MTL/texture and malformed
        // supported skeletal sidecars before the conversion stages begin.
        PreparedPackageSemanticValidationResult semantic =
            new PreparedPackageSemanticValidator().Validate(root, cancellationToken);
        if (!semantic.IsValid)
            throw new InvalidDataException(
                "Prepared-package semantic preflight failed; geometry outputs were not created: " +
                string.Join("; ", semantic.Issues.Take(64)));

        string? skeletalSource = null;
        if (skeletalInterchangePath is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(skeletalInterchangePath);
            skeletalSource = Path.GetFullPath(skeletalInterchangePath);
            if (!File.Exists(skeletalSource))
                throw new FileNotFoundException("Skeletal interchange source was not found.", skeletalSource);
            FileSystemPathSafety.RejectReparsePoints(skeletalSource, "Geometry pipeline skeletal source");
            if (IsWithin(root, skeletalSource))
                throw new InvalidOperationException(
                    "Select a skeletal interchange source outside the prepared package.");
            if (maximumPaletteJoints is < 1 or > 75)
                throw new ArgumentOutOfRangeException(nameof(maximumPaletteJoints));
            _ = new SkeletalInterchangeFileService().Load(skeletalSource, cancellationToken);
        }

        string preparationRoot = Path.Combine(root, "Xbox360-Preparation");
        string meshOutput = Path.Combine(preparationRoot, "IntermediateMeshes");
        string assetSceneOutput = Path.Combine(preparationRoot, "AssetScenes");
        string assetSceneXenosTextureOutput = Path.Combine(preparationRoot, "AssetSceneXenosTextures");
        string assetSceneXenosBlockTextureOutput = Path.Combine(preparationRoot, "AssetSceneXenosBlockTextures");
        string materialOutput = Path.Combine(preparationRoot, "MaterialShaders");
        string textureOutput = Path.Combine(preparationRoot, "TextureMipPackages");
        string tgaOutput = Path.Combine(preparationRoot, "TgaTexturePackages");
        string vertexOutput = Path.Combine(preparationRoot, "VertexStreams");
        string skeletalOutput = Path.Combine(preparationRoot, "SkeletalAssets");
        string skeletalManifest = Path.Combine(root, PreparedPackageSkeletalAssetService.PackageManifestFileName);
        if (File.Exists(preparationRoot) || Directory.Exists(meshOutput) ||
            File.Exists(meshOutput) || Directory.Exists(assetSceneOutput) || File.Exists(assetSceneOutput) ||
            Directory.Exists(assetSceneXenosTextureOutput) || File.Exists(assetSceneXenosTextureOutput) ||
            Directory.Exists(assetSceneXenosBlockTextureOutput) || File.Exists(assetSceneXenosBlockTextureOutput) ||
            Directory.Exists(materialOutput) || File.Exists(materialOutput) ||
            Directory.Exists(textureOutput) || File.Exists(textureOutput) ||
            Directory.Exists(tgaOutput) || File.Exists(tgaOutput) ||
            Directory.Exists(vertexOutput) || File.Exists(vertexOutput))
            throw new IOException(
                "The prepared package already contains geometry pipeline outputs. Use a fresh package or audit the existing outputs.");
        if (File.Exists(skeletalManifest) || Directory.Exists(skeletalManifest))
            throw new IOException(
                "The prepared package already has a supplemental skeletal manifest. Rebuild its package inventory deliberately before adding more pipeline outputs.");
        if (skeletalSource is not null &&
            (Directory.Exists(skeletalOutput) || File.Exists(skeletalOutput)))
            throw new IOException(
                "The prepared package already contains SkeletalAssets output. Use a fresh package or audit the existing outputs.");

        bool hasTgaSources = PreparedPackageTgaTextureBatchService.HasSources(root, cancellationToken);
        if (hasTgaSources && tgaEndianMode is null)
            throw new InvalidOperationException(
                "TGA images were found. Select an explicit Xenos endian mode before running the geometry pipeline.");
        if (tgaEndianMode is { } selectedEndianMode && !Enum.IsDefined(selectedEndianMode))
            throw new ArgumentOutOfRangeException(nameof(tgaEndianMode));

        bool meshPublished = false;
        bool assetScenesPublished = false;
        bool assetSceneXenosTexturesPublished = false;
        bool assetSceneXenosBlockTexturesPublished = false;
        bool materialPublished = false;
        bool texturePublished = false;
        bool tgaPublished = false;
        bool vertexPublished = false;
        bool skeletalPublished = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageAssetSceneBatchResult assetScenes =
                await new PreparedPackageAssetSceneBatchService().ConvertAsync(root, cancellationToken)
                    .ConfigureAwait(false);
            assetScenesPublished = assetScenes.ScenesWritten > 0;

            PreparedPackageAssetSceneXenosTextureResult assetSceneXenosTextures;
            PreparedPackageAssetSceneXenosBlockTextureResult assetSceneXenosBlockTextures;
            if (assetScenes.TexturesWritten > 0)
            {
                if (assetSceneTextureEndianMode is null)
                    throw new InvalidOperationException(
                        "Embedded AssetScene textures were discovered. Select an explicit Xenos endian mode before running the geometry pipeline.");
                assetSceneXenosTextures = new PreparedPackageAssetSceneXenosTextureBatchService().Convert(
                    root, assetSceneTextureEndianMode.Value, cancellationToken);
                assetSceneXenosTexturesPublished = Directory.Exists(assetSceneXenosTextureOutput);
                cancellationToken.ThrowIfCancellationRequested();
                PreparedPackageAssetSceneXenosTextureReport textureReport =
                    new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
                        root,
                        Path.Combine(assetSceneXenosTextureOutput,
                            PreparedPackageAssetSceneXenosTextureBatchService.ReportFileName),
                        cancellationToken);
                if (textureReport.ScenesDiscovered != assetSceneXenosTextures.ScenesDiscovered ||
                    textureReport.TexturesDiscovered != assetSceneXenosTextures.TexturesDiscovered ||
                    textureReport.TexturesConverted != assetSceneXenosTextures.TexturesConverted ||
                    textureReport.UnsupportedTexturesSkipped != assetSceneXenosTextures.UnsupportedTexturesSkipped ||
                    textureReport.OutputBytes != assetSceneXenosTextures.OutputBytes)
                    throw new InvalidDataException(
                        "The AssetScene Xenos RGBA texture batch did not match its independently verified report.");

                assetSceneXenosBlockTextures = new PreparedPackageAssetSceneXenosBlockTextureBatchService()
                    .Convert(root, assetSceneTextureEndianMode.Value, cancellationToken);
                assetSceneXenosBlockTexturesPublished = Directory.Exists(assetSceneXenosBlockTextureOutput);
                cancellationToken.ThrowIfCancellationRequested();
                PreparedPackageAssetSceneXenosBlockTextureReport blockTextureReport =
                    new PreparedPackageAssetSceneXenosBlockTextureBatchService().Verify(
                        root,
                        Path.Combine(assetSceneXenosBlockTextureOutput,
                            PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName),
                        cancellationToken);
                if (blockTextureReport.ScenesDiscovered != assetSceneXenosBlockTextures.ScenesDiscovered ||
                    blockTextureReport.TexturesDiscovered != assetSceneXenosBlockTextures.TexturesDiscovered ||
                    blockTextureReport.TexturesConverted != assetSceneXenosBlockTextures.TexturesConverted ||
                    blockTextureReport.UnsupportedTexturesSkipped != assetSceneXenosBlockTextures.UnsupportedTexturesSkipped ||
                    blockTextureReport.OutputBytes != assetSceneXenosBlockTextures.OutputBytes)
                    throw new InvalidDataException(
                        "The AssetScene Xenos block-compressed texture batch did not match its independently verified report.");
            }
            else
            {
                assetSceneXenosTextures = new PreparedPackageAssetSceneXenosTextureResult(
                    assetSceneXenosTextureOutput, 0, 0, 0, 0, 0,
                    Array.Empty<PreparedPackageAssetSceneXenosTextureItem>(), Array.Empty<string>());
                assetSceneXenosBlockTextures = new PreparedPackageAssetSceneXenosBlockTextureResult(
                    assetSceneXenosBlockTextureOutput, 0, 0, 0, 0, 0,
                    Array.Empty<PreparedPackageAssetSceneXenosBlockTextureItem>(), Array.Empty<string>());
            }

            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageMeshConversionResult meshes =
                await new PreparedPackageMeshConversionService().ConvertAsync(root, cancellationToken)
                    .ConfigureAwait(false);
            meshPublished = true;

            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageMeshConversionVerificationResult meshVerification =
                new PreparedPackageMeshConversionReportVerifier().Verify(root, cancellationToken);
            if (!meshVerification.IsValid ||
                meshVerification.FilesVerified != meshes.ModelsConverted)
                throw new InvalidDataException(
                    "The PSMB batch did not pass independent report verification: " +
                    string.Join("; ", meshVerification.Issues.Take(32)));

            PreparedPackageMaterialShaderBatchResult materialShaders =
                await new PreparedPackageMaterialShaderBatchService()
                    .GenerateAsync(root, meshes, cancellationToken).ConfigureAwait(false);
            materialPublished = materialShaders.PackagesGenerated > 0;

            PreparedPackageDdsTextureBatchResult textures =
                await new PreparedPackageDdsTextureBatchService()
                    .ConvertAsync(root, cancellationToken).ConfigureAwait(false);
            texturePublished = textures.SourcesDiscovered > 0;

            PreparedPackageTgaTextureBatchResult tgaTextures =
                await new PreparedPackageTgaTextureBatchService()
                    .ConvertAsync(root, tgaEndianMode ?? Xbox360TextureEndianMode.None, cancellationToken)
                    .ConfigureAwait(false);
            tgaPublished = tgaTextures.SourcesDiscovered > 0;

            PreparedPackageVertexStreamBatchResult streams =
                await new PreparedPackageVertexStreamBatchService().ConvertAsync(root, cancellationToken)
                    .ConfigureAwait(false);
            vertexPublished = true;

            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageVertexStreamBatchVerificationResult streamVerification =
                new PreparedPackageVertexStreamBatchReportVerifier().Verify(root, cancellationToken);
            if (!streamVerification.IsValid ||
                streamVerification.PackagesVerified != streams.ModelsConverted)
                throw new InvalidDataException(
                    "The vertex-stream batch did not pass independent report verification: " +
                    string.Join("; ", streamVerification.Issues.Take(32)));

            PreparedPackageSkeletalIntegrationResult? skeletalAssets = null;
            if (skeletalSource is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                skeletalAssets = new PreparedPackageSkeletalAssetService().Integrate(
                    root, skeletalSource, maximumPaletteJoints, cancellationToken, skeletalCoordinateTransform);
                skeletalPublished = true;
            }

            Xbox360PreparedPackageReadinessReport readiness =
                new Xbox360PreparedPackageReadinessAuditor().Audit(root, cancellationToken);
            bool meshPass = readiness.Findings.Any(finding =>
                finding.Category == "Intermediate mesh conversion" && finding.Status == "PASS");
            bool vertexPass = readiness.Findings.Any(finding =>
                finding.Category == "Vertex-stream batch reconciliation" && finding.Status == "PASS");
            bool materialPass = materialShaders.PackagesGenerated == 0 ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "Material and shader bindings" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "Material and shader bindings" && finding.Status == "FAIL"));
            bool texturePass = textures.SourcesDiscovered == 0 ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "DDS texture batch reconciliation" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "DDS texture batch reconciliation" && finding.Status == "FAIL"));
            bool tgaPass = tgaTextures.SourcesDiscovered == 0 ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "TGA texture batch reconciliation" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "TGA texture batch reconciliation" && finding.Status == "FAIL"));
            bool skeletalPackagePass = skeletalAssets is null ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "Skeletal package integrity" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "Skeletal package integrity" && finding.Status == "FAIL"));
            bool skinnedStreamsPass = skeletalAssets is null ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "Skinned vertex streams" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "Skinned vertex streams" && finding.Status == "FAIL"));
            bool skeletalAnimationPass = skeletalAssets is null || skeletalAssets.AnimationClips == 0 ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "Skeletal animation streams" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "Skeletal animation streams" && finding.Status == "FAIL"));
            bool aggregateAuditPass = readiness.IsInternallyConsistent;
            if (!aggregateAuditPass || !meshPass || !vertexPass || !materialPass ||
                !texturePass || !tgaPass || !skeletalPackagePass ||
                !skinnedStreamsPass || !skeletalAnimationPass)
                throw new InvalidDataException(
                    "The aggregate package readiness audit did not confirm every requested asset stage. " +
                    string.Join("; ", readiness.Findings
                        .Where(finding => finding.Status == "FAIL")
                        .Select(finding => finding.Category + ": " + finding.Summary)
                        .Take(32)));

            return new PreparedPackageGeometryPipelineResult(
                root, meshes, assetScenes, assetSceneXenosTextures, assetSceneXenosBlockTextures, materialShaders, textures, tgaTextures, streams, skeletalAssets,
                readiness, DateTimeOffset.UtcNow);
        }
        catch
        {
            // Only remove output directories that this invocation successfully
            // published. Never recursively clean the user's original package.
            if (assetSceneXenosBlockTexturesPublished && Directory.Exists(assetSceneXenosBlockTextureOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(assetSceneXenosBlockTextureOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        assetSceneXenosBlockTextureOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            if (assetSceneXenosTexturesPublished && Directory.Exists(assetSceneXenosTextureOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(assetSceneXenosTextureOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        assetSceneXenosTextureOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            if (assetScenesPublished && Directory.Exists(assetSceneOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(assetSceneOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        assetSceneOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            if (tgaPublished && Directory.Exists(tgaOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(tgaOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        tgaOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            if (texturePublished && Directory.Exists(textureOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(textureOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        textureOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            if (materialPublished && Directory.Exists(materialOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(materialOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        materialOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            if (vertexPublished && Directory.Exists(vertexOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(vertexOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        vertexOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            if (skeletalPublished)
            {
                try
                {
                    if (File.Exists(skeletalManifest))
                        File.Delete(skeletalManifest);
                }
                catch { }
                try
                {
                    if (Directory.Exists(skeletalOutput))
                    {
                        FileSystemPathSafety.RejectReparsePoints(skeletalOutput, "Geometry pipeline rollback output");
                        FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        skeletalOutput, "Geometry pipeline rollback output cleanup");
                    }
                }
                catch { }
            }
            if (meshPublished && Directory.Exists(meshOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(meshOutput, "Geometry pipeline rollback output");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                        meshOutput, "Geometry pipeline rollback output cleanup");
                }
                catch { }
            }
            throw;
        }
    }

    private static bool IsWithin(string root, string path)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedPath = Path.GetFullPath(path);
        return string.Equals(normalizedRoot, normalizedPath, StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.StartsWith(
                normalizedRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }
}
