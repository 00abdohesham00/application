using System.Security.Cryptography;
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
    private const int IoChunkBytes = 1024 * 1024;
    private const long MaximumManifestBytes = 1_000_000;
    private const long MaximumJsonBytes = 128L * 1024 * 1024;
    private const long MaximumBufferBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static InterchangeManifest Write(string directory, AssetToSceneResult result, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!result.Success) throw new InvalidOperationException("Refusing to write a conversion result that has errors or is incomplete.");
        var final = Path.GetFullPath(directory);
        SafeIo.ThrowIfReparseInChain(final);
        if (Directory.Exists(final) || File.Exists(final)) throw new IOException("Output already exists; refusing to overwrite.");
        var staging = final + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            ct.ThrowIfCancellationRequested();
            byte[] sceneBytes = new UTF8Encoding(false).GetBytes(SceneJson.Serialize(result.Scene!));
            byte[] sidecarBytes = SceneSidecarJson.Serialize(result.Sidecar!);
            byte[] bufferBytes = result.Buffers!;
            EnsureWriteLimit(SceneFile, sceneBytes.LongLength);
            EnsureWriteLimit(SidecarFile, sidecarBytes.LongLength);
            EnsureWriteLimit(BuffersFile, bufferBytes.LongLength);

            var files = new (string Name, byte[] Data)[]
            {
                (SceneFile, sceneBytes),
                (SidecarFile, sidecarBytes),
                (BuffersFile, bufferBytes),
            };
            var entries = new List<InterchangeFile>();
            foreach (var (name, data) in files)
            {
                ct.ThrowIfCancellationRequested();
                string hash = WriteAndHash(Path.Combine(staging, name), data, ct);
                entries.Add(new InterchangeFile(name, data.LongLength, hash));
            }

            ct.ThrowIfCancellationRequested();
            var manifest = new InterchangeManifest(Schema, PipelineRunner.ToolVersion, entries);
            byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestOptions);
            WriteAndHash(Path.Combine(staging, ManifestFile), manifestBytes, ct);
            Read(staging, ct); // read-back verification before publishing
            ct.ThrowIfCancellationRequested();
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
        ct.ThrowIfCancellationRequested();
        var root = Path.GetFullPath(directory);
        SafeIo.ThrowIfReparseInChain(root);
        var manPath = Path.Combine(root, ManifestFile);
        if (!File.Exists(manPath)) throw new InvalidDataException("Interchange manifest is missing.");
        var manBytes = ReadBoundedFile(manPath, MaximumManifestBytes, ct);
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
            long maximum = f.File == BuffersFile ? MaximumBufferBytes : MaximumJsonBytes;
            var read = ReadBoundedFileAndHash(p, f.Length, maximum, ct);
            if (!string.Equals(read.Hash, f.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Hash mismatch: " + f.File);
            data.Add(f.File, read.Bytes);
        }
        if (expected.Count != 4) throw new InvalidDataException("Manifest must list scene, sidecar and buffers.");

        foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Reparse points are not permitted inside an interchange package: " + Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0)
                throw new InvalidDataException("Nested directories are not permitted inside an interchange package: " + Path.GetFileName(entry));
            if (!expected.Contains(PathGuard.Normalize(Path.GetRelativePath(root, entry))))
                throw new InvalidDataException("Unexpected file in package: " + Path.GetFileName(entry));
        }

        ct.ThrowIfCancellationRequested();
        var scene = SceneJson.Deserialize(Encoding.UTF8.GetString(data[SceneFile]));
        ct.ThrowIfCancellationRequested();
        var sidecar = SceneSidecarJson.Deserialize(data[SidecarFile]);
        ct.ThrowIfCancellationRequested();
        return new SceneInterchangeData(scene, sidecar, data[BuffersFile]);
    }

    private static void EnsureWriteLimit(string name, long length)
    {
        long maximum = name == BuffersFile ? MaximumBufferBytes : MaximumJsonBytes;
        if (length > maximum)
            throw new InvalidDataException($"{name} exceeds the interchange package limit of {maximum:N0} bytes.");
    }

    private static string WriteAndHash(string path, byte[] bytes, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, IoChunkBytes, FileOptions.SequentialScan);
        for (int offset = 0; offset < bytes.Length; offset += IoChunkBytes)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(IoChunkBytes, bytes.Length - offset);
            var chunk = bytes.AsSpan(offset, count);
            stream.Write(chunk);
            hash.AppendData(chunk);
        }
        ct.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static byte[] ReadBoundedFile(string path, long maximumBytes, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, IoChunkBytes, FileOptions.SequentialScan);
        if (stream.Length > maximumBytes || stream.Length > int.MaxValue)
            throw new InvalidDataException($"File exceeds its {maximumBytes:N0}-byte read limit: {Path.GetFileName(path)}");
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)stream.Length);
        int offset = 0;
        while (offset < bytes.Length)
        {
            ct.ThrowIfCancellationRequested();
            int count = stream.Read(bytes, offset, Math.Min(IoChunkBytes, bytes.Length - offset));
            if (count == 0) throw new EndOfStreamException("File changed or ended while reading: " + Path.GetFileName(path));
            offset += count;
        }
        ct.ThrowIfCancellationRequested();
        return bytes;
    }

    private static (byte[] Bytes, string Hash) ReadBoundedFileAndHash(string path, long declaredLength, long maximumBytes, CancellationToken ct)
    {
        if (declaredLength < 0 || declaredLength > maximumBytes || declaredLength > int.MaxValue)
            throw new InvalidDataException($"Declared file length exceeds its {maximumBytes:N0}-byte read limit: {Path.GetFileName(path)}");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, IoChunkBytes, FileOptions.SequentialScan);
        if (stream.Length != declaredLength)
            throw new InvalidDataException("Length mismatch: " + Path.GetFileName(path));
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)declaredLength);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int offset = 0;
        while (offset < bytes.Length)
        {
            ct.ThrowIfCancellationRequested();
            int count = stream.Read(bytes, offset, Math.Min(IoChunkBytes, bytes.Length - offset));
            if (count == 0) throw new EndOfStreamException("File changed or ended while reading: " + Path.GetFileName(path));
            hash.AppendData(bytes, offset, count);
            offset += count;
        }
        ct.ThrowIfCancellationRequested();
        return (bytes, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }
}
