namespace PortingStudio.Core;

/// <summary>A typed asset node in an AssetScene dependency graph.</summary>
public sealed record AssetSceneDependencyNode(string Kind, string Id, string Name);

/// <summary>A typed reference from one scene asset to another.</summary>
public sealed record AssetSceneDependencyEdge(string SourceKind, string SourceId, string Relationship, string TargetKind, string TargetId, bool Resolved);

/// <summary>Deterministic dependency inventory. Resolution is kind-aware; duplicate target identities are ambiguous.</summary>
public sealed record AssetSceneDependencyGraph(string Schema, IReadOnlyList<AssetSceneDependencyNode> Nodes, IReadOnlyList<AssetSceneDependencyEdge> Edges, int UnresolvedReferenceCount)
{
    public bool IsDependencyClosed => UnresolvedReferenceCount == 0;
}

public static class AssetSceneDependencyGraphBuilder
{
    public const string CurrentSchema = "assetscene.dependencies.v1";

    public static AssetSceneDependencyGraph Build(AssetScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var nodes = new List<AssetSceneDependencyNode>();
        AddNodes(nodes, "mesh", scene.Meshes, asset => asset.Id, asset => asset.Name);
        AddNodes(nodes, "material", scene.Materials, asset => asset.Id, asset => asset.Name);
        AddNodes(nodes, "texture", scene.Textures, asset => asset.Id, asset => asset.Name);
        AddNodes(nodes, "skeleton", scene.Skeletons, asset => asset.Id, asset => asset.Name);
        AddNodes(nodes, "clip", scene.Clips, asset => asset.Id, asset => asset.Name);

        var identities = nodes.Where(node => !string.IsNullOrWhiteSpace(node.Id))
            .GroupBy(node => (node.Kind, node.Id))
            .ToDictionary(group => group.Key, group => group.Count());
        var edges = new List<AssetSceneDependencyEdge>();
        void AddEdge(string sourceKind, string sourceId, string relationship, string targetKind, string? targetId)
        {
            string id = targetId ?? string.Empty;
            bool resolved = !string.IsNullOrWhiteSpace(id) && identities.TryGetValue((targetKind, id), out int count) && count == 1;
            edges.Add(new AssetSceneDependencyEdge(sourceKind, sourceId, relationship, targetKind, id, resolved));
        }

        foreach (MeshAsset mesh in scene.Meshes ?? Array.Empty<MeshAsset>())
        {
            if (mesh is null) continue;
            foreach (SubMesh subMesh in mesh.SubMeshes ?? Array.Empty<SubMesh>())
                if (subMesh is not null && subMesh.MaterialId is not null)
                    AddEdge("mesh", mesh.Id, "submesh-material", "material", subMesh.MaterialId);
            if (mesh.SkeletonId is not null) AddEdge("mesh", mesh.Id, "skin-skeleton", "skeleton", mesh.SkeletonId);
        }
        foreach (MaterialAsset material in scene.Materials ?? Array.Empty<MaterialAsset>())
        {
            if (material is null || material.TextureSlots is null) continue;
            foreach (var slot in material.TextureSlots.OrderBy(item => item.Key, StringComparer.Ordinal))
                AddEdge("material", material.Id, "texture:" + slot.Key, "texture", slot.Value);
        }
        foreach (AnimationClip clip in scene.Clips ?? Array.Empty<AnimationClip>())
            if (clip is not null) AddEdge("clip", clip.Id, "animation-skeleton", "skeleton", clip.SkeletonId);

        return new AssetSceneDependencyGraph(CurrentSchema,
            nodes.OrderBy(node => node.Kind, StringComparer.Ordinal).ThenBy(node => node.Id, StringComparer.Ordinal).ToArray(),
            edges.OrderBy(edge => edge.SourceKind, StringComparer.Ordinal).ThenBy(edge => edge.SourceId, StringComparer.Ordinal)
                .ThenBy(edge => edge.Relationship, StringComparer.Ordinal).ThenBy(edge => edge.TargetId, StringComparer.Ordinal).ToArray(),
            edges.Count(edge => !edge.Resolved));
    }

    private static void AddNodes<T>(List<AssetSceneDependencyNode> nodes, string kind, IEnumerable<T>? assets, Func<T, string> id, Func<T, string> name) where T : class
    {
        if (assets is null) return;
        foreach (T? asset in assets)
            if (asset is not null) nodes.Add(new AssetSceneDependencyNode(kind, id(asset) ?? string.Empty, name(asset) ?? string.Empty));
    }
}
