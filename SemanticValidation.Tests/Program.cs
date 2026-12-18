using System.Numerics;
using System.Text.Json;
using PortingStudio.Services;

int passed = 0;
int failed = 0;
string root = Path.Combine(Path.GetTempPath(), "PortingStudioSemanticTests_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

void Check(string name, bool condition)
{
    if (condition) { passed++; Console.WriteLine("PASS " + name); }
    else { failed++; Console.WriteLine("FAIL " + name); }
}

string NewPackage(string name)
{
    string path = Path.Combine(root, name);
    Directory.CreateDirectory(Path.Combine(path, "Models"));
    Directory.CreateDirectory(Path.Combine(path, "Textures"));
    return path;
}

try
{
    var validator = new PreparedPackageSemanticValidator();

    string valid = NewPackage("valid");
    File.WriteAllText(Path.Combine(valid, "Models", "mesh.obj"),
        "mtllib \"materials library.mtl\"\nusemtl \"Spaced Material\"\n");
    File.WriteAllText(Path.Combine(valid, "Models", "materials library.mtl"),
        "newmtl \"Spaced Material\"\nmap_Kd -clamp on \"../Textures/albedo map.ppm\"\n");
    File.WriteAllText(Path.Combine(valid, "Textures", "albedo map.ppm"), "P3\n1 1\n255\n255 255 255\n");
    var validResult = validator.Validate(valid);
    Check("valid quoted OBJ/MTL/texture references pass", validResult.IsValid &&
        validResult.ObjFilesChecked == 1 && validResult.MaterialLibrariesChecked == 1 &&
        validResult.ReferencesChecked == 2);

    string skeletalPackage = NewPackage("skeletal-package");
    string skeletalSource = Path.Combine(root, "skeletal-source.psskel.json");
    var skeletalMesh = new SkeletalMeshData(
        new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) },
        new[] { new SkeletonJoint("root", -1, Matrix4x4.Identity) },
        new IReadOnlyList<BoneWeight>[]
        {
            new[] { new BoneWeight(0, 1f) },
            new[] { new BoneWeight(0, 1f) },
            new[] { new BoneWeight(0, 1f) }
        },
        new[] { 0, 1, 2 });
    new SkeletalInterchangeFileService().Save(skeletalSource, skeletalMesh);
    string skeletalDirectory = Path.Combine(skeletalPackage, "skeletal");
    Directory.CreateDirectory(skeletalDirectory);
    string packagedSkeletal = Path.Combine(skeletalDirectory, "skeleton.psskel.json");
    File.Copy(skeletalSource, packagedSkeletal);
    SkeletalPalettePartitionResult skeletalPartition =
        new SkeletalPalettePartitionService().Partition(skeletalMesh);
    string packagedPalette = Path.Combine(skeletalDirectory, "skeleton.pspalette.json");
    new SkeletalPalettePartitionFileService().Save(
        packagedPalette, "fixture.glb", skeletalPartition);
    string skinnedStreamDirectory = Path.Combine(skeletalDirectory, "SkinnedVertexStreams");
    new Xbox360SkinnedVertexStreamPackageWriter().Write(
        packagedSkeletal, packagedPalette, skinnedStreamDirectory);
    Directory.CreateDirectory(Path.Combine(skeletalPackage, "materials"));
    string skeletalMaterialSourceHash = new('A', 64);
    File.WriteAllText(Path.Combine(skeletalPackage, "materials", "materials.json"),
        JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            sourceFile = "fixture.glb",
            sourceSha256 = skeletalMaterialSourceHash,
            materialCount = 0,
            images = Array.Empty<object>(),
            materials = Array.Empty<object>()
        }));
    new SkeletalMaterialBindingFileService().Save(
        Path.Combine(skeletalDirectory, "material-bindings.json"),
        "fixture.glb", skeletalMaterialSourceHash,
        Path.Combine(skeletalPackage, "materials", "materials.json"),
        new[] { new GlbSkeletalPrimitiveMaterialBinding(0, null, 0, 3, 0, 3) });
    var skeletalResult = validator.Validate(skeletalPackage);
    Check("prepared-package semantic validation verifies paired skeletal interchange, palette and material bindings",
        skeletalResult.IsValid && skeletalResult.SkeletalInterchangesChecked == 1 &&
        skeletalResult.SkeletalPalettePartitionsChecked == 1 &&
        skeletalResult.SkinnedVertexStreamPackagesChecked == 1 &&
        skeletalResult.SkeletalMaterialBindingsChecked == 1);

    PreparedPackageDependencyGraphResult dependencyGraphResult =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(skeletalPackage);
    using (JsonDocument dependencyGraph = JsonDocument.Parse(File.ReadAllText(dependencyGraphResult.OutputPath)))
    {
        JsonElement edges = dependencyGraph.RootElement.GetProperty("Edges");
        bool bindingEdge = edges.EnumerateArray().Any(edge =>
            edge.GetProperty("Relationship").GetString() == "primitive-material-bindings" &&
            edge.GetProperty("Resolved").GetBoolean());
        bool manifestEdge = edges.EnumerateArray().Any(edge =>
            edge.GetProperty("Relationship").GetString() == "material-manifest" &&
            edge.GetProperty("Resolved").GetBoolean());
        Check("dependency graph resolves skeletal primitive bindings to their source material manifest",
            bindingEdge && manifestEdge);
    }

    string invalidGraphPackage = NewPackage("invalid-material-graph");
    string invalidGraphSkeletalDirectory = Path.Combine(invalidGraphPackage, "skeletal");
    string invalidGraphMaterialsDirectory = Path.Combine(invalidGraphPackage, "materials");
    Directory.CreateDirectory(invalidGraphSkeletalDirectory);
    Directory.CreateDirectory(invalidGraphMaterialsDirectory);
    File.Copy(packagedSkeletal, Path.Combine(invalidGraphSkeletalDirectory, "skeleton.psskel.json"));
    File.Copy(packagedPalette, Path.Combine(invalidGraphSkeletalDirectory, "skeleton.pspalette.json"));
    File.Copy(Path.Combine(skeletalDirectory, "material-bindings.json"),
        Path.Combine(invalidGraphSkeletalDirectory, "material-bindings.json"));
    var invalidGraphMaterialManifest = System.Text.Json.Nodes.JsonNode.Parse(
        File.ReadAllText(Path.Combine(skeletalPackage, "materials", "materials.json")))!.AsObject();
    invalidGraphMaterialManifest["sourceFile"] = "different-source.glb";
    File.WriteAllText(Path.Combine(invalidGraphMaterialsDirectory, "materials.json"),
        invalidGraphMaterialManifest.ToJsonString());
    PreparedPackageDependencyGraphResult invalidGraphResult =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(invalidGraphPackage);
    using (JsonDocument invalidGraph = JsonDocument.Parse(File.ReadAllText(invalidGraphResult.OutputPath)))
    {
        bool unresolvedBindingEdge = invalidGraph.RootElement.GetProperty("Edges").EnumerateArray().Any(edge =>
            edge.GetProperty("Relationship").GetString() == "primitive-material-bindings" &&
            !edge.GetProperty("Resolved").GetBoolean());
        Check("dependency graph rejects a material manifest from a different GLB source",
            invalidGraphResult.UnresolvedReferences > 0 && unresolvedBindingEdge);
    }

    string duplicateGraphPackage = NewPackage("duplicate-material-graph");
    string duplicateGraphSkeletalDirectory = Path.Combine(duplicateGraphPackage, "skeletal");
    string duplicateGraphMaterialsDirectory = Path.Combine(duplicateGraphPackage, "materials");
    Directory.CreateDirectory(duplicateGraphSkeletalDirectory);
    Directory.CreateDirectory(duplicateGraphMaterialsDirectory);
    File.Copy(packagedSkeletal, Path.Combine(duplicateGraphSkeletalDirectory, "skeleton.psskel.json"));
    File.Copy(packagedPalette, Path.Combine(duplicateGraphSkeletalDirectory, "skeleton.pspalette.json"));
    File.Copy(Path.Combine(skeletalDirectory, "material-bindings.json"),
        Path.Combine(duplicateGraphSkeletalDirectory, "material-bindings.json"));
    string duplicateGraphManifest = File.ReadAllText(Path.Combine(skeletalPackage, "materials", "materials.json"))
        .Replace("{", """{"schemaVersion":1,""", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(duplicateGraphMaterialsDirectory, "materials.json"), duplicateGraphManifest);
    PreparedPackageDependencyGraphResult duplicateGraphResult =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(duplicateGraphPackage);
    Check("dependency graph rejects duplicate GLB material manifest properties",
        duplicateGraphResult.UnresolvedReferences > 0 &&
        duplicateGraphResult.Warnings.Any(warning =>
            warning.Contains("duplicate", StringComparison.OrdinalIgnoreCase)));

    string oversizedImagePackage = NewPackage("oversized-image-inventory");
    string oversizedImageMaterialsDirectory = Path.Combine(oversizedImagePackage, "materials");
    Directory.CreateDirectory(oversizedImageMaterialsDirectory);
    File.WriteAllText(Path.Combine(oversizedImageMaterialsDirectory, "materials.json"),
        JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            sourceFile = "oversized.glb",
            sourceSha256 = new string('A', 64),
            materialCount = 0,
            images = Enumerable.Range(0, 9).Select(index => new
            {
                FileName = $"image_{index:D4}.png",
                ByteLength = 64 * 1024 * 1024,
                Sha256 = new string('A', 64)
            }).ToArray(),
            materials = Array.Empty<object>()
        }));
    PreparedPackageDependencyGraphResult oversizedImageResult =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(oversizedImagePackage);
    Check("dependency graph rejects GLB image inventories above the aggregate payload limit",
        oversizedImageResult.UnresolvedReferences > 0 &&
        oversizedImageResult.Warnings.Any(warning =>
            warning.Contains("512-MiB aggregate payload limit", StringComparison.OrdinalIgnoreCase)));

    string materialBindingPath = Path.Combine(skeletalDirectory, "material-bindings.json");
    string validMaterialBinding = File.ReadAllText(materialBindingPath);
    File.WriteAllText(materialBindingPath,
        validMaterialBinding.Replace("\"vertexCount\": 3", "\"vertexCount\": 2", StringComparison.Ordinal));
    var incompleteMaterialBindingResult = validator.Validate(skeletalPackage);
    Check("semantic validation rejects skeletal material bindings that do not cover all geometry",
        !incompleteMaterialBindingResult.IsValid && incompleteMaterialBindingResult.Issues.Any(x =>
            x.Contains("do not cover the complete sibling skeletal interchange geometry", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllText(materialBindingPath, validMaterialBinding);

    string materialManifestPath = Path.Combine(skeletalPackage, "materials", "materials.json");
    string validMaterialManifest = File.ReadAllText(materialManifestPath);
    var alteredManifest = System.Text.Json.Nodes.JsonNode.Parse(validMaterialManifest)!.AsObject();
    alteredManifest["sourceFile"] = "different-source.glb";
    File.WriteAllText(materialManifestPath, alteredManifest.ToJsonString());
    var mismatchedMaterialSourceResult = validator.Validate(skeletalPackage);
    Check("semantic validation rejects material manifests with a different source filename",
        !mismatchedMaterialSourceResult.IsValid && mismatchedMaterialSourceResult.Issues.Any(x =>
            x.Contains("same GLB source/material set", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllText(materialManifestPath, validMaterialManifest);

    File.WriteAllText(materialManifestPath,
        validMaterialManifest.Replace("{", """{"schemaVersion":1,""", StringComparison.Ordinal));
    var duplicateMaterialManifestResult = validator.Validate(skeletalPackage);
    Check("semantic validation rejects duplicate material-manifest properties",
        !duplicateMaterialManifestResult.IsValid && duplicateMaterialManifestResult.Issues.Any(x =>
            x.Contains("same GLB source/material set", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllText(materialManifestPath, validMaterialManifest);

    string streamVertexPayload = Directory.GetFiles(
        skinnedStreamDirectory, "*.vertices.bin", SearchOption.AllDirectories).Single();
    using (var payload = new FileStream(streamVertexPayload, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        int firstByte = payload.ReadByte();
        if (firstByte < 0) throw new Exception("Expected a non-empty skinned vertex payload.");
        payload.Position = 0;
        payload.WriteByte((byte)(firstByte ^ 0xFF));
        payload.Flush(true);
    }
    var damagedStreamResult = validator.Validate(skeletalPackage);
    Check("semantic validation rejects tampered skinned vertex-stream payloads",
        !damagedStreamResult.IsValid && damagedStreamResult.Issues.Any(x =>
            x.Contains("skinned vertex-stream payload verification failed", StringComparison.OrdinalIgnoreCase)));

    File.Delete(packagedPalette);
    var missingPaletteResult = validator.Validate(skeletalPackage);
    Check("missing skeletal palette sidecar is reported",
        !missingPaletteResult.IsValid && missingPaletteResult.Issues.Any(x =>
            x.Contains("no matching .pspalette.json", StringComparison.OrdinalIgnoreCase)));

    string missing = NewPackage("missing");
    File.WriteAllText(Path.Combine(missing, "Models", "mesh.obj"),
        "mtllib absent.mtl\nusemtl MissingMaterial\n");
    var missingResult = validator.Validate(missing);
    Check("missing MTL and undefined material references are reported", !missingResult.IsValid &&
        missingResult.Issues.Any(x => x.Contains("missing material library", StringComparison.OrdinalIgnoreCase)) &&
        missingResult.Issues.Any(x => x.Contains("not defined", StringComparison.OrdinalIgnoreCase)));

    string traversal = NewPackage("traversal");
    File.WriteAllText(Path.Combine(traversal, "Models", "mesh.obj"), "mtllib ../../outside.mtl\n");
    var traversalResult = validator.Validate(traversal);
    Check("package path traversal is rejected", !traversalResult.IsValid &&
        traversalResult.Issues.Any(x => x.Contains("unsafe material-library reference", StringComparison.OrdinalIgnoreCase)));

    string missingTexture = NewPackage("missing-texture");
    File.WriteAllText(Path.Combine(missingTexture, "Models", "mesh.obj"), "mtllib mesh.mtl\nusemtl Surface\n");
    File.WriteAllText(Path.Combine(missingTexture, "Models", "mesh.mtl"), "newmtl Surface\nmap_Kd absent.png\n");
    var textureResult = validator.Validate(missingTexture);
    Check("missing texture references are reported", !textureResult.IsValid &&
        textureResult.Issues.Any(x => x.Contains("missing texture", StringComparison.OrdinalIgnoreCase)));

    string undefinedMaterial = NewPackage("undefined-material");
    File.WriteAllText(Path.Combine(undefinedMaterial, "Models", "mesh.obj"),
        "mtllib mesh.mtl\nusemtl RequestedMaterial\n");
    File.WriteAllText(Path.Combine(undefinedMaterial, "Models", "mesh.mtl"), "newmtl DifferentMaterial\n");
    var undefinedMaterialResult = validator.Validate(undefinedMaterial);
    Check("material names must be defined by the referenced MTL libraries", !undefinedMaterialResult.IsValid &&
        undefinedMaterialResult.Issues.Any(x => x.Contains("not defined", StringComparison.OrdinalIgnoreCase)));

    string duplicateMaterial = NewPackage("duplicate-material");
    File.WriteAllText(Path.Combine(duplicateMaterial, "Models", "mesh.obj"),
        "mtllib mesh.mtl\\nusemtl Surface\\n");
    File.WriteAllText(Path.Combine(duplicateMaterial, "Models", "mesh.mtl"),
        "newmtl Surface\\nnewmtl Surface\\n");
    var duplicateMaterialResult = validator.Validate(duplicateMaterial);
    Check("duplicate material definitions in one MTL library are rejected",
        !duplicateMaterialResult.IsValid && duplicateMaterialResult.Issues.Any(x =>
            x.Contains("declared more than once", StringComparison.OrdinalIgnoreCase)));

    string unsafeTexture = NewPackage("unsafe-texture");
    File.WriteAllText(Path.Combine(unsafeTexture, "Models", "mesh.obj"), "mtllib mesh.mtl\n");
    File.WriteAllText(Path.Combine(unsafeTexture, "Models", "mesh.mtl"), "newmtl Surface\nmap_Kd ../../outside.png\n");
    var unsafeTextureResult = validator.Validate(unsafeTexture);
    Check("texture path traversal is rejected", !unsafeTextureResult.IsValid &&
        unsafeTextureResult.Issues.Any(x => x.Contains("unsafe texture reference", StringComparison.OrdinalIgnoreCase)));

    string noLibrary = NewPackage("no-library");
    File.WriteAllText(Path.Combine(noLibrary, "Models", "mesh.obj"), "usemtl Surface\n");
    var noLibraryResult = validator.Validate(noLibrary);
    Check("usemtl without a material library is reported", !noLibraryResult.IsValid &&
        noLibraryResult.Issues.Any(x => x.Contains("references no material library", StringComparison.OrdinalIgnoreCase)));

    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        bool cancellationObserved = false;
        try { validator.Validate(valid, cancelled.Token); }
        catch (OperationCanceledException) { cancellationObserved = true; }
        Check("validation honors pre-cancelled tokens", cancellationObserved);
    }

    var exporter = new PreparedPackageSemanticValidationReportExporter();
    string reportPath = exporter.Write(valid, validResult);
    string reportText = File.ReadAllText(reportPath);
    using JsonDocument reportJson = JsonDocument.Parse(reportText);
    Check("semantic report exports schema, validity and counts without absolute paths",
        reportJson.RootElement.GetProperty("schemaVersion").GetInt32() == 4 &&
        reportJson.RootElement.GetProperty("isValid").GetBoolean() &&
        reportJson.RootElement.GetProperty("skeletalMaterialBindingsChecked").GetInt32() == 0 &&
        !reportText.Contains(root, StringComparison.OrdinalIgnoreCase));
    string sourceProject = Path.Combine(root, "source-project");
    Directory.CreateDirectory(sourceProject);
    string manifestPath = Path.Combine(valid, "portingstudio-package-manifest.json");
    PreparedPackageManifest manifest = new PreparedPackageManifestService()
        .Create(valid, manifestPath, sourceProject, "Synthetic");
    PreparedPackageVerificationResult manifestVerification =
        new PreparedPackageManifestService().Verify(valid, manifestPath);
    Check("semantic report is covered by the package hash manifest when written before it",
        manifestVerification.IsValid && manifestVerification.VerifiedFileCount == manifest.FileCount);

    bool packageLocalExportRejected = false;
    try { exporter.Write(valid, validResult); }
    catch (InvalidOperationException) { packageLocalExportRejected = true; }
    Check("package-local report export is blocked after integrity manifest creation", packageLocalExportRejected);

    string externalReports = Path.Combine(root, "external-reports");
    Directory.CreateDirectory(externalReports);
    string externalReportPath = Path.Combine(externalReports, "semantic.json");
    string externalWritten = exporter.WriteToFile(externalReportPath, valid, validResult);
    Check("external report export leaves the prepared package manifest valid",
        File.Exists(externalWritten) && new PreparedPackageManifestService().Verify(valid, manifestPath).IsValid);

    bool internalExternalExportRejected = false;
    try { exporter.WriteToFile(Path.Combine(valid, "outside.json"), valid, validResult); }
    catch (InvalidOperationException) { internalExternalExportRejected = true; }
    Check("standalone report API rejects destinations inside the package", internalExternalExportRejected);

    string gateValid = NewPackage("gate-valid");
    File.WriteAllText(Path.Combine(gateValid, "Models", "mesh.obj"),
        "mtllib mesh.mtl\nusemtl Surface\n");
    File.WriteAllText(Path.Combine(gateValid, "Models", "mesh.mtl"),
        "newmtl Surface\nmap_Kd ../Textures/albedo.ppm\n");
    File.WriteAllText(Path.Combine(gateValid, "Textures", "albedo.ppm"), "synthetic texture");
    var gate = new PreparedPackageSemanticValidationGate();
    PreparedPackageSemanticValidationGateResult gateValidResult = gate.ValidateAndWrite(gateValid);
    Check("package-build semantic gate validates and writes its report before manifest creation",
        gateValidResult.Validation.IsValid && File.Exists(gateValidResult.ReportPath));
    string gateManifestPath = Path.Combine(gateValid, "portingstudio-package-manifest.json");
    PreparedPackageManifest gateManifest = new PreparedPackageManifestService()
        .Create(gateValid, gateManifestPath, sourceProject, "Synthetic");
    PreparedPackageVerificationResult gateManifestVerification =
        new PreparedPackageManifestService().Verify(gateValid, gateManifestPath);
    Check("package integrity manifest includes and verifies the semantic validation report",
        gateManifestVerification.IsValid &&
        gateManifest.Files.Any(file => file.RelativePath == "portingstudio-semantic-validation.json") &&
        gateManifestVerification.VerifiedFileCount == gateManifest.FileCount);

    string gateInvalid = NewPackage("gate-invalid");
    File.WriteAllText(Path.Combine(gateInvalid, "Models", "mesh.obj"),
        "mtllib mesh.mtl\nusemtl Surface\n");
    File.WriteAllText(Path.Combine(gateInvalid, "Models", "mesh.mtl"),
        "newmtl Surface\nmap_Kd absent.ppm\n");
    PreparedPackageSemanticValidationGateResult gateInvalidResult = gate.ValidateAndWrite(gateInvalid);
    Check("package-build semantic gate retains an issue report and marks invalid packages",
        !gateInvalidResult.Validation.IsValid && gateInvalidResult.Validation.Issues.Count > 0 &&
        File.Exists(gateInvalidResult.ReportPath) &&
        !File.Exists(Path.Combine(gateInvalid, "portingstudio-package-manifest.json")));

    using (var gateCancelled = new CancellationTokenSource())
    {
        gateCancelled.Cancel();
        bool gateCancellationObserved = false;
        try { gate.ValidateAndWrite(gateValid, gateCancelled.Token); }
        catch (OperationCanceledException) { gateCancellationObserved = true; }
        Check("package-build semantic gate honors cancellation before scanning", gateCancellationObserved);
    }
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine("FAIL unexpected exception: " + ex);
}
finally
{
    try { Directory.Delete(root, recursive: true); }
    catch (IOException) { }
    catch (UnauthorizedAccessException) { }
}

Console.WriteLine($"Semantic validation tests: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
