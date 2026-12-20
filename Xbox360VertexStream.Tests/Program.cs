using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PortingStudio.Services;

int passed = 0;
int failed = 0;
string root = Path.Combine(Path.GetTempPath(), "PortingStudioVertexStreamTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

try
{
    // The shared cleanup routine must remove a directory link itself rather
    // than recursively deleting files from the link target.
    string cleanupTree = Path.Combine(root, "safe-cleanup-tree");
    string cleanupTarget = Path.Combine(root, "safe-cleanup-target");
    Directory.CreateDirectory(Path.Combine(cleanupTree, "nested"));
    Directory.CreateDirectory(cleanupTarget);
    string cleanupTargetSentinel = Path.Combine(cleanupTarget, "preserve.txt");
    File.WriteAllText(cleanupTargetSentinel, "outside-staging-tree");
    string cleanupLink = Path.Combine(cleanupTree, "redirected-target");
    bool cleanupLinkCreated = false;
    try
    {
        Directory.CreateSymbolicLink(cleanupLink, cleanupTarget);
        cleanupLinkCreated = true;
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
    {
        Console.WriteLine("SKIP reparse-point cleanup link test: symbolic links are unavailable: " + ex.Message);
    }
    if (cleanupLinkCreated)
    {
        FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
            cleanupTree, "Vertex-stream test cleanup");
        Check("Safe staging cleanup removes a directory link without deleting its target",
            !Directory.Exists(cleanupTree) &&
            File.Exists(cleanupTargetSentinel) &&
            File.ReadAllText(cleanupTargetSentinel) == "outside-staging-tree");
    }

    string psmbV2 = Path.Combine(root, "triangle-v2.psmb");
    CreatePsmbFixture(psmbV2, version: 2, tangentZ: 0.019f);
    string outputV2 = Path.Combine(root, "vertex-stream-v2");
    Xbox360VertexStreamPackageResult v2 = new Xbox360VertexStreamPackageWriter().Write(psmbV2, outputV2);
    Check("PSMB v2 converts into a read-back-verified vertex/index package",
        v2.Verification.IsValid &&
        v2.Manifest.SourcePsmbVersion == 2 &&
        v2.Manifest.SubmeshCount == 1 &&
        v2.Manifest.VertexCount == 3 &&
        v2.Manifest.TriangleCount == 1 &&
        v2.Verification.FilesVerified == 2);
    Check("PSMB v2 layout contains FLOAT3, SHORT4N normal/tangent and FLOAT16_2 UV streams",
        v2.Manifest.Submeshes[0].VertexStride == 32 &&
        v2.Manifest.Submeshes[0].Attributes.Select(a => a.Format)
            .SequenceEqual(["FLOAT3", "SHORT4N", "SHORT4N", "FLOAT16_2"]));
    Check("Source-aware verification accepts payloads matching their exact PSMB source",
        new Xbox360VertexStreamPackageVerifier().VerifyAgainstSource(outputV2, psmbV2).IsValid);

    var assetSceneForExport = new AssetScenePsmBImporter().ImportToAssetScene(psmbV2).Scene;
    string assetSceneExportPath = Path.Combine(root, "assetscene-default-uv.psmb");
    AssetScenePsmBExportResult assetSceneExport =
        new AssetScenePsmBExporter().ExportWithReadBackValidation(
            assetSceneForExport, assetSceneExportPath);
    IndexedMeshVertex defaultExportVertex = assetSceneExport.VerifiedExport.ReadBack.Submeshes[0].Vertices[0];
    Check("AssetScene-to-PSMB preserves UV values by default",
        assetSceneExport.VerifiedExport.IsValid &&
        defaultExportVertex.TextureU == 0f &&
        defaultExportVertex.TextureV == 0f &&
        assetSceneExport.Warnings.Any(warning =>
            warning.Contains("UV values are preserved", StringComparison.Ordinal)));

    string assetSceneFlippedExportPath = Path.Combine(root, "assetscene-flipped-uv.psmb");
    AssetScenePsmBExportResult flippedAssetSceneExport =
        new AssetScenePsmBExporter().ExportWithReadBackValidation(
            assetSceneForExport, assetSceneFlippedExportPath,
            new MeshCoordinateTransform(FlipTextureV: true));
    IndexedMeshVertex flippedExportVertex =
        flippedAssetSceneExport.VerifiedExport.ReadBack.Submeshes[0].Vertices[0];
    Check("AssetScene-to-PSMB flips UV V only when the explicit transform requests it",
        flippedAssetSceneExport.VerifiedExport.IsValid &&
        flippedExportVertex.TextureU == 0f &&
        flippedExportVertex.TextureV == 1f);

    string vertexPath = Path.Combine(outputV2, v2.Manifest.Submeshes[0].VertexPayload.RelativePath);
    string indexPath = Path.Combine(outputV2, v2.Manifest.Submeshes[0].IndexPayload.RelativePath);
    byte[] vertexBytes = File.ReadAllBytes(vertexPath);
    byte[] indexBytes = File.ReadAllBytes(indexPath);
    Check("Vertex and index payload byte lengths match their declared strides and counts",
        vertexBytes.Length == 3 * 32 &&
        indexBytes.Length == 3 * sizeof(ushort) &&
        BinaryPrimitives.ReadUInt16LittleEndian(indexBytes.AsSpan(0, 2)) == 0 &&
        BinaryPrimitives.ReadUInt16LittleEndian(indexBytes.AsSpan(2, 2)) == 1 &&
        BinaryPrimitives.ReadUInt16LittleEndian(indexBytes.AsSpan(4, 2)) == 2);
    Check("Packed normal, tangent handedness and half-float UV values round-trip to expected values",
        BinaryPrimitives.ReadInt16LittleEndian(vertexBytes.AsSpan(16, 2)) == short.MaxValue &&
        BinaryPrimitives.ReadInt16LittleEndian(vertexBytes.AsSpan(26, 2)) == short.MaxValue &&
        BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(vertexBytes.AsSpan(28, 2))) == (Half)0);

    double packedNormalZ = Math.Max(-1.0,
        BinaryPrimitives.ReadInt16LittleEndian(vertexBytes.AsSpan(16, 2)) / 32767.0);
    double packedTangentZ = Math.Max(-1.0,
        BinaryPrimitives.ReadInt16LittleEndian(vertexBytes.AsSpan(24, 2)) / 32767.0);
    Check("Writer orthogonalizes non-perpendicular source tangents against packed normals",
        Math.Abs(packedNormalZ * packedTangentZ) < 0.005);

    string sourceTamperOutput = Path.Combine(root, "source-tampered-vertex-stream");
    DirectoryCopy(outputV2, sourceTamperOutput);
    string sourceTamperManifestPath = Path.Combine(
        sourceTamperOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    Xbox360VertexStreamManifest sourceTamperManifest = ReadManifest(sourceTamperManifestPath);
    Xbox360VertexStreamSubmesh sourceTamperSubmesh = sourceTamperManifest.Submeshes[0];
    string sourceTamperVertexPath = Path.Combine(
        sourceTamperOutput, sourceTamperSubmesh.VertexPayload.RelativePath);
    byte[] sourceTamperVertexBytes = File.ReadAllBytes(sourceTamperVertexPath);
    BinaryPrimitives.WriteInt32LittleEndian(
        sourceTamperVertexBytes.AsSpan(0, 4), BitConverter.SingleToInt32Bits(7.25f));
    File.WriteAllBytes(sourceTamperVertexPath, sourceTamperVertexBytes);
    string sourceTamperHash = Convert.ToHexString(SHA256.HashData(sourceTamperVertexBytes));
    sourceTamperManifest = sourceTamperManifest with
    {
        Submeshes = [sourceTamperSubmesh with
        {
            VertexPayload = sourceTamperSubmesh.VertexPayload with { Sha256 = sourceTamperHash }
        }]
    };
    WriteManifest(sourceTamperManifestPath, sourceTamperManifest);
    var packageVerifier = new Xbox360VertexStreamPackageVerifier();
    Xbox360VertexStreamPackageVerificationReport internallyValidTamper =
        packageVerifier.Verify(sourceTamperOutput);
    Xbox360VertexStreamPackageVerificationReport sourceMismatch =
        packageVerifier.VerifyAgainstSource(sourceTamperOutput, psmbV2);
    Check("Source-aware verification catches changed vertex values even when payload hashes are updated",
        internallyValidTamper.IsValid && !sourceMismatch.IsValid &&
        sourceMismatch.Issues.Any(issue =>
            issue.Contains("position differs from its source PSMB", StringComparison.OrdinalIgnoreCase)));

    string parallelTangentPsmb = Path.Combine(root, "parallel-tangent.psmb");
    CreatePsmbFixture(parallelTangentPsmb, version: 2, tangentX: 0f, tangentZ: 1f);
    string parallelTangentOutput = Path.Combine(root, "parallel-tangent-output");
    bool parallelTangentRejected = false;
    try { new Xbox360VertexStreamPackageWriter().Write(parallelTangentPsmb, parallelTangentOutput); }
    catch (InvalidDataException) { parallelTangentRejected = true; }
    Check("PSMB reader rejects a tangent parallel to its normal",
        parallelTangentRejected && !Directory.Exists(parallelTangentOutput));

    string invalidHandednessPsmb = Path.Combine(root, "invalid-handedness.psmb");
    CreatePsmbFixture(invalidHandednessPsmb, version: 2, tangentHandedness: 0f);
    string invalidHandednessOutput = Path.Combine(root, "invalid-handedness-output");
    bool invalidHandednessRejected = false;
    try { new Xbox360VertexStreamPackageWriter().Write(invalidHandednessPsmb, invalidHandednessOutput); }
    catch (InvalidDataException) { invalidHandednessRejected = true; }
    Check("PSMB reader rejects invalid tangent handedness before package output",
        invalidHandednessRejected && !Directory.Exists(invalidHandednessOutput));

    string psmbV1 = Path.Combine(root, "triangle-v1.psmb");
    CreatePsmbFixture(psmbV1, version: 1);
    string outputV1 = Path.Combine(root, "vertex-stream-v1");
    Xbox360VertexStreamPackageResult v1 = new Xbox360VertexStreamPackageWriter().Write(psmbV1, outputV1);
    Check("PSMB v1 converts without inventing a tangent stream",
        v1.Verification.IsValid &&
        v1.Manifest.Submeshes[0].VertexStride == 24 &&
        v1.Manifest.Submeshes[0].Attributes.Select(a => a.Semantic)
            .SequenceEqual(["POSITION", "NORMAL", "TEXCOORD0"]));

    string sourceProject = Path.Combine(root, "integrated-source");
    Directory.CreateDirectory(sourceProject);
    string sourceObj = Path.Combine(sourceProject, "triangle.obj");
    File.WriteAllText(sourceObj,
        "o triangle\n" +
        "v 0 0 0\n" +
        "v 1 0 0\n" +
        "v 0 1 0\n" +
        "vt 0 0\n" +
        "vt 1 0\n" +
        "vt 0 1\n" +
        "vn 0 0 1\n" +
        "f 1/1/1 2/2/1 3/3/1\n");
    string sourceObj2 = Path.Combine(sourceProject, "triangle-second.obj");
    File.WriteAllText(sourceObj2,
        "o triangle-second\n" +
        "v 0 0 0\n" +
        "v 2 0 0\n" +
        "v 0 2 0\n" +
        "vt 0 0\n" +
        "vt 1 0\n" +
        "vt 0 1\n" +
        "vn 0 0 1\n" +
        "f 1/1/1 2/2/1 3/3/1\n");
    string integratedPackage = Path.Combine(root, "integrated-prepared-package");
    PreparedAssetPackageResult prepared = await new PreparedAssetPackageBuilder().BuildAsync(
        [sourceObj, sourceObj2], sourceProject, integratedPackage);
    PreparedPackageMeshConversionResult converted =
        await new PreparedPackageMeshConversionService().ConvertAsync(integratedPackage);
    using (var cancellation = new CancellationTokenSource())
    {
        cancellation.Cancel();
        bool batchCancelled = false;
        try
        {
            await new PreparedPackageVertexStreamBatchService().ConvertAsync(integratedPackage, cancellation.Token);
        }
        catch (OperationCanceledException) { batchCancelled = true; }
        Check("Prepared-package vertex-stream batch observes cancellation before staging output",
            batchCancelled && !Directory.Exists(Path.Combine(integratedPackage, "Xbox360-Preparation", "VertexStreams")));
    }

    PreparedPackageVertexStreamBatchResult vertexBatch =
        await new PreparedPackageVertexStreamBatchService().ConvertAsync(integratedPackage);
    string integratedManifestPath = Path.Combine(integratedPackage, "portingstudio-package-manifest.json");
    PreparedPackageManifest integratedManifest = new PreparedPackageManifestService().Create(
        integratedPackage, integratedManifestPath, sourceProject, "Synthetic integration profile");
    PreparedPackageVerificationResult integratedVerification =
        new PreparedPackageManifestService().Verify(integratedPackage, integratedManifestPath);
    Check("Prepared package pipeline can add verified vertex-stream packages before final manifest hashing",
        prepared.ModelsPrepared == 2 &&
        converted.ModelsConverted == 2 &&
        vertexBatch.ModelsDiscovered == 2 &&
        vertexBatch.ModelsConverted == 2 &&
        vertexBatch.Items.Count == 2 &&
        vertexBatch.Items.All(item => item.FilesVerified == 3) &&
        vertexBatch.TotalVertices == 6 &&
        vertexBatch.TotalTriangles == 2 &&
        File.Exists(vertexBatch.ReportPath) &&
        integratedManifest.Files.Any(file => file.RelativePath.EndsWith(".vertices.bin", StringComparison.Ordinal)) &&
        integratedVerification.IsValid);

    string sourceAwareBatchTamper = Path.Combine(root, "source-aware-batch-tamper");
    DirectoryCopy(integratedPackage, sourceAwareBatchTamper);
    string batchTamperedManifestPath = Directory.GetFiles(sourceAwareBatchTamper,
        Xbox360VertexStreamPackageWriter.ManifestFileName, SearchOption.AllDirectories).First();
    string batchTamperedDirectory = Path.GetDirectoryName(batchTamperedManifestPath)!;
    Xbox360VertexStreamManifest batchTamperedManifest = ReadManifest(batchTamperedManifestPath);
    Xbox360VertexStreamSubmesh batchTamperedSubmesh = batchTamperedManifest.Submeshes[0];
    string batchTamperedVertexPath = Path.Combine(
        batchTamperedDirectory, batchTamperedSubmesh.VertexPayload.RelativePath);
    byte[] batchTamperedVertexBytes = File.ReadAllBytes(batchTamperedVertexPath);
    BinaryPrimitives.WriteInt32LittleEndian(
        batchTamperedVertexBytes.AsSpan(0, 4), BitConverter.SingleToInt32Bits(-13.5f));
    File.WriteAllBytes(batchTamperedVertexPath, batchTamperedVertexBytes);
    batchTamperedManifest = batchTamperedManifest with
    {
        Submeshes = [batchTamperedSubmesh with
        {
            VertexPayload = batchTamperedSubmesh.VertexPayload with
            {
                Sha256 = Convert.ToHexString(SHA256.HashData(batchTamperedVertexBytes))
            }
        }]
    };
    WriteManifest(batchTamperedManifestPath, batchTamperedManifest);
    PreparedPackageVertexStreamBatchVerificationResult sourceAwareBatchVerification =
        new PreparedPackageVertexStreamBatchReportVerifier().Verify(sourceAwareBatchTamper);
    Check("Prepared-package batch reconciliation detects source geometry tampering despite updated payload hashes",
        !sourceAwareBatchVerification.IsValid &&
        sourceAwareBatchVerification.Issues.Any(issue =>
            issue.Contains("source PSMB", StringComparison.OrdinalIgnoreCase)));

    string existingBatchPackage = Path.Combine(root, "existing-vertex-batch-output");
    string existingBatchSourceDirectory = Path.Combine(existingBatchPackage,
        "Xbox360-Preparation", "IntermediateMeshes");
    Directory.CreateDirectory(existingBatchSourceDirectory);
    CreatePsmbFixture(Path.Combine(existingBatchSourceDirectory, "mesh.psmb"), version: 2);
    string existingBatchOutputDirectory = Path.Combine(existingBatchPackage,
        "Xbox360-Preparation", "VertexStreams");
    Directory.CreateDirectory(existingBatchOutputDirectory);
    string existingBatchSentinel = Path.Combine(existingBatchOutputDirectory, "keep.txt");
    File.WriteAllText(existingBatchSentinel, "preserve-existing-output");
    bool existingBatchRejected = false;
    try
    {
        await new PreparedPackageVertexStreamBatchService().ConvertAsync(existingBatchPackage);
    }
    catch (IOException) { existingBatchRejected = true; }
    Check("Prepared-package vertex-stream batch preserves a pre-existing output directory",
        existingBatchRejected && File.Exists(existingBatchSentinel) &&
        File.ReadAllText(existingBatchSentinel) == "preserve-existing-output");

    string rollbackBatchPackage = Path.Combine(root, "rollback-vertex-batch-output");
    string rollbackBatchSourceDirectory = Path.Combine(rollbackBatchPackage,
        "Xbox360-Preparation", "IntermediateMeshes");
    Directory.CreateDirectory(rollbackBatchSourceDirectory);
    CreatePsmbFixture(Path.Combine(rollbackBatchSourceDirectory, "a-valid.psmb"), version: 2);
    File.WriteAllBytes(Path.Combine(rollbackBatchSourceDirectory, "z-invalid.psmb"),
        "not-a-psmb"u8.ToArray());
    string rollbackBatchOutputDirectory = Path.Combine(rollbackBatchPackage,
        "Xbox360-Preparation", "VertexStreams");
    Exception? rollbackBatchFailure = null;
    try
    {
        await new PreparedPackageVertexStreamBatchService().ConvertAsync(rollbackBatchPackage);
    }
    catch (Exception ex) { rollbackBatchFailure = ex; }
    Check("Prepared-package vertex-stream batch removes staging after a later PSMB failure",
        rollbackBatchFailure is not null &&
        !Directory.Exists(rollbackBatchOutputDirectory) &&
        !Directory.EnumerateDirectories(rollbackBatchPackage,
            ".portingstudio-vertexbatch-*", SearchOption.TopDirectoryOnly).Any() &&
        File.Exists(Path.Combine(rollbackBatchSourceDirectory, "a-valid.psmb")) &&
        File.Exists(Path.Combine(rollbackBatchSourceDirectory, "z-invalid.psmb")));

    var readinessAuditor = new Xbox360PreparedPackageReadinessAuditor();

    string missingVertexBatchReportPackage = Path.Combine(root, "missing-vertex-batch-report");
    string missingVertexBatchSourceDirectory = Path.Combine(missingVertexBatchReportPackage,
        "Xbox360-Preparation", "IntermediateMeshes");
    Directory.CreateDirectory(missingVertexBatchSourceDirectory);
    CreatePsmbFixture(Path.Combine(missingVertexBatchSourceDirectory, "source.psmb"), version: 2);
    Check("Readiness audit detects PSMB sources without their vertex-stream batch report",
        PreparedPackageVertexStreamBatchService.HasSources(missingVertexBatchReportPackage) &&
        readinessAuditor.Audit(missingVertexBatchReportPackage).Findings.Any(finding =>
            finding.Category == "Vertex-stream batch reconciliation" && finding.Status == "FAIL"));

    string orphanVertexBatchOutputPackage = Path.Combine(root, "orphan-vertex-batch-output");
    Directory.CreateDirectory(Path.Combine(orphanVertexBatchOutputPackage,
        "Xbox360-Preparation", "VertexStreams"));
    Check("Readiness audit detects orphaned vertex-stream batch output without its report",
        readinessAuditor.Audit(orphanVertexBatchOutputPackage).Findings.Any(finding =>
            finding.Category == "Vertex-stream batch reconciliation" && finding.Status == "FAIL"));

    string noVertexBatchPackage = Path.Combine(root, "no-vertex-batch-required");
    Directory.CreateDirectory(noVertexBatchPackage);
    Check("Readiness audit accepts packages with neither PSMB sources nor vertex-stream batch outputs",
        readinessAuditor.Audit(noVertexBatchPackage).Findings.Any(finding =>
            finding.Category == "Vertex-stream batch reconciliation" && finding.Status == "PASS"));

    Xbox360PreparedPackageReadinessReport readiness = readinessAuditor.Audit(integratedPackage);
    string orphanStaticPackage = Path.Combine(root, "orphan-static-stream-package");
    DirectoryCopy(integratedPackage, orphanStaticPackage);
    string orphanStaticDirectory = Path.Combine(orphanStaticPackage,
        "Xbox360-Preparation", "VertexStreams", "orphan", "submeshes");
    Directory.CreateDirectory(orphanStaticDirectory);
    File.WriteAllBytes(Path.Combine(orphanStaticDirectory, "0000.vertices.bin"), [1, 2, 3, 4]);
    Xbox360PreparedPackageReadinessReport orphanStaticAudit = readinessAuditor.Audit(orphanStaticPackage);
    Check("Package-wide audit fails when static vertex payloads exist without a stream manifest",
        orphanStaticAudit.Findings.Any(finding =>
            finding.Category == "Static vertex streams" && finding.Status == "FAIL" &&
            finding.Summary.Contains("without its package manifest", StringComparison.OrdinalIgnoreCase)));

    string orphanSkinnedPackage = Path.Combine(root, "orphan-skinned-stream-package");
    DirectoryCopy(integratedPackage, orphanSkinnedPackage);
    string orphanSkinnedDirectory = Path.Combine(orphanSkinnedPackage,
        "Xbox360-Preparation", "SkinnedVertexStreams", "orphan", "batches");
    Directory.CreateDirectory(orphanSkinnedDirectory);
    File.WriteAllBytes(Path.Combine(orphanSkinnedDirectory, "00000.indices.bin"), [1, 2, 3, 4]);
    Xbox360PreparedPackageReadinessReport orphanSkinnedAudit = readinessAuditor.Audit(orphanSkinnedPackage);
    Check("Package-wide audit fails when skinned index payloads exist without a stream manifest",
        orphanSkinnedAudit.Findings.Any(finding =>
            finding.Category == "Skinned vertex streams" && finding.Status == "FAIL" &&
            finding.Summary.Contains("without its package manifest", StringComparison.OrdinalIgnoreCase)));

    string readinessReportPath = Path.Combine(root, "integrated-readiness-report.json");
    bool packageLocalReportRejected = false;
    try
    {
        readinessAuditor.WriteReport(
            Path.Combine(integratedPackage, "readiness-report.json"), integratedPackage, readiness);
    }
    catch (InvalidOperationException) { packageLocalReportRejected = true; }
    readinessAuditor.WriteReport(readinessReportPath, integratedPackage, readiness);
    string originalReadinessReport = File.ReadAllText(readinessReportPath);
    bool readinessOverwriteRejected = false;
    try { readinessAuditor.WriteReport(readinessReportPath, integratedPackage, readiness); }
    catch (IOException) { readinessOverwriteRejected = true; }
    Check("Readiness report writer refuses to overwrite an existing report without changing it",
        readinessOverwriteRejected && File.ReadAllText(readinessReportPath) == originalReadinessReport);
    string inconsistentReadinessPath = Path.Combine(root, "inconsistent-readiness-report.json");
    bool inconsistentReadinessRejected = false;
    try
    {
        readinessAuditor.WriteReport(inconsistentReadinessPath, integratedPackage,
            readiness with { ChecksPassed = readiness.ChecksPassed + 1 });
    }
    catch (InvalidDataException) { inconsistentReadinessRejected = true; }
    Check("Readiness report writer rejects inconsistent summary counters without creating output",
        inconsistentReadinessRejected && !File.Exists(inconsistentReadinessPath));
    bool falseIntegrityClaimRejected = false;
    try
    {
        readinessAuditor.WriteReport(inconsistentReadinessPath, integratedPackage,
            readiness with { PackageIntegrityVerified = false });
    }
    catch (InvalidDataException) { falseIntegrityClaimRejected = true; }
    Check("Readiness report writer binds package-integrity flag to its PASS finding",
        falseIntegrityClaimRejected && !File.Exists(inconsistentReadinessPath));
    bool unsafeNativeReadyRejected = false;
    try
    {
        readinessAuditor.WriteReport(inconsistentReadinessPath, integratedPackage,
            readiness with { NativeXbox360BuildReady = true });
    }
    catch (InvalidDataException) { unsafeNativeReadyRejected = true; }
    Check("Readiness report writer cannot publish a false native Xbox 360 readiness claim",
        unsafeNativeReadyRejected && !File.Exists(inconsistentReadinessPath));
    bool unsafeFindingPathRejected = false;
    Xbox360PreparedPackageAuditFinding[] unsafeFindings = readiness.Findings
        .Select((finding, index) => index == 0
            ? finding with { RelativePath = "../outside-package.txt" }
            : finding).ToArray();
    try
    {
        readinessAuditor.WriteReport(inconsistentReadinessPath, integratedPackage,
            readiness with { Findings = unsafeFindings });
    }
    catch (InvalidDataException) { unsafeFindingPathRejected = true; }
    Check("Readiness report writer rejects path-traversal findings",
        unsafeFindingPathRejected && !File.Exists(inconsistentReadinessPath));
    using (JsonDocument readinessJson = JsonDocument.Parse(File.ReadAllText(readinessReportPath)))
    {
        Check("Readiness report v2 serializes explicit package-integrity verification",
            readinessJson.RootElement.GetProperty("schema").GetString() ==
                "PortingStudio.Xbox360PreparedPackageReadiness.v2" &&
            readinessJson.RootElement.GetProperty("packageIntegrityVerified").GetBoolean());
    }
    using (var preCancelledAudit = new CancellationTokenSource())
    {
        preCancelledAudit.Cancel();
        bool auditCancellationObserved = false;
        try { readinessAuditor.Audit(integratedPackage, preCancelledAudit.Token); }
        catch (OperationCanceledException) { auditCancellationObserved = true; }
        Check("Package-wide audit honors cancellation before scanning", auditCancellationObserved);
    }
    Check("Readiness report writer refuses to place output inside the package", packageLocalReportRejected);
    Check("Package-wide audit verifies semantic dependencies, final inventory and every discovered vertex-stream package",
        readiness.IsInternallyConsistent &&
        readiness.PackageIntegrityVerified &&
        !readiness.NativeXbox360BuildReady &&
        readiness.ChecksFailed == 0 &&
        readiness.ChecksPassed >= 5 &&
        readiness.Findings.Any(finding => finding.Category == "Intermediate mesh conversion" && finding.Status == "PASS") &&
        readiness.Findings.Count(finding => finding.Category == "Static vertex streams" && finding.Status == "PASS") == 2 &&
        readiness.NativeBuildBlockers.Count >= 4 &&
        File.Exists(readinessReportPath));

    string packageWithoutIntegrityManifest = Path.Combine(root, "package-without-integrity-manifest");
    DirectoryCopy(integratedPackage, packageWithoutIntegrityManifest);
    File.Delete(Path.Combine(packageWithoutIntegrityManifest, "portingstudio-package-manifest.json"));
    Xbox360PreparedPackageReadinessReport missingIntegrity =
        readinessAuditor.Audit(packageWithoutIntegrityManifest);
    Check("Package-wide audit distinguishes valid individual assets from a missing package integrity manifest",
        !missingIntegrity.PackageIntegrityVerified &&
        missingIntegrity.Findings.Any(finding =>
            finding.Category == "Package integrity" && finding.Status == "INFO"));

    string packageWithoutMeshReport = Path.Combine(root, "package-without-mesh-report");
    DirectoryCopy(integratedPackage, packageWithoutMeshReport);
    File.Delete(Path.Combine(packageWithoutMeshReport,
        "Xbox360-Preparation", "IntermediateMeshes", "mesh-conversion-report.json"));
    Xbox360PreparedPackageReadinessReport missingMeshReport =
        readinessAuditor.Audit(packageWithoutMeshReport);
    Check("Package-wide audit fails when PSMB files exist without their conversion inventory report",
        !missingMeshReport.IsInternallyConsistent &&
        missingMeshReport.Findings.Any(finding =>
            finding.Category == "Intermediate mesh conversion" && finding.Status == "FAIL" &&
            finding.Summary.Contains("report is missing", StringComparison.OrdinalIgnoreCase)));

    string tamperedPreparedPackage = Path.Combine(root, "tampered-prepared-package");
    DirectoryCopy(integratedPackage, tamperedPreparedPackage);
    string tamperedPreparedVertex = Directory.GetFiles(tamperedPreparedPackage, "*.vertices.bin", SearchOption.AllDirectories).First();
    byte[] tamperedPreparedBytes = File.ReadAllBytes(tamperedPreparedVertex);
    tamperedPreparedBytes[0] ^= 0x40;
    File.WriteAllBytes(tamperedPreparedVertex, tamperedPreparedBytes);
    Xbox360PreparedPackageReadinessReport tamperedReadiness =
        readinessAuditor.Audit(tamperedPreparedPackage);
    Check("Package-wide audit catches both package-hash and vertex-stream payload tampering",
        !tamperedReadiness.IsInternallyConsistent &&
        tamperedReadiness.ChecksFailed >= 2 &&
        tamperedReadiness.Findings.Any(finding =>
            finding.Category == "Static vertex streams" && finding.Status == "FAIL"));

    string duplicateMeshReportPackage = Path.Combine(root, "duplicate-mesh-report-package");
    DirectoryCopy(integratedPackage, duplicateMeshReportPackage);
    string duplicateMeshReportPath = Path.Combine(duplicateMeshReportPackage,
        "Xbox360-Preparation", "IntermediateMeshes", "mesh-conversion-report.json");
    string duplicateMeshReport = File.ReadAllText(duplicateMeshReportPath);
    const string meshSchemaProperty = "\"Schema\": \"PortingStudio.PreparedPackageMeshConversion.v1\"";
    if (!duplicateMeshReport.Contains(meshSchemaProperty, StringComparison.Ordinal))
        throw new InvalidDataException("Mesh conversion test fixture did not contain its expected schema property.");
    duplicateMeshReport = duplicateMeshReport.Replace(meshSchemaProperty,
        meshSchemaProperty + ", " + meshSchemaProperty, StringComparison.Ordinal);
    File.WriteAllText(duplicateMeshReportPath, duplicateMeshReport);
    Xbox360PreparedPackageReadinessReport duplicateMeshReportReadiness =
        readinessAuditor.Audit(duplicateMeshReportPackage);
    Check("Package-wide audit rejects duplicate JSON properties in mesh conversion reports",
        !duplicateMeshReportReadiness.IsInternallyConsistent &&
        duplicateMeshReportReadiness.Findings.Any(finding =>
            finding.Category == "Intermediate mesh conversion" && finding.Status == "FAIL"));

    string inconsistentMeshReportPackage = Path.Combine(root, "inconsistent-mesh-report-package");
    DirectoryCopy(integratedPackage, inconsistentMeshReportPackage);
    string inconsistentMeshReportPath = Path.Combine(inconsistentMeshReportPackage,
        "Xbox360-Preparation", "IntermediateMeshes", "mesh-conversion-report.json");
    string inconsistentMeshReport = File.ReadAllText(inconsistentMeshReportPath);
    const string declaredIndexCount = "\"Indices\": 3";
    if (!inconsistentMeshReport.Contains(declaredIndexCount, StringComparison.Ordinal))
        throw new InvalidDataException("Mesh conversion test fixture did not contain its expected index count.");
    inconsistentMeshReport = inconsistentMeshReport.Replace(declaredIndexCount,
        "\"Indices\": 4", StringComparison.Ordinal);
    File.WriteAllText(inconsistentMeshReportPath, inconsistentMeshReport);
    Xbox360PreparedPackageReadinessReport inconsistentMeshReadiness =
        readinessAuditor.Audit(inconsistentMeshReportPackage);
    Check("Package-wide audit rejects inconsistent mesh report triangle and index counts",
        !inconsistentMeshReadiness.IsInternallyConsistent &&
        inconsistentMeshReadiness.Findings.Any(finding =>
            finding.Category == "Intermediate mesh conversion" && finding.Status == "FAIL"));

    string tamperedPsmbPackage = Path.Combine(root, "tampered-psmb-package");
    DirectoryCopy(integratedPackage, tamperedPsmbPackage);
    string tamperedPsmbPath = Directory.GetFiles(tamperedPsmbPackage, "*.psmb", SearchOption.AllDirectories).First();
    byte[] tamperedPsmbBytes = File.ReadAllBytes(tamperedPsmbPath);
    tamperedPsmbBytes[^1] ^= 0x20;
    File.WriteAllBytes(tamperedPsmbPath, tamperedPsmbBytes);
    Xbox360PreparedPackageReadinessReport tamperedPsmbReadiness =
        readinessAuditor.Audit(tamperedPsmbPackage);
    Check("Package-wide audit detects tampered PSMB intermediates through the mesh conversion report verifier",
        !tamperedPsmbReadiness.IsInternallyConsistent &&
        tamperedPsmbReadiness.Findings.Any(finding =>
            finding.Category == "Intermediate mesh conversion" && finding.Status == "FAIL"));

    string extraPsmbPackage = Path.Combine(root, "extra-psmb-package");
    DirectoryCopy(integratedPackage, extraPsmbPackage);
    string extraPsmbSource = Directory.GetFiles(extraPsmbPackage, "*.psmb", SearchOption.AllDirectories).First();
    File.Copy(extraPsmbSource, Path.Combine(Path.GetDirectoryName(extraPsmbSource)!, "unlisted-extra.psmb"));
    Xbox360PreparedPackageReadinessReport extraPsmbReadiness =
        readinessAuditor.Audit(extraPsmbPackage);
    Check("Package-wide audit rejects PSMB files missing from the mesh conversion report inventory",
        !extraPsmbReadiness.IsInternallyConsistent &&
        extraPsmbReadiness.Findings.Any(finding =>
            finding.Category == "Intermediate mesh conversion" && finding.Status == "FAIL"));

    string tamperedOutput = Path.Combine(root, "tampered-index");
    DirectoryCopy(outputV2, tamperedOutput);
    string tamperedManifestPath = Path.Combine(tamperedOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    Xbox360VertexStreamManifest tamperedManifest = ReadManifest(tamperedManifestPath);
    Xbox360VertexStreamSubmesh tamperedSubmesh = tamperedManifest.Submeshes[0];
    string tamperedIndexPath = Path.Combine(tamperedOutput, tamperedSubmesh.IndexPayload.RelativePath);
    byte[] tamperedIndices = File.ReadAllBytes(tamperedIndexPath);
    BinaryPrimitives.WriteUInt16LittleEndian(tamperedIndices.AsSpan(0, 2), 99);
    File.WriteAllBytes(tamperedIndexPath, tamperedIndices);
    string updatedHash = Convert.ToHexString(SHA256.HashData(tamperedIndices));
    tamperedManifest = tamperedManifest with
    {
        Submeshes = [tamperedSubmesh with
        {
            IndexPayload = tamperedSubmesh.IndexPayload with { Sha256 = updatedHash }
        }]
    };
    WriteManifest(tamperedManifestPath, tamperedManifest);
    Xbox360VertexStreamPackageVerificationReport badIndex =
        new Xbox360VertexStreamPackageVerifier().Verify(tamperedOutput);
    Check("Verifier rejects an out-of-range index even when the manifest hash is updated",
        !badIndex.IsValid &&
        badIndex.Issues.Any(issue => issue.Contains("references a vertex outside", StringComparison.OrdinalIgnoreCase)));

    string extraOutput = Path.Combine(root, "extra-file");
    DirectoryCopy(outputV2, extraOutput);
    File.WriteAllText(Path.Combine(extraOutput, "unexpected.bin"), "unexpected");
    Xbox360VertexStreamPackageVerificationReport extra =
        new Xbox360VertexStreamPackageVerifier().Verify(extraOutput);
    Check("Verifier rejects unexpected files in a vertex-stream package", !extra.IsValid);

    string emptyDirectoryOutput = Path.Combine(root, "empty-directory");
    DirectoryCopy(outputV2, emptyDirectoryOutput);
    Directory.CreateDirectory(Path.Combine(emptyDirectoryOutput, "unexpected-empty-folder"));
    Xbox360VertexStreamPackageVerificationReport emptyDirectory =
        new Xbox360VertexStreamPackageVerifier().Verify(emptyDirectoryOutput);
    Check("Verifier rejects unexpected empty directories in a vertex-stream package",
        !emptyDirectory.IsValid && emptyDirectory.Issues.Any(issue =>
            issue.Contains("Unexpected directory", StringComparison.OrdinalIgnoreCase)));

    string traversalOutput = Path.Combine(root, "traversal");
    DirectoryCopy(outputV2, traversalOutput);
    string traversalManifestPath = Path.Combine(traversalOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    Xbox360VertexStreamManifest traversalManifest = ReadManifest(traversalManifestPath);
    Xbox360VertexStreamSubmesh traversalSubmesh = traversalManifest.Submeshes[0];
    traversalManifest = traversalManifest with
    {
        Submeshes = [traversalSubmesh with
        {
            VertexPayload = traversalSubmesh.VertexPayload with { RelativePath = "../outside.bin" }
        }]
    };
    WriteManifest(traversalManifestPath, traversalManifest);
    Xbox360VertexStreamPackageVerificationReport traversal =
        new Xbox360VertexStreamPackageVerifier().Verify(traversalOutput);
    Check("Verifier rejects package payload path traversal", !traversal.IsValid);

    string sourceTraversalOutput = Path.Combine(root, "source-traversal");
    DirectoryCopy(outputV2, sourceTraversalOutput);
    string sourceTraversalManifestPath = Path.Combine(sourceTraversalOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    string sourceTraversalManifest = File.ReadAllText(sourceTraversalManifestPath)
        .Replace("\"sourceFileName\": \"triangle-v2.psmb\"",
            "\"sourceFileName\": \"../triangle-v2.psmb\"", StringComparison.Ordinal);
    File.WriteAllText(sourceTraversalManifestPath, sourceTraversalManifest);
    Xbox360VertexStreamPackageVerificationReport sourceTraversal =
        new Xbox360VertexStreamPackageVerifier().Verify(sourceTraversalOutput);
    Check("Verifier rejects path components in the source filename metadata", !sourceTraversal.IsValid &&
        sourceTraversal.Issues.Any(issue => issue.Contains("source identity", StringComparison.OrdinalIgnoreCase)));

    string invalidMaterialOutput = Path.Combine(root, "invalid-material-name");
    DirectoryCopy(outputV2, invalidMaterialOutput);
    string invalidMaterialPath = Path.Combine(invalidMaterialOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    string invalidMaterialJson = File.ReadAllText(invalidMaterialPath)
        .Replace("\"materialName\": \"fixture-material\"",
            "\"materialName\": \" \"", StringComparison.Ordinal);
    File.WriteAllText(invalidMaterialPath, invalidMaterialJson);
    Xbox360VertexStreamPackageVerificationReport invalidMaterial =
        new Xbox360VertexStreamPackageVerifier().Verify(invalidMaterialOutput);
    Check("Verifier rejects blank material identity metadata", !invalidMaterial.IsValid &&
        invalidMaterial.Issues.Any(issue => issue.Contains("material metadata", StringComparison.OrdinalIgnoreCase)));

    string oversizedMaterialOutput = Path.Combine(root, "oversized-material-name");
    DirectoryCopy(outputV2, oversizedMaterialOutput);
    string oversizedMaterialPath = Path.Combine(oversizedMaterialOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    string oversizedMaterialJson = File.ReadAllText(oversizedMaterialPath)
        .Replace("\"materialName\": \"fixture-material\"",
            "\"materialName\": \"" + new string('M', 4_097) + "\"", StringComparison.Ordinal);
    File.WriteAllText(oversizedMaterialPath, oversizedMaterialJson);
    Xbox360VertexStreamPackageVerificationReport oversizedMaterial =
        new Xbox360VertexStreamPackageVerifier().Verify(oversizedMaterialOutput);
    Check("Verifier rejects oversized material identity metadata", !oversizedMaterial.IsValid &&
        oversizedMaterial.Issues.Any(issue => issue.Contains("material metadata", StringComparison.OrdinalIgnoreCase)));

    string duplicateJsonOutput = Path.Combine(root, "duplicate-json-output");
    DirectoryCopy(outputV2, duplicateJsonOutput);
    string duplicateJsonPath = Path.Combine(duplicateJsonOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    string duplicateJson = File.ReadAllText(duplicateJsonPath)
        .Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1,\n  \"SchemaVersion\": 1,", StringComparison.Ordinal);
    File.WriteAllText(duplicateJsonPath, duplicateJson);
    Xbox360VertexStreamPackageVerificationReport duplicateJsonReport =
        new Xbox360VertexStreamPackageVerifier().Verify(duplicateJsonOutput);
    Check("Verifier rejects case-variant duplicate JSON manifest properties",
        !duplicateJsonReport.IsValid && duplicateJsonReport.Issues.Any(issue =>
            issue.Contains("duplicate or case-variant", StringComparison.OrdinalIgnoreCase)));

    string unknownJsonOutput = Path.Combine(root, "unknown-json-output");
    DirectoryCopy(outputV2, unknownJsonOutput);
    string unknownJsonPath = Path.Combine(unknownJsonOutput, Xbox360VertexStreamPackageWriter.ManifestFileName);
    string unknownJson = File.ReadAllText(unknownJsonPath)
        .Replace("\"materialName\":", "\"unexpectedField\": true,\n      \"materialName\":", StringComparison.Ordinal);
    File.WriteAllText(unknownJsonPath, unknownJson);
    Xbox360VertexStreamPackageVerificationReport unknownJsonReport =
        new Xbox360VertexStreamPackageVerifier().Verify(unknownJsonOutput);
    Check("Verifier rejects unknown nested manifest properties",
        !unknownJsonReport.IsValid && unknownJsonReport.Issues.Any(issue =>
            issue.Contains("unsupported JSON property", StringComparison.OrdinalIgnoreCase)));

    using (var cancellation = new CancellationTokenSource())
    {
        cancellation.Cancel();
        string cancelledOutput = Path.Combine(root, "cancelled-output");
        bool observed = false;
        try
        {
            new Xbox360VertexStreamPackageWriter().Write(psmbV2, cancelledOutput, cancellation.Token);
        }
        catch (OperationCanceledException) { observed = true; }
        Check("Vertex-stream writer observes pre-cancellation without publishing output",
            observed && !Directory.Exists(cancelledOutput));
    }

    bool overwriteRejected = false;
    try { new Xbox360VertexStreamPackageWriter().Write(psmbV2, outputV2); }
    catch (IOException) { overwriteRejected = true; }
    Check("Vertex-stream writer refuses to overwrite an existing package", overwriteRejected);

    string largePsmb = Path.Combine(root, "large-mesh.psmb");
    string cancelledStreamOutput = Path.Combine(root, "cancelled-stream-output");
    CreatePsmbFixture(largePsmb, version: 2, vertexCount: 65_000);
    using (var cancellation = new CancellationTokenSource())
    {
        Task<Xbox360VertexStreamPackageResult> writeTask = Task.Run(() =>
            new Xbox360VertexStreamPackageWriter().Write(
                largePsmb, cancelledStreamOutput, cancellation.Token));

        string[] stagingDirectories = [];
        string stagedVertices = string.Empty;
        bool stagedPayloadStarted = false;
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            stagingDirectories = Directory.GetDirectories(root, ".PortingStudio-VertexStreams-*");
            if (stagingDirectories.Length > 0)
            {
                stagedVertices = Path.Combine(stagingDirectories[0], "submeshes", "0000.vertices.bin");
                if (File.Exists(stagedVertices) && new FileInfo(stagedVertices).Length > 0)
                {
                    stagedPayloadStarted = true;
                    break;
                }
            }
            if (writeTask.IsCompleted)
                break;
            await Task.Delay(2);
        }

                cancellation.Cancel();

        bool cancellationObserved = false;
        try { await writeTask; }
        catch (OperationCanceledException) { cancellationObserved = true; }
        bool stagingCleaned = !Directory.GetDirectories(root, ".PortingStudio-VertexStreams-*").Any();
        Check("Vertex-stream writer cancels during staged vertex serialization",
            stagedPayloadStarted && cancellationObserved);
        Check("Cancelled vertex-stream conversion publishes no partial package and removes staging",
            !Directory.Exists(cancelledStreamOutput) && stagingCleaned);
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("UNEXPECTED TEST ERROR: " + ex);
    failed++;
}
finally
{
    try { if (Directory.Exists(root)) Directory.Delete(root, true); }
    catch { Console.Error.WriteLine("WARNING: test fixture cleanup failed: " + root); }
}

Console.WriteLine($"Xbox 360 vertex-stream tests: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

void Check(string name, bool condition)
{
    if (condition)
    {
        passed++;
        Console.WriteLine("PASS " + name);
    }
    else
    {
        failed++;
        Console.WriteLine("FAIL " + name);
    }
}

static void CreatePsmbFixture(
    string path, ushort version, int vertexCount = 3,
    float tangentX = 1f, float tangentZ = 0f, float tangentHandedness = 1f)
{
    if (vertexCount is < 3 or > ushort.MaxValue)
        throw new ArgumentOutOfRangeException(nameof(vertexCount));

    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
    writer.Write(Encoding.ASCII.GetBytes("PSMB"));
    writer.Write(version);
    writer.Write((ushort)0);
    writer.Write(1);
    writer.Write("fixture-material");
    writer.Write(vertexCount);
    writer.Write(3);
    writer.Write((byte)2);
    writer.Write((byte)0);
    writer.Write((ushort)0);

    for (int i = 0; i < vertexCount; i++)
    {
        float x = i switch { 0 => 0f, 1 => 1f, 2 => 0f, _ => i };
        float y = i == 2 ? 1f : 0f;
        float u = i % 2;
        float v = (i / 2) % 2;
        writer.Write(x);
        writer.Write(y);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(1f);
        writer.Write(u);
        writer.Write(v);
        if (version >= 2)
        {
            writer.Write(tangentX);
            writer.Write(0f);
            writer.Write(tangentZ);
            writer.Write(tangentHandedness);
        }
    }

    writer.Write((ushort)0);
    writer.Write((ushort)1);
    writer.Write((ushort)2);
}

static Xbox360VertexStreamManifest ReadManifest(string path) =>
    JsonSerializer.Deserialize<Xbox360VertexStreamManifest>(File.ReadAllText(path),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
    ?? throw new InvalidDataException("Test manifest could not be deserialized.");

static void WriteManifest(string path, Xbox360VertexStreamManifest manifest) =>
    File.WriteAllText(path, JsonSerializer.Serialize(manifest,
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));

static void DirectoryCopy(string source, string destination)
{
    Directory.CreateDirectory(destination);
    foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
        string relative = Path.GetRelativePath(source, file);
        string target = Path.Combine(destination, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target);
    }
}
