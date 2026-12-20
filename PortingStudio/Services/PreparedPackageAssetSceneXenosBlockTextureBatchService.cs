using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record PreparedPackageAssetSceneXenosBlockTextureItem(
    string SceneRelativePath,
    string SceneSha256,
    string TextureId,
    string TextureName,
    TextureFormat SourceFormat,
    TextureFormat OutputFormat,
    ColorSpace SourceColorSpace,
    AlphaMode SourceAlphaMode,
    int SourceMipCount,
    IReadOnlyList<AssetSceneXenosBlockMipEncodingResult> Mips,
    int Width,
    int Height,
    int PitchInBlocks,
    Xbox360TextureEndianMode EndianMode,
    string SourcePayloadSha256,
    string OutputRelativePath,
    long OutputBytes,
    string OutputSha256);

public sealed record PreparedPackageAssetSceneXenosBlockTextureReport(
    string Schema,
    int ScenesDiscovered,
    int TexturesDiscovered,
    int TexturesConverted,
    int UnsupportedTexturesSkipped,
    long OutputBytes,
    IReadOnlyList<PreparedPackageAssetSceneXenosBlockTextureItem> Items,
    IReadOnlyList<string> Skipped);

public sealed record PreparedPackageAssetSceneXenosBlockTextureResult(
    string OutputDirectory,
    int ScenesDiscovered,
    int TexturesDiscovered,
    int TexturesConverted,
    int UnsupportedTexturesSkipped,
    long OutputBytes,
    IReadOnlyList<PreparedPackageAssetSceneXenosBlockTextureItem> Items,
    IReadOnlyList<string> Skipped);

/// <summary>
/// Converts embedded AssetScene BC1/BC2/BC3/BC5 textures into verified Xenos-tiled
/// BC block-compressed intermediates. Outputs are staged and published as one directory.
/// Block pitch is padded to 32 blocks; endian mode is always supplied by the caller.
/// </summary>
public sealed class PreparedPackageAssetSceneXenosBlockTextureBatchService
{
    public const string ReportFileName = "assetscene-xenos-block-texture-batch.json";
    private const int MaximumScenes = 256;
    private const int MaximumTextures = 4096;
    private const long MaximumAggregateOutputBytes = 2L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public static bool HasSources(string packageRoot, CancellationToken cancellationToken = default)
    {
        string root = Path.GetFullPath(packageRoot);
        string scenesRoot = Path.Combine(root, "Xbox360-Preparation", "AssetScenes");
        if (!Directory.Exists(scenesRoot)) return false;
        return EnumerateScenes(scenesRoot, cancellationToken).Any();
    }

    public PreparedPackageAssetSceneXenosBlockTextureResult Convert(
        string packageRoot,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        if (!Enum.IsDefined(endianMode)) throw new ArgumentOutOfRangeException(nameof(endianMode));
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "AssetScene Xenos texture package root");
        string sceneRoot = Path.Combine(root, "Xbox360-Preparation", "AssetScenes");
        if (!Directory.Exists(sceneRoot))
            return Empty(Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosBlockTextures"));
        string output = Path.Combine(root, "Xbox360-Preparation", "AssetSceneXenosBlockTextures");
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("AssetScene Xenos texture output already exists; use a fresh prepared package.");

        string[] scenes = EnumerateScenes(sceneRoot, cancellationToken)
            .OrderBy(path => Path.GetRelativePath(root, path), StringComparer.Ordinal).ToArray();
        if (scenes.Length > MaximumScenes)
            throw new InvalidDataException($"AssetScene Xenos texture batch exceeds the {MaximumScenes} scene limit.");
        string staging = output + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        var items = new List<PreparedPackageAssetSceneXenosBlockTextureItem>();
        var skipped = new List<string>();
        int texturesDiscovered = 0;
        long outputBytes = 0;
        try
        {
            foreach (string scenePath in scenes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (AssetScene scene, string sceneHash) = ReadSceneSnapshot(scenePath, cancellationToken);
                ValidationReport validation = AssetSceneValidator.Validate(scene, cancellationToken);
                if (!validation.IsValid)
                {
                    string errors = string.Join("; ", validation.Findings
                        .Where(finding => finding.Severity == Severity.Error)
                        .Select(finding => $"{finding.RuleId} at {finding.Location}: {finding.Message}"));
                    throw new InvalidDataException(
                        $"AssetScene failed validation before Xenos texture conversion: {Path.GetRelativePath(root, scenePath)}. {errors}");
                }
                string sceneRelative = Path.GetRelativePath(root, scenePath).Replace('\\', '/');
                int textureOrdinal = 0;
                foreach (TextureAsset texture in scene.Textures)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int ordinal = textureOrdinal++;
                    if (++texturesDiscovered > MaximumTextures)
                        throw new InvalidDataException($"AssetScene Xenos texture batch exceeds the {MaximumTextures} texture limit.");
                    if (texture.Format is not (TextureFormat.Bc1 or TextureFormat.Bc2 or TextureFormat.Bc3 or TextureFormat.Bc5) ||
                        texture.Kind != SurfaceKind.Texture2D || texture.Depth != 1 || texture.ArraySize != 1 ||
                        texture.Layout != MemoryLayout.Linear || texture.Mips.Count is < 1 or > 16)
                    {
                        skipped.Add($"{sceneRelative} :: {texture.Id} — unsupported kind, format, layout or mip count.");
                        continue;
                    }
                    int pitch = checked(((texture.Width + 3) / 4 + 31) / 32 * 32);
                    AssetSceneXenosBlockTextureEncodingResult encoded =
                        new AssetSceneXenosBlockTextureEncoder().Encode(texture, pitch, endianMode, cancellationToken);
                    if (encoded.TiledPayloadBytes > MaximumAggregateOutputBytes - outputBytes)
                        throw new InvalidDataException("AssetScene Xenos texture batch exceeds the 2 GiB aggregate output limit.");
                    string safeId = SafeSegment(texture.Id);
                    string scenePathKey = ScenePathIdentity(sceneRoot, scenePath);
                    string outputRelative = scenePathKey + "." + sceneHash[..16].ToLowerInvariant() +
                        "." + safeId + "." +
                        ordinal.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".bc.xenos";
                    string outputPath = Path.Combine(staging, outputRelative);
                    WriteDurable(outputPath, encoded.TiledPayload);
                    _ = new Xbox360TextureResourceLayoutDescriptorWriter()
                        .WriteAssetSceneBlockSurface(
                            outputPath,
                            (Xbox360TextureResourceFormat)Enum.Parse(typeof(Xbox360TextureResourceFormat), texture.Format.ToString(), ignoreCase: true),
                            encoded.Width, encoded.Height, encoded.BytesPerBlock, encoded.EndianMode,
                            encoded.TiledPayloadBytes, encoded.TiledPayloadSha256,
                            encoded.Mips.Select(mip => new Xbox360TextureResourceMipPayload(
                                mip.Level, mip.WidthInBlocks, mip.HeightInBlocks, mip.PitchInBlocks,
                                mip.PayloadOffset, mip.PayloadBytes, mip.PayloadSha256)).ToArray(),
                            cancellationToken);
                    string sourcePayloadHash = HashBytes(texture.Data);
                    if (!string.Equals(sourcePayloadHash, encoded.SourcePayloadSha256, StringComparison.Ordinal))
                        throw new InvalidDataException($"Source texture changed during conversion: {texture.Id}");
                    outputBytes = checked(outputBytes + encoded.TiledPayloadBytes);
                    items.Add(new(sceneRelative, sceneHash, texture.Id, texture.Name, texture.Format,
                        texture.Format, texture.ColorSpace, texture.Alpha, texture.Mips.Count,
                        encoded.Mips, texture.Width, texture.Height, pitch, endianMode, sourcePayloadHash,
                        Path.Combine("Xbox360-Preparation", "AssetSceneXenosBlockTextures", outputRelative).Replace('\\', '/'),
                        encoded.TiledPayloadBytes, encoded.TiledPayloadSha256));
                }
            }
            var report = new PreparedPackageAssetSceneXenosBlockTextureReport(
                "PortingStudio.PreparedPackageAssetSceneXenosBlockTextureBatch.v1",
                scenes.Length, texturesDiscovered, items.Count, skipped.Count, outputBytes,
                items.AsReadOnly(), skipped.AsReadOnly());
            WriteDurable(Path.Combine(staging, ReportFileName),
                JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions));
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(staging, "AssetScene Xenos texture staging directory");
            Directory.Move(staging, output);
            return new(output, scenes.Length, texturesDiscovered, items.Count, skipped.Count,
                outputBytes, items.AsReadOnly(), skipped.AsReadOnly());
        }
        catch
        {
            // Staging is outside the untrusted package tree, but still verify
            // its complete path before recursive cleanup. If another process
            // replaced it with a reparse point, leave it untouched rather than
            // risk traversing a redirected directory while preserving the
            // original conversion exception.
            try
            {
                if (Directory.Exists(staging))
                {
                    FileSystemPathSafety.RejectReparsePoints(
                        staging, "AssetScene Xenos texture staging cleanup");
                    Directory.Delete(staging, true);
                }
            }
            catch { }
            throw;
        }
    }

    public PreparedPackageAssetSceneXenosBlockTextureReport Verify(
        string packageRoot, string reportPath, CancellationToken cancellationToken = default)
    {
        string root = Path.GetFullPath(packageRoot);
        string fullReport = Path.GetFullPath(reportPath);
        FileSystemPathSafety.RejectReparsePoints(root, "AssetScene Xenos verification package root");
        FileSystemPathSafety.RejectReparsePoints(fullReport, "AssetScene Xenos batch report");
        string expectedReportPath = Path.GetFullPath(Path.Combine(
            root, "Xbox360-Preparation", "AssetSceneXenosBlockTextures", ReportFileName));
        if (!IsWithin(root, fullReport) || !File.Exists(fullReport) ||
            !string.Equals(fullReport, expectedReportPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("AssetScene Xenos texture report is missing, outside the package, or not in its canonical output directory.");
        var info = new FileInfo(fullReport);
        if (info.Length is <= 0 or > 64L * 1024 * 1024)
            throw new InvalidDataException("AssetScene Xenos texture report is empty or exceeds 64 MiB.");
        byte[] reportBytes = File.ReadAllBytes(fullReport);
        using JsonDocument json = JsonDocument.Parse(reportBytes, new JsonDocumentOptions
        {
            MaxDepth = 64,
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow
        });
        RejectDuplicateProperties(json.RootElement, "$", cancellationToken);
        PreparedPackageAssetSceneXenosBlockTextureReport? report =
            json.RootElement.Deserialize<PreparedPackageAssetSceneXenosBlockTextureReport>(JsonOptions);
        if (report is null || report.Schema != "PortingStudio.PreparedPackageAssetSceneXenosBlockTextureBatch.v1" ||
            report.Items is null || report.Skipped is null ||
            report.ScenesDiscovered is < 1 or > MaximumScenes ||
            report.TexturesDiscovered is < 0 or > MaximumTextures ||
            report.Items.Count > MaximumTextures || report.Skipped.Count > MaximumTextures ||
            report.TexturesDiscovered < report.TexturesConverted || report.TexturesConverted != report.Items.Count ||
            report.UnsupportedTexturesSkipped != report.Skipped.Count ||
            report.OutputBytes < 0 || report.OutputBytes > MaximumAggregateOutputBytes ||
            (report.TexturesConverted == 0 && report.OutputBytes != 0))
            throw new InvalidDataException("AssetScene Xenos texture report header or counters are invalid.");
        string sceneRoot = Path.Combine(root, "Xbox360-Preparation", "AssetScenes");
        string[] sourceScenes = Directory.Exists(sceneRoot)
            ? EnumerateScenes(sceneRoot, cancellationToken)
                .OrderBy(path => Path.GetRelativePath(root, path), StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
        if (sourceScenes.Length > MaximumScenes)
            throw new InvalidDataException($"AssetScene Xenos verification exceeds the {MaximumScenes} scene limit.");
        if (sourceScenes.Length != report.ScenesDiscovered)
            throw new InvalidDataException("AssetScene Xenos report scene count does not match the current source-scene inventory.");

        var sourceTextures = new Dictionary<string, (string SceneSha256, TextureAsset Texture)>(StringComparer.Ordinal);
        var expectedSkipped = new List<string>();
        int texturesDiscovered = 0;
        foreach (string scenePath in sourceScenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (AssetScene sourceScene, string sceneSha256) = ReadSceneSnapshot(scenePath, cancellationToken);
            ValidationReport sourceValidation = AssetSceneValidator.Validate(sourceScene, cancellationToken);
            if (!sourceValidation.IsValid)
            {
                string errors = string.Join("; ", sourceValidation.Findings
                    .Where(finding => finding.Severity == Severity.Error)
                    .Select(finding => $"{finding.RuleId} at {finding.Location}: {finding.Message}"));
                throw new InvalidDataException(
                    $"Source AssetScene is invalid during Xenos texture verification: {Path.GetRelativePath(root, scenePath)}. {errors}");
            }
            string sceneRelativePath = Path.GetRelativePath(root, scenePath).Replace('\\', '/');
            foreach (TextureAsset texture in sourceScene.Textures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                texturesDiscovered++;
                if (texturesDiscovered > MaximumTextures)
                    throw new InvalidDataException($"AssetScene Xenos verification exceeds the {MaximumTextures} texture limit.");
                bool supported = texture.Format is TextureFormat.Bc1 or TextureFormat.Bc2 or TextureFormat.Bc3 or TextureFormat.Bc5 &&
                    texture.Kind == SurfaceKind.Texture2D && texture.Depth == 1 &&
                    texture.ArraySize == 1 && texture.Layout == MemoryLayout.Linear &&
                    texture.Mips.Count is >= 1 and <= 16;
                if (!supported)
                {
                    expectedSkipped.Add(
                        $"{sceneRelativePath} :: {texture.Id} — unsupported kind, format, layout or mip count.");
                    continue;
                }
                string key = TextureIdentityKey(sceneRelativePath, texture.Id);
                if (!sourceTextures.TryAdd(key, (sceneSha256, texture)))
                    throw new InvalidDataException("Source AssetScene texture identities are not unique within the prepared package.");
            }
        }
        if (texturesDiscovered != report.TexturesDiscovered ||
            sourceTextures.Count != report.TexturesConverted ||
            expectedSkipped.Count != report.UnsupportedTexturesSkipped ||
            !report.Skipped.SequenceEqual(expectedSkipped, StringComparer.Ordinal))
            throw new InvalidDataException(
                "AssetScene Xenos report counters or skipped-source inventory do not match the current validated AssetScene inputs.");

        long totalBytes = 0;
        var expectedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var verifiedTextureKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in report.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item is null || !PathGuard.IsSafeRelative(item.SceneRelativePath, out _) ||
                !PathGuard.IsSafeRelative(item.OutputRelativePath, out _) ||
                !IsSha256(item.SceneSha256) || !IsSha256(item.SourcePayloadSha256) ||
                !IsSha256(item.OutputSha256) || item.Width < 1 || item.Height < 1 ||
                item.PitchInBlocks < (item.Width + 3) / 4 || item.PitchInBlocks % 32 != 0 ||
                item.OutputBytes < 1 || item.Mips is null || item.Mips.Count != item.SourceMipCount ||
                item.Mips.Any(mip => mip is null) ||
                item.SourceMipCount is < 1 or > 16 || !expectedOutputs.Add(item.OutputRelativePath))
                throw new InvalidDataException("AssetScene Xenos texture report contains an unsafe or incomplete item.");
            string scenePath = Path.GetFullPath(Path.Combine(root, item.SceneRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            string outputPath = Path.GetFullPath(Path.Combine(root, item.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            FileSystemPathSafety.RejectReparsePoints(scenePath, "AssetScene Xenos source scene");
            FileSystemPathSafety.RejectReparsePoints(outputPath, "AssetScene Xenos tiled payload");
            if (!IsWithin(root, scenePath) || !IsWithin(root, outputPath) ||
                !File.Exists(scenePath) || !File.Exists(outputPath))
                throw new InvalidDataException("AssetScene Xenos texture report references a missing or escaping file.");
            string textureKey = TextureIdentityKey(item.SceneRelativePath, item.TextureId);
            if (!verifiedTextureKeys.Add(textureKey) ||
                !sourceTextures.TryGetValue(textureKey, out var sourceTexture))
                throw new InvalidDataException($"AssetScene Xenos report contains a duplicate or unknown source texture: {item.TextureId}");
            if (!string.Equals(sourceTexture.SceneSha256, item.SceneSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Source AssetScene hash mismatch: {item.SceneRelativePath}");
            TextureAsset texture = sourceTexture.Texture;
            if (texture.Width != item.Width || texture.Height != item.Height ||
                texture.Format != item.SourceFormat || item.OutputFormat != texture.Format ||
                texture.ColorSpace != item.SourceColorSpace || texture.Alpha != item.SourceAlphaMode ||
                texture.Mips.Count != item.SourceMipCount || item.Mips.Count != texture.Mips.Count ||
                !string.Equals(HashBytes(texture.Data), item.SourcePayloadSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Source texture metadata or payload hash mismatch: {item.TextureId}");
            var payloadInfo = new FileInfo(outputPath);
            if (payloadInfo.Length is <= 0 or > 512L * 1024 * 1024)
                throw new InvalidDataException($"Xenos tiled payload is empty or exceeds 512 MiB: {item.OutputRelativePath}");
            long payloadLength = payloadInfo.Length;
            if (payloadLength != item.OutputBytes ||
                !string.Equals(HashFile(outputPath, cancellationToken), item.OutputSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Xenos tiled payload length/hash mismatch: {item.OutputRelativePath}");

            string layoutPath = outputPath + ".layout.json";
            FileSystemPathSafety.RejectReparsePoints(layoutPath, "AssetScene Xenos resource-layout sidecar");
            if (!File.Exists(layoutPath))
                throw new InvalidDataException($"Xenos resource-layout sidecar is missing: {item.OutputRelativePath}");
            Xbox360TextureResourceLayout layout =
                new Xbox360TextureResourceLayoutReader().Read(layoutPath, cancellationToken);
            long expectedMipDataOffset = item.Mips.Count > 1
                ? item.Mips[1].PayloadOffset : item.OutputBytes;
            if (layout.Dimension != Xbox360TextureResourceDimension.Texture2D ||
                layout.Width != item.Width || layout.Height != item.Height || layout.Depth != 1 ||
                layout.ArraySize != 1 || layout.Format != (Xbox360TextureResourceFormat)Enum.Parse(typeof(Xbox360TextureResourceFormat), item.SourceFormat.ToString(), ignoreCase: true) ||
                layout.EndianMode != item.EndianMode || !layout.IsTiled || layout.PackedMipTail ||
                layout.MinimumMipLevel != 0 || layout.MaximumMipLevel != item.SourceMipCount - 1 ||
                layout.BaseDataOffset != 0 || layout.BaseDataLength != item.Mips[0].PayloadBytes ||
                layout.MipDataOffset != expectedMipDataOffset ||
                layout.MipDataLength != item.OutputBytes - expectedMipDataOffset ||
                !string.Equals(layout.PackageSha256, item.OutputSha256, StringComparison.OrdinalIgnoreCase) ||
                layout.Subresources.Count != item.Mips.Count)
                throw new InvalidDataException($"Xenos resource-layout sidecar does not match the verified texture payload: {item.OutputRelativePath}");

            long expectedMipOffset = 0;
            for (int mipIndex = 0; mipIndex < item.Mips.Count; mipIndex++)
            {
                AssetSceneXenosBlockMipEncodingResult mip = item.Mips[mipIndex];
                if (mip.Level != mipIndex || mip.WidthInBlocks != (Math.Max(1, item.Width >> mipIndex) + 3) / 4 ||
                    mip.HeightInBlocks != (Math.Max(1, item.Height >> mipIndex) + 3) / 4 ||
                    mip.PitchInBlocks < mip.WidthInBlocks || mip.PitchInBlocks % 32 != 0 ||
                    mip.PayloadOffset != expectedMipOffset || mip.PayloadBytes <= 0 ||
                    mip.PayloadOffset > payloadLength - mip.PayloadBytes ||
                    !IsSha256(mip.PayloadSha256))
                    throw new InvalidDataException($"Xenos mip layout is invalid: {item.TextureId} mip {mipIndex}");
                Xbox360TextureResourceSubresource subresource = layout.Subresources[mipIndex];
                if (subresource.MipLevel != mipIndex || subresource.ArraySlice != 0 ||
                    subresource.DataOffset != mip.PayloadOffset || subresource.DataLength != mip.PayloadBytes ||
                    subresource.WidthInBlocks != mip.WidthInBlocks || subresource.HeightInBlocks != mip.HeightInBlocks ||
                    subresource.DepthInBlocks != 1 || subresource.PitchInBlocks != mip.PitchInBlocks)
                    throw new InvalidDataException($"Xenos resource-layout subresource does not match mip {mipIndex}: {item.TextureId}");
                if (!string.Equals(
                    HashFileRange(outputPath, mip.PayloadOffset, mip.PayloadBytes, cancellationToken),
                    mip.PayloadSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Xenos mip payload hash mismatch: {item.TextureId} mip {mipIndex}");
                expectedMipOffset = checked(expectedMipOffset + mip.PayloadBytes);
            }
            if (expectedMipOffset != payloadLength)
                throw new InvalidDataException($"Xenos mip descriptors do not cover the complete payload: {item.TextureId}");
            var reencoded = new AssetSceneXenosBlockTextureEncoder().Encode(
                texture, item.PitchInBlocks, item.EndianMode, cancellationToken);
            if (!FileMatchesBytes(outputPath, reencoded.TiledPayload, cancellationToken) ||
                !string.Equals(reencoded.TiledPayloadSha256, item.OutputSha256, StringComparison.OrdinalIgnoreCase) ||
                !reencoded.Mips.SequenceEqual(item.Mips))
                throw new InvalidDataException($"Xenos tiled payload or per-mip metadata does not reproduce from its source AssetScene: {item.TextureId}");
            totalBytes = checked(totalBytes + payloadLength);
        }
        if (verifiedTextureKeys.Count != sourceTextures.Count)
            throw new InvalidDataException("AssetScene Xenos report does not include every supported source texture exactly once.");
        string outputDirectory = Path.GetDirectoryName(fullReport)!;
        string[] actualPayloads = Directory.EnumerateFiles(outputDirectory, "*.bc.xenos", SearchOption.TopDirectoryOnly)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).ToArray();
        string[] expectedLayouts = expectedOutputs.Select(path => path + ".layout.json").ToArray();
        string[] actualLayouts = Directory.EnumerateFiles(outputDirectory, "*.bc.xenos.layout.json", SearchOption.TopDirectoryOnly)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).ToArray();
        var expectedFiles = new HashSet<string>(expectedOutputs, StringComparer.OrdinalIgnoreCase);
        expectedFiles.UnionWith(expectedLayouts);
        expectedFiles.Add(Path.GetRelativePath(root, fullReport).Replace('\\', '/'));
        string[] actualFiles = Directory.EnumerateFileSystemEntries(outputDirectory)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).ToArray();
        if (!expectedOutputs.SetEquals(actualPayloads) ||
            !new HashSet<string>(expectedLayouts, StringComparer.OrdinalIgnoreCase).SetEquals(actualLayouts) ||
            !expectedFiles.SetEquals(actualFiles) ||
            totalBytes != report.OutputBytes)
            throw new InvalidDataException("AssetScene Xenos texture report does not match the exact output-file inventory or aggregate byte total.");
        return report;
    }

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException(
                        $"AssetScene Xenos report contains duplicate JSON property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, path + "[" + index++ + "]", cancellationToken);
        }
    }

    private static (AssetScene Scene, string Sha256) ReadSceneSnapshot(
        string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileSystemPathSafety.RejectReparsePoints(path, "AssetScene texture source");
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > AssetSceneJson.DefaultMaxBytes)
            throw new InvalidDataException(
                $"AssetScene source must be between 1 byte and {AssetSceneJson.DefaultMaxBytes} bytes.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        int offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(bytes, offset, Math.Min(128 * 1024, bytes.Length - offset));
            if (read == 0)
                throw new IOException("AssetScene source ended before its declared length.");
            offset = checked(offset + read);
        }
        if (stream.Length != bytes.LongLength)
            throw new IOException("AssetScene source length changed while it was being read.");
        string sha256 = System.Convert.ToHexString(SHA256.HashData(bytes));
        AssetScene scene = AssetSceneJson.Deserialize(bytes);
        return (scene, sha256);
    }

    private static string TextureIdentityKey(string sceneRelativePath, string textureId) =>
        sceneRelativePath + "\0" + textureId;

    private static string ScenePathIdentity(string sceneRoot, string scenePath)
    {
        string relativePath = Path.GetRelativePath(sceneRoot, scenePath).Replace('\\', '/');
        return System.Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(relativePath)))
            .ToLowerInvariant()[..16];
    }

    private static PreparedPackageAssetSceneXenosBlockTextureResult Empty(string output) =>
        new(output, 0, 0, 0, 0, 0, Array.Empty<PreparedPackageAssetSceneXenosBlockTextureItem>(), Array.Empty<string>());

    private static IEnumerable<string> EnumerateScenes(string root, CancellationToken token)
    {
        var pending = new Stack<string>(); pending.Push(root); int entries = 0;
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "AssetScene texture source directory");
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 100_000) throw new InvalidDataException("AssetScene texture scan exceeds 100,000 entries.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("AssetScene texture scan rejects reparse points.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else if (Path.GetFileName(entry).EndsWith(".assetscene.v1.json", StringComparison.OrdinalIgnoreCase))
                    yield return entry;
            }
        }
    }

    private static string SafeSegment(string value)
    {
        string safe = new string(value.Take(48).Select(ch =>
            char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray()).Trim('_');
        return safe.Length == 0 ? "texture" : safe;
    }
    private static string HashFile(string path, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024]; int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, read); }
        return System.Convert.ToHexString(hash.GetHashAndReset());
    }
    private static string HashFileRange(string path, long offset, long length, CancellationToken token)
    {
        if (offset < 0 || length <= 0)
            throw new InvalidDataException("Payload hash range must have a non-negative offset and positive length.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.RandomAccess);
        if (offset > stream.Length - length)
            throw new InvalidDataException("Payload hash range extends beyond the file.");
        stream.Position = offset;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        long remaining = length;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int requested = (int)Math.Min(buffer.Length, remaining);
            int read = stream.Read(buffer, 0, requested);
            if (read == 0) throw new EndOfStreamException("Payload ended while hashing a declared mip range.");
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
        return System.Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool FileMatchesBytes(string path, byte[] expected, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (stream.Length != expected.LongLength) return false;
        byte[] buffer = new byte[64 * 1024];
        int offset = 0;
        while (offset < expected.Length)
        {
            token.ThrowIfCancellationRequested();
            int requested = Math.Min(buffer.Length, expected.Length - offset);
            int read = stream.Read(buffer, 0, requested);
            if (read == 0 || !buffer.AsSpan(0, read).SequenceEqual(expected.AsSpan(offset, read)))
                return false;
            offset += read;
        }
        return stream.ReadByte() == -1;
    }

    private static string HashBytes(byte[] bytes) => System.Convert.ToHexString(SHA256.HashData(bytes));
    private static bool IsSha256(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }
    private static void WriteDurable(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough);
        stream.Write(bytes); stream.Flush(true);
    }
}
