using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Core;

public sealed record InterchangeFile(string File, long Length, string Sha256);
public sealed record InterchangeManifest(string Schema, string ToolVersion, IReadOnlyList<InterchangeFile> Files);
public sealed record SceneInterchangeData(SceneModel Scene, SceneSidecar Sidecar, byte[] Buffers);

/// <summary>
/// Folder format for a converted scene: scene.json (SceneModel), scene.sidecar.json, scene.buffers.bin and a hashed manifest.
/// Written to a staging folder and published atomically; read back with full verification.
/// </summary>
public static class SceneInterchangePackage
{
    public const string SceneFile = "scene.json", SidecarFile = "scene.sidecar.json", BuffersFile = "scene.buffers.bin", ManifestFile = "interchange-manifest.json";
    private const string Schema = "sceneinterchange.v1";
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static InterchangeManifest Write(string directory, AssetToSceneResult result, CancellationToken ct = default)
    {
        if (!result.Success) throw new InvalidOperationException("Refusing to write a conversion result that has errors or is incomplete.");
        var final = Path.GetFullPath(directory);
        SafeIo.ThrowIfReparseInChain(final);
        if (Directory.Exists(final) || File.Exists(final)) throw new IOException("Output already exists; refusing to overwrite.");
        var staging = final + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            ct.ThrowIfCancellationRequested();
            var files = new (string Name, byte[] Data)[]
            {
                (SceneFile, new UTF8Encoding(false).GetBytes(SceneJson.Serialize(result.Scene!))),
                (SidecarFile, SceneSidecarJson.Serialize(result.Sidecar!)),
                (BuffersFile, result.Buffers!),
            };
            var entries = new List<InterchangeFile>();
            foreach (var (name, data) in files)
            {
                File.WriteAllBytes(Path.Combine(staging, name), data);
                entries.Add(new InterchangeFile(name, data.Length, SafeIo.Sha256Hex(data)));
            }
            var manifest = new InterchangeManifest(Schema, PipelineRunner.ToolVersion, entries);
            File.WriteAllBytes(Path.Combine(staging, ManifestFile), JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestOptions));
            Read(staging, ct); // read-back verification before publishing
            Directory.Move(staging, final);
            return manifest;
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public static SceneInterchangeData Read(string directory, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(directory);
        SafeIo.ThrowIfReparseInChain(root);
        var manPath = Path.Combine(root, ManifestFile);
        if (!File.Exists(manPath)) throw new InvalidDataException("Interchange manifest is missing.");
        var manBytes = File.ReadAllBytes(manPath);
        if (manBytes.Length > 1_000_000) throw new InvalidDataException("Interchange manifest is too large.");
        InterchangeManifest? man;
        try
        {
            SafeIo.RejectDuplicateJsonProperties(manBytes);
            man = JsonSerializer.Deserialize<InterchangeManifest>(manBytes, ManifestOptions);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        { throw new InvalidDataException("Interchange manifest is malformed: " + ex.Message, ex); }
        if (man == null || man.Schema != Schema || man.Files == null) throw new InvalidDataException("Unsupported interchange manifest.");

        var expected = new HashSet<string>(StringComparer.Ordinal) { ManifestFile };
        var data = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var f in man.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (f.File is not (SceneFile or SidecarFile or BuffersFile)) throw new InvalidDataException($"Unexpected file in manifest: {f.File}");
            if (!expected.Add(f.File)) throw new InvalidDataException("Duplicate file in manifest: " + f.File);
            var p = Path.Combine(root, f.File);
            if (!File.Exists(p) || SafeIo.IsReparsePoint(p)) throw new InvalidDataException("Missing or unsafe file: " + f.File);
            var b = File.ReadAllBytes(p);
            if (b.Length != f.Length) throw new InvalidDataException("Length mismatch: " + f.File);
            if (!string.Equals(SafeIo.Sha256Hex(b), f.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Hash mismatch: " + f.File);
            data[f.File] = b;
        }
        if (expected.Count != 4) throw new InvalidDataException("Manifest must list scene, sidecar and buffers.");
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            if (!expected.Contains(PathGuard.Normalize(Path.GetRelativePath(root, path)))) throw new InvalidDataException("Unexpected file in package: " + Path.GetRelativePath(root, path));

        var scene = SceneJson.Deserialize(Encoding.UTF8.GetString(data[SceneFile]));
        var sidecar = SceneSidecarJson.Deserialize(data[SidecarFile]);
        return new SceneInterchangeData(scene, sidecar, data[BuffersFile]);
    }
}
