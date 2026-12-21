using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using PortingStudio.Services;

string root = Path.Combine(Path.GetTempPath(), "PortingStudioDependencyGraph_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int passed = 0;
int failed = 0;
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

try
{
    string models = Path.Combine(root, "models");
    string materials = Path.Combine(root, "materials");
    string textures = Path.Combine(root, "textures");
    Directory.CreateDirectory(models);
    Directory.CreateDirectory(materials);
    Directory.CreateDirectory(textures);

    File.WriteAllText(Path.Combine(models, "hero.obj"),
        "# deterministic dependency fixture\nmtllib ../materials/hero.mtl\no hero\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl Body\nf 1 2 3\n");
    File.WriteAllText(Path.Combine(models, "prop.obj"),
        "mtllib missing.mtl\no prop\nv 0 0 0\n");
    File.WriteAllText(Path.Combine(models, "unsafe.obj"),
        "mtllib ../../outside.mtl\no unsafe\nv 0 0 0\n");
    File.WriteAllText(Path.Combine(materials, "hero.mtl"),
        "newmtl Body\nKd 1 1 1\nmap_Kd ../textures/albedo.png\nmap_Ke \"../textures/emissive map.png\"\n" +
        "newmtl MissingMap\nKd 0.5 0.5 0.5\nmap_Kd ../textures/missing.png\n");
    // Dependency graph analysis checks path resolution and existence; it does not decode image payloads.
    File.WriteAllBytes(Path.Combine(textures, "albedo.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
    File.WriteAllBytes(Path.Combine(textures, "emissive map.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });

    PreparedPackageDependencyGraphResult result =
        new PreparedPackageDependencyGraphService().AnalyzeAndWrite(root);
    PreparedPackageDependencyGraph graph =
        JsonSerializer.Deserialize<PreparedPackageDependencyGraph>(File.ReadAllText(result.OutputPath))
        ?? throw new InvalidDataException("Dependency graph JSON could not be reopened.");

    Check("Inventories model, material and texture files",
        result.FilesInventoried == 6 && graph.Nodes.Count == 6);
    Check("Resolves OBJ-to-MTL dependency",
        graph.Edges.Any(edge => edge.SourcePath == "models/hero.obj" &&
            edge.Relationship == "mtllib" && edge.ResolvedTargetPath == "materials/hero.mtl" && edge.Resolved));
    Check("Resolves MTL-to-texture dependency",
        graph.Edges.Any(edge => edge.SourcePath == "materials/hero.mtl" &&
            edge.Relationship.Equals("map_Kd", StringComparison.OrdinalIgnoreCase) &&
            edge.ResolvedTargetPath == "textures/albedo.png" && edge.Resolved));
    Check("Resolves quoted texture paths containing spaces",
        graph.Edges.Any(edge => edge.SourcePath == "materials/hero.mtl" &&
            edge.Relationship.Equals("map_Ke", StringComparison.OrdinalIgnoreCase) &&
            edge.ResolvedTargetPath == "textures/emissive map.png" && edge.Resolved));
    Check("Reports missing material texture as unresolved",
        graph.Edges.Any(edge => edge.SourcePath == "materials/hero.mtl" &&
            edge.Reference == "../textures/missing.png" && !edge.Resolved) &&
        graph.UnresolvedReferenceCount == 3 && !graph.IsDependencyClosed);
    Check("Reports missing OBJ material library as unresolved",
        graph.Edges.Any(edge => edge.SourcePath == "models/prop.obj" &&
            edge.Relationship == "mtllib" && edge.Reference == "missing.mtl" && !edge.Resolved));
    Check("Rejects OBJ material-library path traversal",
        graph.Edges.Any(edge => edge.SourcePath == "models/unsafe.obj" &&
            edge.Relationship == "mtllib" && edge.Reference == "../../outside.mtl" && !edge.Resolved));
    string shaderPlanRelativePath = graph.MaterialShaderPlanRelativePath
        ?? throw new InvalidDataException("Generated graph omitted its shader-plan path.");
    string generatedShaderPlanPath = Path.Combine(root,
        shaderPlanRelativePath.Replace('/', Path.DirectorySeparatorChar));
    Check("Writes material shader translation planning metadata with a SHA-256 fingerprint",
        graph.MaterialShaderPlanRelativePath == "Xbox360-Preparation/Dependencies/material-shader-translation-plan.json" &&
        File.Exists(generatedShaderPlanPath) &&
        graph.MaterialShaderPlanSha256 is { Length: 64 } &&
        string.Equals(graph.MaterialShaderPlanSha256,
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(generatedShaderPlanPath))),
            StringComparison.OrdinalIgnoreCase));
    Check("Reopens dependency graph JSON with bounded graph records",
        graph.Schema == "PortingStudio.PreparedPackageDependencyGraph.v1" &&
        graph.Edges.Count == result.EdgesAnalyzed && graph.Warnings.Count > 0);

    PreparedPackageDependencyGraphVerificationResult verification =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    Check("Verifies generated graph nodes, resolved edges and shader plan",
        verification.IsValid && verification.NodesVerified == 6 &&
        verification.ResolvedEdgesVerified == 3 && verification.UnresolvedEdgesVerified == 3);

    byte[] graphBeforeCountTamper = File.ReadAllBytes(result.OutputPath);
    string countTamperedText = System.Text.Encoding.UTF8.GetString(graphBeforeCountTamper)
        .Replace("\"UnresolvedReferenceCount\": 3", "\"UnresolvedReferenceCount\": 4", StringComparison.Ordinal);
    File.WriteAllText(result.OutputPath, countTamperedText);
    PreparedPackageDependencyGraphVerificationResult tamperedCount =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    File.WriteAllBytes(result.OutputPath, graphBeforeCountTamper);
    Check("Rejects dependency graphs whose unresolved count overstates unresolved edges",
        !tamperedCount.IsValid && tamperedCount.Issues.Any(issue =>
            issue.Contains("does not exactly match", StringComparison.OrdinalIgnoreCase)));

    byte[] graphBeforeDuplicate = File.ReadAllBytes(result.OutputPath);
    string duplicatePropertyText = System.Text.Encoding.UTF8.GetString(graphBeforeDuplicate)
        .Replace("\"Schema\": \"PortingStudio.PreparedPackageDependencyGraph.v1\"",
            "\"Schema\": \"PortingStudio.PreparedPackageDependencyGraph.v1\", \"Schema\": \"PortingStudio.PreparedPackageDependencyGraph.v1\"",
            StringComparison.Ordinal);
    File.WriteAllText(result.OutputPath, duplicatePropertyText);
    bool duplicatePropertyRejected = false;
    try { _ = new PreparedPackageDependencyGraphVerifier().Verify(root); }
    catch (JsonException) { duplicatePropertyRejected = true; }
    File.WriteAllBytes(result.OutputPath, graphBeforeDuplicate);
    Check("Rejects duplicate dependency graph JSON properties", duplicatePropertyRejected);

    string unexpectedPath = Path.Combine(root, "textures", "added-after-graph.png");
    File.WriteAllBytes(unexpectedPath, new byte[] { 1, 2, 3 });
    PreparedPackageDependencyGraphVerificationResult addedFile =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    File.Delete(unexpectedPath);
    Check("Detects package files added after graph generation",
        !addedFile.IsValid && addedFile.Issues.Any(issue => issue.Contains("not present in the saved dependency graph", StringComparison.OrdinalIgnoreCase)));

    string albedoPath = Path.Combine(textures, "albedo.png");
    byte[] originalAlbedo = File.ReadAllBytes(albedoPath);
    File.AppendAllText(albedoPath, "tamper");
    PreparedPackageDependencyGraphVerificationResult tampered =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    File.WriteAllBytes(albedoPath, originalAlbedo);
    Check("Detects package files whose size changes after graph generation",
        !tampered.IsValid && tampered.Issues.Any(issue => issue.Contains("size changed", StringComparison.OrdinalIgnoreCase)));

    File.WriteAllBytes(albedoPath, originalAlbedo.Select(value => (byte)(value ^ 0x01)).ToArray());
    PreparedPackageDependencyGraphVerificationResult sameSizeTamper =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    File.WriteAllBytes(albedoPath, originalAlbedo);
    Check("Detects same-size package content changes with SHA-256",
        !sameSizeTamper.IsValid && sameSizeTamper.Issues.Any(issue =>
            issue.Contains("content hash changed", StringComparison.OrdinalIgnoreCase)));

    byte[] graphBeforeTamper = File.ReadAllBytes(result.OutputPath);
    string graphText = System.Text.Encoding.UTF8.GetString(graphBeforeTamper);
    string tamperedGraphText = graphText.Replace(
        "\"ResolvedTargetPath\": \"textures/albedo.png\"",
        "\"ResolvedTargetPath\": \"textures/ghost.png\"", StringComparison.Ordinal);
    File.WriteAllText(result.OutputPath, tamperedGraphText);
    PreparedPackageDependencyGraphVerificationResult tamperedEdge =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    File.WriteAllBytes(result.OutputPath, graphBeforeTamper);
    Check("Detects resolved edges that point to non-inventoried targets",
        !tamperedEdge.IsValid && tamperedEdge.Issues.Any(issue => issue.Contains("not inventoried", StringComparison.OrdinalIgnoreCase)));

    string alternateGraphPath = Path.Combine(textures, "alternate-graph.json");
    File.Copy(result.OutputPath, alternateGraphPath);
    PreparedPackageDependencyGraphVerificationResult alternateGraphLocation =
        new PreparedPackageDependencyGraphVerifier().Verify(root, alternateGraphPath);
    File.Delete(alternateGraphPath);
    Check("Rejects dependency graph reports outside the generated package-relative location",
        !alternateGraphLocation.IsValid && alternateGraphLocation.Issues.Any(issue =>
            issue.Contains("Dependency graph path does not match", StringComparison.OrdinalIgnoreCase)));

    byte[] graphBeforePlanPathTamper = File.ReadAllBytes(result.OutputPath);
    string planPathTamperedText = System.Text.Encoding.UTF8.GetString(graphBeforePlanPathTamper)
        .Replace(
            "\"MaterialShaderPlanRelativePath\": \"Xbox360-Preparation/Dependencies/material-shader-translation-plan.json\"",
            "\"MaterialShaderPlanRelativePath\": \"textures/albedo.png\"", StringComparison.Ordinal);
    File.WriteAllText(result.OutputPath, planPathTamperedText);
    PreparedPackageDependencyGraphVerificationResult tamperedPlanPath =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    File.WriteAllBytes(result.OutputPath, graphBeforePlanPathTamper);
    Check("Rejects a shader-plan path that could hide an inventoried package file",
        !tamperedPlanPath.IsValid && tamperedPlanPath.Issues.Any(issue =>
            issue.Contains("does not match the generated package-relative location", StringComparison.OrdinalIgnoreCase)));

    byte[] graphBeforeWarningTamper = File.ReadAllBytes(result.OutputPath);
    string oversizedWarningText = System.Text.Encoding.UTF8.GetString(graphBeforeWarningTamper)
        .Replace("\"Warnings\": [", "\"Warnings\": [\"" + new string('x', 4097) + "\",", StringComparison.Ordinal);
    File.WriteAllText(result.OutputPath, oversizedWarningText);
    bool oversizedWarningRejected = false;
    try { _ = new PreparedPackageDependencyGraphVerifier().Verify(root); }
    catch (InvalidDataException) { oversizedWarningRejected = true; }
    File.WriteAllBytes(result.OutputPath, graphBeforeWarningTamper);
    Check("Rejects dependency graph warning metadata exceeding the per-field bound",
        oversizedWarningRejected);

    string shaderPlanPath = Path.Combine(root,
        graph.MaterialShaderPlanRelativePath!.Replace('/', Path.DirectorySeparatorChar));
    byte[] shaderPlanBeforeTamper = File.ReadAllBytes(shaderPlanPath);
    File.AppendAllText(shaderPlanPath, " ");
    PreparedPackageDependencyGraphVerificationResult tamperedShaderPlan =
        new PreparedPackageDependencyGraphVerifier().Verify(root);
    File.WriteAllBytes(shaderPlanPath, shaderPlanBeforeTamper);
    Check("Detects shader-plan content changes even when its JSON remains valid",
        !tamperedShaderPlan.IsValid && tamperedShaderPlan.Issues.Any(issue =>
            issue.Contains("content hash changed", StringComparison.OrdinalIgnoreCase)));

    byte[] graphBeforeAuditTamper = File.ReadAllBytes(result.OutputPath);
    string auditTamperedText = System.Text.Encoding.UTF8.GetString(graphBeforeAuditTamper)
        .Replace("textures/albedo.png", "textures/audit-missing.png", StringComparison.Ordinal);
    File.WriteAllText(result.OutputPath, auditTamperedText);
    Xbox360PreparedPackageReadinessReport audit =
        new Xbox360PreparedPackageReadinessAuditor().Audit(root);
    File.WriteAllBytes(result.OutputPath, graphBeforeAuditTamper);
    Check("Prepared-package readiness audit detects a stale dependency graph",
        audit.Findings.Any(finding =>
            finding.Category == "Prepared-package dependency graph integrity" &&
            finding.Status == "FAIL"));

    byte[] graphHashBeforeRepeat = SHA256.HashData(File.ReadAllBytes(result.OutputPath));
    bool existingOutputRejected = false;
    try { _ = new PreparedPackageDependencyGraphService().AnalyzeAndWrite(root); }
    catch (IOException) { existingOutputRejected = true; }
    Check("Refuses to overwrite an existing dependency graph and shader plan",
        existingOutputRejected &&
        graphHashBeforeRepeat.SequenceEqual(SHA256.HashData(File.ReadAllBytes(result.OutputPath))));

    Console.WriteLine($"RESULT: {passed} passed, {failed} failed");
    if (failed != 0) Environment.ExitCode = 1;
}
finally
{
    try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    catch (Exception ex) { Console.Error.WriteLine("Cleanup warning: " + ex.Message); }
}
