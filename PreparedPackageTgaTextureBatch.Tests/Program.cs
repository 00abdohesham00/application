using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PortingStudio.Services;
using PortingStudio.Core;

string temporaryRoot = Path.Combine(
    Path.GetTempPath(), "PortingStudio.PreparedTgaBatch.Tests." + Guid.NewGuid().ToString("N"));
string packageRoot = Path.Combine(temporaryRoot, "prepared-package");
Directory.CreateDirectory(packageRoot);
try
{
    string textureDirectory = Path.Combine(packageRoot, "textures");
    Directory.CreateDirectory(textureDirectory);
    string source = Path.Combine(textureDirectory, "hero-diffuse.tga");
    WriteTga(source);

    Assert(PreparedPackageTgaTextureBatchService.HasSources(packageRoot),
        "TGA discovery finds source images outside generated preparation output");
    PreparedPackageTgaTextureBatchResult result =
        await new PreparedPackageTgaTextureBatchService().ConvertAsync(
            packageRoot, Xbox360TextureEndianMode.None);
    Assert(result.SourcesDiscovered == 1 && result.PackagesGenerated == 1 &&
        result.UnsupportedSourcesSkipped == 0,
        "supported TGA source is converted into one package");
    Assert(result.Items.Single().PitchInBlocks == 32 &&
        result.Items.Single().EndianMode == Xbox360TextureEndianMode.None,
        "batch derives 32-pixel-aligned pitch and records the caller-selected endian mode");
    Assert(result.ReportPath is not null && File.Exists(result.ReportPath),
        "TGA batch publishes a report with its output packages");
    string firstPackageDirectory = Path.Combine(packageRoot, result.Items.Single().OutputRelativePath);
    string layoutDescriptorPath = Path.Combine(firstPackageDirectory,
        Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName);
    Assert(File.Exists(layoutDescriptorPath),
        "TGA batch package includes a schema-validated Xenos resource layout sidecar");
    Xbox360TextureResourcePackageVerificationReport layoutVerified =
        new Xbox360TextureResourcePackageVerifier().Verify(
            layoutDescriptorPath,
            Path.Combine(firstPackageDirectory, TgaXbox360TexturePackageBuilder.DataFileName));
    Assert(layoutVerified.IsValid &&
        string.Equals(layoutVerified.Layout?.PackageSha256, layoutVerified.PackageSha256,
            StringComparison.OrdinalIgnoreCase),
        "TGA package layout sidecar binds the declared RGBA8 surface, payload range and SHA-256 identity");
    byte[] descriptorBytesBeforeIdentityTamper = File.ReadAllBytes(layoutDescriptorPath);
    JsonNode descriptorIdentity = JsonNode.Parse(descriptorBytesBeforeIdentityTamper)!;
    descriptorIdentity["packageSha256"] = new string('0', 64);
    File.WriteAllText(layoutDescriptorPath, descriptorIdentity.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    TgaXbox360TextureVerificationReport changedDescriptorIdentity =
        new TgaXbox360TexturePackageVerifier().Verify(
            Path.Combine(firstPackageDirectory, TgaXbox360TexturePackageBuilder.ManifestFileName));
    Assert(!changedDescriptorIdentity.IsValid && changedDescriptorIdentity.Issues.Any(issue =>
        issue.Contains("layout descriptor", StringComparison.OrdinalIgnoreCase)),
        "standalone TGA package verifier rejects a sidecar with a mismatched package identity");
    File.WriteAllBytes(layoutDescriptorPath, descriptorBytesBeforeIdentityTamper);
    string tgaPayloadPath = Path.Combine(firstPackageDirectory, TgaXbox360TexturePackageBuilder.DataFileName);
    byte[] originalTgaPayload = File.ReadAllBytes(tgaPayloadPath);
    byte[] replacedTgaPayload = (byte[])originalTgaPayload.Clone();
    replacedTgaPayload[0] ^= 0x5a;
    File.WriteAllBytes(tgaPayloadPath, replacedTgaPayload);
    Xbox360TextureResourcePackageVerificationReport changedPayloadIdentity =
        new Xbox360TextureResourcePackageVerifier().Verify(layoutDescriptorPath, tgaPayloadPath);
    Assert(!changedPayloadIdentity.IsValid && changedPayloadIdentity.Errors.Any(issue =>
        issue.Contains("SHA-256 does not match", StringComparison.Ordinal)),
        "Xenos resource verifier rejects payload replacement against an unchanged layout sidecar");
    File.WriteAllBytes(tgaPayloadPath, originalTgaPayload);

    PreparedPackageTgaTextureBatchVerificationReport verified =
        new PreparedPackageTgaTextureBatchVerifier().Verify(packageRoot);
    Assert(verified.IsValid && verified.SourcesVerified == 1 &&
        verified.PackagesVerified == 1 && verified.UnsupportedSourcesVerified == 0 &&
        verified.TiledPayloadBytesVerified > 0,
        "TGA batch verifier replays the source conversion and reconciles package inventory: " +
        string.Join("; ", verified.Issues) + $" (sources={verified.SourcesVerified}, packages={verified.PackagesVerified}, payload={verified.TiledPayloadBytesVerified})");
    using (var cancelledPackageVerification = new CancellationTokenSource())
    {
        cancelledPackageVerification.Cancel();
        bool verifierCancellationObserved = false;
        try
        {
            new TgaXbox360TexturePackageVerifier().Verify(
                Path.Combine(firstPackageDirectory, TgaXbox360TexturePackageBuilder.ManifestFileName),
                source,
                cancelledPackageVerification.Token);
        }
        catch (OperationCanceledException) { verifierCancellationObserved = true; }
        Assert(verifierCancellationObserved,
            "standalone TGA package verifier propagates cancellation before hashing or replaying payloads");
    }
    Xbox360PreparedPackageReadinessReport tgaAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(packageRoot);
    Assert(tgaAudit.Findings.Any(finding =>
        finding.Category == "TGA texture batch reconciliation" && finding.Status == "PASS"),
        "aggregate readiness audit independently verifies the prepared-package TGA batch");

    byte[] originalLayoutDescriptor = File.ReadAllBytes(layoutDescriptorPath);
    JsonNode layoutJson = JsonNode.Parse(originalLayoutDescriptor)!;
    layoutJson["width"] = 3;
    File.WriteAllText(layoutDescriptorPath, layoutJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    PreparedPackageTgaTextureBatchVerificationReport changedLayout =
        new PreparedPackageTgaTextureBatchVerifier().Verify(packageRoot);
    Assert(!changedLayout.IsValid && changedLayout.Issues.Any(issue =>
        issue.Contains("layout descriptor", StringComparison.OrdinalIgnoreCase)),
        "TGA batch verifier rejects a layout sidecar that disagrees with the package manifest");
    File.WriteAllBytes(layoutDescriptorPath, originalLayoutDescriptor);
    byte[] originalBatchPayload = File.ReadAllBytes(tgaPayloadPath);
    byte[] changedBatchPayload = (byte[])originalBatchPayload.Clone();
    changedBatchPayload[^1] ^= 0x33;
    File.WriteAllBytes(tgaPayloadPath, changedBatchPayload);
    PreparedPackageTgaTextureBatchVerificationReport changedBatchPayloadReport =
        new PreparedPackageTgaTextureBatchVerifier().Verify(packageRoot);
    Assert(!changedBatchPayloadReport.IsValid && changedBatchPayloadReport.Issues.Any(issue =>
        issue.Contains("layout descriptor failed package verification", StringComparison.OrdinalIgnoreCase)),
        "TGA batch verifier detects payload replacement using the descriptor's package SHA-256");
    File.WriteAllBytes(tgaPayloadPath, originalBatchPayload);
    File.Delete(layoutDescriptorPath);
    PreparedPackageTgaTextureBatchVerificationReport missingLayout =
        new PreparedPackageTgaTextureBatchVerifier().Verify(packageRoot);
    Assert(!missingLayout.IsValid && missingLayout.Issues.Any(issue =>
        issue.Contains("missing its Xenos resource layout descriptor", StringComparison.Ordinal)),
        "TGA batch verifier rejects packages with a missing Xenos layout sidecar");
    File.WriteAllBytes(layoutDescriptorPath, originalLayoutDescriptor);

    string unreportedSource = Path.Combine(textureDirectory, "late-added.tga");
    WriteTga(unreportedSource);
    PreparedPackageTgaTextureBatchVerificationReport incompleteInventory =
        new PreparedPackageTgaTextureBatchVerifier().Verify(packageRoot);
    Assert(!incompleteInventory.IsValid && incompleteInventory.Issues.Any(issue =>
        issue.Contains("missing from the batch report", StringComparison.Ordinal)),
        "TGA batch verifier rejects source images omitted from the batch report");
    File.Delete(unreportedSource);

    byte[] originalSource = File.ReadAllBytes(source);
    byte[] modifiedSource = (byte[])originalSource.Clone();
    modifiedSource[^1] ^= 0x7f;
    File.WriteAllBytes(source, modifiedSource);
    PreparedPackageTgaTextureBatchVerificationReport changedSource =
        new PreparedPackageTgaTextureBatchVerifier().Verify(packageRoot);
    Assert(!changedSource.IsValid &&
        changedSource.Issues.Any(issue => issue.Contains("SHA-256")),
        "TGA batch verifier detects a changed source image");
    Xbox360PreparedPackageReadinessReport changedSourceAudit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(packageRoot);
    Assert(changedSourceAudit.Findings.Any(finding =>
        finding.Category == "TGA texture batch reconciliation" && finding.Status == "FAIL"),
        "aggregate readiness audit surfaces changed TGA source provenance");
    File.WriteAllBytes(source, originalSource);
    
    string unsupportedPackage = Path.Combine(temporaryRoot, "unsupported-package");
    Directory.CreateDirectory(unsupportedPackage);
    string unsupportedDirectory = Path.Combine(unsupportedPackage, "textures");
    Directory.CreateDirectory(unsupportedDirectory);
    WriteTga(Path.Combine(unsupportedDirectory, "unsupported.tga"), imageType: 0);
    PreparedPackageTgaTextureBatchResult unsupported =
        await new PreparedPackageTgaTextureBatchService().ConvertAsync(
            unsupportedPackage, Xbox360TextureEndianMode.Swap8In32);
    Assert(unsupported.SourcesDiscovered == 1 && unsupported.PackagesGenerated == 0 &&
        unsupported.UnsupportedSourcesSkipped == 1,
        "unsupported TGA variants are explicitly skipped instead of being treated as converted");
    PreparedPackageTgaTextureBatchVerificationReport unsupportedAudit =
        new PreparedPackageTgaTextureBatchVerifier().Verify(unsupportedPackage);
    Assert(unsupportedAudit.IsValid && unsupportedAudit.UnsupportedSourcesVerified == 1,
        "unsupported TGA skip inventory reconciles independently");
    using (var cancelledSkippedSourceAudit = new CancellationTokenSource())
    {
        cancelledSkippedSourceAudit.Cancel();
        bool skippedSourceAuditCancellationObserved = false;
        try
        {
            new PreparedPackageTgaTextureBatchVerifier().Verify(
                unsupportedPackage, cancelledSkippedSourceAudit.Token);
        }
        catch (OperationCanceledException) { skippedSourceAuditCancellationObserved = true; }
        Assert(skippedSourceAuditCancellationObserved,
            "TGA batch verifier propagates cancellation while validating unsupported-source inventory");
    }
    string skippedSource = Path.Combine(unsupportedDirectory, "unsupported.tga");
    string unsupportedReportPath = Path.Combine(unsupportedPackage, "Xbox360-Preparation", "TgaTexturePackages",
        PreparedPackageTgaTextureBatchService.ReportFileName);
    byte[] originalUnsupportedReport = File.ReadAllBytes(unsupportedReportPath);
    JsonNode incorrectSkippedLengthReport = JsonNode.Parse(originalUnsupportedReport)!;
    incorrectSkippedLengthReport["skipped"]![0]!["sourceBytes"] =
        incorrectSkippedLengthReport["skipped"]![0]!["sourceBytes"]!.GetValue<long>() + 1;
    File.WriteAllText(unsupportedReportPath,
        incorrectSkippedLengthReport.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    PreparedPackageTgaTextureBatchVerificationReport changedSkippedLength =
        new PreparedPackageTgaTextureBatchVerifier().Verify(unsupportedPackage);
    Assert(!changedSkippedLength.IsValid && changedSkippedLength.Issues.Any(issue =>
        issue.Contains("Skipped TGA source size changed", StringComparison.Ordinal)),
        "TGA batch verifier rejects a skipped-source report with a tampered byte count");
    File.WriteAllBytes(unsupportedReportPath, originalUnsupportedReport);

    byte[] originalUnsupported = File.ReadAllBytes(skippedSource);
    File.AppendAllText(skippedSource, "x");
    PreparedPackageTgaTextureBatchVerificationReport physicallyResizedSkippedSource =
        new PreparedPackageTgaTextureBatchVerifier().Verify(unsupportedPackage);
    Assert(!physicallyResizedSkippedSource.IsValid && physicallyResizedSkippedSource.Issues.Any(issue =>
        issue.Contains("Skipped TGA source size changed", StringComparison.Ordinal)),
        "TGA batch verifier detects a skipped source whose actual file length changed");
    File.WriteAllBytes(skippedSource, originalUnsupported);

    byte[] originalUnsupportedAgain = File.ReadAllBytes(skippedSource);
    byte[] replacedUnsupported = (byte[])originalUnsupportedAgain.Clone();
    replacedUnsupported[17] ^= 0x10;
    File.WriteAllBytes(skippedSource, replacedUnsupported);
    PreparedPackageTgaTextureBatchVerificationReport changedSkippedSource =
        new PreparedPackageTgaTextureBatchVerifier().Verify(unsupportedPackage);
    Assert(!changedSkippedSource.IsValid && changedSkippedSource.Issues.Any(issue =>
        issue.Contains("Skipped TGA source SHA-256 changed", StringComparison.Ordinal)),
        "TGA batch verifier detects replacement of an unsupported source image");
    File.WriteAllBytes(skippedSource, originalUnsupportedAgain);

    JsonNode oversizedSkippedInventory = JsonNode.Parse(originalUnsupportedReport)!;
    JsonArray oversizedSkippedEntries = new();
    for (int i = 0; i < 9; i++)
    {
        JsonNode entry = oversizedSkippedInventory["skipped"]![0]!.DeepClone();
        entry["sourceRelativePath"] = $"textures/oversized-{i}.tga";
        entry["sourceBytes"] = 512L * 1024 * 1024;
        oversizedSkippedEntries.Add(entry);
    }
    oversizedSkippedInventory["skipped"] = oversizedSkippedEntries;
    oversizedSkippedInventory["sourcesDiscovered"] = 9;
    oversizedSkippedInventory["unsupportedSourcesSkipped"] = 9;
    File.WriteAllText(unsupportedReportPath,
        oversizedSkippedInventory.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    PreparedPackageTgaTextureBatchVerificationReport oversizedSkippedReport =
        new PreparedPackageTgaTextureBatchVerifier().Verify(unsupportedPackage);
    Assert(!oversizedSkippedReport.IsValid && oversizedSkippedReport.Issues.Any(issue =>
        issue.Contains("4 GiB aggregate source-byte safety limit", StringComparison.Ordinal)),
        "TGA batch verifier rejects report inventories exceeding the aggregate source-byte limit");
    File.WriteAllBytes(unsupportedReportPath, originalUnsupportedReport);

    WriteTga(skippedSource);
    JsonNode unsupportedReport = JsonNode.Parse(File.ReadAllText(
        Path.Combine(unsupportedPackage, "Xbox360-Preparation", "TgaTexturePackages",
            PreparedPackageTgaTextureBatchService.ReportFileName)))!;
    byte[] supportedReplacement = File.ReadAllBytes(skippedSource);
    unsupportedReport["skipped"]![0]!["sourceBytes"] = supportedReplacement.LongLength;
    unsupportedReport["skipped"]![0]!["sourceSha256"] =
        Convert.ToHexString(SHA256.HashData(supportedReplacement));
    File.WriteAllText(
        Path.Combine(unsupportedPackage, "Xbox360-Preparation", "TgaTexturePackages",
            PreparedPackageTgaTextureBatchService.ReportFileName),
        unsupportedReport.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    PreparedPackageTgaTextureBatchVerificationReport falseSkip =
        new PreparedPackageTgaTextureBatchVerifier().Verify(unsupportedPackage);
    Assert(!falseSkip.IsValid && falseSkip.Issues.Any(issue =>
        issue.Contains("marked unsupported but decodes successfully", StringComparison.Ordinal)),
        "TGA batch verifier rejects a supported image falsely listed as skipped even when report hashes are reconciled");

    string preparationOnlyPackage = Path.Combine(temporaryRoot, "preparation-only-package");
    string generatedDirectory = Path.Combine(preparationOnlyPackage, "Xbox360-Preparation", "previous");
    Directory.CreateDirectory(generatedDirectory);
    WriteTga(Path.Combine(generatedDirectory, "generated.tga"));
    Assert(!PreparedPackageTgaTextureBatchService.HasSources(preparationOnlyPackage),
        "TGA discovery excludes generated preparation output to prevent recursive conversion");

    string cancelledPackage = Path.Combine(temporaryRoot, "cancelled-package");
    Directory.CreateDirectory(Path.Combine(cancelledPackage, "textures"));
    WriteTga(Path.Combine(cancelledPackage, "textures", "cancel.tga"));
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try
    {
        await new PreparedPackageTgaTextureBatchService().ConvertAsync(
            cancelledPackage, Xbox360TextureEndianMode.None, cancelled.Token);
        throw new Exception("pre-cancelled TGA batch should throw");
    }
    catch (OperationCanceledException) { }
    Assert(!Directory.Exists(Path.Combine(cancelledPackage, "Xbox360-Preparation")),
        "pre-cancelled TGA batch publishes no output");

    string tamperedReportPackage = Path.Combine(temporaryRoot, "tampered-report-package");
    Directory.CreateDirectory(Path.Combine(tamperedReportPackage, "textures"));
    WriteTga(Path.Combine(tamperedReportPackage, "textures", "report.tga"));
    PreparedPackageTgaTextureBatchResult reportResult =
        await new PreparedPackageTgaTextureBatchService().ConvertAsync(
            tamperedReportPackage, Xbox360TextureEndianMode.None);
    JsonNode report = JsonNode.Parse(File.ReadAllText(reportResult.ReportPath!))!;
    report["packagesGenerated"] = 0;
    File.WriteAllText(reportResult.ReportPath!, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Assert(!new PreparedPackageTgaTextureBatchVerifier().Verify(tamperedReportPackage).IsValid,
        "TGA batch verifier rejects tampered report totals");

    // AssetScene source inventories must require both Xenos texture stages even
    // when an attacker or accidental cleanup removes the output folders and reports.
    Provenance xenosAuditProvenance = Provenance.Synthetic("Xenos readiness fixture");
    var xenosAuditScene = new AssetScene
    {
        Name = "xenos-audit-fixture",
        Textures = new[]
        {
            new TextureAsset("texture:rgba", "rgba", xenosAuditProvenance,
                SurfaceKind.Texture2D, TextureFormat.Rgba8, ColorSpace.Srgb, AlphaMode.None,
                MemoryLayout.Linear, 4, 4, 1, 1,
                new[] { new MipLevel(0, 4, 4, 1, 0, 64) }, new byte[64]),
            new TextureAsset("texture:bc1", "bc1", xenosAuditProvenance,
                SurfaceKind.Texture2D, TextureFormat.Bc1, ColorSpace.Srgb, AlphaMode.None,
                MemoryLayout.Linear, 4, 4, 1, 1,
                new[] { new MipLevel(0, 4, 4, 1, 0, 8) }, new byte[8])
        }
    };
    string missingXenosPackage = Path.Combine(temporaryRoot, "missing-assetscene-xenos");
    string missingXenosSceneDirectory = Path.Combine(missingXenosPackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(missingXenosSceneDirectory);
    File.WriteAllBytes(Path.Combine(missingXenosSceneDirectory,
        "xenos-fixture.assetscene.v1.json"), AssetSceneJson.Serialize(xenosAuditScene));
    Xbox360PreparedPackageReadinessReport missingXenosReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(missingXenosPackage);
    Assert(missingXenosReadiness.Findings.Count(finding =>
            finding.Category == "AssetScene Xenos stage completeness" &&
            finding.Status == "FAIL") == 2 &&
        !missingXenosReadiness.IsInternallyConsistent,
        "readiness audit detects both absent Xenos texture stages from embedded AssetScene sources");

    string texturelessPackage = Path.Combine(temporaryRoot, "textureless-assetscene");
    string texturelessSceneDirectory = Path.Combine(texturelessPackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(texturelessSceneDirectory);
    File.WriteAllBytes(Path.Combine(texturelessSceneDirectory, "empty.assetscene.v1.json"),
        AssetSceneJson.Serialize(new AssetScene { Name = "textureless-fixture" }));
    Xbox360PreparedPackageReadinessReport texturelessReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(texturelessPackage);
    Assert(!texturelessReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos stage completeness"),
        "textureless AssetScenes do not require Xenos texture stages");

    string completeXenosPackage = Path.Combine(temporaryRoot, "complete-assetscene-xenos");
    string completeXenosSceneDirectory = Path.Combine(completeXenosPackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(completeXenosSceneDirectory);
    File.WriteAllBytes(Path.Combine(completeXenosSceneDirectory,
        "xenos-fixture.assetscene.v1.json"), AssetSceneJson.Serialize(xenosAuditScene));
    _ = new PreparedPackageAssetSceneXenosTextureBatchService().Convert(
        completeXenosPackage, Xbox360TextureEndianMode.Swap8In32);
    _ = new PreparedPackageAssetSceneXenosBlockTextureBatchService().Convert(
        completeXenosPackage, Xbox360TextureEndianMode.Swap8In32);
    Xbox360PreparedPackageReadinessReport completeXenosReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(completeXenosPackage);
    Assert(completeXenosReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos texture batch reconciliation" &&
            finding.Status == "PASS") &&
        completeXenosReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos BC texture batch reconciliation" &&
            finding.Status == "PASS") &&
        !completeXenosReadiness.Findings.Any(finding =>
            finding.Category == "AssetScene Xenos stage completeness" &&
            finding.Status == "FAIL"),
        "readiness audit accepts independently verified RGBA and BC AssetScene Xenos batches");

    // The BC AssetScene batch must reject pre-existing output without
    // disturbing files that belong to the caller's prepared package.
    string existingBlockOutputPackage = Path.Combine(temporaryRoot, "existing-block-output");
    string existingBlockSceneDirectory = Path.Combine(existingBlockOutputPackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(existingBlockSceneDirectory);
    File.WriteAllBytes(Path.Combine(existingBlockSceneDirectory, "scene.assetscene.v1.json"),
        AssetSceneJson.Serialize(xenosAuditScene));
    string existingBlockOutputDirectory = Path.Combine(existingBlockOutputPackage,
        "Xbox360-Preparation", "AssetSceneXenosBlockTextures");
    Directory.CreateDirectory(existingBlockOutputDirectory);
    string existingBlockSentinel = Path.Combine(existingBlockOutputDirectory, "keep.txt");
    File.WriteAllText(existingBlockSentinel, "preserve-existing-output");
    bool existingBlockOutputRejected = false;
    try
    {
        new PreparedPackageAssetSceneXenosBlockTextureBatchService().Convert(
            existingBlockOutputPackage, Xbox360TextureEndianMode.Swap8In32);
    }
    catch (IOException) { existingBlockOutputRejected = true; }
    Assert(existingBlockOutputRejected &&
        File.Exists(existingBlockSentinel) &&
        File.ReadAllText(existingBlockSentinel) == "preserve-existing-output",
        "AssetScene BC batch rejects an existing output directory without overwriting its contents");

    // Force a failure after the first scene has generated staged BC output.
    // The published output must remain absent and the temporary stage must be
    // removed, while both source AssetScene documents remain untouched.
    string rollbackBlockPackage = Path.Combine(temporaryRoot, "rollback-block-output");
    string rollbackBlockSceneDirectory = Path.Combine(rollbackBlockPackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(rollbackBlockSceneDirectory);
    string validRollbackScene = Path.Combine(rollbackBlockSceneDirectory, "a-valid.assetscene.v1.json");
    string invalidRollbackScene = Path.Combine(rollbackBlockSceneDirectory, "z-invalid.assetscene.v1.json");
    File.WriteAllBytes(validRollbackScene, AssetSceneJson.Serialize(xenosAuditScene));
    File.WriteAllText(invalidRollbackScene, "{");
    string rollbackPreparationDirectory = Path.Combine(rollbackBlockPackage, "Xbox360-Preparation");
    string rollbackBlockOutputDirectory = Path.Combine(rollbackPreparationDirectory,
        "AssetSceneXenosBlockTextures");
    Exception? rollbackFailure = null;
    try
    {
        new PreparedPackageAssetSceneXenosBlockTextureBatchService().Convert(
            rollbackBlockPackage, Xbox360TextureEndianMode.Swap8In32);
    }
    catch (Exception ex) { rollbackFailure = ex; }
    Assert(rollbackFailure is not null &&
        !Directory.Exists(rollbackBlockOutputDirectory) &&
        File.Exists(validRollbackScene) &&
        File.Exists(invalidRollbackScene) &&
        !Directory.EnumerateDirectories(rollbackPreparationDirectory,
            "AssetSceneXenosBlockTextures.staging-*", SearchOption.TopDirectoryOnly).Any(),
        "AssetScene BC batch rolls back staged payloads after a later source failure without altering inputs");

    string existingRgbaOutputPackage = Path.Combine(temporaryRoot, "existing-rgba-output");
    string existingRgbaSceneDirectory = Path.Combine(existingRgbaOutputPackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(existingRgbaSceneDirectory);
    File.WriteAllBytes(Path.Combine(existingRgbaSceneDirectory, "scene.assetscene.v1.json"),
        AssetSceneJson.Serialize(xenosAuditScene));
    string existingRgbaOutputDirectory = Path.Combine(existingRgbaOutputPackage,
        "Xbox360-Preparation", "AssetSceneXenosTextures");
    Directory.CreateDirectory(existingRgbaOutputDirectory);
    string existingRgbaSentinel = Path.Combine(existingRgbaOutputDirectory, "keep.txt");
    File.WriteAllText(existingRgbaSentinel, "preserve-existing-output");
    bool existingRgbaOutputRejected = false;
    try
    {
        new PreparedPackageAssetSceneXenosTextureBatchService().Convert(
            existingRgbaOutputPackage, Xbox360TextureEndianMode.Swap8In32);
    }
    catch (IOException) { existingRgbaOutputRejected = true; }
    Assert(existingRgbaOutputRejected &&
        File.Exists(existingRgbaSentinel) &&
        File.ReadAllText(existingRgbaSentinel) == "preserve-existing-output",
        "AssetScene RGBA batch rejects an existing output directory without overwriting its contents");

    string rollbackRgbaPackage = Path.Combine(temporaryRoot, "rollback-rgba-output");
    string rollbackRgbaSceneDirectory = Path.Combine(rollbackRgbaPackage,
        "Xbox360-Preparation", "AssetScenes");
    Directory.CreateDirectory(rollbackRgbaSceneDirectory);
    string validRollbackRgbaScene = Path.Combine(rollbackRgbaSceneDirectory, "a-valid.assetscene.v1.json");
    string invalidRollbackRgbaScene = Path.Combine(rollbackRgbaSceneDirectory, "z-invalid.assetscene.v1.json");
    File.WriteAllBytes(validRollbackRgbaScene, AssetSceneJson.Serialize(xenosAuditScene));
    File.WriteAllText(invalidRollbackRgbaScene, "{");
    string rollbackRgbaPreparationDirectory = Path.Combine(rollbackRgbaPackage, "Xbox360-Preparation");
    string rollbackRgbaOutputDirectory = Path.Combine(rollbackRgbaPreparationDirectory,
        "AssetSceneXenosTextures");
    Exception? rollbackRgbaFailure = null;
    try
    {
        new PreparedPackageAssetSceneXenosTextureBatchService().Convert(
            rollbackRgbaPackage, Xbox360TextureEndianMode.Swap8In32);
    }
    catch (Exception ex) { rollbackRgbaFailure = ex; }
    Assert(rollbackRgbaFailure is not null &&
        !Directory.Exists(rollbackRgbaOutputDirectory) &&
        File.Exists(validRollbackRgbaScene) &&
        File.Exists(invalidRollbackRgbaScene) &&
        !Directory.EnumerateDirectories(rollbackRgbaPreparationDirectory,
            "AssetSceneXenosTextures.staging-*", SearchOption.TopDirectoryOnly).Any(),
        "AssetScene RGBA batch rolls back staged payloads after a later source failure without altering inputs");

    string missingTextureBatchPackage = Path.Combine(temporaryRoot, "missing-dds-tga-batches");
    string missingTextureSourceDirectory = Path.Combine(missingTextureBatchPackage, "textures");
    Directory.CreateDirectory(missingTextureSourceDirectory);
    File.WriteAllBytes(Path.Combine(missingTextureSourceDirectory, "orphan.dds"), [0x44, 0x44, 0x53, 0x20]);
    WriteTga(Path.Combine(missingTextureSourceDirectory, "orphan.tga"));
    Assert(PreparedPackageDdsTextureBatchService.HasSources(missingTextureBatchPackage) &&
        PreparedPackageTgaTextureBatchService.HasSources(missingTextureBatchPackage),
        "DDS and TGA discovery both find external source textures before conversion");
    Xbox360PreparedPackageReadinessReport missingTextureBatchReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(missingTextureBatchPackage);
    Assert(missingTextureBatchReadiness.Findings.Any(finding =>
            finding.Category == "DDS texture batch reconciliation" && finding.Status == "FAIL") &&
        missingTextureBatchReadiness.Findings.Any(finding =>
            finding.Category == "TGA texture batch reconciliation" && finding.Status == "FAIL") &&
        !missingTextureBatchReadiness.IsInternallyConsistent,
        "aggregate readiness audit detects missing DDS and TGA reports when both output stages are absent");

    string preparationOnlyTexturePackage = Path.Combine(temporaryRoot, "preparation-only-textures");
    string preparationOnlyTextureDirectory = Path.Combine(preparationOnlyTexturePackage,
        "Xbox360-Preparation", "previous");
    Directory.CreateDirectory(preparationOnlyTextureDirectory);
    File.WriteAllBytes(Path.Combine(preparationOnlyTextureDirectory, "generated.dds"), [0x44, 0x44, 0x53, 0x20]);
    WriteTga(Path.Combine(preparationOnlyTextureDirectory, "generated.tga"));
    Assert(!PreparedPackageDdsTextureBatchService.HasSources(preparationOnlyTexturePackage) &&
        !PreparedPackageTgaTextureBatchService.HasSources(preparationOnlyTexturePackage),
        "DDS and TGA source discovery excludes generated preparation output and prevents recursive batches");

    string orphanTextureOutputPackage = Path.Combine(temporaryRoot, "orphan-texture-outputs");
    Directory.CreateDirectory(Path.Combine(orphanTextureOutputPackage,
        "Xbox360-Preparation", "TextureMipPackages"));
    Directory.CreateDirectory(Path.Combine(orphanTextureOutputPackage,
        "Xbox360-Preparation", "TgaTexturePackages"));
    Xbox360PreparedPackageReadinessReport orphanTextureOutputReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(orphanTextureOutputPackage);
    Assert(orphanTextureOutputReadiness.Findings.Any(finding =>
            finding.Category == "DDS texture batch reconciliation" && finding.Status == "FAIL") &&
        orphanTextureOutputReadiness.Findings.Any(finding =>
            finding.Category == "TGA texture batch reconciliation" && finding.Status == "FAIL"),
        "aggregate readiness audit rejects generated DDS/TGA output directories whose batch reports are missing");

    string orphanMaterialShaderOutputPackage = Path.Combine(temporaryRoot, "orphan-material-shader-output");
    Directory.CreateDirectory(Path.Combine(orphanMaterialShaderOutputPackage,
        "Xbox360-Preparation", "MaterialShaders"));
    Xbox360PreparedPackageReadinessReport orphanMaterialShaderReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(orphanMaterialShaderOutputPackage);
    Assert(orphanMaterialShaderReadiness.Findings.Any(finding =>
        finding.Category == "Material-shader batch reconciliation" && finding.Status == "FAIL"),
        "aggregate readiness audit rejects material-shader output directories whose batch report is missing");

    Console.WriteLine("Prepared-package TGA texture batch tests passed; 0 failures.");
}
finally
{
    try { Directory.Delete(temporaryRoot, true); } catch { }
}

static void WriteTga(string path, byte imageType = 2)
{
    byte[] bytes = new byte[imageType == 2 ? 18 + 12 : 18];
    bytes[2] = imageType;
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14, 2), 2);
    bytes[16] = 24;
    bytes[17] = 0x20;
    if (imageType == 2)
    {
        byte[] pixels =
        [
            0, 0, 255, 0, 255, 0,
            255, 0, 0, 255, 255, 255
        ];
        pixels.CopyTo(bytes, 18);
    }
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, bytes);
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception("Assertion failed: " + message);
}
