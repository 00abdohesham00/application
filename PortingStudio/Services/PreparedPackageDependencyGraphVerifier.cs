using System.Text.Json;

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
            graph.UnresolvedReferenceCount < 0)
            throw new InvalidDataException("Dependency graph schema or bounded collections are invalid.");

        var issues = new List<string>();
        void AddIssue(string message)
        {
            if (issues.Count < MaximumIssues) issues.Add(message);
        }

        var nodes = new Dictionary<string, PreparedPackageDependencyNode>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (PreparedPackageDependencyNode? node in graph.Nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is null || !IsSafeRelative(node.RelativePath) ||
                string.IsNullOrWhiteSpace(node.Kind) || node.SizeBytes < 0 ||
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
                if (!current.Exists || current.Length != node.SizeBytes)
                    AddIssue($"Inventoried file size changed: {node.RelativePath}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                AddIssue($"Cannot safely verify node {node.RelativePath}: {ex.Message}");
            }
        }

        int resolved = 0, unresolved = 0;
        foreach (PreparedPackageDependencyEdge? edge in graph.Edges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (edge is null || string.IsNullOrWhiteSpace(edge.Relationship) ||
                string.IsNullOrWhiteSpace(edge.Reference) || !nodes.ContainsKey(edge.SourcePath))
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

        if (graph.UnresolvedReferenceCount < unresolved)
            AddIssue("Graph unresolved-reference total is smaller than its unresolved edge count.");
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
                            using JsonDocument plan = JsonDocument.Parse(File.ReadAllBytes(planPath),
                                new JsonDocumentOptions { MaxDepth = 48 });
                            RejectDuplicateProperties(plan.RootElement, "$shaderPlan");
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
