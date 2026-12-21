using System.Text.Json;
using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record PreparedPackageDependencyGraphVerificationResult(
    bool IsValid,
    int NodesVerified,
    int ResolvedEdgesVerified,
    int UnresolvedEdgesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Reopens a generated dependency graph and verifies its claims against the
/// current package tree. This is integrity/consistency checking, not a new
/// dependency discovery pass or a native Xbox 360 compatibility certification.
/// </summary>
public sealed class PreparedPackageDependencyGraphVerifier
{
    private const long MaximumGraphBytes = 128L * 1024 * 1024;
    private const int MaximumNodes = 100_000;
    private const int MaximumEdges = 1_000_000;
    private const int MaximumIssues = 10_000;

    public PreparedPackageDependencyGraphVerificationResult Verify(
        string packageRoot, string? graphPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "Dependency graph verification root");

        string path = string.IsNullOrWhiteSpace(graphPath)
            ? Path.Combine(root, "Xbox360-Preparation", "Dependencies", "dependency-graph.json")
            : Path.GetFullPath(Path.Combine(root, graphPath));
        if (!IsWithin(root, path) || !File.Exists(path))
            throw new InvalidDataException("Dependency graph report is missing or outside the selected package.");
        FileSystemPathSafety.RejectReparsePoints(path, "Dependency graph report");
        var info = new FileInfo(path);
        if (info.Length is <= 0 or > MaximumGraphBytes)
            throw new InvalidDataException("Dependency graph report is empty or exceeds the 128 MiB verification limit.");

        PreparedPackageDependencyGraph graph;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 64 }))
        {
            RejectDuplicateProperties(document.RootElement, "$");
            graph = document.RootElement.Deserialize<PreparedPackageDependencyGraph>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Dependency graph JSON is null.");
        }

        if (graph.Schema != "PortingStudio.PreparedPackageDependencyGraph.v1" ||
            string.IsNullOrWhiteSpace(graph.PackageRootName) ||
            graph.Nodes is null || graph.Edges is null || graph.Warnings is null ||
            graph.Nodes.Count > MaximumNodes || graph.Edges.Count > MaximumEdges ||
            graph.Warnings.Count > MaximumIssues ||
            graph.Warnings.Any(warning => string.IsNullOrWhiteSpace(warning) || warning.Length > 4096) ||
            graph.UnresolvedReferenceCount < 0)
            throw new InvalidDataException("Dependency graph schema or bounded collections are invalid.");

        var issues = new List<string>();
        void AddIssue(string message)
        {
            if (issues.Count < MaximumIssues) issues.Add(message);
        }

        if (!string.Equals(graph.PackageRootName, new DirectoryInfo(root).Name, StringComparison.Ordinal))
            AddIssue("Graph package-root identity does not match the selected package directory.");

        var nodes = new Dictionary<string, PreparedPackageDependencyNode>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (PreparedPackageDependencyNode? node in graph.Nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is null || !IsSafeRelative(node.RelativePath) ||
                node.RelativePath.Length > 4096 ||
                string.IsNullOrWhiteSpace(node.Kind) || node.Kind.Length > 128 ||
                node.SizeBytes < 0 ||
                !nodes.TryAdd(node.RelativePath, node))
            {
                AddIssue("Graph contains an unsafe, invalid or duplicate node.");
                continue;
            }

            string fullPath = Path.GetFullPath(Path.Combine(root,
                node.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsWithin(root, fullPath) || !File.Exists(fullPath))
            {
                AddIssue($"Inventoried file is missing or escapes the package: {node.RelativePath}");
                continue;
            }

            try
            {
                FileSystemPathSafety.RejectReparsePoints(fullPath, "Dependency graph node");
                var current = new FileInfo(fullPath);
                current.Refresh();
                if (!current.Exists)
                {
                    AddIssue($"Inventoried file is missing: {node.RelativePath}");
                    continue;
                }
                if (current.Length != node.SizeBytes)
                {
                    AddIssue($"Inventoried file size changed: {node.RelativePath}");
                    continue; // Do not hash an unexpectedly enlarged file.
                }
                if (string.IsNullOrWhiteSpace(node.Sha256) || node.Sha256.Length != 64 ||
                    node.Sha256.Any(character => !Uri.IsHexDigit(character)))
                    AddIssue($"Inventoried file SHA-256 is missing or malformed: {node.RelativePath}");
                else
                {
                    using var contentStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
                        FileShare.Read, bufferSize: 1024 * 1024, FileOptions.SequentialScan);
                    if (contentStream.Length != node.SizeBytes)
                    {
                        AddIssue($"Inventoried file size changed while opening for hash verification: {node.RelativePath}");
                        continue;
                    }
                    string actualHash = ComputeSha256(contentStream, cancellationToken);
                    if (!string.Equals(actualHash, node.Sha256, StringComparison.OrdinalIgnoreCase))
                        AddIssue($"Inventoried file content hash changed: {node.RelativePath}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                AddIssue($"Cannot safely verify node {node.RelativePath}: {ex.Message}");
            }
        }

        // Detect newly added files as well as missing/changed inventoried files.
        // The two generated reports are excluded because they are created after inventory.
        string graphRelativePath = Path.GetRelativePath(root, path).Replace('\\', '/');
        const string expectedGraphRelativePath =
            "Xbox360-Preparation/Dependencies/dependency-graph.json";
        const string expectedPlanRelativePath =
            "Xbox360-Preparation/Dependencies/material-shader-translation-plan.json";
        if (!string.Equals(graphRelativePath, expectedGraphRelativePath, StringComparison.Ordinal))
            AddIssue("Dependency graph path does not match the generated package-relative location.");
        string? planRelativePath = graph.MaterialShaderPlanRelativePath;
        if (!string.Equals(planRelativePath, expectedPlanRelativePath, StringComparison.Ordinal))
            AddIssue("Material shader plan path does not match the generated package-relative location.");
        if (string.Equals(graphRelativePath, planRelativePath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            AddIssue("Dependency graph and material shader plan cannot occupy the same package path.");
        var expectedInventory = new HashSet<string>(nodes.Keys,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var actualInventory = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(root);
        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pendingDirectories.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    AddIssue("Package inventory contains a symbolic link or reparse point.");
                    continue;
                }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Push(entry);
                    continue;
                }

                string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                if (string.Equals(relative, graphRelativePath,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                    (!string.IsNullOrWhiteSpace(planRelativePath) &&
                     string.Equals(relative, planRelativePath,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                    continue;
                if (actualInventory.Count >= MaximumNodes)
                {
                    AddIssue("Current package inventory exceeds the 100,000-file verification limit.");
                    pendingDirectories.Clear();
                    break;
                }
                actualInventory.Add(relative);
            }
        }

        foreach (string added in actualInventory.Except(expectedInventory))
            AddIssue($"Package contains a file not present in the saved dependency graph: {added}");
        foreach (string missing in expectedInventory.Except(actualInventory))
            AddIssue($"Saved dependency graph inventories a file no longer present: {missing}");

        int resolved = 0, unresolved = 0;
        foreach (PreparedPackageDependencyEdge? edge in graph.Edges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (edge is null || string.IsNullOrWhiteSpace(edge.Relationship) ||
                edge.Relationship.Length > 256 ||
                string.IsNullOrWhiteSpace(edge.Reference) || edge.Reference.Length > 8192 ||
                string.IsNullOrWhiteSpace(edge.SourcePath) || edge.SourcePath.Length > 4096 ||
                !nodes.ContainsKey(edge.SourcePath))
            {
                AddIssue("Graph contains an invalid edge or an edge whose source is not inventoried.");
                continue;
            }

            if (edge.Resolved)
            {
                resolved++;
                if (string.IsNullOrWhiteSpace(edge.ResolvedTargetPath) ||
                    !nodes.ContainsKey(edge.ResolvedTargetPath))
                    AddIssue($"Resolved edge target is not inventoried: {edge.SourcePath} -> {edge.Reference}");
            }
            else
            {
                unresolved++;
                if (!string.IsNullOrEmpty(edge.ResolvedTargetPath))
                    AddIssue($"Unresolved edge unexpectedly declares a target: {edge.SourcePath} -> {edge.Reference}");
            }
        }

        if (graph.UnresolvedReferenceCount != unresolved)
            AddIssue("Graph unresolved-reference total does not exactly match its unresolved edge count.");
        if (graph.IsDependencyClosed != (graph.UnresolvedReferenceCount == 0))
            AddIssue("Graph dependency-closure flag disagrees with its unresolved-reference total.");

        if (!string.IsNullOrWhiteSpace(graph.MaterialShaderPlanRelativePath))
        {
            if (!IsSafeRelative(graph.MaterialShaderPlanRelativePath))
                AddIssue("Material shader plan path is unsafe.");
            else
            {
                string planPath = Path.GetFullPath(Path.Combine(root,
                    graph.MaterialShaderPlanRelativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsWithin(root, planPath) || !File.Exists(planPath))
                    AddIssue("Material shader translation plan is missing or escapes the package.");
                else
                {
                    try
                    {
                        FileSystemPathSafety.RejectReparsePoints(planPath, "Material shader plan");
                        var planInfo = new FileInfo(planPath);
                        if (planInfo.Length is <= 0 or > 64L * 1024 * 1024)
                            AddIssue("Material shader translation plan is empty or exceeds the 64 MiB verification limit.");
                        else
                        {
                            if (string.IsNullOrWhiteSpace(graph.MaterialShaderPlanSha256) ||
                                graph.MaterialShaderPlanSha256.Length != 64 ||
                                graph.MaterialShaderPlanSha256.Any(character => !Uri.IsHexDigit(character)))
                            {
                                AddIssue("Material shader translation plan SHA-256 is missing or malformed.");
                            }
                            else
                            {
                                using var planHashStream = new FileStream(planPath, FileMode.Open, FileAccess.Read,
                                    FileShare.Read, bufferSize: 1024 * 1024, FileOptions.SequentialScan);
                                string actualPlanHash = ComputeSha256(planHashStream, cancellationToken);
                                if (!string.Equals(actualPlanHash, graph.MaterialShaderPlanSha256,
                                        StringComparison.OrdinalIgnoreCase))
                                    AddIssue("Material shader translation plan content hash changed.");
                            }

                            using JsonDocument plan = JsonDocument.Parse(File.ReadAllBytes(planPath),
                                new JsonDocumentOptions { MaxDepth = 48 });
                            RejectDuplicateProperties(plan.RootElement, "$shaderPlan");
                            JsonElement planRoot = plan.RootElement;
                            if (planRoot.ValueKind != JsonValueKind.Object ||
                                !planRoot.TryGetProperty("Schema", out JsonElement planSchema) ||
                                planSchema.GetString() != "PortingStudio.MaterialShaderTranslationPlan.v1" ||
                                !planRoot.TryGetProperty("MaterialsPlanned", out JsonElement plannedCount) ||
                                !plannedCount.TryGetInt32(out int materialsPlanned) ||
                                !planRoot.TryGetProperty("MaterialsRequiringManualReview", out JsonElement reviewCount) ||
                                !reviewCount.TryGetInt32(out int materialsRequiringReview) ||
                                !planRoot.TryGetProperty("Materials", out JsonElement materials) ||
                                materials.ValueKind != JsonValueKind.Array ||
                                materials.GetArrayLength() != materialsPlanned ||
                                materialsPlanned != graph.MaterialsPlanned ||
                                materialsRequiringReview != graph.MaterialsRequiringManualReview ||
                                materialsRequiringReview < 0 || materialsRequiringReview > materialsPlanned)
                                AddIssue("Material shader translation plan schema or aggregate counts do not match the dependency graph.");
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                    {
                        AddIssue("Material shader translation plan cannot be safely reopened: " + ex.Message);
                    }
                }
            }
        }

        return new(issues.Count == 0, nodes.Count, resolved, unresolved, issues);
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsSafeRelative(string value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Contains('\\') &&
        !Path.IsPathRooted(value) && !value.Contains(':') &&
        value.Split('/').All(part => part.Length > 0 && part != "." && part != "..");

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void RejectDuplicateProperties(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new JsonException($"Duplicate JSON property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, $"{path}[{index++}]");
        }
    }
}
