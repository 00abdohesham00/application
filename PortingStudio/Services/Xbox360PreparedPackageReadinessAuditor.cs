using System.Text.Json;
using System.Security.Cryptography;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record Xbox360PreparedPackageAuditFinding(
    string Category, string RelativePath, string Status, string Summary,
    IReadOnlyList<string> Details);

public sealed record Xbox360PreparedPackageReadinessReport(
    string Schema, DateTimeOffset GeneratedUtc, string PackageDirectory,
    bool IsInternallyConsistent, bool PackageIntegrityVerified, bool NativeXbox360BuildReady,
    int FilesDiscovered, int ChecksPassed, int ChecksFailed, int ChecksInformational,
    IReadOnlyList<Xbox360PreparedPackageAuditFinding> Findings,
    IReadOnlyList<string> NativeBuildBlockers);

/// <summary>
/// Runs the existing package, semantic, mesh, skeletal, material and texture
/// verifiers as one read-only audit. Passing means discovered intermediates
/// agree with their schemas; it never claims native XDK/XPR serialization,
/// compiled Xbox 360 GPU shaders or executable/runtime readiness.
/// </summary>
public sealed class Xbox360PreparedPackageReadinessAuditor
{
    private const int MaximumEntries = 250_000;
    private const int MaximumFindings = 20_000;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public Xbox360PreparedPackageReadinessReport Audit(
        string packageDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageDirectory));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package audit root");

        string[] files = EnumerateFiles(root, cancellationToken);
        var findings = new List<Xbox360PreparedPackageAuditFinding>();
        int passed = 0, failed = 0, informational = 0;

        void Add(string category, string path, string status, string summary,
            IEnumerable<string>? details = null)
        {
            if (findings.Count >= MaximumFindings)
                throw new InvalidDataException("Package audit exceeds its finding limit.");
            findings.Add(new(category, ToRelative(root, path), status, summary,
                (details ?? []).Take(64).ToArray()));
            if (status == "PASS") passed++;
            else if (status == "FAIL") failed++;
            else informational++;
        }

        void Run(string category, string path, Action verify, string success)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                verify();
                Add(category, path, "PASS", success);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                InvalidDataException or ArgumentException or InvalidOperationException or
                JsonException or AssetSceneFormatException or OverflowException or NotSupportedException)
            {
                Add(category, path, "FAIL", ex.Message);
            }
        }

        Run("Semantic dependencies", root, () =>
        {
            PreparedPackageSemanticValidationResult result =
                new PreparedPackageSemanticValidator().Validate(root, cancellationToken);
            if (!result.IsValid)
                throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
        }, "OBJ, MTL, texture references and supported skeletal sidecars passed semantic validation.");

        string preparedAssetSceneRoot = Path.Combine(root, "Xbox360-Preparation", "AssetScenes");
        bool preparedAssetSceneHasEmbeddedTextures = false;
        string[] assetSceneDocuments = files.Where(path =>
                Path.GetFileName(path).Equals("assetscene.v1.json", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).EndsWith(".assetscene.v1.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string assetScenePath in assetSceneDocuments)
        {
            Run("AssetScene structural and dependency integrity", assetScenePath, () =>
            {
                AssetScene scene = AssetSceneJson.Read(assetScenePath);
                if (IsWithin(preparedAssetSceneRoot, assetScenePath) && scene.Textures.Count > 0)
                    preparedAssetSceneHasEmbeddedTextures = true;
                ValidationReport validation = AssetSceneValidator.Validate(scene, cancellationToken);
                if (!validation.IsValid)
                {
                    string[] errors = validation.Findings
                        .Where(finding => finding.Severity == Severity.Error)
                        .Take(64)
                        .Select(finding => $"{finding.RuleId}: {finding.Location}: {finding.Message}")
                        .ToArray();
                    throw new InvalidDataException("AssetScene structural validation failed: " +
                        string.Join(Environment.NewLine, errors));
                }

                AssetSceneDependencyGraph graph = AssetSceneDependencyGraphBuilder.Build(scene);
                if (!graph.IsDependencyClosed)
                {
                    string[] unresolved = graph.Edges.Where(edge => !edge.Resolved).Take(64)
                        .Select(edge => $"{edge.SourceKind}:{edge.SourceId} --{edge.Relationship}--> {edge.TargetKind}:{edge.TargetId}")
                        .ToArray();
                    throw new InvalidDataException(
                        $"{graph.UnresolvedReferenceCount:N0} AssetScene dependency reference(s) are unresolved: " +
                        string.Join(Environment.NewLine, unresolved));
                }
            }, "AssetScene v1 schema, structural validation and typed mesh/material/texture/skeleton/animation dependencies verified.");

            string sceneFileName = Path.GetFileName(assetScenePath);
            string dependencyManifestName = sceneFileName.Equals("assetscene.v1.json", StringComparison.OrdinalIgnoreCase)
                ? "assetscene.dependencies.v1.json"
                : sceneFileName[..^".assetscene.v1.json".Length] + ".assetscene.dependencies.v1.json";
            string dependencyManifestPath = Path.Combine(Path.GetDirectoryName(assetScenePath)!, dependencyManifestName);
            if (File.Exists(dependencyManifestPath))
            {
                Run("AssetScene dependency manifest integrity", dependencyManifestPath, () =>
                {
                    var manifestInfo = new FileInfo(dependencyManifestPath);
                    if (manifestInfo.Length is <= 0 or > 64L * 1024 * 1024)
                        throw new InvalidDataException("AssetScene dependency manifest is empty or exceeds the 64 MiB audit limit.");
                    byte[] manifestBytes = File.ReadAllBytes(dependencyManifestPath);
                    using JsonDocument document = JsonDocument.Parse(manifestBytes, new JsonDocumentOptions { MaxDepth = 64 });
                    RejectDuplicateJsonProperties(document.RootElement, "$");
                    AssetScene pairedScene = AssetSceneJson.Read(assetScenePath);
                    AssetSceneDependencyManifest? manifest = document.RootElement.Deserialize<AssetSceneDependencyManifest>(JsonOptions);
                    if (manifest is null || manifest.Schema != AssetSceneDependencyGraphBuilder.CurrentSchema ||
                        manifest.Graph is null || manifest.Graph.Nodes is null || manifest.Graph.Edges is null)
                        throw new InvalidDataException("AssetScene dependency manifest header or graph collections are missing or unsupported.");

                    string actualSceneHash;
                    using (var sceneStream = new FileStream(assetScenePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        actualSceneHash = Convert.ToHexString(SHA256.HashData(sceneStream));
                    if (!string.Equals(manifest.AssetSceneSha256, actualSceneHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Dependency manifest SHA-256 does not match the exact paired AssetScene document.");

                    AssetSceneDependencyGraph expectedGraph = AssetSceneDependencyGraphBuilder.Build(pairedScene);
                    if (!expectedGraph.IsDependencyClosed || !manifest.Graph.IsDependencyClosed ||
                        manifest.Graph.UnresolvedReferenceCount != 0 ||
                        manifest.Graph.Schema != AssetSceneDependencyGraphBuilder.CurrentSchema)
                        throw new InvalidDataException("Dependency manifest contains unresolved or unsupported dependency graph data.");

                    byte[] expectedGraphBytes = JsonSerializer.SerializeToUtf8Bytes(expectedGraph, JsonOptions);
                    byte[] actualGraphBytes = JsonSerializer.SerializeToUtf8Bytes(manifest.Graph, JsonOptions);
                    if (!expectedGraphBytes.AsSpan().SequenceEqual(actualGraphBytes))
                        throw new InvalidDataException("Dependency manifest graph does not exactly match the paired AssetScene dependency graph.");
                }, "Dependency manifest schema, paired AssetScene SHA-256, dependency closure and exact typed graph contents verified.");
            }
            else
            {
                Add("AssetScene dependency manifest integrity", dependencyManifestPath, "INFO",
                    "No paired AssetScene dependency manifest was found; structural and dependency validation still ran directly against the scene.");
            }
        }
        if (assetSceneDocuments.Length == 0)
            Add("AssetScene structural and dependency integrity", root, "INFO",
                "No AssetScene v1 documents were discovered in the prepared package.");

        string[] assetSceneBatchReports = Find(files, "assetscene-batch-report.json");
        foreach (string batchReportPath in assetSceneBatchReports)
        {
            Run("AssetScene batch reconciliation", batchReportPath, () =>
            {
                var info = new FileInfo(batchReportPath);
                if (info.Length is <= 0 or > 64L * 1024 * 1024)
                    throw new InvalidDataException("AssetScene batch report is empty or exceeds the 64 MiB audit limit.");
                byte[] bytes = File.ReadAllBytes(batchReportPath);
                using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
                RejectDuplicateJsonProperties(document.RootElement, "$");
                PreparedPackageAssetSceneBatchReport? report =
                    document.RootElement.Deserialize<PreparedPackageAssetSceneBatchReport>(JsonOptions);
                if (report is null || report.Schema != "PortingStudio.PreparedPackageAssetSceneBatch.v1" ||
                    report.Items is null || report.SourcesDiscovered < 1 ||
                    report.ScenesWritten != report.SourcesDiscovered ||
                    report.Items.Count != report.ScenesWritten || report.MeshesWritten < 0 ||
                    report.MaterialsWritten < 0 || report.TexturesWritten < 0)
                    throw new InvalidDataException("AssetScene batch report header or aggregate counts are invalid.");

                var expectedScenes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var expectedManifests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int meshes = 0, materials = 0, textures = 0;
                foreach (PreparedPackageAssetSceneBatchItem? item in report.Items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (item is null ||
                        !PathGuard.IsSafeRelative(item.SourceRelativePath, out _) ||
                        !PathGuard.IsSafeRelative(item.SceneRelativePath, out _) ||
                        !PathGuard.IsSafeRelative(item.DependencyManifestRelativePath, out _) ||
                        item.SourceRelativePath.Contains('\\') ||
                        item.SceneRelativePath.Contains('\\') ||
                        item.DependencyManifestRelativePath.Contains('\\') ||
                        !item.SourceRelativePath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) ||
                        !item.SceneRelativePath.EndsWith(".assetscene.v1.json", StringComparison.OrdinalIgnoreCase) ||
                        !item.DependencyManifestRelativePath.EndsWith(".assetscene.dependencies.v1.json", StringComparison.OrdinalIgnoreCase) ||
                        !IsSha256(item.SourceSha256) || !IsSha256(item.SceneSha256) ||
                        !IsSha256(item.DependencyManifestSha256) || item.MeshCount < 1 ||
                        item.MaterialCount < 0 || item.TextureCount < 0 || item.WarningCount < 0 ||
                        !expectedScenes.Add(item.SceneRelativePath) ||
                        !expectedManifests.Add(item.DependencyManifestRelativePath))
                        throw new InvalidDataException("AssetScene batch report contains an unsafe, duplicate or incomplete item.");

                    string sourcePath = Path.GetFullPath(Path.Combine(root, item.SourceRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                    string scenePath = Path.GetFullPath(Path.Combine(root, item.SceneRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                    string manifestPath = Path.GetFullPath(Path.Combine(root, item.DependencyManifestRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                    if (!IsWithin(root, sourcePath) || !IsWithin(root, scenePath) || !IsWithin(root, manifestPath) ||
                        !File.Exists(sourcePath) || !File.Exists(scenePath) || !File.Exists(manifestPath))
                        throw new InvalidDataException("AssetScene batch report references a missing or escaping source/output file.");
                    if (!string.Equals(ComputeSha256File(sourcePath), item.SourceSha256, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(ComputeSha256File(scenePath), item.SceneSha256, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(ComputeSha256File(manifestPath), item.DependencyManifestSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"AssetScene batch source/output hash mismatch for {item.SourceRelativePath}.");
                    AssetScene scene = AssetSceneJson.Read(scenePath);
                    if (scene.Meshes.Count != item.MeshCount ||
                        scene.Materials.Count != item.MaterialCount ||
                        scene.Textures.Count != item.TextureCount)
                        throw new InvalidDataException($"AssetScene batch item counts do not match its document: {item.SourceRelativePath}.");
                    meshes = checked(meshes + item.MeshCount);
                    materials = checked(materials + item.MaterialCount);
                    textures = checked(textures + item.TextureCount);
                }

                string batchDirectory = Path.GetDirectoryName(batchReportPath)!;
                var actualScenes = files.Where(file => IsWithin(batchDirectory, file) &&
                    Path.GetFileName(file).EndsWith(".assetscene.v1.json", StringComparison.OrdinalIgnoreCase))
                    .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var actualManifests = files.Where(file => IsWithin(batchDirectory, file) &&
                    Path.GetFileName(file).EndsWith(".assetscene.dependencies.v1.json", StringComparison.OrdinalIgnoreCase))
                    .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!expectedScenes.SetEquals(actualScenes) || !expectedManifests.SetEquals(actualManifests))
                    throw new InvalidDataException("AssetScene batch report does not describe the exact scene and dependency-manifest file set.");
                if (meshes != report.MeshesWritten || materials != report.MaterialsWritten || textures != report.TexturesWritten)
                    throw new InvalidDataException("AssetScene batch report mesh/material/texture totals do not match its items.");
            }, "Batch report source mappings, exact scene/manifest inventory, geometry/material/texture totals and source/output SHA-256 hashes verified.");
        }
        if (assetSceneBatchReports.Length == 0 &&
            assetSceneDocuments.Any(file => IsWithin(Path.Combine(root, "Xbox360-Preparation", "AssetScenes"), file)))
            Add("AssetScene batch reconciliation", Path.Combine(root, "Xbox360-Preparation", "AssetScenes"), "FAIL",
                "Prepared-package AssetScene batch documents were found without their batch reconciliation report.");

        string[] assetSceneXenosTextureReports = Find(files, PreparedPackageAssetSceneXenosTextureBatchService.ReportFileName);
        foreach (string textureReportPath in assetSceneXenosTextureReports)
        {
            Run("AssetScene Xenos texture batch reconciliation", textureReportPath, () =>
            {
                PreparedPackageAssetSceneXenosTextureBatchService verifier = new();
                _ = verifier.Verify(root, textureReportPath, cancellationToken);
            }, "Source AssetScene hashes, texture payload hashes, explicit Xenos settings, exact tiled-payload inventory and deterministic re-encoding verified.");
        }
        if (assetSceneXenosTextureReports.Length == 0 &&
            Directory.Exists(Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosTextures")))
            Add("AssetScene Xenos texture batch reconciliation",
                Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosTextures"), "FAIL",
                "AssetScene Xenos texture outputs were found without their batch reconciliation report.");

        string[] assetSceneXenosBlockTextureReports = Find(files, PreparedPackageAssetSceneXenosBlockTextureBatchService.ReportFileName);
        foreach (string blockTextureReportPath in assetSceneXenosBlockTextureReports)
        {
            Run("AssetScene Xenos BC texture batch reconciliation", blockTextureReportPath, () =>
            {
                PreparedPackageAssetSceneXenosBlockTextureBatchService verifier = new();
                _ = verifier.Verify(root, blockTextureReportPath, cancellationToken);
            }, "Source AssetScene hashes, BC payload and per-mip hashes, explicit block pitch/endian settings, resource descriptors, exact output inventory and deterministic re-encoding verified.");
        }
        if (assetSceneXenosBlockTextureReports.Length == 0 &&
            Directory.Exists(Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosBlockTextures")))
            Add("AssetScene Xenos BC texture batch reconciliation",
                Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosBlockTextures"), "FAIL",
                "AssetScene Xenos BC texture outputs were found without their batch reconciliation report.");

        // The pipeline emits both AssetScene Xenos texture batch reports whenever
        // an AssetScene contains embedded textures. Reconcile expected stages from
        // the source scenes, even when both output folders and reports were deleted.
        if (preparedAssetSceneHasEmbeddedTextures &&
            assetSceneXenosTextureReports.Length == 0 &&
            !Directory.Exists(Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosTextures")))
            Add("AssetScene Xenos stage completeness", preparedAssetSceneRoot, "FAIL",
                "Embedded AssetScene textures were discovered, but both the RGBA/BGRA Xenos texture outputs and their batch report are missing.");
        if (preparedAssetSceneHasEmbeddedTextures &&
            assetSceneXenosBlockTextureReports.Length == 0 &&
            !Directory.Exists(Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosBlockTextures")))
            Add("AssetScene Xenos stage completeness", preparedAssetSceneRoot, "FAIL",
                "Embedded AssetScene textures were discovered, but both the BC Xenos texture outputs and their batch report are missing.");

        bool packageIntegrityVerified = false;
        string packageManifest = Path.Combine(root, "portingstudio-package-manifest.json");
        if (File.Exists(packageManifest))
        {
            Run("Package integrity", packageManifest, () =>
            {
                PreparedPackageVerificationResult result =
                    new PreparedPackageManifestService().Verify(root, packageManifest, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
                packageIntegrityVerified = true;
            }, "Package inventory, file sizes, hashes and exact file set verified.");
        }
        else Add("Package integrity", packageManifest, "INFO",
            "No prepared-package integrity manifest was found; package-wide hashes were not checked.");

        string skeletalPackageManifest = Path.Combine(root, PreparedPackageSkeletalAssetService.PackageManifestFileName);
        if (File.Exists(skeletalPackageManifest))
        {
            Run("Skeletal package integrity", skeletalPackageManifest, () =>
            {
                PreparedPackageVerificationResult result =
                    new PreparedPackageManifestService().Verify(root, skeletalPackageManifest, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "Supplemental skeletal package inventory, file sizes, hashes and exact file set verified.");
        }
        else
            Add("Skeletal package integrity", root, "INFO",
                "No supplemental skeletal package manifest was discovered; skeletal output files are checked by their individual verifiers.");

        string[] sampleKitManifests = Find(files, PortingSampleKitService.ManifestFileName);
        foreach (string sampleManifest in sampleKitManifests)
        {
            string sampleDirectory = Path.GetDirectoryName(sampleManifest)!;
            Run("Authorized sample-kit evidence", sampleManifest, () =>
            {
                PortingSampleKitVerificationReport result =
                    new PortingSampleKitVerifier().Verify(sampleDirectory, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(
                        $"Sample kit verified {result.FilesVerified}/{result.FilesDeclared} payloads: " +
                        string.Join("; ", result.Issues.Take(64)));
            }, "Explicitly selected sample-kit payload inventory, sizes and SHA-256 hashes verified.");
        }
        if (sampleKitManifests.Length == 0)
            Add("Authorized sample-kit evidence", root, "INFO",
                "No authorized sample-kit manifest was discovered; no real source samples were validated by this audit.");

        string meshConversionReport = Path.Combine(root, "Xbox360-Preparation", "IntermediateMeshes", "mesh-conversion-report.json");
        if (File.Exists(meshConversionReport))
        {
            Run("Intermediate mesh conversion", meshConversionReport, () =>
            {
                PreparedPackageMeshConversionVerificationResult result =
                    new PreparedPackageMeshConversionReportVerifier().Verify(root, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "Converted PSMB files, report inventory, geometry totals and SHA-256 hashes verified.");
        }
        else if (files.Any(path => Path.GetExtension(path).Equals(".psmb", StringComparison.OrdinalIgnoreCase)))
        {
            Add("Intermediate mesh conversion", root, "FAIL",
                "PSMB intermediates were discovered, but their batch conversion report is missing.");
        }
        else
        {
            Add("Intermediate mesh conversion", root, "INFO",
                "No prepared-package PSMB mesh conversion batch was discovered.");
        }

        string[] vertexManifests = Find(files, Xbox360VertexStreamPackageWriter.ManifestFileName);
        var vertexPackageDirectories = new HashSet<string>(
            vertexManifests.Select(path => Path.GetDirectoryName(path)!),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string manifest in vertexManifests)
        {
            string directory = Path.GetDirectoryName(manifest)!;
            Run("Static vertex streams", manifest, () =>
            {
                Xbox360VertexStreamPackageVerificationReport result =
                    new Xbox360VertexStreamPackageVerifier().Verify(directory, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "Vertex/index payload hashes, declarations, finite attributes and index bounds verified.");
        }
        foreach (string orphan in files.Where(path =>
            (Path.GetFileName(path).EndsWith(".vertices.bin", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(path).EndsWith(".indices.bin", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "submeshes",
                StringComparison.OrdinalIgnoreCase) &&
            !vertexPackageDirectories.Contains(Directory.GetParent(Path.GetDirectoryName(path)!)!.FullName)))
            Add("Static vertex streams", orphan, "FAIL",
                "A static vertex/index payload was found without its package manifest.");
        if (vertexManifests.Length == 0 && !files.Any(path =>
            string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "submeshes",
                StringComparison.OrdinalIgnoreCase) &&
            (Path.GetFileName(path).EndsWith(".vertices.bin", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(path).EndsWith(".indices.bin", StringComparison.OrdinalIgnoreCase))))
            Add("Static vertex streams", root, "INFO", "No static vertex-stream intermediate package was discovered.");

        string vertexBatchReport = Path.Combine(root, "Xbox360-Preparation", "VertexStreams", "vertex-stream-batch-report.json");
        if (File.Exists(vertexBatchReport))
        {
            Run("Vertex-stream batch reconciliation", vertexBatchReport, () =>
            {
                PreparedPackageVertexStreamBatchVerificationResult result =
                    new PreparedPackageVertexStreamBatchReportVerifier().Verify(root, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "Batch source mapping, per-model manifests, geometry totals and verified file counts reconcile.");
        }
        else
        {
            Run("Vertex-stream batch reconciliation", root, () =>
            {
                string vertexBatchOutput = Path.Combine(
                    root, "Xbox360-Preparation", "VertexStreams");
                if (PreparedPackageVertexStreamBatchService.HasSources(root, cancellationToken) ||
                    Directory.Exists(vertexBatchOutput) || File.Exists(vertexBatchOutput))
                    throw new InvalidDataException(
                        "PSMB source intermediates or generated vertex-stream outputs were discovered, but their batch reconciliation report is missing.");
            }, "No prepared PSMB sources or generated vertex-stream batch outputs were discovered; no batch report is required.");
        }

        string[] skinnedManifests = Find(files, Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName);
        var skinnedPackageDirectories = new HashSet<string>(
            skinnedManifests.Select(path => Path.GetDirectoryName(path)!),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string manifest in skinnedManifests)
        {
            string directory = Path.GetDirectoryName(manifest)!;
            Run("Skinned vertex streams", manifest, () =>
            {
                string skeletalDirectory = Path.GetDirectoryName(directory)
                    ?? throw new InvalidDataException("Skinned vertex-stream package has no skeletal source directory.");
                string skeletalSource = Path.Combine(skeletalDirectory, "skeleton.psskel.json");
                string paletteSource = Path.Combine(skeletalDirectory, "skeleton.pspalette.json");
                Xbox360SkinnedVertexStreamVerification result =
                    new Xbox360SkinnedVertexStreamPackageWriter().VerifyAgainstSource(
                        directory, skeletalSource, paletteSource, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "Skinned vertex/index batches, palette references and payload integrity verified.");
        }
        foreach (string orphan in files.Where(path =>
            (Path.GetFileName(path).EndsWith(".vertices.bin", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(path).EndsWith(".indices.bin", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "batches",
                StringComparison.OrdinalIgnoreCase) &&
            !skinnedPackageDirectories.Contains(Directory.GetParent(Path.GetDirectoryName(path)!)!.FullName)))
            Add("Skinned vertex streams", orphan, "FAIL",
                "A skinned vertex/index payload was found without its package manifest.");
        if (skinnedManifests.Length == 0 && !files.Any(path =>
            string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "batches",
                StringComparison.OrdinalIgnoreCase) &&
            (Path.GetFileName(path).EndsWith(".vertices.bin", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(path).EndsWith(".indices.bin", StringComparison.OrdinalIgnoreCase))))
            Add("Skinned vertex streams", root, "INFO", "No skinned vertex-stream package manifest was discovered.");

        string[] animationManifests = Find(files, Xbox360SkeletalAnimationStreamPackageWriter.ManifestFileName);
        var animationPackageDirectories = new HashSet<string>(
            animationManifests.Select(path => Path.GetDirectoryName(path)!),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string manifest in animationManifests)
        {
            string directory = Path.GetDirectoryName(manifest)!;
            Run("Skeletal animation streams", manifest, () =>
            {
                string sourceInterchange = Path.Combine(
                    Path.GetDirectoryName(directory)!,
                    "skeleton.psskel.json");
                Xbox360SkeletalAnimationStreamVerification result =
                    new Xbox360SkeletalAnimationStreamPackageWriter().Verify(
                        directory, sourceInterchange, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "Animation track offsets, keyframe transforms, source/payload hashes and exact package inventory verified.");
        }
        foreach (string orphan in files.Where(path =>
            string.Equals(Path.GetFileName(path), Xbox360SkeletalAnimationStreamPackageWriter.PayloadFileName,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "AnimationStreams",
                StringComparison.OrdinalIgnoreCase) &&
            !animationPackageDirectories.Contains(Path.GetDirectoryName(path)!)))
            Add("Skeletal animation streams", orphan, "FAIL",
                "An animation binary payload was found without its animation-stream manifest.");
        if (animationManifests.Length == 0 && !files.Any(path =>
            string.Equals(Path.GetFileName(path), Xbox360SkeletalAnimationStreamPackageWriter.PayloadFileName,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "AnimationStreams",
                StringComparison.OrdinalIgnoreCase)))
            Add("Skeletal animation streams", root, "INFO",
                "No skeletal animation-stream package was discovered.");

        string[] materialManifests = Find(files, "asset-pipeline-manifest.json");
        foreach (string manifest in materialManifests)
        {
            string directory = Path.GetDirectoryName(manifest)!;
            Run("Material and shader bindings", manifest,
                () => _ = Xbox360MaterialAssetPackageVerifier.Verify(directory, cancellationToken),
                "Material bindings, generated shader source files and bundled texture hashes verified.");
        }
        if (materialManifests.Length == 0)
            Add("Material and shader bindings", root, "INFO", "No material asset pipeline package was discovered.");

        string materialShaderBatchReport = Path.Combine(root, "Xbox360-Preparation",
            "MaterialShaders", "material-shader-batch-report.json");
        if (File.Exists(materialShaderBatchReport))
        {
            Run("Material-shader batch reconciliation", materialShaderBatchReport, () =>
            {
                PreparedPackageMaterialShaderBatchVerificationReport result =
                    new PreparedPackageMaterialShaderBatchVerifier().Verify(root, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "OBJ/MTL/PSMB source paths, generated material packages, shader files, bundled textures and exact output inventory verified.");
        }
        else
        {
            Run("Material-shader batch reconciliation", root, () =>
            {
                string materialShaderOutput = Path.Combine(
                    root, "Xbox360-Preparation", "MaterialShaders");
                if (Directory.Exists(materialShaderOutput) || File.Exists(materialShaderOutput))
                    throw new InvalidDataException(
                        "Generated material-shader outputs were discovered, but their batch reconciliation report is missing.");
            }, "No generated material-shader batch output was discovered; no batch report is required.");
        }

        string[] textureMipManifests = Find(files, Xbox360TextureMipPackageBuilder.ManifestFileName);
        foreach (string manifest in textureMipManifests)
        {
            Run("Xenos texture mip package", manifest, () =>
            {
                Xbox360TextureMipPackageVerificationReport result =
                    new Xbox360TextureMipPackageVerifier().Verify(manifest, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Errors.Take(64)));
            }, "Texture mip payload integrity and layout records verified. Original source identity and regenerated conversion equivalence require the original source file.");
        }
        if (textureMipManifests.Length == 0)
            Add("Xenos texture mip package", root, "INFO", "No explicit texture mip package was discovered.");

        string ddsBatchReport = Path.Combine(root, "Xbox360-Preparation", "TextureMipPackages", "dds-texture-batch-report.json");
        if (File.Exists(ddsBatchReport))
        {
            Run("DDS texture batch reconciliation", ddsBatchReport, () =>
            {
                PreparedPackageDdsTextureBatchVerificationReport result =
                    new PreparedPackageDdsTextureBatchVerifier().Verify(root, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "DDS source inventory, source hashes, mip-package identities and exact output directory set verified.");
        }
        else
        {
            Run("DDS texture batch reconciliation", root, () =>
            {
                if (PreparedPackageDdsTextureBatchService.HasSources(root, cancellationToken) ||
                    Directory.Exists(Path.Combine(root, "Xbox360-Preparation", "TextureMipPackages")))
                    throw new InvalidDataException(
                        "DDS sources or generated mip-package outputs were discovered, but their batch reconciliation report is missing.");
            }, "No external DDS source textures were discovered; no DDS batch report is required.");
        }

        string[] tiledDdsManifests = Find(files, Xbox360TiledDdsMipPackageWriter.ManifestFileName);
        foreach (string manifest in tiledDdsManifests)
        {
            string directory = Path.GetDirectoryName(manifest)!;
            Run("Tiled DDS mip package", manifest,
                () => _ = Xbox360TiledDdsMipPackageVerifier.Verify(directory, cancellationToken),
                "Tiled DDS mip inventory and payload hashes verified.");
        }
        if (tiledDdsManifests.Length == 0)
            Add("Tiled DDS mip package", root, "INFO", "No tiled DDS mip package was discovered.");

        string[] ddsTextureManifests = Find(files, "texture.xenos2d.json");
        foreach (string manifest in ddsTextureManifests)
        {
            Run("DDS to Xenos surface package", manifest, () =>
            {
                DdsXbox360TextureVerificationReport result =
                    new DdsXbox360TextureConversionVerifier().Verify(
                        manifest, cancellationToken: cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "DDS-derived BC2/BC3 tiled surface manifest, payload length and SHA-256 verified; source replay is not claimed.");
        }
        if (ddsTextureManifests.Length == 0)
            Add("DDS to Xenos surface package", root, "INFO",
                "No DDS-derived Xenos surface package manifest was discovered.");

        string tgaBatchReport = Path.Combine(root, "Xbox360-Preparation", "TgaTexturePackages",
            PreparedPackageTgaTextureBatchService.ReportFileName);
        if (File.Exists(tgaBatchReport))
        {
            Run("TGA texture batch reconciliation", tgaBatchReport, () =>
            {
                PreparedPackageTgaTextureBatchVerificationReport result =
                    new PreparedPackageTgaTextureBatchVerifier().Verify(root, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "TGA source inventory, explicit endian selection, replayed conversions, payload hashes and exact package directories verified.");
        }
        else
        {
            Run("TGA texture batch reconciliation", root, () =>
            {
                if (PreparedPackageTgaTextureBatchService.HasSources(root, cancellationToken) ||
                    Directory.Exists(Path.Combine(root, "Xbox360-Preparation", "TgaTexturePackages")))
                    throw new InvalidDataException(
                        "TGA sources or generated Xenos surface outputs were discovered, but their batch reconciliation report is missing.");
            }, "No external TGA source textures were discovered; no TGA batch report is required.");
        }

        string[] tgaTextureManifests = Find(files, TgaXbox360TexturePackageBuilder.ManifestFileName);
        foreach (string manifest in tgaTextureManifests)
        {
            string directory = Path.GetDirectoryName(manifest)!;
            Run("TGA to Xenos surface package", manifest, () =>
            {
                TgaXbox360TextureVerificationReport result =
                    new TgaXbox360TexturePackageVerifier().Verify(manifest, cancellationToken: cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Issues.Take(64)));
            }, "TGA-derived tiled RGBA8 surface manifest, payload length and SHA-256 verified; source replay is not claimed.");
        }
        if (tgaTextureManifests.Length == 0)
            Add("TGA to Xenos surface package", root, "INFO",
                "No TGA-derived Xenos surface package manifest was discovered.");

        string[] layouts = files.Where(path =>
            path.EndsWith(".xenos2d.layout.json", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".rgba8.xenos.layout.json", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".bc.xenos.layout.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (string layout in layouts)
        {
            string dataPath = layout[..^".layout.json".Length];
            Run("Xenos resource layout", layout, () =>
            {
                Xbox360TextureResourcePackageVerificationReport result =
                    new Xbox360TextureResourcePackageVerifier().Verify(layout, dataPath, cancellationToken);
                if (!result.IsValid)
                    throw new InvalidDataException(string.Join(Environment.NewLine, result.Errors.Take(64)));
            }, "Explicit resource descriptor, package byte ranges and package SHA-256 verified.");
            Xbox360TextureResourceLayout? parsedLayout = null;
            Run("Xenos resource address assessment", layout, () =>
            {
                Xbox360TextureResourcePackageVerificationReport package =
                    new Xbox360TextureResourcePackageVerifier().Verify(layout, dataPath, cancellationToken);
                if (!package.IsValid)
                    throw new InvalidDataException("Address assessment skipped because the resource package failed structural verification.");
                parsedLayout = new Xbox360TextureResourceLayoutReader().Read(layout, cancellationToken);
            }, "Resource layout parsed for conservative tiled-address assessment.");
            if (parsedLayout is not null)
            {
                Xbox360TextureResourceAddressAuditReport address =
                    new Xbox360TextureResourceAddressAuditor().Audit(parsedLayout, cancellationToken);
                if (!address.AllSubresourcesAssessable || !address.AllDeclaredRangesCoverConservativeUpperBounds)
                {
                    string[] warnings = address.Warnings.Take(64).ToArray();
                    Add("Xenos resource address assessment", layout, "INFO",
                        "One or more subresources could not be fully assessed or did not cover the conservative address upper bound; this is a screening warning, not proof of an invalid native allocation.",
                        warnings.Length == 0 ? ["Address assessment did not establish complete coverage."] : warnings);
                }
                else
                {
                    Add("Xenos resource address assessment", layout, "PASS",
                        "Every subresource covers the current conservative tiled-address upper bound; this is not hardware certification.");
                }

                if (parsedLayout is not null)
                {
                    try
                    {
                        if (parsedLayout.Dimension == Xbox360TextureResourceDimension.Texture3D)
                        {
                            Xbox360Texture3DGuestLayoutPlan guestPlan =
                                new Xbox360Texture3DGuestLayoutPlanner().Plan(parsedLayout, cancellationToken);
                            var evidence = new List<string>
                            {
                                $"Dimension: 3D; declared base {guestPlan.DeclaredBaseRegionBytes} bytes; reference extent {guestPlan.RequiredBaseRegionBytes} bytes; covered: {guestPlan.BaseRegionCoversReferenceExtent}.",
                                $"Declared mip region {guestPlan.DeclaredMipRegionBytes} bytes; reference extent {guestPlan.RequiredMipRegionBytes} bytes; covered: {guestPlan.MipRegionCoversReferenceExtent}."
                            };
                            evidence.AddRange(guestPlan.MipLevels.Select(mip =>
                                $"Mip {mip.MipLevel}: row pitch {mip.RowPitchBytes} bytes; Z stride {mip.ZSliceStrideBytes} bytes; depth stride {mip.ArraySliceStrideBytes} bytes; address extent {mip.AddressDataExtentBytes} bytes; mip offset {mip.RegionOffsetBytes} bytes."));
                            evidence.AddRange(guestPlan.Warnings);
                            if (!guestPlan.IsAssessable ||
                                !guestPlan.BaseRegionCoversReferenceExtent ||
                                !guestPlan.MipRegionCoversReferenceExtent ||
                                guestPlan.Warnings.Count > 0)
                            {
                                Add("Xenos guest storage assessment", layout, "INFO",
                                    guestPlan.Limitation ??
                                    "The declared 3D base/mip regions or subresource metadata differ from the pinned Xenia guest-layout estimate; this is not hardware certification.",
                                    evidence);
                            }
                            else
                            {
                                Add("Xenos guest storage assessment", layout, "PASS",
                                    "Declared 3D base/mip regions cover the pinned Xenia guest-layout estimate; this is not hardware certification.",
                                    evidence);
                            }
                        }
                        else
                        {
                            Xbox360TextureResourceStoragePlan storagePlan =
                                new Xbox360TextureResourceStoragePlanner().Plan(parsedLayout, cancellationToken);
                            var evidence = new List<string>
                            {
                                $"Dimension: {storagePlan.Dimension}; format: {storagePlan.Format}; size: {storagePlan.Width}x{storagePlan.Height}; layers/faces: {storagePlan.LayerCount}.",
                                $"Base region: declared {storagePlan.DeclaredBaseRegionBytes} bytes; reference requirement {storagePlan.RequiredBaseRegionBytes} bytes; covered: {storagePlan.BaseRegionCoversReferenceSize}.",
                                $"Mip region: declared {storagePlan.DeclaredMipRegionBytes} bytes; reference requirement {storagePlan.RequiredMipRegionBytes} bytes; covered: {storagePlan.MipRegionCoversReferenceSize}.",
                                $"All descriptor pitches match the reference: {storagePlan.AllDescriptorPitchesMatchReference}."
                            };
                            evidence.AddRange(storagePlan.MipLevels.Select(mip =>
                                $"Mip {mip.MipLevel}: {mip.WidthTexels}x{mip.HeightTexels} texels; reference pitch {mip.ReferencePitchInBlocks} blocks; aligned height {mip.AlignedHeightInBlocks} blocks; stored {mip.RequiredStoredBytes} bytes at mip offset {mip.RegionOffsetBytes} bytes."));
                            evidence.AddRange(storagePlan.Warnings);
                            if (!storagePlan.IsAssessable ||
                                !storagePlan.BaseRegionCoversReferenceSize ||
                                !storagePlan.MipRegionCoversReferenceSize ||
                                !storagePlan.AllDescriptorPitchesMatchReference)
                            {
                                Add("Xenos guest storage assessment", layout, "INFO",
                                    storagePlan.Limitation ??
                                    "The declared 2D/cube base/mip regions or pitches differ from the pinned Xenia guest-storage estimate; this is not hardware certification.",
                                    evidence);
                            }
                            else
                            {
                                Add("Xenos guest storage assessment", layout, "PASS",
                                    "Declared 2D/cube base/mip regions and pitches match the pinned Xenia guest-storage estimate; this is not hardware certification.",
                                    evidence);
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                        InvalidDataException or ArgumentException or InvalidOperationException or
                        OverflowException or NotSupportedException)
                    {
                        Add("Xenos guest storage assessment", layout, "INFO",
                            "The descriptor passed package verification, but the guest-storage estimate could not be completed safely: " + ex.Message);
                    }
                }
            }
        }
        var describedXenosPayloads = new HashSet<string>(
            layouts.Select(layout => Path.GetFullPath(layout[..^".layout.json".Length])),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string payload in files.Where(path =>
            (Path.GetFileName(path).EndsWith(".xenos2d", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(path).EndsWith(".rgba8.xenos", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(path).EndsWith(".bc.xenos", StringComparison.OrdinalIgnoreCase)) &&
            !describedXenosPayloads.Contains(Path.GetFullPath(path))))
        {
            Add("Xenos resource layout", payload, "FAIL",
                "A Xenos 2D resource payload was discovered without its required schema-v1 .layout.json sidecar; the payload cannot be structurally or hash-verified by this audit.");
        }
        if (layouts.Length == 0 && !files.Any(path =>
            Path.GetFileName(path).EndsWith(".xenos2d", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).EndsWith(".rgba8.xenos", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).EndsWith(".bc.xenos", StringComparison.OrdinalIgnoreCase)))
            Add("Xenos resource layout", root, "INFO", "No schema-v1 Xenos 2D resource layout sidecar or resource payload was discovered.");

        cancellationToken.ThrowIfCancellationRequested();
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package audit root");
        return new(
            "PortingStudio.Xbox360PreparedPackageReadiness.v2", DateTimeOffset.UtcNow,
            new DirectoryInfo(root).Name, failed == 0, packageIntegrityVerified, false, files.Length,
            passed, failed, informational, findings.AsReadOnly(),
            [
                "Native XDK/XPR/XG resource serialization and title-specific resource headers are not generated.",
                "Generated shader files are source, not verified Xbox 360 GPU microcode compiled with the official toolchain.",
                "A complete target executable, runtime bindings, game-specific integration and deployment package are not produced.",
                "No real LEGO Batman 3 or LEGO DC Super-Villains asset set has been validated end-to-end by this audit.",
                "Passing intermediate checks does not establish Xbox 360 hardware or emulator compatibility."
            ]);
    }

    public string WriteReport(string reportPath, string packageDirectory,
        Xbox360PreparedPackageReadinessReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(packageDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "Readiness report package root");
        ValidateReportForWrite(report, new DirectoryInfo(root).Name);
        string output = Path.GetFullPath(reportPath);
        if (IsWithin(root, output))
            throw new InvalidOperationException(
                "Readiness reports must be written outside the prepared package so its integrity manifest remains valid.");
        string? parent = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("Readiness report destination folder does not exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Readiness report destination");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("Refusing to overwrite an existing readiness report.");
        string temporary = Path.Combine(parent, "." + Path.GetFileName(output) +
            "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, report, JsonOptions);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, output, false);
            return output;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void ValidateReportForWrite(
        Xbox360PreparedPackageReadinessReport report, string expectedPackageName)
    {
        if (!string.Equals(report.Schema, "PortingStudio.Xbox360PreparedPackageReadiness.v2",
                StringComparison.Ordinal) ||
            report.GeneratedUtc == default ||
            !string.Equals(report.PackageDirectory, expectedPackageName, StringComparison.Ordinal) ||
            report.FilesDiscovered < 0 ||
            report.Findings is null || report.Findings.Count > MaximumFindings ||
            report.NativeBuildBlockers is null || report.NativeBuildBlockers.Count is < 1 or > 32 ||
            report.NativeBuildBlockers.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 4096))
            throw new InvalidDataException("Readiness report header or required collections are invalid.");

        int passed = 0, failed = 0, informational = 0;
        foreach (Xbox360PreparedPackageAuditFinding? finding in report.Findings)
        {
            if (finding is null ||
                string.IsNullOrWhiteSpace(finding.Category) || finding.Category.Length > 256 ||
                string.IsNullOrWhiteSpace(finding.RelativePath) || finding.RelativePath.Length > 4096 ||
                Path.IsPathRooted(finding.RelativePath) ||
                finding.RelativePath.Contains('\\') ||
                finding.RelativePath.Contains(':') ||
                (finding.RelativePath != "." &&
                 finding.RelativePath.Split('/').Any(segment => segment is "" or "." or "..")) ||
                string.IsNullOrWhiteSpace(finding.Summary) || finding.Summary.Length > 4096 ||
                finding.Details is null || finding.Details.Count > 64 ||
                finding.Details.Any(detail => string.IsNullOrWhiteSpace(detail) || detail.Length > 4096))
                throw new InvalidDataException("Readiness report contains an incomplete or unsafe finding.");

            switch (finding.Status)
            {
                case "PASS": passed++; break;
                case "FAIL": failed++; break;
                case "INFO": informational++; break;
                default:
                    throw new InvalidDataException("Readiness report contains an unsupported finding status.");
            }
        }

        bool packageIntegrityPass = report.Findings.Any(finding =>
            finding.Category == "Package integrity" && finding.Status == "PASS");
        if (report.ChecksPassed != passed ||
            report.ChecksFailed != failed ||
            report.ChecksInformational != informational ||
            report.IsInternallyConsistent != (failed == 0) ||
            report.PackageIntegrityVerified != packageIntegrityPass ||
            report.NativeXbox360BuildReady ||
            report.NativeBuildBlockers.Count == 0 ||
            report.NativeBuildBlockers.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException(
                "Readiness report summary counters, package-integrity declaration or native-build safety declarations are inconsistent.");
    }

    private static string[] EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        int entries = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "Prepared package audit directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entries > MaximumEntries)
                    throw new InvalidDataException("Prepared package exceeds the 250,000-entry audit limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Prepared package audit does not follow symbolic links or reparse points.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else files.Add(entry);
            }
        }
        return files.ToArray();
    }


    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static string ComputeSha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void RejectDuplicateJsonProperties(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new JsonException($"Duplicate JSON property '{property.Name}' at {path}.");
                RejectDuplicateJsonProperties(property.Value, path + "." + property.Name);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateJsonProperties(item, $"{path}[{index++}]");
        }
    }

    private static string[] Find(IEnumerable<string> files, string fileName) =>
        files.Where(path => Path.GetFileName(path).Equals(fileName,
            StringComparison.OrdinalIgnoreCase)).ToArray();

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string ToRelative(string root, string path)
    {
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            !string.Equals(full, root,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return Path.GetFileName(full);
        return Path.GetRelativePath(root, full).Replace('\\', '/');
    }
}
