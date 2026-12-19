using PortingStudio.Core;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PortingStudio.Services;

string temp = Path.Combine(Path.GetTempPath(), "PortingStudio.SkeletalGlb.Tests." + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    string validPath = Path.Combine(temp, "weighted-triangle.glb");
    File.WriteAllBytes(validPath, CreateGlb(invalidJoint: false));
    GlbSkeletalImportResult imported = new GlbSkeletalInterchangeImporter().Import(validPath);
    Assert(imported.Validation.VertexCount == 3, "three positions imported");
    Assert(imported.Validation.TriangleCount == 1, "one triangle imported");
    Assert(imported.Validation.JointCount == 2, "two joints imported");
    Assert(imported.Validation.WeightedVertexCount == 3, "all vertices have weights");
    Assert(imported.Mesh.Joints[0].Name == "root", "joint name retained");
    Assert(imported.Validation.MaximumInfluencesPerVertex == 2, "second influence set is imported");
    Assert(imported.Mesh.VertexWeights.All(x => x.Count == 2 &&
        Math.Abs(x.Sum(w => w.Weight) - 1f) < 0.0001f &&
        Math.Abs(x.Single(w => w.JointIndex == 0).Weight - 0.75f) < 0.0001f &&
        Math.Abs(x.Single(w => w.JointIndex == 1).Weight - 0.25f) < 0.0001f),
        "both influence sets are combined and normalized");
    Assert(imported.Mesh.TriangleIndices.SequenceEqual(new[] { 0, 1, 2 }), "indices retained");
    Assert(imported.PrimitiveMaterialBindings?.Count == 1 &&
        imported.PrimitiveMaterialBindings[0] == new GlbSkeletalPrimitiveMaterialBinding(0, 0, 0, 3, 0, 3),
        "skinned primitive material index and source vertex/index ranges are preserved");
    string defaultMaterialPath = Path.Combine(temp, "default-material.glb");
    File.WriteAllBytes(defaultMaterialPath, CreateGlb(false, omitMaterialIndex: true));
    GlbSkeletalImportResult defaultMaterialImport = new GlbSkeletalInterchangeImporter().Import(defaultMaterialPath);
    Assert(defaultMaterialImport.PrimitiveMaterialBindings?.Single().MaterialIndex is null,
        "a primitive without a material index retains an explicit default-material binding");
    string invalidMaterialPath = Path.Combine(temp, "invalid-material-index.glb");
    File.WriteAllBytes(invalidMaterialPath, CreateGlb(false, invalidMaterialIndex: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(invalidMaterialPath),
        "out-of-range skinned primitive material indices are rejected");

    string interleavedPath = Path.Combine(temp, "interleaved-positions.glb");
    File.WriteAllBytes(interleavedPath, CreateGlb(invalidJoint: false, interleavedPositions: true));
    SkeletalMeshData interleavedMesh = new GlbSkeletalInterchangeImporter().Import(interleavedPath).Mesh;
    Assert(interleavedMesh.Positions.Count == 3 &&
        interleavedMesh.Positions[1] == Vector3.UnitX &&
        interleavedMesh.Positions[2] == Vector3.UnitY,
        "interleaved FLOAT POSITION data honors the declared 16-byte vertex stride");
    Assert(imported.Mesh.Normals?.Count == 3 && imported.Mesh.Normals.All(normal => Math.Abs(normal.Z - 1f) < 0.0001f), "FLOAT NORMAL attributes imported");
    Assert(imported.Mesh.Tangents?.Count == 3 && imported.Mesh.Tangents.All(tangent => Math.Abs(tangent.X - 1f) < 0.0001f && Math.Abs(tangent.W - 1f) < 0.0001f), "FLOAT TANGENT attributes and handedness imported");
    Assert(imported.Mesh.TextureCoordinates?.Count == 3 && imported.Mesh.TextureCoordinates[1].X == 1f && imported.Mesh.TextureCoordinates[2].Y == 1f, "TEXCOORD_0 attributes imported");
    foreach (int uvType in new[] { 5121, 5123 })
    {
        string normalizedUvPath = Path.Combine(temp, $"normalized-uv-{uvType}.glb");
        File.WriteAllBytes(normalizedUvPath, CreateGlb(false, uvComponentType: uvType));
        SkeletalMeshData normalizedUvMesh = new GlbSkeletalInterchangeImporter().Import(normalizedUvPath).Mesh;
        Assert(normalizedUvMesh.TextureCoordinates?.Count == 3 &&
            Math.Abs(normalizedUvMesh.TextureCoordinates[1].X - 1f) < 0.0001f &&
            Math.Abs(normalizedUvMesh.TextureCoordinates[2].Y - 1f) < 0.0001f,
            $"normalized unsigned UV component type {uvType} decodes to [0,1]");
    }

    ExpectInvalidData(() => new SkeletalMeshDataValidator().Validate(
        imported.Mesh with { Normals = new[] { System.Numerics.Vector3.UnitZ } }),
        "optional vertex attribute counts must match positions");


    Assert(imported.Animation is not null, "one skeletal animation clip is imported");
    Assert(imported.AnimationValidation?.TrackCount == 1, "one joint animation track is validated");
    Assert(imported.Animation!.Tracks[0].JointIndex == 1, "animation channel maps to the selected child joint");
    Assert(imported.AnimationValidation?.KeyframeCount == 2, "two animation keyframes are imported");
    Assert(Math.Abs(imported.Animation!.Tracks[0].Keyframes[1].Translation.Y - 1f) < 0.0001f,
        "animated translation values are preserved");
    Assert(imported.Warnings.Any(x => x.Contains("not", StringComparison.OrdinalIgnoreCase)),
        "limitations are disclosed");

    GlbSkeletalAssetSceneResult assetSceneResult =
        new GlbSkeletalAssetSceneAdapter().ImportToAssetScene(validPath, Profiles.Lb3Ps4.Id);
    AssetScene assetScene = assetSceneResult.Scene;
    ValidationReport assetSceneValidation = AssetSceneValidator.Validate(assetScene);
    Assert(assetSceneValidation.IsValid,
        "GLB skeletal adapter produces a structurally valid AssetScene");
    MeshAsset coreMesh = assetScene.Meshes.Single();
    Assert(coreMesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.Position)) &&
        coreMesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.Normal)) &&
        coreMesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.Tangent)) &&
        coreMesh.Streams.Any(s => s.Elements.Any(e => e.Semantic == VertexSemantic.TexCoord)),
        "adapter preserves position, normal, tangent and UV vertex streams");
    Assert(coreMesh.Streams.Count(s => s.Elements.Any(e => e.Semantic == VertexSemantic.BlendIndices)) == 1 &&
        coreMesh.Streams.Count(s => s.Elements.Any(e => e.Semantic == VertexSemantic.BlendWeights)) == 1,
        "adapter packs skin indices and weights into typed vertex streams");
    Assert(coreMesh.Indices.Format == IndexFormat.UInt32 && coreMesh.Indices.Count == 3 &&
        coreMesh.Indices.Read(2) == 2,
        "adapter preserves and validates the triangle index buffer");
    Assert(coreMesh.SubMeshes.Single().MaterialId is string materialId &&
        assetScene.Materials.Single().Id == materialId &&
        assetScene.Materials.Single().Provenance.Warnings.Any(w => w.Code == "GLB-MATERIAL-BINDING-ONLY"),
        "adapter preserves primitive material binding without inventing material properties");
    Assert(assetScene.Skeletons.Single().Joints.Count == 2 &&
        assetScene.Skeletons.Single().Joints[0].InverseBind4x4?.Length == 16 &&
        assetScene.Skeletons.Single().Provenance.Losses.Any(l => l.Attribute == "joint.localTransform"),
        "adapter preserves inverse-bind matrices and labels identity local-transform placeholders");
    Assert(assetScene.Clips.Single().Channels.Count == 3 &&
        assetScene.Clips.Single().Channels.Any(ch => ch.Path == ChannelPath.Translation) &&
        assetScene.Clips.Single().Channels.Any(ch => ch.Path == ChannelPath.Rotation) &&
        assetScene.Clips.Single().Channels.Any(ch => ch.Path == ChannelPath.Scale),
        "adapter maps imported animation TRS keyframes into typed core channels");
    byte[] assetSceneJson = AssetSceneJson.Serialize(assetScene);
    Assert(AssetSceneValidator.Validate(AssetSceneJson.Deserialize(assetSceneJson)).IsValid,
        "adapted GLB AssetScene survives strict JSON round trip");
    bool adapterCancelled = false;
    try { new GlbSkeletalAssetSceneAdapter().ImportToAssetScene(validPath, cancellationToken: new CancellationToken(true)); }
    catch (OperationCanceledException) { adapterCancelled = true; }
    Assert(adapterCancelled, "GLB AssetScene adapter honors pre-cancellation");

    string interchangePath = Path.Combine(temp, "animated.psskel.json");
    SkeletalInterchangeFileService interchange = new();
    interchange.Save(interchangePath, imported.Mesh, imported.Animation);
    SkeletalInterchangeLoadResult roundTrip = interchange.Load(interchangePath);
    Assert(roundTrip.Document.Animation?.Tracks[0].Keyframes.Count == 2,
        "animation survives skeletal interchange save/load");
    Assert(roundTrip.Document.Schema == SkeletalInterchangeFileService.CurrentSchema &&
        roundTrip.Document.Mesh.Normals?.SequenceEqual(imported.Mesh.Normals!) == true &&
        roundTrip.Document.Mesh.Tangents?.SequenceEqual(imported.Mesh.Tangents!) == true &&
        roundTrip.Document.Mesh.TextureCoordinates?.SequenceEqual(imported.Mesh.TextureCoordinates!) == true,
        "schema-v2 interchange preserves optional vertex attributes");
    string legacyInterchangePath = Path.Combine(temp, "legacy-v1.psskel.json");
    JsonObject legacyDocument = JsonNode.Parse(File.ReadAllText(interchangePath))!.AsObject();
    legacyDocument["schema"] = SkeletalInterchangeFileService.LegacySchema;
    JsonObject legacyMesh = legacyDocument["mesh"]!.AsObject();
    legacyMesh.Remove("normals"); legacyMesh.Remove("tangents"); legacyMesh.Remove("textureCoordinates");
    File.WriteAllText(legacyInterchangePath, legacyDocument.ToJsonString());
    SkeletalInterchangeLoadResult legacyRoundTrip = interchange.Load(legacyInterchangePath);
    Assert(legacyRoundTrip.Document.Mesh.Normals is null && legacyRoundTrip.Document.Mesh.Tangents is null &&
        legacyRoundTrip.Document.Mesh.TextureCoordinates is null, "schema-v1 interchange remains readable");


    string packagePath = Path.Combine(temp, "combined-skinned-package");
    GlbAssetPackageBuildResult package = new GlbAssetPackageBuilder().Build(validPath, packagePath);
    Assert(package.SkeletalInterchangePath is not null && File.Exists(package.SkeletalInterchangePath),
        "combined GLB package contains its skeletal interchange");
    string materialBindingsPath = Path.Combine(packagePath, "skeletal", "material-bindings.json");
    SkeletalMaterialBindingLoadResult materialBindings = new SkeletalMaterialBindingFileService().Load(
        materialBindingsPath, package.SourceSha256, expectedMaterialCount: package.Materials);
    Assert(materialBindings.Bindings.Count == 1 &&
        materialBindings.Bindings[0] == new GlbSkeletalPrimitiveMaterialBinding(0, 0, 0, 3, 0, 3),
        "combined package material-binding sidecar links the skinned primitive to the extracted material manifest");
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Save(
        Path.Combine(temp, "null-material-binding.json"),
        "weighted-triangle.glb", package.SourceSha256,
        Path.Combine(packagePath, "materials", "materials.json"),
        new GlbSkeletalPrimitiveMaterialBinding[] { null! }),
        "material-binding writer rejects null primitive entries without an unhandled null-reference failure");
    string mismatchedMaterialManifestPath = Path.Combine(temp, "mismatched-source-materials.json");
    JsonObject mismatchedMaterialManifest = JsonNode.Parse(
        File.ReadAllText(Path.Combine(packagePath, "materials", "materials.json")))!.AsObject();
    mismatchedMaterialManifest["sourceFile"] = "different-source.glb";
    File.WriteAllText(mismatchedMaterialManifestPath, mismatchedMaterialManifest.ToJsonString());
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Save(
        Path.Combine(temp, "mismatched-source-bindings.json"),
        "weighted-triangle.glb", package.SourceSha256, mismatchedMaterialManifestPath,
        materialBindings.Bindings),
        "material-binding writer rejects a material manifest from a different source filename");
    string unknownMaterialBindingPath = Path.Combine(temp, "unknown-material-binding-field.json");
    JsonObject unknownMaterialBinding = JsonNode.Parse(File.ReadAllText(materialBindingsPath))!.AsObject();
    unknownMaterialBinding["unexpected"] = true;
    File.WriteAllText(unknownMaterialBindingPath, unknownMaterialBinding.ToJsonString());
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Load(
        unknownMaterialBindingPath, package.SourceSha256, expectedMaterialCount: package.Materials),
        "material-binding sidecar rejects unknown root fields");
    string unknownPrimitiveBindingPath = Path.Combine(temp, "unknown-primitive-binding-field.json");
    JsonObject unknownPrimitiveBinding = JsonNode.Parse(File.ReadAllText(materialBindingsPath))!.AsObject();
    unknownPrimitiveBinding["bindings"]![0]!["unexpected"] = true;
    File.WriteAllText(unknownPrimitiveBindingPath, unknownPrimitiveBinding.ToJsonString());
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Load(
        unknownPrimitiveBindingPath, package.SourceSha256, expectedMaterialCount: package.Materials),
        "material-binding sidecar rejects unknown primitive-binding fields");
    string duplicateMaterialBindingPath = Path.Combine(temp, "duplicate-material-binding-field.json");
    string materialBindingJson = File.ReadAllText(materialBindingsPath);
    File.WriteAllText(duplicateMaterialBindingPath,
        materialBindingJson.Replace("{", "{\n  \"schemaVersion\": 1,", StringComparison.Ordinal));
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Load(
        duplicateMaterialBindingPath, package.SourceSha256, expectedMaterialCount: package.Materials),
        "material-binding sidecar rejects duplicate root fields");
    string unsafeMaterialBindingSourcePath = Path.Combine(temp, "unsafe-material-binding-source.json");
    JsonObject unsafeMaterialBindingSource = JsonNode.Parse(File.ReadAllText(materialBindingsPath))!.AsObject();
    unsafeMaterialBindingSource["sourceFile"] = "../outside.glb";
    File.WriteAllText(unsafeMaterialBindingSourcePath, unsafeMaterialBindingSource.ToJsonString());
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Load(
        unsafeMaterialBindingSourcePath, package.SourceSha256, expectedMaterialCount: package.Materials),
        "material-binding sidecar rejects source filenames containing path traversal");
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Load(
        materialBindingsPath, package.SourceSha256, expectedMaterialCount: 16385),
        "material-binding sidecar rejects material counts above the supported limit");
    string invalidMaterialBindingsPath = Path.Combine(temp, "invalid-material-bindings.json");
    JsonObject invalidMaterialBindings = JsonNode.Parse(File.ReadAllText(materialBindingsPath))!.AsObject();
    invalidMaterialBindings["bindings"]![0]!["materialIndex"] = 1;
    File.WriteAllText(invalidMaterialBindingsPath, invalidMaterialBindings.ToJsonString());
    ExpectInvalidData(() => new SkeletalMaterialBindingFileService().Load(
        invalidMaterialBindingsPath, package.SourceSha256, expectedMaterialCount: package.Materials),
        "material-binding sidecar rejects references outside the extracted material manifest");
    Assert(package.SkeletalPalettePartitionPath is not null && File.Exists(package.SkeletalPalettePartitionPath),
        "combined GLB package contains its palette partition sidecar");
    Assert(package.Images == 1 && File.Exists(Path.Combine(packagePath, "materials", "image_0000.png")),
        "combined package extracts the embedded PBR base-color image");
    Assert(package.SkeletalJoints == 2 && package.SkeletalAnimationClips == 1 &&
        package.SkeletalAnimationTracks == 1 && package.SkeletalAnimationKeyframes == 2,
        "combined package summary reports skeleton and animation data");
    _ = new SkeletalPalettePartitionFileService().Load(
        package.SkeletalPalettePartitionPath!, imported.Mesh);
    SkeletalPalettePartitionLoadResult partitionWithAttributes = new SkeletalPalettePartitionFileService().Load(package.SkeletalPalettePartitionPath!, imported.Mesh);
    Assert(partitionWithAttributes.Document.Partition.Batches.All(batch =>
        batch.Normals?.Count == batch.Positions.Count && batch.Tangents?.Count == batch.Positions.Count &&
        batch.TextureCoordinates?.Count == batch.Positions.Count), "palette partition preserves normals, tangents and UVs");
    string legacyPalettePath = Path.Combine(temp, "legacy-v1.pspalette.json");
    JsonObject legacyPalette = JsonNode.Parse(File.ReadAllText(package.SkeletalPalettePartitionPath!))!.AsObject();
    legacyPalette["schema"] = "PortingStudio.SkeletalPalettePartition.v1";
    foreach (JsonNode? batch in legacyPalette["partition"]!["batches"]!.AsArray())
    {
        JsonObject batchObject = batch!.AsObject();
        batchObject.Remove("normals"); batchObject.Remove("tangents"); batchObject.Remove("textureCoordinates");
    }
    File.WriteAllText(legacyPalettePath, legacyPalette.ToJsonString());
    SkeletalPalettePartitionLoadResult legacyPaletteRead =
        new SkeletalPalettePartitionFileService().Load(legacyPalettePath, imported.Mesh);
    Assert(legacyPaletteRead.Document.Partition.Batches.All(batch =>
        batch.Normals is null && batch.Tangents is null && batch.TextureCoordinates is null),
        "schema-v1 palette partitions remain readable with no optional attributes");


    Assert(package.SkinnedVertexStreamDirectory is not null &&
        File.Exists(Path.Combine(package.SkinnedVertexStreamDirectory,
            Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName)),
        "combined GLB package contains a verified skinned vertex-stream package");
    Assert(package.SkinnedVertexStreamBatches == imported.Mesh.TriangleIndices.Count / 3 &&
        package.SkinnedVertexStreamPayloadBytes > 0,
        "combined GLB package reports its skinned vertex-stream batches and payload size");
    using (JsonDocument skinnedManifest = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(package.SkinnedVertexStreamDirectory!,
            Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName))))
    {
        Assert(skinnedManifest.RootElement.GetProperty("animationTracks").GetInt32() == 1 &&
            skinnedManifest.RootElement.GetProperty("animationKeyframes").GetInt32() == 2,
            "skinned vertex-stream manifest retains imported animation metadata");
        Assert(skinnedManifest.RootElement.GetProperty("schemaVersion").GetInt32() == 2 &&
            skinnedManifest.RootElement.GetProperty("vertexStride").GetInt32() == 96 &&
            skinnedManifest.RootElement.GetProperty("attributes").EnumerateArray().Select(x => x.GetString())
                .SequenceEqual(new[] { "POSITION:FLOAT32x3@0", "NORMAL:FLOAT32x3@12",
                    "TANGENT:FLOAT32x4@24", "TEXCOORD_0:FLOAT32x2@40",
                    "BLENDINDICES:UINT16x8@48", "BLENDWEIGHT:FLOAT32x8@64" }),
            "skinned stream layout declares optional normals, tangents and UVs at stable offsets");
    }
    byte[] streamVertices = File.ReadAllBytes(Path.Combine(package.SkinnedVertexStreamDirectory!,
        "batches", "00000.vertices.bin"));
    Assert(streamVertices.Length == 3 * Xbox360SkinnedVertexStreamPackageWriter.VertexStride &&
        Math.Abs(BitConverter.ToSingle(streamVertices, 20) - 1f) < 0.0001f &&
        Math.Abs(BitConverter.ToSingle(streamVertices, 24) - 1f) < 0.0001f &&
        Math.Abs(BitConverter.ToSingle(streamVertices, 36) - 1f) < 0.0001f &&
        Math.Abs(BitConverter.ToSingle(streamVertices, 40) - 0f) < 0.0001f &&
        Math.Abs(BitConverter.ToSingle(streamVertices, 44) - 0f) < 0.0001f,
        "binary skinned stream readback contains normal, tangent and UV attributes");

    string transformedPackagePath = Path.Combine(temp, "transformed-skinned-package");
    GlbAssetPackageBuildResult transformedPackage = new GlbAssetPackageBuilder().Build(
        validPath, transformedPackagePath,
        new MeshCoordinateTransform(Scale: 2.0, FlipX: true, FlipTextureV: true));
    SkeletalInterchangeLoadResult transformedSkeletal =
        interchange.Load(transformedPackage.SkeletalInterchangePath!);
    Assert(Math.Abs(transformedSkeletal.Document.Mesh.Positions[1].X + 2f) < 0.0001f,
        "combined package applies the same scale and axis reflection to skeletal positions as PSMB");
    Assert(transformedSkeletal.Document.Mesh.TriangleIndices.SequenceEqual(new[] { 0, 2, 1 }),
        "handedness-changing package transform reverses skeletal triangle winding");
    Assert(Math.Abs(transformedSkeletal.Document.Animation!.Tracks[0].Keyframes[1].Translation.Y - 2f) < 0.0001f,
        "combined package applies the same unit scale to skeletal animation translations");
    Assert(Math.Abs(transformedSkeletal.Document.Mesh.Normals![0].Z - 1f) < 0.0001f &&
        Math.Abs(transformedSkeletal.Document.Mesh.Tangents![0].X + 1f) < 0.0001f &&
        Math.Abs(transformedSkeletal.Document.Mesh.Tangents![0].W + 1f) < 0.0001f &&
        transformedSkeletal.Document.Mesh.TextureCoordinates![1].X == 1f,
        "coordinate conversion reflects tangent direction/handedness and preserves normals/UVs");

    Assert(transformedPackage.SkinnedVertexStreamDirectory is not null &&
        File.Exists(Path.Combine(transformedPackage.SkinnedVertexStreamDirectory,
            Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName)),
        "transformed skeletal package regenerates verified skinned vertex streams");
    SkeletalInterchangeLoadResult packagedSkeletal = interchange.Load(package.SkeletalInterchangePath!);
    Assert(packagedSkeletal.Document.Animation?.Tracks[0].Keyframes.Count == 2,
        "animation survives combined asset-package generation");
    Assert(package.SemanticValidationReportPath is not null && File.Exists(package.SemanticValidationReportPath),
        "combined package includes a semantic validation report");
    PreparedPackageSemanticValidationResult materialSemanticValidation =
        new PreparedPackageSemanticValidator().Validate(packagePath);
    Assert(materialSemanticValidation.IsValid && materialSemanticValidation.SkeletalMaterialBindingsChecked == 1,
        "prepared-package semantic validation verifies source-linked skinned primitive material bindings");
    string graphPackagePath = Path.Combine(temp, "dependency-graph-package-copy");
    Directory.CreateDirectory(graphPackagePath);
    foreach (string packageFile in Directory.GetFiles(packagePath, "*", SearchOption.AllDirectories))
    {
        string relativeFile = Path.GetRelativePath(packagePath, packageFile);
        string graphCopyFile = Path.Combine(graphPackagePath, relativeFile);
        Directory.CreateDirectory(Path.GetDirectoryName(graphCopyFile)!);
        File.Copy(packageFile, graphCopyFile);
    }
    PreparedPackageDependencyGraphResult glbDependencies =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(graphPackagePath);
    string glbDependencyGraph = File.ReadAllText(glbDependencies.OutputPath);
    Assert(glbDependencyGraph.Contains("primitive-material-bindings", StringComparison.Ordinal) &&
        glbDependencyGraph.Contains("material-manifest", StringComparison.Ordinal) &&
        glbDependencyGraph.Contains("skeletal/material-bindings.json", StringComparison.Ordinal) &&
        glbDependencyGraph.Contains("materials/materials.json", StringComparison.Ordinal) &&
        glbDependencyGraph.Contains("texture-slot:baseColor", StringComparison.Ordinal) &&
        glbDependencyGraph.Contains("materials/image_0000.png", StringComparison.Ordinal),
        "dependency graph links skinned primitive bindings through PBR slots to extracted image payloads");
    string tamperedGraphPackagePath = Path.Combine(temp, "tampered-dependency-graph-package");
    Directory.CreateDirectory(tamperedGraphPackagePath);
    foreach (string packageFile in Directory.GetFiles(packagePath, "*", SearchOption.AllDirectories))
    {
        string relativeFile = Path.GetRelativePath(packagePath, packageFile);
        string graphCopyFile = Path.Combine(tamperedGraphPackagePath, relativeFile);
        Directory.CreateDirectory(Path.GetDirectoryName(graphCopyFile)!);
        File.Copy(packageFile, graphCopyFile);
    }
    string tamperedImagePath = Path.Combine(tamperedGraphPackagePath, "materials", "image_0000.png");
    byte[] tamperedImage = File.ReadAllBytes(tamperedImagePath);
    tamperedImage[^1] ^= 0x01;
    File.WriteAllBytes(tamperedImagePath, tamperedImage);
    PreparedPackageDependencyGraphResult tamperedDependencies =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(tamperedGraphPackagePath);
    Assert(tamperedDependencies.UnresolvedReferences > 0 &&
        tamperedDependencies.Warnings.Any(warning => warning.Contains("does not match its declared size/hash", StringComparison.Ordinal)),
        "dependency graph refuses to resolve a texture image whose payload hash no longer matches the GLB material manifest");
    Assert(package.SkeletalInterchangesValidated == 1 && package.SkeletalPalettePartitionsValidated == 1,
        "combined package semantic gate validates both skeletal sidecars");
    PreparedPackageVerificationResult packageVerification = new PreparedPackageManifestService().Verify(
        package.PackageDirectory, package.PackageManifestPath);
    Assert(packageVerification.IsValid, "combined package manifest verifies skeletal, semantic report and static assets");

    string invalidPath = Path.Combine(temp, "bad-joint-reference.glb");
    File.WriteAllBytes(invalidPath, CreateGlb(invalidJoint: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(invalidPath),
        "joint references outside the skin are rejected");

    string incompletePath = Path.Combine(temp, "incomplete-second-influence.glb");
    File.WriteAllBytes(incompletePath, CreateGlb(invalidJoint: false, incompleteSecondSet: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(incompletePath),
        "incomplete JOINTS_1/WEIGHTS_1 pairs are rejected");

    string stepPath = Path.Combine(temp, "unsupported-step.glb");
    File.WriteAllBytes(stepPath, CreateGlb(invalidJoint: false, stepAnimation: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(stepPath),
        "STEP animation interpolation is explicitly rejected");

    string invalidStridePath = Path.Combine(temp, "invalid-byte-stride.glb");
    File.WriteAllBytes(invalidStridePath, CreateGlb(invalidJoint: false, invalidByteStride: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(invalidStridePath),
        "misaligned glTF vertex byteStride values are rejected");

    string normalizedIndicesPath = Path.Combine(temp, "normalized-indices.glb");
    File.WriteAllBytes(normalizedIndicesPath, CreateGlb(invalidJoint: false, normalizedIndices: true));
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(normalizedIndicesPath),
        "normalized glTF mesh index accessors are rejected");

    string truncatedPath = Path.Combine(temp, "truncated.glb");
    File.WriteAllBytes(truncatedPath, new byte[20]);
    ExpectInvalidData(() => new GlbSkeletalInterchangeImporter().Import(truncatedPath),
        "invalid GLB header is rejected");

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try
    {
        new GlbSkeletalInterchangeImporter().Import(validPath, cancelled.Token);
        throw new Exception("pre-cancelled import should throw");
    }
    catch (OperationCanceledException) { }

    Console.WriteLine("Skeletal GLB import tests passed; 0 failures.");
}
finally
{
    try { Directory.Delete(temp, true); } catch { }
}

static byte[] CreateGlb(bool invalidJoint, bool stepAnimation = false, bool incompleteSecondSet = false, int uvComponentType = 5126, bool invalidByteStride = false, bool normalizedIndices = false, bool interleavedPositions = false, bool invalidMaterialIndex = false, bool omitMaterialIndex = false)
{
    using var binary = new MemoryStream();
    void WriteFloat(float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.SingleToInt32Bits(value));
        binary.Write(bytes);
    }
    void WriteU16(ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        binary.Write(bytes);
    }

    foreach (Vector3 position in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
    {
        WriteFloat(position.X); WriteFloat(position.Y); WriteFloat(position.Z);
        if (interleavedPositions) WriteFloat(1234f);
    }
    for (int i = 0; i < 3; i++)
    {
        WriteU16(invalidJoint ? (ushort)3 : (ushort)0);
        WriteU16(0); WriteU16(0); WriteU16(0);
    }
    for (int i = 0; i < 3; i++)
    {
        WriteFloat(0.75f); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    }
    WriteU16(0); WriteU16(1); WriteU16(2);
    while (binary.Length % 4 != 0) binary.WriteByte(0);
    WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(1); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(0); WriteFloat(1);
    WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(1); WriteFloat(0);
    WriteFloat(0); WriteFloat(0); WriteFloat(0); WriteFloat(1);
    WriteFloat(0); WriteFloat(1);
    WriteFloat(0); WriteFloat(0); WriteFloat(0);
    WriteFloat(0); WriteFloat(1); WriteFloat(0);
    for (int i = 0; i < 3; i++)
    {
        WriteU16(1); WriteU16(0); WriteU16(0); WriteU16(0);
    }
    for (int i = 0; i < 3; i++)
    {
        WriteFloat(0.25f); WriteFloat(0); WriteFloat(0); WriteFloat(0);
    }
    for (int i = 0; i < 3; i++) { WriteFloat(0); WriteFloat(0); WriteFloat(1); }
    for (int i = 0; i < 3; i++) { WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(1); }
    if (uvComponentType == 5126)
    {
        WriteFloat(0); WriteFloat(0); WriteFloat(1); WriteFloat(0); WriteFloat(0); WriteFloat(1);
    }
    else if (uvComponentType == 5123)
    {
        WriteU16(0); WriteU16(0); WriteU16(65535); WriteU16(0); WriteU16(0); WriteU16(65535);
    }
    else if (uvComponentType == 5121)
    {
        binary.WriteByte(0); binary.WriteByte(0);
        binary.WriteByte(255); binary.WriteByte(0);
        binary.WriteByte(0); binary.WriteByte(255);
    }
    else throw new InvalidDataException("Unsupported UV fixture component type.");
    while (binary.Length % 4 != 0) binary.WriteByte(0);
    int imageOffset = checked((int)binary.Position);
    byte[] imagePayload = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j7ZkAAAAASUVORK5CYII=");
    binary.Write(imagePayload);
    byte[] bin = binary.ToArray();

    var attributes = new Dictionary<string, int>
    {
        ["POSITION"] = 0, ["JOINTS_0"] = 1, ["WEIGHTS_0"] = 2,
        ["JOINTS_1"] = 7, ["WEIGHTS_1"] = 8,
        ["NORMAL"] = 9, ["TANGENT"] = 10, ["TEXCOORD_0"] = 11
    };
    if (incompleteSecondSet) attributes.Remove("WEIGHTS_1");

    var primitiveDefinition = new Dictionary<string, object>
    {
        ["attributes"] = attributes,
        ["indices"] = 3
    };
    if (!omitMaterialIndex) primitiveDefinition["material"] = invalidMaterialIndex ? 1 : 0;

    var jsonObject = new
    {
        asset = new { version = "2.0" },
        buffers = new[] { new { byteLength = bin.Length } },
        bufferViews = new object[]
        {
            new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = interleavedPositions ? 48 : 36, ["byteStride"] = invalidByteStride ? 6 : interleavedPositions ? 16 : 12 },
            new { buffer = 0, byteOffset = interleavedPositions ? 48 : 36, byteLength = 24 },
            new { buffer = 0, byteOffset = interleavedPositions ? 72 : 60, byteLength = 48 },
            new { buffer = 0, byteOffset = interleavedPositions ? 120 : 108, byteLength = 6 },
            new { buffer = 0, byteOffset = interleavedPositions ? 128 : 116, byteLength = 128 },
            new { buffer = 0, byteOffset = interleavedPositions ? 256 : 244, byteLength = 8 },
            new { buffer = 0, byteOffset = interleavedPositions ? 264 : 252, byteLength = 24 },
            new { buffer = 0, byteOffset = interleavedPositions ? 288 : 276, byteLength = 24 },
            new { buffer = 0, byteOffset = interleavedPositions ? 312 : 300, byteLength = 48 },
            new { buffer = 0, byteOffset = interleavedPositions ? 360 : 348, byteLength = 36 },
            new { buffer = 0, byteOffset = interleavedPositions ? 396 : 384, byteLength = 48 },
            new { buffer = 0, byteOffset = interleavedPositions ? 444 : 432, byteLength = uvComponentType == 5126 ? 24 : uvComponentType == 5123 ? 12 : 6 },
            new { buffer = 0, byteOffset = imageOffset, byteLength = imagePayload.Length }
        },
        accessors = new object[]
        {
            new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
            new { bufferView = 1, componentType = 5123, count = 3, type = "VEC4" },
            new { bufferView = 2, componentType = 5126, count = 3, type = "VEC4" },
            new Dictionary<string, object> { ["bufferView"] = 3, ["componentType"] = 5123, ["count"] = 3, ["type"] = "SCALAR", ["normalized"] = normalizedIndices },
            new { bufferView = 4, componentType = 5126, count = 2, type = "MAT4" },
            new { bufferView = 5, componentType = 5126, count = 2, type = "SCALAR" },
            new { bufferView = 6, componentType = 5126, count = 2, type = "VEC3" },
            new { bufferView = 7, componentType = 5123, count = 3, type = "VEC4" },
            new { bufferView = 8, componentType = 5126, count = 3, type = "VEC4" },
            new { bufferView = 9, componentType = 5126, count = 3, type = "VEC3" },
            new { bufferView = 10, componentType = 5126, count = 3, type = "VEC4" },
            new { bufferView = 11, componentType = uvComponentType, normalized = uvComponentType != 5126, count = 3, type = "VEC2" }
        },
        meshes = new[]
        {
            new { primitives = new[] { primitiveDefinition } }
        },
        materials = new[] { new { name = "skin-test-material", pbrMetallicRoughness = new { metallicFactor = 0.2, roughnessFactor = 0.8, baseColorTexture = new { index = 0 } } } },
        images = new[] { new { bufferView = 12, mimeType = "image/png" } },
        textures = new[] { new { source = 0 } },
        nodes = new object[]
        {
            new { mesh = 0, skin = 0 },
            new { name = "root", children = new[] { 2 } },
            new { name = "child" }
        },
        skins = new[] { new { joints = new[] { 1, 2 }, inverseBindMatrices = 4 } },
        animations = new[]
        {
            new
            {
                name = "root-motion",
                samplers = new[] { new { input = 5, output = 6, interpolation = stepAnimation ? "STEP" : "LINEAR" } },
                channels = new[]
                {
                    new { sampler = 0, target = new { node = 2, path = "translation" } }
                }
            }
        },
        scenes = new[] { new { nodes = new[] { 0, 1 } } },
        scene = 0
    };
    byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(jsonObject));
    int jsonPadding = (4 - json.Length % 4) % 4;
    int binPadding = (4 - bin.Length % 4) % 4;
    int jsonLength = json.Length + jsonPadding;
    int binLength = bin.Length + binPadding;
    byte[] glb = new byte[12 + 8 + jsonLength + 8 + binLength];
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(0, 4), 0x46546C67);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(4, 4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8, 4), (uint)glb.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(12, 4), (uint)jsonLength);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(16, 4), 0x4E4F534A);
    json.CopyTo(glb, 20);
    glb.AsSpan(20 + json.Length, jsonPadding).Fill(0x20);
    int binHeader = 20 + jsonLength;
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binHeader, 4), (uint)binLength);
    BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(binHeader + 4, 4), 0x004E4942);
    bin.CopyTo(glb, binHeader + 8);
    return glb;
}

static void Assert(bool condition, string description)
{
    if (!condition) throw new Exception("Assertion failed: " + description);
}

static void ExpectInvalidData(Action action, string description)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Expected InvalidDataException: " + description);
}
