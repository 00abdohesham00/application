using System.Text.Json;

namespace PortingStudio.Core;

// Everything the lightweight SceneModel cannot express travels here (or in the buffer set).
public sealed record StreamSidecar(int Index, int Stride, int VertexCount, IReadOnlyList<VertexElement> Elements, long Offset, long Length);
/// <param name="Offset">Offset of the index data in the buffer set, stored as 32-bit little-endian values.</param>
public sealed record IndexSidecar(IndexFormat OriginalFormat, PrimitiveType Primitive, int Count, long Offset, long Length);
public sealed record SubMeshSidecar(string SceneMeshId, SubMesh SubMesh, bool Synthetic = false);
public sealed record MeshSidecar(string Id, string Name, Provenance Provenance, CoordinateSystem Coordinates,
    IReadOnlyList<StreamSidecar> Streams, IndexSidecar Indices, IReadOnlyList<SubMeshSidecar> SubMeshes, string? SkeletonId);
public sealed record TextureSidecar(string Id, string Name, Provenance Provenance, SurfaceKind Kind, TextureFormat Format, ColorSpace ColorSpace,
    AlphaMode Alpha, MemoryLayout Layout, int Width, int Height, int Depth, int ArraySize, IReadOnlyList<MipLevel> Mips, long Offset, long Length);
public sealed record MaterialSidecar(string Id, string Name, Provenance Provenance, AlphaMode Alpha, bool TwoSided,
    IReadOnlyDictionary<string, float[]> Parameters, IReadOnlyList<string> SourceFeatures);
public sealed record SkeletonSidecar(string Id, string Name, Provenance Provenance, CoordinateSystem Coordinates, IReadOnlyList<Joint> Joints);
public sealed record ClipSidecar(string Id, string Name, Provenance Provenance, float DurationSeconds, IReadOnlyList<AnimationChannel> Channels);

public sealed record SceneSidecar
{
    public const string CurrentSchema = "scenesidecar.v1";
    public string Schema { get; init; } = CurrentSchema;
    public string Name { get; init; } = "";
    public string? GameProfileId { get; init; }
    public long BufferLength { get; init; }
    public string BufferSha256 { get; init; } = "";
    public IReadOnlyList<MeshSidecar> Meshes { get; init; } = Array.Empty<MeshSidecar>();
    public IReadOnlyList<TextureSidecar> Textures { get; init; } = Array.Empty<TextureSidecar>();
    public IReadOnlyList<MaterialSidecar> Materials { get; init; } = Array.Empty<MaterialSidecar>();
    public IReadOnlyList<SkeletonSidecar> Skeletons { get; init; } = Array.Empty<SkeletonSidecar>();
    public IReadOnlyList<ClipSidecar> Clips { get; init; } = Array.Empty<ClipSidecar>();
}

/// <summary>Strict, bounded, deterministic JSON for the sidecar (same rules as assetscene.v1).</summary>
public static class SceneSidecarJson
{
    public static byte[] Serialize(SceneSidecar s) => JsonSerializer.SerializeToUtf8Bytes(s, AssetSceneJson.Options);

    public static SceneSidecar Deserialize(ReadOnlySpan<byte> utf8, long maxBytes = AssetSceneJson.DefaultMaxBytes)
    {
        if (utf8.Length == 0) throw new AssetSceneFormatException("Empty sidecar document.");
        if (utf8.Length > maxBytes) throw new AssetSceneFormatException("Sidecar document exceeds the size limit.");
        try
        {
            SafeIo.RejectDuplicateJsonProperties(utf8);
            var s = JsonSerializer.Deserialize<SceneSidecar>(utf8, AssetSceneJson.Options) ?? throw new AssetSceneFormatException("Sidecar is null.");
            if (s.Schema != SceneSidecar.CurrentSchema) throw new AssetSceneFormatException($"Unsupported sidecar schema '{s.Schema}'.");
            if (s.Name is null || s.Meshes is null || s.Textures is null || s.Materials is null || s.Skeletons is null || s.Clips is null || s.BufferSha256 is null)
                throw new AssetSceneFormatException("Sidecar has null required fields.");
            if (s.Meshes.Any(m => m is null || m.Streams is null || m.Indices is null || m.SubMeshes is null || m.Provenance is null || m.Coordinates is null || m.Streams.Any(x => x is null || x.Elements is null) || m.SubMeshes.Any(x => x is null || x.SubMesh is null))
                || s.Textures.Any(t => t is null || t.Mips is null || t.Provenance is null)
                || s.Materials.Any(t => t is null || t.Parameters is null || t.SourceFeatures is null || t.Provenance is null)
                || s.Skeletons.Any(k => k is null || k.Joints is null || k.Provenance is null || k.Coordinates is null || k.Joints.Any(j => j is null || j.LocalTranslation is null || j.LocalRotationXyzw is null || j.LocalScale is null))
                || s.Clips.Any(c => c is null || c.Channels is null || c.Provenance is null || c.Channels.Any(ch => ch is null || ch.Times is null || ch.Values is null)))
                throw new AssetSceneFormatException("Sidecar contains null required fields.");
            return s;
        }
        catch (AssetSceneFormatException) { throw; }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException or OverflowException)
        { throw new AssetSceneFormatException("Malformed sidecar document: " + ex.Message, ex); }
    }
}
