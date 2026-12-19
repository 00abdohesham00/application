namespace PortingStudio.Core;

public sealed record SceneModel
{
    public int SchemaVersion { get; init; } = 1;
    public string SourceGame { get; init; } = "";
    public string SourceAsset { get; init; } = "";
    public List<SceneMesh> Meshes { get; init; } = [];
    public List<SceneMaterial> Materials { get; init; } = [];
    public List<SceneTexture> Textures { get; init; } = [];
    public List<SceneSkeleton> Skeletons { get; init; } = [];
    public List<SceneAnimation> Animations { get; init; } = [];
    public List<AssetProvenance> Provenance { get; init; } = [];
}

public sealed record SceneMesh
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int VertexCount { get; init; }
    public int IndexCount { get; init; }
    public int VertexStride { get; init; }
    public long VertexOffset { get; init; }
    public long VertexBufferLength { get; init; }
    public long IndexOffset { get; init; }
    public long IndexBufferLength { get; init; }
    public string? MaterialId { get; init; }
    public string? SkeletonId { get; init; }
}

public sealed record SceneMaterial
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public Dictionary<string, string> TextureSlots { get; init; } = new(StringComparer.Ordinal);
}

public sealed record SceneTexture
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Format { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public string? SourcePath { get; init; }
    public string? ContentSha256 { get; init; }
}

public sealed record SceneSkeleton
{
    public string Id { get; init; } = "";
    public List<SceneBone> Bones { get; init; } = [];
}

public sealed record SceneBone
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int ParentIndex { get; init; } = -1;
}

public sealed record SceneAnimation
{
    public string Id { get; init; } = "";
    public string SkeletonId { get; init; } = "";
    public double DurationSeconds { get; init; }
    public List<SceneAnimationTrack> Tracks { get; init; } = [];
}

public sealed record SceneAnimationTrack
{
    public string BoneId { get; init; } = "";
    public List<double> KeyTimesSeconds { get; init; } = [];
}

public sealed record AssetProvenance
{
    public string AssetId { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public string Decoder { get; init; } = "";
    public string Confidence { get; init; } = "unknown";
    public string Evidence { get; init; } = "";
}
