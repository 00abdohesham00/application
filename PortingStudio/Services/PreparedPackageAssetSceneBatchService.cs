using System.Security.Cryptography;
using System.Text.Json;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record PreparedPackageAssetSceneBatchItem(
    string SourceRelativePath,
    string SourceSha256,
    string SceneRelativePath,
    string SceneSha256,
    string DependencyManifestRelativePath,
    string DependencyManifestSha256,
    int MeshCount,
    int MaterialCount,
    int TextureCount,
    int WarningCount);

public sealed record PreparedPackageAssetSceneBatchReport(
    string Schema,
    int SourcesDiscovered,
    int ScenesWritten,
    int MeshesWritten,
    int MaterialsWritten,
    int TexturesWritten,
    IReadOnlyList<PreparedPackageAssetSceneBatchItem> Items);

public sealed record PreparedPackageAssetSceneBatchResult(
    string OutputDirectory,
    int SourcesDiscovered,
    int ScenesWritten,
    int MeshesWritten,
    int MaterialsWritten,
    int TexturesWritten,
    IReadOnlyList<PreparedPackageAssetSceneBatchItem> Items);

/// <summary>
/// Imports prepared OBJ sources into the shared AssetScene model and writes a
/// paired typed dependency manifest. Outputs are staged and published as one directory.
/// OBJ coordinate conventions are recorded as unknown rather than inferred.
/// </summary>
public sealed class PreparedPackageAssetSceneBatchService
{
    private const int MaximumScannedEntries = 100_000;
    private const int MaximumObjSources = 256;
    private const long MaximumSourceBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static bool HasSources(string packageRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root)) return false;
        FileSystemPathSafety.RejectReparsePoints(root, "AssetScene source discovery root");
        var pending = new Stack<string>();
        pending.Push(root);
        int scanned = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "AssetScene source discovery directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++scanned > MaximumScannedEntries)
                    throw new InvalidDataException($"AssetScene source discovery exceeds the {MaximumScannedEntries:N0}-entry limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("AssetScene source discovery rejects reparse points.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (string.Equals(Path.GetFileName(entry), "Xbox360-Preparation", StringComparison.OrdinalIgnoreCase))
                        continue;
                    pending.Push(entry);
                }
                else if (Path.GetExtension(entry).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    public Task<PreparedPackageAssetSceneBatchResult> ConvertAsync(
        string packageRoot, CancellationToken cancellationToken = default) =>
        Task.Run(() => Convert(packageRoot, cancellationToken), cancellationToken);

    public PreparedPackageAssetSceneBatchResult Convert(
        string packageRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "AssetScene batch package root");

        var pending = new Stack<string>();
        var sources = new List<string>();
        pending.Push(root);
        int scanned = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "AssetScene batch source directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++scanned > MaximumScannedEntries)
                    throw new InvalidDataException($"AssetScene source scan exceeds the {MaximumScannedEntries:N0}-entry limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"AssetScene source scan rejects reparse points: {entry}");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (string.Equals(Path.GetFileName(entry), "Xbox360-Preparation", StringComparison.OrdinalIgnoreCase))
                        continue;
                    pending.Push(entry);
                }
                else if (Path.GetExtension(entry).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                {
                    sources.Add(entry);
                    if (sources.Count > MaximumObjSources)
                        throw new InvalidDataException($"Prepared package contains more than {MaximumObjSources} OBJ sources.");
                }
            }
        }

        sources.Sort((left, right) => StringComparer.Ordinal.Compare(
            ToRelative(root, left), ToRelative(root, right)));
        string output = Path.Combine(root, "Xbox360-Preparation", "AssetScenes");
        if (sources.Count == 0)
            return new PreparedPackageAssetSceneBatchResult(output, 0, 0, 0, 0, 0, Array.Empty<PreparedPackageAssetSceneBatchItem>());
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("AssetScene batch output already exists; use a fresh prepared package.");

        string? parent = Path.GetDirectoryName(output);
        if (parent is null) throw new IOException("AssetScene batch output parent could not be determined.");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "AssetScene batch output parent");
        string staging = output + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        var items = new List<PreparedPackageAssetSceneBatchItem>(sources.Count);
        int meshesWritten = 0, materialsWritten = 0, texturesWritten = 0;
        try
        {
            foreach (string source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new FileInfo(source);
                if (info.Length is <= 0 or > MaximumSourceBytes)
                    throw new InvalidDataException($"OBJ source is empty or exceeds the 512 MiB AssetScene batch limit: {ToRelative(root, source)}");
                string sourceRelative = ToRelative(root, source);
                string sceneRelative = Path.ChangeExtension(sourceRelative, ".assetscene.v1.json").Replace('\\', '/');
                if (!PathGuard.IsSafeRelative(sceneRelative, out string reason))
                    throw new InvalidDataException($"OBJ source cannot be represented as a safe AssetScene output path: {reason}");
                string manifestRelative = sceneRelative[..^".assetscene.v1.json".Length] + ".assetscene.dependencies.v1.json";
                string scenePath = Path.Combine(staging, sceneRelative.Replace('/', Path.DirectorySeparatorChar));
                string manifestPath = Path.Combine(staging, manifestRelative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(scenePath)!);

                ObjAssetSceneImportResult imported = new ObjAssetSceneAdapter().ImportToAssetScene(
                    source, CoordinateSystem.Unknown, cancellationToken: cancellationToken);
                ValidationReport validation = AssetSceneValidator.Validate(imported.Scene, cancellationToken);
                if (!validation.IsValid)
                    throw new InvalidDataException($"OBJ AssetScene import failed validation for {sourceRelative}: " +
                        string.Join("; ", validation.Findings.Where(finding => finding.Severity == Severity.Error)
                            .Take(32).Select(finding => finding.RuleId + ": " + finding.Message)));
                byte[] sceneBytes = AssetSceneJson.Serialize(imported.Scene, indented: true);
                AssetScene roundTrip = AssetSceneJson.Deserialize(sceneBytes);
                if (!AssetSceneJson.Serialize(roundTrip, indented: true).AsSpan().SequenceEqual(sceneBytes))
                    throw new InvalidDataException($"AssetScene JSON read-back differs for {sourceRelative}.");

                AssetSceneDependencyGraph graph = AssetSceneDependencyGraphBuilder.Build(roundTrip);
                if (!graph.IsDependencyClosed)
                    throw new InvalidDataException($"AssetScene dependency graph is not closed for {sourceRelative}.");
                string sceneHash = System.Convert.ToHexString(SHA256.HashData(sceneBytes));
                var dependencyManifest = new AssetSceneDependencyManifest(
                    AssetSceneDependencyGraphBuilder.CurrentSchema, sceneHash, graph);
                byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(dependencyManifest, JsonOptions);
                AssetSceneDependencyManifest? manifestBack =
                    JsonSerializer.Deserialize<AssetSceneDependencyManifest>(manifestBytes, JsonOptions);
                if (manifestBack is null || manifestBack.AssetSceneSha256 != sceneHash ||
                    !manifestBack.Graph.IsDependencyClosed ||
                    !JsonSerializer.SerializeToUtf8Bytes(manifestBack, JsonOptions).AsSpan().SequenceEqual(manifestBytes))
                    throw new InvalidDataException($"AssetScene dependency manifest read-back failed for {sourceRelative}.");

                WriteDurable(scenePath, sceneBytes);
                WriteDurable(manifestPath, manifestBytes);
                meshesWritten = checked(meshesWritten + roundTrip.Meshes.Count);
                materialsWritten = checked(materialsWritten + roundTrip.Materials.Count);
                texturesWritten = checked(texturesWritten + roundTrip.Textures.Count);
                string sourceHash = roundTrip.Meshes.Select(mesh => mesh.Provenance.Source?.Sha256)
                    .FirstOrDefault(hash => !string.IsNullOrWhiteSpace(hash))
                    ?? throw new InvalidDataException($"AssetScene import did not retain source SHA-256 for {sourceRelative}.");
                items.Add(new PreparedPackageAssetSceneBatchItem(
                    sourceRelative,
                    sourceHash,
                    Path.Combine("Xbox360-Preparation", "AssetScenes", sceneRelative).Replace('\\', '/'),
                    sceneHash,
                    Path.Combine("Xbox360-Preparation", "AssetScenes", manifestRelative).Replace('\\', '/'),
                    System.Convert.ToHexString(SHA256.HashData(manifestBytes)),
                    roundTrip.Meshes.Count,
                    roundTrip.Materials.Count,
                    roundTrip.Textures.Count,
                    imported.Warnings.Count + validation.WarningCount));
            }

            var report = new PreparedPackageAssetSceneBatchReport(
                "PortingStudio.PreparedPackageAssetSceneBatch.v1",
                sources.Count, items.Count, meshesWritten, materialsWritten, texturesWritten, items.AsReadOnly());
            byte[] reportBytes = JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions);
            WriteDurable(Path.Combine(staging, "assetscene-batch-report.json"), reportBytes);
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(staging, "AssetScene batch staging directory");
            Directory.Move(staging, output);
            return new PreparedPackageAssetSceneBatchResult(
                output, sources.Count, items.Count, meshesWritten, materialsWritten, texturesWritten, items.AsReadOnly());
        }
        catch
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    FileSystemPathSafety.RejectReparsePoints(staging, "AssetScene batch rollback directory");
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "AssetScene batch staging cleanup");
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void WriteDurable(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            64 * 1024, FileOptions.WriteThrough);
        stream.Write(bytes);
        stream.Flush(true);
    }

    private static string ToRelative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');
}
