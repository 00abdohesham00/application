using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Core;

public sealed class AssetSceneFormatException : Exception
{
    public AssetSceneFormatException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Strict, bounded reader/writer for the assetscene.v1 schema.</summary>
public static class AssetSceneJson
{
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    internal static readonly JsonSerializerOptions Options = Create(false);
    private static readonly JsonSerializerOptions Indented = Create(true);

    private static JsonSerializerOptions Create(bool indent)
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = indent,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 64,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return o;
    }

    public static byte[] Serialize(AssetScene scene, bool indented = false) =>
        JsonSerializer.SerializeToUtf8Bytes(scene, indented ? Indented : Options);

    public static AssetScene Deserialize(ReadOnlySpan<byte> utf8, long maxBytes = DefaultMaxBytes)
    {
        if (utf8.Length == 0) throw new AssetSceneFormatException("Empty scene document.");
        if (utf8.Length > maxBytes) throw new AssetSceneFormatException($"Scene document exceeds the {maxBytes}-byte limit.");
        try
        {
            SafeIo.RejectDuplicateJsonProperties(utf8);
            var scene = JsonSerializer.Deserialize<AssetScene>(utf8, Options)
                        ?? throw new AssetSceneFormatException("Scene document is null.");
            if (scene.Schema != AssetScene.CurrentSchema)
                throw new AssetSceneFormatException($"Unsupported schema '{scene.Schema}'; expected '{AssetScene.CurrentSchema}'.");
            RequireNonNull(scene);
            return scene;
        }
        catch (AssetSceneFormatException) { throw; }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException or OverflowException)
        {
            throw new AssetSceneFormatException("Malformed scene document: " + ex.Message, ex);
        }
    }

    public static AssetScene Read(string path, long maxBytes = DefaultMaxBytes)
    {
        SafeIo.ThrowIfReparseInChain(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > maxBytes) throw new AssetSceneFormatException($"Scene file exceeds the {maxBytes}-byte limit.");
        var buf = new byte[fs.Length];
        int off = 0, n;
        while (off < buf.Length && (n = fs.Read(buf, off, buf.Length - off)) > 0) off += n;
        if (off != buf.Length) throw new AssetSceneFormatException("Scene file ended early.");
        return Deserialize(buf, maxBytes);
    }

    // System.Text.Json can leave null in non-nullable members when input says "x": null; reject those.
    private static void RequireNonNull(AssetScene s)
    {
        if (s.Name is null || s.Meshes is null || s.Materials is null || s.Textures is null || s.Skeletons is null || s.Clips is null)
            throw new AssetSceneFormatException("Required collection is null.");
        foreach (var m in s.Meshes)
            if (m is null || m.Id is null || m.Provenance is null || m.Streams is null || m.Indices?.Data is null || m.SubMeshes is null || m.Coordinates is null
                || m.Streams.Any(x => x is null || x.Data is null || x.Elements is null))
                throw new AssetSceneFormatException("Mesh contains null required fields.");
        foreach (var x in s.Materials) if (x is null || x.Id is null || x.Provenance is null || x.TextureSlots is null || x.Parameters is null || x.SourceFeatures is null) throw new AssetSceneFormatException("Material contains null required fields.");
        foreach (var x in s.Textures) if (x is null || x.Id is null || x.Provenance is null || x.Mips is null || x.Data is null) throw new AssetSceneFormatException("Texture contains null required fields.");
        foreach (var x in s.Skeletons) if (x is null || x.Id is null || x.Provenance is null || x.Joints is null || x.Coordinates is null || x.Joints.Any(j => j is null || j.LocalTranslation is null || j.LocalRotationXyzw is null || j.LocalScale is null || j.Name is null)) throw new AssetSceneFormatException("Skeleton contains null required fields.");
        foreach (var x in s.Clips) if (x is null || x.Id is null || x.SkeletonId is null || x.Provenance is null || x.Channels is null || x.Channels.Any(c => c is null || c.Times is null || c.Values is null)) throw new AssetSceneFormatException("Clip contains null required fields.");
    }
}
