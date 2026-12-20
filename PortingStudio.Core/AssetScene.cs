namespace PortingStudio.Core;

/// <summary>Versioned container that links meshes, materials, textures, skeletons and animation.</summary>
public sealed record AssetScene
{
    public const string CurrentSchema = "assetscene.v1";
    public string Schema { get; init; } = CurrentSchema;
    public string Name { get; init; } = "";
    public string? GameProfileId { get; init; }
    public IReadOnlyList<MeshAsset> Meshes { get; init; } = Array.Empty<MeshAsset>();
    public IReadOnlyList<MaterialAsset> Materials { get; init; } = Array.Empty<MaterialAsset>();
    public IReadOnlyList<TextureAsset> Textures { get; init; } = Array.Empty<TextureAsset>();
    public IReadOnlyList<SkeletonAsset> Skeletons { get; init; } = Array.Empty<SkeletonAsset>();
    public IReadOnlyList<AnimationClip> Clips { get; init; } = Array.Empty<AnimationClip>();

    public IEnumerable<(string Kind, string Id)> AllIds() =>
        Meshes.Select(x => ("mesh", x.Id)).Concat(Materials.Select(x => ("material", x.Id)))
        .Concat(Textures.Select(x => ("texture", x.Id))).Concat(Skeletons.Select(x => ("skeleton", x.Id)))
        .Concat(Clips.Select(x => ("clip", x.Id)));

    /// <summary>Ids this scene's assets depend on (material→texture, mesh→material/skeleton, clip→skeleton).</summary>
    public IReadOnlyList<(string From, string To)> Dependencies()
    {
        var d = new List<(string, string)>();
        foreach (var m in Meshes)
        {
            foreach (var s in m.SubMeshes) if (s.MaterialId != null) d.Add((m.Id, s.MaterialId));
            if (m.SkeletonId != null) d.Add((m.Id, m.SkeletonId));
        }
        foreach (var m in Materials) foreach (var t in m.TextureSlots.Values) d.Add((m.Id, t));
        foreach (var c in Clips) d.Add((c.Id, c.SkeletonId));
        return d;
    }
}
