using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PortingStudio.Services;
using PortingStudio.Core;

string temporaryRoot = Path.Combine(
    Path.GetTempPath(), "PortingStudio.PreparedSkeletal.Tests." + Guid.NewGuid().ToString("N"));
string packageRoot = Path.Combine(temporaryRoot, "prepared-package");
string sourceRoot = Path.Combine(temporaryRoot, "source");
Directory.CreateDirectory(packageRoot);
Directory.CreateDirectory(sourceRoot);
try
{
    File.WriteAllText(Path.Combine(packageRoot, "existing-asset.txt"), "prepared asset fixture");
    string assetSceneFixturePath = Path.Combine(packageRoot, "character.assetscene.v1.json");
    File.WriteAllBytes(assetSceneFixturePath,
        AssetSceneJson.Serialize(new AssetScene { Name = "readiness audit fixture" }));
    string source = Path.Combine(sourceRoot, "animated-character.psskel.json");
    var mesh = new SkeletalMeshData(
        new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) },
        new[] { new SkeletonJoint("root", -1, Matrix4x4.Identity) },
        new IReadOnlyList<BoneWeight>[]
        {
            new[] { new BoneWeight(0, 1f) },
            new[] { new BoneWeight(0, 1f) },
            new[] { new BoneWeight(0, 1f) }
        },
        new[] { 0, 1, 2 });
    var animation = new SkeletalAnimationClip(
        "idle",
        1f,
        new[]
        {
            new JointAnimationTrack(0, new[]
            {
                new JointTransformKeyframe(0f, Vector3.Zero, Quaternion.Identity, Vector3.One),
                new JointTransformKeyframe(1f, new Vector3(0, 0.1f, 0), Quaternion.Identity, Vector3.One)
            })
        });
    new SkeletalInterchangeFileService().Save(source, mesh, animation);

    PreparedPackageSkeletalIntegrationResult result =
        new PreparedPackageSkeletalAssetService().Integrate(packageRoot, source);
    Assert(result.Vertices == 3 && result.Triangles == 1, "mesh geometry summary is retained");
    Assert(result.Joints == 1 && result.WeightedVertices == 3, "skeleton and skin weights are retained");
    Assert(result.PaletteBatches == 1, "a palette sidecar is generated");
    Assert(File.Exists(result.InterchangePath), "original skeletal interchange is copied into the package");
    Assert(File.Exists(result.PalettePartitionPath), "palette partition is included in the package");
    Assert(File.Exists(result.PackageManifestPath), "supplemental package manifest is generated");
    Assert(result.FilesVerified >= 3, "package manifest verifies existing and skeletal package assets");
    Assert(Directory.Exists(result.SkinnedVertexStreamDirectory) &&
        File.Exists(Path.Combine(result.SkinnedVertexStreamDirectory,
            Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName)),
        "prepared-package integration includes the verified skinned vertex-stream package");
    Assert(result.SkinnedVertexStreamBatches == 1 && result.SkinnedVertexStreamPayloadBytes > 0,
        "prepared-package integration reports skinned batch and payload totals");
    Assert(result.AnimationStreamDirectory is not null && result.AnimationStreamPayloadBytes > 0,
        "prepared-package integration emits a binary animation stream");
    Xbox360SkeletalAnimationStreamVerification animationVerification =
        new Xbox360SkeletalAnimationStreamPackageWriter().Verify(
            result.AnimationStreamDirectory!, result.InterchangePath);
    Assert(animationVerification.IsValid && animationVerification.TracksVerified == 1 &&
        animationVerification.KeyframesVerified == 2,
        "animation stream verifies track offsets, keyframes and source provenance");

    Xbox360SkinnedVertexStreamVerification skinnedSourceVerification =
        new Xbox360SkinnedVertexStreamPackageWriter().VerifyAgainstSource(
            result.SkinnedVertexStreamDirectory, result.InterchangePath, result.PalettePartitionPath);
    Assert(skinnedSourceVerification.IsValid &&
        skinnedSourceVerification.VerticesVerified == result.Vertices &&
        skinnedSourceVerification.TrianglesVerified == result.Triangles,
        "skinned vertex streams verify every packed attribute, influence and index against their source sidecars");

    string sourceAwareSkinnedTamperPackage = Path.Combine(temporaryRoot, "source-aware-skinned-tamper");
    Directory.CreateDirectory(sourceAwareSkinnedTamperPackage);
    PreparedPackageSkeletalIntegrationResult sourceAwareSkinnedTamper =
        new PreparedPackageSkeletalAssetService().Integrate(sourceAwareSkinnedTamperPackage, source);
    string skinnedManifestPath = Path.Combine(
        sourceAwareSkinnedTamper.SkinnedVertexStreamDirectory,
        Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName);
    JsonNode skinnedManifestNode = JsonNode.Parse(File.ReadAllText(skinnedManifestPath))!;
    string skinnedVertexPath = Directory.GetFiles(
        sourceAwareSkinnedTamper.SkinnedVertexStreamDirectory,
        "*.vertices.bin", SearchOption.AllDirectories).Single();
    byte[] skinnedVertexBytes = File.ReadAllBytes(skinnedVertexPath);
    BinaryPrimitives.WriteInt32LittleEndian(
        skinnedVertexBytes.AsSpan(0, 4), BitConverter.SingleToInt32Bits(9.5f));
    File.WriteAllBytes(skinnedVertexPath, skinnedVertexBytes);
    skinnedManifestNode["batches"]![0]!["vertexSha256"] =
        Convert.ToHexString(SHA256.HashData(skinnedVertexBytes));
    File.WriteAllText(skinnedManifestPath, skinnedManifestNode.ToJsonString(
        new JsonSerializerOptions { WriteIndented = true }));
    Xbox360SkinnedVertexStreamPackageWriter skinnedVerifier = new();
    Assert(skinnedVerifier.Verify(sourceAwareSkinnedTamper.SkinnedVertexStreamDirectory).IsValid &&
        !skinnedVerifier.VerifyAgainstSource(
            sourceAwareSkinnedTamper.SkinnedVertexStreamDirectory,
            sourceAwareSkinnedTamper.InterchangePath,
            sourceAwareSkinnedTamper.PalettePartitionPath).IsValid,
        "source-aware skinned verification rejects finite geometry tampering even when the payload and manifest hashes are recalculated");
    Xbox360PreparedPackageReadinessReport tamperedSkinnedAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(sourceAwareSkinnedTamperPackage);
    Assert(tamperedSkinnedAudit.Findings.Any(finding =>
        finding.Category == "Skinned vertex streams" && finding.Status == "FAIL"),
        "aggregate readiness audit detects source-mismatched skinned vertex payloads");

    Xbox360PreparedPackageReadinessReport animationAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(packageRoot);
    Assert(animationAudit.Findings.Any(finding =>
        finding.Category == "Skeletal animation streams" && finding.Status == "PASS"),
        "aggregate readiness audit independently verifies skeletal animation stream packages");
    Assert(animationAudit.Findings.Any(finding =>
        finding.Category == "Skeletal package integrity" && finding.Status == "PASS"),
        "aggregate readiness audit verifies the supplemental skeletal package manifest");
    Assert(animationAudit.Findings.Any(finding =>
        finding.Category == "AssetScene structural and dependency integrity" && finding.Status == "PASS"),
        "aggregate readiness audit discovers and validates packaged AssetScene documents");
    string dependencyManifestPackage = Path.Combine(temporaryRoot, "assetscene-manifest-package");
    Directory.CreateDirectory(dependencyManifestPackage);
    AssetScene readinessScene = AssetSceneJson.Read(assetSceneFixturePath);
    byte[] readinessSceneBytes = File.ReadAllBytes(assetSceneFixturePath);
    string readinessSceneHash = Convert.ToHexString(SHA256.HashData(readinessSceneBytes));
    var readinessGraph = AssetSceneDependencyGraphBuilder.Build(readinessScene);
    var readinessDependencyManifest = new AssetSceneDependencyManifest(
        AssetSceneDependencyGraphBuilder.CurrentSchema, readinessSceneHash, readinessGraph);
    string namedScenePath = Path.Combine(dependencyManifestPackage, "character.assetscene.v1.json");
    File.WriteAllBytes(namedScenePath, readinessSceneBytes);
    string readinessDependencyPath = Path.Combine(dependencyManifestPackage, "character.assetscene.dependencies.v1.json");
    File.WriteAllBytes(readinessDependencyPath, JsonSerializer.SerializeToUtf8Bytes(
        readinessDependencyManifest, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
    string pipelineScenePath = Path.Combine(dependencyManifestPackage, "assetscene.v1.json");
    File.WriteAllBytes(pipelineScenePath, readinessSceneBytes);
    string pipelineDependencyPath = Path.Combine(dependencyManifestPackage, "assetscene.dependencies.v1.json");
    File.WriteAllBytes(pipelineDependencyPath, JsonSerializer.SerializeToUtf8Bytes(
        readinessDependencyManifest, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
    Xbox360PreparedPackageReadinessReport dependencyManifestAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(dependencyManifestPackage);
    Assert(dependencyManifestAudit.Findings.Count(finding =>
        finding.Category == "AssetScene structural and dependency integrity" && finding.Status == "PASS") >= 2,
        "aggregate readiness audit discovers both named and pipeline-standard AssetScene filenames");
    Assert(dependencyManifestAudit.Findings.Count(finding =>
        finding.Category == "AssetScene dependency manifest integrity" && finding.Status == "PASS") >= 2,
        "aggregate readiness audit verifies paired deterministic dependency manifests and exact graph linkage");
    byte[] validDependencyManifestBytes = File.ReadAllBytes(pipelineDependencyPath);
    var tamperedDependencyManifest = JsonNode.Parse(validDependencyManifestBytes)!;
    tamperedDependencyManifest["assetSceneSha256"] = new string('0', 64);
    File.WriteAllText(pipelineDependencyPath, tamperedDependencyManifest.ToJsonString());
    Xbox360PreparedPackageReadinessReport tamperedDependencyAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(dependencyManifestPackage);
    Assert(tamperedDependencyAudit.Findings.Any(finding =>
        finding.Category == "AssetScene dependency manifest integrity" && finding.Status == "FAIL" &&
        finding.RelativePath.EndsWith("assetscene.dependencies.v1.json", StringComparison.OrdinalIgnoreCase)),
        "aggregate readiness audit detects a dependency manifest paired with the wrong AssetScene hash");
    File.WriteAllBytes(pipelineDependencyPath, validDependencyManifestBytes);

    byte[] originalInterchangeBytes = File.ReadAllBytes(result.InterchangePath);
    File.WriteAllBytes(result.InterchangePath, originalInterchangeBytes.Concat(new byte[] { 10 }).ToArray());
    Xbox360PreparedPackageReadinessReport staleAnimationAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(packageRoot);
    Assert(staleAnimationAudit.Findings.Any(finding =>
        finding.Category == "Skeletal animation streams" && finding.Status == "FAIL"),
        "aggregate readiness audit detects animation streams generated from a different skeletal interchange revision");
    File.WriteAllBytes(result.InterchangePath, originalInterchangeBytes);
    Assert(!new Xbox360SkeletalAnimationStreamPackageWriter().Verify(
        result.AnimationStreamDirectory!, source).IsValid,
        "animation stream rejects a source with the wrong filename even when its content hash matches");

    var bindPose = new SkeletalLocalTransform[]
    {
        new(Vector3.Zero, Quaternion.Identity, Vector3.One)
    };
    SkeletalAnimationPose midpoint = new SkeletalAnimationSampler().Sample(
        animation, bindPose, 0.5f);
    Assert(Math.Abs(midpoint.SampleTimeSeconds - 0.5f) < 0.0001f &&
        Vector3.Distance(midpoint.JointTransforms[0].Translation, new Vector3(0, 0.05f, 0)) < 0.0001f,
        "animation sampler linearly interpolates local translation at a midpoint");
    Assert(Math.Abs(midpoint.JointTransforms[0].Rotation.Length() - 1f) < 0.0001f,
        "animation sampler returns normalized quaternion rotations");
    SkeletalAnimationPose clamped = new SkeletalAnimationSampler().Sample(
        animation, bindPose, 3f);
    Assert(clamped.SampleTimeSeconds == 1f &&
        Vector3.Distance(clamped.JointTransforms[0].Translation, new Vector3(0, 0.1f, 0)) < 0.0001f,
        "clamp sampling holds the final keyframe outside the clip duration");
    SkeletalAnimationPose looped = new SkeletalAnimationSampler().Sample(
        animation, bindPose, 1.25f, SkeletalAnimationSamplingMode.Loop);
    Assert(Math.Abs(looped.SampleTimeSeconds - 0.25f) < 0.0001f &&
        Vector3.Distance(looped.JointTransforms[0].Translation, new Vector3(0, 0.025f, 0)) < 0.0001f,
        "loop sampling wraps time and evaluates the wrapped keyframe interval");
    var twoJointBindPose = new[]
    {
        new SkeletalLocalTransform(Vector3.Zero, Quaternion.Identity, Vector3.One),
        new SkeletalLocalTransform(new Vector3(4, 5, 6), Quaternion.Identity, Vector3.One)
    };
    SkeletalAnimationPose sparsePose = new SkeletalAnimationSampler().Sample(
        animation, twoJointBindPose, 0.5f);
    Assert(sparsePose.JointTransforms[1].Translation == new Vector3(4, 5, 6),
        "joints without animation tracks retain their supplied bind-pose transforms");
    using (var cancelledSample = new CancellationTokenSource())
    {
        cancelledSample.Cancel();
        try
        {
            new SkeletalAnimationSampler().Sample(
                animation, bindPose, 0.5f, cancellationToken: cancelledSample.Token);
            throw new Exception("pre-cancelled animation sampling should throw");
        }
        catch (OperationCanceledException) { }
    }

    string convertedPackage = Path.Combine(temporaryRoot, "converted-package");
    Directory.CreateDirectory(convertedPackage);
    byte[] originalSourceBytes = File.ReadAllBytes(source);
    PreparedPackageSkeletalIntegrationResult convertedResult =
        new PreparedPackageSkeletalAssetService().Integrate(
            convertedPackage,
            source,
            coordinateTransform: new MeshCoordinateTransform(2.0, true, false, false));
    Assert(convertedResult.CoordinateConversionApplied &&
        convertedResult.CoordinateConversionWarnings.Count >= 3,
        "prepared-package integration reports explicit coordinate conversion and limitations");
    SkeletalInterchangeLoadResult convertedInterchange =
        new SkeletalInterchangeFileService().Load(convertedResult.InterchangePath);
    Assert(convertedInterchange.Document.Mesh.Positions[1] == new Vector3(-2, 0, 0) &&
        convertedInterchange.Document.Mesh.Positions[2] == new Vector3(0, 2, 0),
        "prepared-package coordinate conversion applies scale and X reflection to vertex positions");
    Assert(convertedInterchange.Document.Mesh.TriangleIndices.SequenceEqual(new[] { 0, 2, 1 }),
        "prepared-package coordinate conversion reverses triangle winding for handedness changes");
    Assert(convertedInterchange.Document.Animation!.Tracks.Single().Keyframes[1].Translation ==
        new Vector3(0, 0.2f, 0),
        "prepared-package coordinate conversion applies the same basis to animation translations");
    Assert(File.ReadAllBytes(source).SequenceEqual(originalSourceBytes),
        "coordinate-converted package generation never modifies the original source interchange");
    Assert(new Xbox360SkeletalAnimationStreamPackageWriter().Verify(
        convertedResult.AnimationStreamDirectory!, convertedResult.InterchangePath).IsValid,
        "animation streams are generated from and verified against the converted interchange");
    Assert(new PreparedPackageManifestService().Verify(
        convertedPackage, convertedResult.PackageManifestPath).IsValid,
        "coordinate-converted prepared package manifest verifies all published outputs");

    string selfImportPackage = Path.Combine(temporaryRoot, "self-import-package");
    Directory.CreateDirectory(selfImportPackage);
    string internalSkeletalSource = Path.Combine(selfImportPackage, "internal-source.json");
    File.Copy(source, internalSkeletalSource);
    bool selfImportRejected = false;
    try
    {
        await new PreparedPackageGeometryPipelineService().ConvertAsync(
            selfImportPackage, skeletalInterchangePath: internalSkeletalSource);
    }
    catch (InvalidOperationException ex)
    {
        selfImportRejected = ex.Message.Contains("outside the prepared package", StringComparison.OrdinalIgnoreCase);
    }
    Assert(selfImportRejected &&
        !Directory.Exists(Path.Combine(selfImportPackage, "Xbox360-Preparation")),
        "unified pipeline rejects a skeletal source inside the package before publishing any stage");

    string unifiedPipelinePackage = Path.Combine(temporaryRoot, "unified-pipeline-package");
    string unifiedModels = Path.Combine(unifiedPipelinePackage, "Models");
    Directory.CreateDirectory(unifiedModels);
    File.WriteAllText(Path.Combine(unifiedModels, "triangle.obj"),
        "mtllib triangle.mtl\no triangle\nv 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nvn 0 0 1\nusemtl body\nf 1/1/1 2/2/1 3/3/1\n");
    File.WriteAllText(Path.Combine(unifiedModels, "triangle.mtl"),
        "newmtl body\nKd 1 1 1\nmap_Kd albedo.png\n");
    File.WriteAllBytes(Path.Combine(unifiedModels, "albedo.png"),
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jXioAAAAASUVORK5CYII="));
    PreparedPackageGeometryPipelineResult unifiedPipeline =
        await new PreparedPackageGeometryPipelineService().ConvertAsync(
            unifiedPipelinePackage, skeletalInterchangePath: source,
            assetSceneTextureEndianMode: Xbox360TextureEndianMode.None);

    Assert(unifiedPipeline.AssetScenes.SourcesDiscovered == 1 &&
        unifiedPipeline.AssetScenes.ScenesWritten == 1 &&
        unifiedPipeline.AssetScenes.MeshesWritten == 1 &&
        unifiedPipeline.AssetScenes.MaterialsWritten == 1 &&
        unifiedPipeline.AssetScenes.TexturesWritten == 1,
        "unified geometry pipeline imports every prepared OBJ into the shared AssetScene model before PSMB conversion");
    string generatedAssetScenePath = Path.Combine(unifiedPipelinePackage, "Xbox360-Preparation", "AssetScenes", "Models", "triangle.assetscene.v1.json");
    string generatedDependencyPath = Path.Combine(unifiedPipelinePackage, "Xbox360-Preparation", "AssetScenes", "Models", "triangle.assetscene.dependencies.v1.json");
    Assert(File.Exists(generatedAssetScenePath) && File.Exists(generatedDependencyPath),
        "unified pipeline publishes a paired AssetScene document and typed dependency manifest for each OBJ source");
    AssetScene generatedAssetScene = AssetSceneJson.Read(generatedAssetScenePath);
    Assert(AssetSceneValidator.Validate(generatedAssetScene).IsValid &&
        generatedAssetScene.Meshes.Count == 1 &&
        generatedAssetScene.Materials.Count == 1 &&
        generatedAssetScene.Textures.Count == 1 &&
        generatedAssetScene.Materials[0].TextureSlots.TryGetValue("diffuse", out string? generatedDiffuseId) &&
        generatedDiffuseId == generatedAssetScene.Textures[0].Id &&
        generatedAssetScene.Meshes[0].Coordinates == CoordinateSystem.Unknown &&
        generatedAssetScene.Meshes[0].SubMeshes.Single().MaterialId == generatedAssetScene.Materials[0].Id,
        "generated AssetScene preserves validated geometry and MTL material bindings");
    PreparedPackageAssetSceneXenosTextureResult assetSceneXenosBatch =
        unifiedPipeline.AssetSceneXenosTextures;
    Assert(assetSceneXenosBatch.ScenesDiscovered == 1 &&
        assetSceneXenosBatch.TexturesDiscovered == 1 &&
        assetSceneXenosBatch.TexturesConverted == 1 &&
        assetSceneXenosBatch.UnsupportedTexturesSkipped == 0 &&
        assetSceneXenosBatch.OutputBytes > 0,
        "prepared-package batch converts embedded AssetScene diffuse textures into Xenos-tiled payloads");
    string assetSceneXenosReportPath = Path.Combine(assetSceneXenosBatch.OutputDirectory,
        PreparedPackageAssetSceneXenosTextureBatchService.ReportFileName);
    PreparedPackageAssetSceneXenosTextureReport verifiedAssetSceneXenosBatch =
        new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            unifiedPipelinePackage, assetSceneXenosReportPath);
    Assert(verifiedAssetSceneXenosBatch.TexturesConverted == 1 &&
        verifiedAssetSceneXenosBatch.Items.Single().EndianMode == Xbox360TextureEndianMode.None &&
        verifiedAssetSceneXenosBatch.Items.Single().OutputFormat == TextureFormat.Rgba8 &&
        verifiedAssetSceneXenosBatch.Items.Single().SourceColorSpace == generatedAssetScene.Textures.Single().ColorSpace &&
        verifiedAssetSceneXenosBatch.Items.Single().SourceAlphaMode == generatedAssetScene.Textures.Single().Alpha &&
        verifiedAssetSceneXenosBatch.Items.Single().SourceMipCount == generatedAssetScene.Textures.Single().Mips.Count,
        "AssetScene Xenos texture report preserves source color/alpha/mip semantics and explicit output format");
    PreparedPackageAssetSceneXenosBlockTextureResult blockBatchResult =
        unifiedPipeline.AssetSceneXenosBlockTextures;
    string blockBatchReportPath = Path.Combine(blockBatchResult.OutputDirectory,
        PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName);
    PreparedPackageAssetSceneXenosBlockTextureReport verifiedBlockBatch =
        new PreparedPackageAssetSceneXenosBlockTextureBatchService().Verify(
            unifiedPipelinePackage, blockBatchReportPath);
    Assert(verifiedBlockBatch.ScenesDiscovered == 1 &&
        verifiedBlockBatch.TexturesDiscovered == 1 &&
        verifiedBlockBatch.TexturesConverted == 0 &&
        verifiedBlockBatch.UnsupportedTexturesSkipped == 1 &&
        verifiedBlockBatch.Skipped.Single().Contains(generatedAssetScene.Textures.Single().Id, StringComparison.Ordinal),
        "unified geometry pipeline publishes and verifies the BC batch report without coercing embedded RGBA8 textures");

    string compressedBatchPackage = Path.Combine(temporaryRoot, "compressed-assetscene-batch-package");
    string compressedBatchSceneDirectory = Path.Combine(
        compressedBatchPackage, "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(compressedBatchSceneDirectory);
    TextureAsset CreateBlockTexture(string id, TextureFormat format, int bytesPerBlock)
    {
        var mips = new List<MipLevel>();
        int offset = 0;
        for (int level = 0; level < 4; level++)
        {
            int mipWidth = Math.Max(1, 8 >> level);
            int mipHeight = Math.Max(1, 8 >> level);
            int blocksWide = Math.Max(1, (mipWidth + 3) / 4);
            int blocksHigh = Math.Max(1, (mipHeight + 3) / 4);
            int length = checked(blocksWide * blocksHigh * bytesPerBlock);
            mips.Add(new MipLevel(level, mipWidth, mipHeight, 1, offset, length));
            offset = checked(offset + length);
        }
        return new TextureAsset(
            id, id, Provenance.Synthetic("BC batch format coverage"),
            SurfaceKind.Texture2D, format, ColorSpace.Linear, AlphaMode.None,
            MemoryLayout.Linear, 8, 8, 1, 1, mips, new byte[offset]);
    }
    var compressedBatchScene = new AssetScene
    {
        Name = "BC1 BC2 BC3 BC5 batch coverage",
        Textures = new[]
        {
            CreateBlockTexture("texture:bc1", TextureFormat.Bc1, 8),
            CreateBlockTexture("texture:bc2", TextureFormat.Bc2, 16),
            CreateBlockTexture("texture:bc3", TextureFormat.Bc3, 16),
            CreateBlockTexture("texture:bc5", TextureFormat.Bc5, 16)
        }
    };
    File.WriteAllBytes(
        Path.Combine(compressedBatchSceneDirectory, "bc-formats.assetscene.v1.json"),
        AssetSceneJson.Serialize(compressedBatchScene));
    var compressedBatchService = new PreparedPackageAssetSceneXenosBlockTextureBatchService();
    PreparedPackageAssetSceneXenosBlockTextureResult compressedBatchResult =
        compressedBatchService.Convert(compressedBatchPackage, Xbox360TextureEndianMode.None);
    PreparedPackageAssetSceneXenosBlockTextureReport compressedBatchReport =
        compressedBatchService.Verify(
            compressedBatchPackage,
            Path.Combine(compressedBatchResult.OutputDirectory,
                PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName));
    Assert(compressedBatchReport.ScenesDiscovered == 1 &&
        compressedBatchReport.TexturesDiscovered == 4 &&
        compressedBatchReport.TexturesConverted == 4 &&
        compressedBatchReport.UnsupportedTexturesSkipped == 0 &&
        compressedBatchReport.Items.Select(item => item.SourceFormat).ToHashSet()
            .SetEquals(new[] { TextureFormat.Bc1, TextureFormat.Bc2, TextureFormat.Bc3, TextureFormat.Bc5 }) &&
        compressedBatchReport.Items.All(item => item.Mips.Count == 4) &&
        Directory.EnumerateFiles(compressedBatchResult.OutputDirectory, "*.bc.xenos").Count() == 4 &&
        Directory.EnumerateFiles(compressedBatchResult.OutputDirectory, "*.bc.xenos.layout.json").Count() == 4,
        "prepared-package BC batch converts and verifies all four supported block formats with complete mip chains and descriptors");
    Xbox360PreparedPackageReadinessReport assetSceneXenosAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(unifiedPipelinePackage);
    Assert(assetSceneXenosAudit.Findings.Any(finding =>
        finding.Category == "AssetScene Xenos texture batch reconciliation" && finding.Status == "PASS"),
        "aggregate readiness audit independently reconciles AssetScene Xenos texture outputs");
    Assert(assetSceneXenosAudit.Findings.Any(finding =>
        finding.Category == "AssetScene Xenos BC texture batch reconciliation" && finding.Status == "PASS"),
        "aggregate readiness audit independently reconciles the BC texture batch report");
    string assetSceneXenosPayloadPath = Path.Combine(
        unifiedPipelinePackage,
        assetSceneXenosBatch.Items.Single().OutputRelativePath.Replace('/', Path.DirectorySeparatorChar));
    byte[] originalAssetSceneXenosPayload = File.ReadAllBytes(assetSceneXenosPayloadPath);
    byte[] tamperedAssetSceneXenosPayload = (byte[])originalAssetSceneXenosPayload.Clone();
    tamperedAssetSceneXenosPayload[^1] ^= 0x5A;
    File.WriteAllBytes(assetSceneXenosPayloadPath, tamperedAssetSceneXenosPayload);
    bool assetSceneXenosTamperRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            unifiedPipelinePackage, assetSceneXenosReportPath);
    }
    catch (InvalidDataException) { assetSceneXenosTamperRejected = true; }
    Assert(assetSceneXenosTamperRejected,
        "AssetScene Xenos texture verifier detects tampered tiled payload bytes");
    File.WriteAllBytes(assetSceneXenosPayloadPath, originalAssetSceneXenosPayload);

    Assert(unifiedPipeline.Readiness.Findings.Any(finding =>
        finding.Category == "AssetScene structural and dependency integrity" && finding.Status == "PASS" &&
        finding.RelativePath.EndsWith("triangle.assetscene.v1.json", StringComparison.OrdinalIgnoreCase)) &&
        unifiedPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "AssetScene dependency manifest integrity" && finding.Status == "PASS" &&
            finding.RelativePath.EndsWith("triangle.assetscene.dependencies.v1.json", StringComparison.OrdinalIgnoreCase)),
        "aggregate readiness audit verifies the generated AssetScene and its exact dependency manifest");
    Assert(unifiedPipeline.Readiness.Findings.Any(finding =>
        finding.Category == "AssetScene batch reconciliation" && finding.Status == "PASS" &&
        finding.RelativePath.EndsWith("assetscene-batch-report.json", StringComparison.OrdinalIgnoreCase)),
        "aggregate readiness audit independently reconciles AssetScene batch inventory and source/output hashes");
    string generatedObjPath = Path.Combine(unifiedModels, "triangle.obj");
    byte[] generatedObjBytes = File.ReadAllBytes(generatedObjPath);
    File.AppendAllText(generatedObjPath, "# changed after AssetScene import\n");
    Xbox360PreparedPackageReadinessReport staleAssetSceneBatchAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(unifiedPipelinePackage);
    Assert(staleAssetSceneBatchAudit.Findings.Any(finding =>
        finding.Category == "AssetScene batch reconciliation" && finding.Status == "FAIL"),
        "aggregate readiness audit detects source OBJ changes after AssetScene batch generation");
    File.WriteAllBytes(generatedObjPath, generatedObjBytes);


    PreparedPackageSkeletalIntegrationResult? unifiedSkeletal = unifiedPipeline.SkeletalAssets;
    Assert(unifiedSkeletal is not null &&
        unifiedSkeletal.Vertices == 3 &&
        unifiedSkeletal.AnimationClips == 1 &&
        unifiedSkeletal.PaletteBatches == 1 &&
        unifiedSkeletal.SkinnedVertexStreamBatches == 1,
        "unified geometry pipeline integrates the supplied skeletal mesh, palette, skinning and animation streams");
    Assert(unifiedPipeline.Readiness.Findings.Any(finding =>
        finding.Category == "Skeletal package integrity" && finding.Status == "PASS") &&
        unifiedPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "Skinned vertex streams" && finding.Status == "PASS") &&
        unifiedPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "Skeletal animation streams" && finding.Status == "PASS"),
        "unified pipeline aggregate readiness audit independently verifies supplemental skeletal outputs");
    Assert(unifiedPipeline.Readiness.Findings.Any(finding =>
        finding.Category == "Intermediate mesh conversion" && finding.Status == "PASS") &&
        unifiedPipeline.Readiness.Findings.Any(finding =>
            finding.Category == "Vertex-stream batch reconciliation" && finding.Status == "PASS"),
        "unified pipeline retains the static geometry and vertex-stream verification stages");

    string animationPayload = Path.Combine(result.AnimationStreamDirectory!,
        Xbox360SkeletalAnimationStreamPackageWriter.PayloadFileName);
    byte[] originalAnimationPayload = File.ReadAllBytes(animationPayload);
    byte[] tamperedAnimationPayload = (byte[])originalAnimationPayload.Clone();
    tamperedAnimationPayload[^1] ^= 0x5A;
    File.WriteAllBytes(animationPayload, tamperedAnimationPayload);
    Assert(!new Xbox360SkeletalAnimationStreamPackageWriter().Verify(
        result.AnimationStreamDirectory!, result.InterchangePath).IsValid,
        "animation stream verifier rejects tampered binary payload bytes");
    Xbox360PreparedPackageReadinessReport damagedAnimationAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(packageRoot);
    Assert(damagedAnimationAudit.Findings.Any(finding =>
        finding.Category == "Skeletal animation streams" && finding.Status == "FAIL"),
        "aggregate readiness audit reports tampered skeletal animation payloads as failures");
    Assert(damagedAnimationAudit.Findings.Any(finding =>
        finding.Category == "Skeletal package integrity" && finding.Status == "FAIL"),
        "aggregate readiness audit detects package-manifest hash drift after animation tampering");
    File.WriteAllBytes(animationPayload, originalAnimationPayload);

    string sourceAwareAnimationTamperDirectory = Path.Combine(
        temporaryRoot, "source-aware-animation-tamper");
    Directory.CreateDirectory(sourceAwareAnimationTamperDirectory);
    string animationManifestPath = Path.Combine(
        result.AnimationStreamDirectory!,
        Xbox360SkeletalAnimationStreamPackageWriter.ManifestFileName);
    string copiedAnimationManifestPath = Path.Combine(
        sourceAwareAnimationTamperDirectory,
        Xbox360SkeletalAnimationStreamPackageWriter.ManifestFileName);
    string copiedAnimationPayloadPath = Path.Combine(
        sourceAwareAnimationTamperDirectory,
        Xbox360SkeletalAnimationStreamPackageWriter.PayloadFileName);
    File.Copy(animationManifestPath, copiedAnimationManifestPath);
    File.Copy(animationPayload, copiedAnimationPayloadPath);
    byte[] sourceAwareAnimationPayload = File.ReadAllBytes(copiedAnimationPayloadPath);
    BinaryPrimitives.WriteInt32LittleEndian(
        sourceAwareAnimationPayload.AsSpan(28, 4), BitConverter.SingleToInt32Bits(0.75f));
    File.WriteAllBytes(copiedAnimationPayloadPath, sourceAwareAnimationPayload);
    JsonNode animationManifestNode = JsonNode.Parse(File.ReadAllText(copiedAnimationManifestPath))!;
    animationManifestNode["payloadSha256"] =
        Convert.ToHexString(SHA256.HashData(sourceAwareAnimationPayload));
    File.WriteAllText(copiedAnimationManifestPath, animationManifestNode.ToJsonString(
        new JsonSerializerOptions { WriteIndented = true }));
    Xbox360SkeletalAnimationStreamPackageWriter animationVerifier = new();
    Assert(animationVerifier.Verify(sourceAwareAnimationTamperDirectory).IsValid &&
        !animationVerifier.Verify(
            sourceAwareAnimationTamperDirectory, result.InterchangePath).IsValid,
        "source-aware animation verification rejects a changed finite keyframe even when its payload and manifest hashes are recalculated");

    SkeletalInterchangeLoadResult roundTrip =
        new SkeletalInterchangeFileService().Load(result.InterchangePath);
    Assert(roundTrip.Document.Mesh.Joints.Count == 1, "copied skeleton can be loaded");
    Assert(roundTrip.Document.Animation?.Name == "idle" &&
        roundTrip.Document.Animation.Tracks.Single().Keyframes.Count == 2,
        "copied animation clip and local-space keyframes are preserved");
    Assert(roundTrip.Document.Mesh.VertexWeights.All(weights =>
        weights.Count == 1 && weights[0].JointIndex == 0 && Math.Abs(weights[0].Weight - 1f) < 0.0001f),
        "copied skin weights are preserved");
    PreparedPackageVerificationResult verified =
        new PreparedPackageManifestService().Verify(packageRoot, result.PackageManifestPath);
    Assert(verified.IsValid, "supplemental prepared-package manifest passes read-back verification");

    PreparedPackageDependencyGraphResult dependencyResult =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(packageRoot);
    Assert(dependencyResult.ModelsAnalyzed == 0 && dependencyResult.UnresolvedReferences == 0,
        "skeletal-only prepared packages can be dependency-analyzed without an OBJ model");
    string dependencyJson = File.ReadAllText(dependencyResult.OutputPath);
    Assert(dependencyJson.Contains("palette-partition") &&
        dependencyJson.Contains("skinned-vertex-streams") &&
        dependencyJson.Contains("vertex-payload") &&
        dependencyJson.Contains("index-payload"),
        "dependency graph links skeletal interchange, palette, skinned stream manifest and binary payloads");

    bool existingSkeletalManifestProtected = false;
    try
    {
        await new PreparedPackageGeometryPipelineService().ConvertAsync(packageRoot);
    }
    catch (IOException ex)
    {
        existingSkeletalManifestProtected =
            ex.Message.Contains("supplemental skeletal manifest", StringComparison.OrdinalIgnoreCase);
    }
    Assert(existingSkeletalManifestProtected &&
        !Directory.Exists(Path.Combine(packageRoot, "Xbox360-Preparation", "IntermediateMeshes")),
        "unified pipeline refuses to stale an existing supplemental skeletal package manifest");


    string multiMipAssetScenePackage = Path.Combine(temporaryRoot, "multi-mip-assetscene-package");
    string multiMipAssetSceneDirectory = Path.Combine(multiMipAssetScenePackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(multiMipAssetSceneDirectory);
    byte[] multiMipTexturePixels = Enumerable.Range(0, 20).Select(value => (byte)(value * 7)).ToArray();
    var multiMipAssetScene = new AssetScene
    {
        Name = "multi mip texture fixture",
        Textures = new[]
        {
            new TextureAsset("texture:multi-mip", "multi mip diffuse",
                Provenance.Synthetic("prepared multi-mip texture test"),
                SurfaceKind.Texture2D, TextureFormat.Rgba8, ColorSpace.Srgb,
                AlphaMode.Straight, MemoryLayout.Linear, 2, 2, 1, 1,
                new[]
                {
                    new MipLevel(0, 2, 2, 1, 0, 16),
                    new MipLevel(1, 1, 1, 1, 16, 4)
                }, multiMipTexturePixels)
        }
    };
    File.WriteAllBytes(Path.Combine(multiMipAssetSceneDirectory, "multi-mip.assetscene.v1.json"),
        AssetSceneJson.Serialize(multiMipAssetScene));
    PreparedPackageAssetSceneXenosTextureResult multiMipBatch =
        new PreparedPackageAssetSceneXenosTextureBatchService().Convert(
            multiMipAssetScenePackage, Xbox360TextureEndianMode.None);
    string multiMipReportPath = Path.Combine(multiMipBatch.OutputDirectory,
        PreparedPackageAssetSceneXenosTextureBatchService.ReportFileName);
    PreparedPackageAssetSceneXenosTextureReport verifiedMultiMipBatch =
        new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, multiMipReportPath);
    Assert(multiMipBatch.TexturesConverted == 1 &&
        verifiedMultiMipBatch.Items.Single().SourceMipCount == 2 &&
        verifiedMultiMipBatch.Items.Single().Mips.Count == 2 &&
        verifiedMultiMipBatch.Items.Single().Mips[1].Level == 1 &&
        verifiedMultiMipBatch.Items.Single().Mips[1].PayloadOffset ==
            verifiedMultiMipBatch.Items.Single().Mips[0].PayloadBytes,
        "prepared-package AssetScene Xenos batch converts, reports and independently verifies every mip level");

    TextureAsset validMultiMipTexture = multiMipAssetScene.Textures.Single();
    TextureAsset gappedMipTexture = validMultiMipTexture with
    {
        Mips = new[]
        {
            validMultiMipTexture.Mips[0],
            validMultiMipTexture.Mips[1] with { Offset = 17 }
        }
    };
    bool gappedMipPayloadRejected = false;
    try
    {
        _ = new AssetSceneXenosTextureEncoder().Encode(
            gappedMipTexture, 32, Xbox360TextureEndianMode.None);
    }
    catch (InvalidDataException) { gappedMipPayloadRejected = true; }
    Assert(gappedMipPayloadRejected,
        "AssetScene Xenos encoder rejects gaps between source mip payload ranges");

    TextureAsset trailingMipPayloadTexture = validMultiMipTexture with
    {
        Data = validMultiMipTexture.Data.Concat(new byte[] { 0xA5 }).ToArray()
    };
    bool trailingMipPayloadRejected = false;
    try
    {
        _ = new AssetSceneXenosTextureEncoder().Encode(
            trailingMipPayloadTexture, 32, Xbox360TextureEndianMode.None);
    }
    catch (InvalidDataException) { trailingMipPayloadRejected = true; }
    Assert(trailingMipPayloadRejected,
        "AssetScene Xenos encoder rejects unreferenced trailing source mip bytes");

    string multiMipPayloadPath = Path.Combine(multiMipAssetScenePackage,
        verifiedMultiMipBatch.Items.Single().OutputRelativePath.Replace('/', Path.DirectorySeparatorChar));
    string multiMipLayoutPath = multiMipPayloadPath + ".layout.json";
    string originalMultiMipLayout = File.ReadAllText(multiMipLayoutPath);
    string alteredMultiMipLayout = originalMultiMipLayout.Replace(
        "\"width\": 2", "\"width\": 3", StringComparison.Ordinal);
    bool descriptorTamperRejected = false;
    if (!string.Equals(originalMultiMipLayout, alteredMultiMipLayout, StringComparison.Ordinal))
    {
        File.WriteAllText(multiMipLayoutPath, alteredMultiMipLayout);
        try
        {
            try
            {
                _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
                    multiMipAssetScenePackage, multiMipReportPath);
            }
            catch (InvalidDataException) { descriptorTamperRejected = true; }
        }
        finally
        {
            File.WriteAllText(multiMipLayoutPath, originalMultiMipLayout);
        }
    }
    Assert(descriptorTamperRejected,
        "AssetScene Xenos verifier rejects a tampered resource-layout sidecar");

    File.Delete(multiMipLayoutPath);
    bool missingDescriptorRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, multiMipReportPath);
    }
    catch (InvalidDataException) { missingDescriptorRejected = true; }
    finally
    {
        File.WriteAllText(multiMipLayoutPath, originalMultiMipLayout);
    }
    Assert(missingDescriptorRejected,
        "AssetScene Xenos verifier rejects a missing resource-layout sidecar");

    string extraDescriptorPath = Path.Combine(
        Path.GetDirectoryName(multiMipPayloadPath)!, "unexpected.rgba8.xenos.layout.json");
    File.WriteAllText(extraDescriptorPath, originalMultiMipLayout);
    bool extraDescriptorRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, multiMipReportPath);
    }
    catch (InvalidDataException) { extraDescriptorRejected = true; }
    finally
    {
        File.Delete(extraDescriptorPath);
    }
    Assert(extraDescriptorRejected,
        "AssetScene Xenos verifier rejects unreported extra resource-layout sidecars");
    string unexpectedOutputPath = Path.Combine(multiMipBatch.OutputDirectory, "unexpected.txt");
    File.WriteAllText(unexpectedOutputPath, "untracked package output");
    bool unexpectedOutputRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, multiMipReportPath);
    }
    catch (InvalidDataException) { unexpectedOutputRejected = true; }
    finally
    {
        File.Delete(unexpectedOutputPath);
    }
    Assert(unexpectedOutputRejected,
        "AssetScene Xenos verifier rejects unexpected files in its published output directory");

    string misplacedReportPath = Path.Combine(multiMipAssetScenePackage, "alternate-xenos-report.json");
    File.Copy(multiMipReportPath, misplacedReportPath);
    bool misplacedReportRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, misplacedReportPath);
    }
    catch (InvalidDataException) { misplacedReportRejected = true; }
    finally
    {
        File.Delete(misplacedReportPath);
    }
    Assert(misplacedReportRejected,
        "AssetScene Xenos verifier requires its report to reside in the canonical output directory");

    string originalMultiMipReport = File.ReadAllText(multiMipReportPath);
    string schemaProperty = "\"schema\": \"PortingStudio.PreparedPackageAssetSceneXenosTextureBatch.v2\",";
    string duplicateSchemaReport = originalMultiMipReport.Replace(
        schemaProperty,
        schemaProperty + Environment.NewLine + "  " + schemaProperty,
        StringComparison.Ordinal);
    File.WriteAllText(multiMipReportPath, duplicateSchemaReport);
    bool duplicateReportPropertyRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, multiMipReportPath);
    }
    catch (InvalidDataException) { duplicateReportPropertyRejected = true; }
    finally
    {
        File.WriteAllText(multiMipReportPath, originalMultiMipReport);
    }
    Assert(duplicateReportPropertyRejected,
        "AssetScene Xenos verifier rejects duplicate JSON properties instead of accepting ambiguous report values");

    string unknownFieldReport = originalMultiMipReport.Replace(
        "{", "{\"unexpectedField\": true,", StringComparison.Ordinal);
    File.WriteAllText(multiMipReportPath, unknownFieldReport);
    bool unknownReportFieldRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, multiMipReportPath);
    }
    catch (System.Text.Json.JsonException) { unknownReportFieldRejected = true; }
    finally
    {
        File.WriteAllText(multiMipReportPath, originalMultiMipReport);
    }
    Assert(unknownReportFieldRejected,
        "AssetScene Xenos verifier rejects unknown report fields rather than silently ignoring schema drift");

    File.WriteAllText(multiMipReportPath,
        originalMultiMipReport.Replace(((char)34).ToString() + "pitchInPixels" + ((char)34) + ": 32",
            ((char)34).ToString() + "pitchInPixels" + ((char)34) + ": 64",
            StringComparison.Ordinal));
    bool multiMipMetadataTamperRejected = false;
    try
    {
        _ = new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            multiMipAssetScenePackage, multiMipReportPath);
    }
    catch (InvalidDataException) { multiMipMetadataTamperRejected = true; }
    Assert(multiMipMetadataTamperRejected,
        "AssetScene Xenos verifier rejects altered per-mip pitch metadata even when payload bytes are unchanged");
    File.WriteAllText(multiMipReportPath, originalMultiMipReport);

    string unsupportedAssetScenePackage = Path.Combine(temporaryRoot, "unsupported-assetscene-package");
    string unsupportedAssetSceneDirectory = Path.Combine(
        unsupportedAssetScenePackage, "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(unsupportedAssetSceneDirectory);
    var unsupportedTextureScene = new AssetScene
    {
        Name = "unsupported texture format fixture",
        Textures = new[]
        {
            new TextureAsset(
                "texture:bc1", "compressed diffuse",
                Provenance.Synthetic("prepared texture test"),
                SurfaceKind.Texture2D, TextureFormat.Bc1, ColorSpace.Linear,
                AlphaMode.None, MemoryLayout.Linear, 4, 4, 1, 1,
                new[] { new MipLevel(0, 4, 4, 1, 0, 8) },
                new byte[8])
        }
    };
    File.WriteAllBytes(
        Path.Combine(unsupportedAssetSceneDirectory, "unsupported.assetscene.v1.json"),
        AssetSceneJson.Serialize(unsupportedTextureScene));
    PreparedPackageAssetSceneXenosTextureResult unsupportedTextureBatch =
        new PreparedPackageAssetSceneXenosTextureBatchService().Convert(
            unsupportedAssetScenePackage, Xbox360TextureEndianMode.None);
    Assert(unsupportedTextureBatch.TexturesDiscovered == 1 &&
        unsupportedTextureBatch.TexturesConverted == 0 &&
        unsupportedTextureBatch.UnsupportedTexturesSkipped == 1 &&
        unsupportedTextureBatch.OutputBytes == 0,
        "AssetScene Xenos texture batch records unsupported compressed textures without coercing their payloads");
    PreparedPackageAssetSceneXenosTextureReport unsupportedTextureReport =
        new PreparedPackageAssetSceneXenosTextureBatchService().Verify(
            unsupportedAssetScenePackage,
            Path.Combine(unsupportedTextureBatch.OutputDirectory,
                PreparedPackageAssetSceneXenosTextureBatchService.ReportFileName));
    Assert(unsupportedTextureReport.Skipped.Single().Contains("unsupported", StringComparison.OrdinalIgnoreCase),
        "unsupported AssetScene texture skip reason is retained and independently reconciled");

    string unresolvedAssetScenePackage = Path.Combine(temporaryRoot, "unresolved-assetscene-package");
    Directory.CreateDirectory(unresolvedAssetScenePackage);
    var unresolvedAssetScene = new AssetScene
    {
        Name = "unresolved dependency fixture",
        Materials = new[]
        {
            new MaterialAsset("material:test", "test", Provenance.Synthetic("readiness test"),
                AlphaMode.None, false,
                new Dictionary<string, string> { ["baseColor"] = "texture:missing" },
                new Dictionary<string, float[]>(),
                Array.Empty<string>())
        }
    };
    File.WriteAllBytes(Path.Combine(unresolvedAssetScenePackage, "unresolved.assetscene.v1.json"),
        AssetSceneJson.Serialize(unresolvedAssetScene));
    Xbox360PreparedPackageReadinessReport unresolvedAssetSceneAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(unresolvedAssetScenePackage);
    Assert(unresolvedAssetSceneAudit.Findings.Any(finding =>
        finding.Category == "AssetScene structural and dependency integrity" && finding.Status == "FAIL"),
        "aggregate readiness audit rejects AssetScene documents with dangling material-to-texture references");

    string texturePackage = Path.Combine(temporaryRoot, "texture-package");
    Directory.CreateDirectory(texturePackage);
    WriteTshCropFixture(texturePackage, tamperCrop: false, tamperTotals: false);
    PreparedPackageDependencyGraphResult textureDependencies =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(texturePackage);
    string textureDependencyJson = File.ReadAllText(textureDependencies.OutputPath);
    Assert(textureDependencies.UnresolvedReferences == 0 &&
        textureDependencyJson.Contains("tsh-atlas") && textureDependencyJson.Contains("tsh-crop-png"),
        "dependency graph links a TSH crop manifest to its atlas and extracted PNG assets");

    string damagedTexturePackage = Path.Combine(temporaryRoot, "damaged-texture-package");
    Directory.CreateDirectory(damagedTexturePackage);
    WriteTshCropFixture(damagedTexturePackage, tamperCrop: true, tamperTotals: false);
    PreparedPackageDependencyGraphResult damagedTextureDependencies =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(damagedTexturePackage);
    Assert(damagedTextureDependencies.UnresolvedReferences == 1 &&
        File.ReadAllText(damagedTextureDependencies.OutputPath).Contains("tsh-crop-png"),
        "dependency graph rejects a TSH crop PNG whose size/hash differs from its manifest");

    string inconsistentTexturePackage = Path.Combine(temporaryRoot, "inconsistent-texture-package");
    Directory.CreateDirectory(inconsistentTexturePackage);
    WriteTshCropFixture(inconsistentTexturePackage, tamperCrop: false, tamperTotals: true);
    PreparedPackageDependencyGraphResult inconsistentTextureDependencies =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(inconsistentTexturePackage);
    Assert(inconsistentTextureDependencies.UnresolvedReferences == 1 &&
        inconsistentTextureDependencies.Warnings.Any(warning => warning.Contains("aggregate byte/pixel totals")),
        "dependency graph rejects TSH crop manifests whose aggregate totals disagree with their entries");

    ExpectIOException(() =>
        new PreparedPackageSkeletalAssetService().Integrate(packageRoot, source),
        "existing skeletal output is never overwritten");

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    string secondPackage = Path.Combine(temporaryRoot, "cancelled-package");
    Directory.CreateDirectory(secondPackage);
    try
    {
        new PreparedPackageSkeletalAssetService().Integrate(secondPackage, source, cancellationToken: cancelled.Token);
        throw new Exception("pre-cancelled integration should throw");
    }
    catch (OperationCanceledException) { }
    Assert(!Directory.Exists(Path.Combine(secondPackage, "Xbox360-Preparation", "SkeletalAssets")),
        "pre-cancelled integration publishes no skeletal output");

    string tamperedPalettePackage = Path.Combine(temporaryRoot, "tampered-palette-package");
    Directory.CreateDirectory(tamperedPalettePackage);
    PreparedPackageSkeletalIntegrationResult tamperedPaletteIntegration =
        new PreparedPackageSkeletalAssetService().Integrate(tamperedPalettePackage, source);
    JsonNode paletteDocument = JsonNode.Parse(File.ReadAllText(tamperedPaletteIntegration.PalettePartitionPath))!;
    paletteDocument["partition"]!["batches"]![0]!["globalJointIndices"]![0] = 9;
    File.WriteAllText(tamperedPaletteIntegration.PalettePartitionPath,
        paletteDocument.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    PreparedPackageDependencyGraphResult tamperedPaletteDependencies =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(tamperedPalettePackage);
    Assert(tamperedPaletteDependencies.UnresolvedReferences >= 1 &&
        tamperedPaletteDependencies.Warnings.Any(warning =>
            warning.Contains("palette sidecar failed source-consistency validation")),
        "dependency graph rejects a palette sidecar whose global joint mapping exceeds its source skeleton");

    string damagedPackage = Path.Combine(temporaryRoot, "damaged-package");
    Directory.CreateDirectory(damagedPackage);
    PreparedPackageSkeletalIntegrationResult damagedIntegration =
        new PreparedPackageSkeletalAssetService().Integrate(damagedPackage, source);
    File.Delete(damagedIntegration.PalettePartitionPath);
    string damagedVertexPayload = Directory.GetFiles(
        damagedIntegration.SkinnedVertexStreamDirectory, "*.vertices.bin", SearchOption.AllDirectories).Single();
    using (var payload = new FileStream(damagedVertexPayload, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        int firstByte = payload.ReadByte();
        if (firstByte < 0) throw new Exception("Expected a non-empty skinned vertex payload.");
        payload.Position = 0;
        payload.WriteByte((byte)(firstByte ^ 0xFF));
        payload.Flush(true);
    }
    PreparedPackageDependencyGraphResult damagedDependencies =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(damagedPackage);
    Assert(damagedDependencies.UnresolvedReferences >= 2,
        "dependency graph reports both a missing palette partner and tampered skinned payload package");
}
finally
{
    try { Directory.Delete(temporaryRoot, true); } catch { }
}

Console.WriteLine("Prepared package skeletal integration tests passed; 0 failures.");

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception("Assertion failed: " + message);
}

static void ExpectIOException(Action action, string message)
{
    try { action(); }
    catch (IOException) { return; }
    throw new Exception("Expected IOException: " + message);
}
static string WriteTshCropFixture(string packageRoot, bool tamperCrop, bool tamperTotals)
{
    string directory = Path.Combine(packageRoot, "Textures", "Character");
    Directory.CreateDirectory(directory);
    byte[] atlasBytes = "fixture-atlas-payload"u8.ToArray();
    byte[] cropBytes = "fixture-png-payload"u8.ToArray();
    string atlasPath = Path.Combine(directory, "character-atlas.dds");
    string cropPath = Path.Combine(directory, "entry-00000-1234ABCD.png");
    File.WriteAllBytes(atlasPath, atlasBytes);
    File.WriteAllBytes(cropPath, tamperCrop ? cropBytes.Concat(new byte[] { 0xEE }).ToArray() : cropBytes);
    string manifestPath = Path.Combine(directory, "crops-manifest.json");
    var manifest = new
    {
        schemaVersion = 1,
        format = "tt-games-tsh-crop-png-extraction",
        atlasFile = Path.GetFileName(atlasPath),
        atlasSha256 = Convert.ToHexString(SHA256.HashData(atlasBytes)).ToLowerInvariant(),
        cropsWritten = 1,
        totalBytesWritten = cropBytes.Length + (tamperTotals ? 1 : 0),
        totalPixelsWritten = 16,
        crops = new[]
        {
            new TtGamesTextureSheetExtractedCrop(
                0, 0x1234ABCD, Path.GetFileName(cropPath), 4, 4, cropBytes.Length,
                Convert.ToHexString(SHA256.HashData(cropBytes)).ToLowerInvariant())
            {
                MinU = 0f, MinV = 0f, MaxU = 1f, MaxV = 1f,
                CompressionFourCc = "DXT1"
            }
        }
    };
    File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest));
    return manifestPath;
}

