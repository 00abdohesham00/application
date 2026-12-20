using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageMaterialLibraryReference(
    string ObjRelativePath,
    string MaterialLibraryRelativePath);

public sealed record PreparedPackageSemanticValidationResult(
    int ObjFilesChecked,
    int MaterialLibrariesChecked,
    int ReferencesChecked,
    IReadOnlyList<string> Issues,
    int SkeletalInterchangesChecked = 0,
    int SkeletalPalettePartitionsChecked = 0,
    int SkinnedVertexStreamPackagesChecked = 0,
    int SkeletalMaterialBindingsChecked = 0,
    IReadOnlyList<PreparedPackageMaterialLibraryReference>? MaterialLibraries = null)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Checks OBJ -> MTL -> texture references inside a prepared asset folder.
/// This is semantic dependency validation, not format conversion or console certification.
/// </summary>
public sealed class PreparedPackageSemanticValidator
{
    private const int MaximumEntries = 100_000;
    private const long MaximumPackageBytes = 4L * 1024 * 1024 * 1024;
    private const int MaximumObjFiles = 256;
    private const int MaximumMaterialLibraries = 256;
    private const int MaximumSkeletalAssets = 128;
    private const int MaximumSkinnedStreamPackages = 128;
    private const int MaximumSkeletalMaterialBindings = 128;
    private const int MaximumReferences = 1_000_000;
    private const int MaximumIssues = 10_000;
    private const long MaximumTextFileBytes = 256L * 1024 * 1024;
    private const int MaximumLines = 5_000_000;
    private const int MaximumLineLength = 1_000_000;

    public PreparedPackageSemanticValidationResult Validate(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        if (HasReparsePointInPath(root))
            throw new InvalidOperationException("Package root cannot pass through a symbolic link or reparse point.");

        var files = EnumerateFiles(root, cancellationToken).ToArray();
        long packageBytes = 0;
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            packageBytes = checked(packageBytes + new FileInfo(file).Length);
            if (packageBytes > MaximumPackageBytes)
                throw new InvalidDataException($"Package exceeds the {MaximumPackageBytes / (1024 * 1024 * 1024)} GiB semantic-validation limit.");
        }

        var objFiles = files.Where(path => Path.GetExtension(path).Equals(".obj", StringComparison.OrdinalIgnoreCase)).ToArray();
        var materialFiles = files.Where(path => Path.GetExtension(path).Equals(".mtl", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (objFiles.Length > MaximumObjFiles)
            throw new InvalidDataException($"Package exceeds the {MaximumObjFiles} OBJ semantic-validation limit.");
        if (materialFiles.Length > MaximumMaterialLibraries)
            throw new InvalidDataException($"Package exceeds the {MaximumMaterialLibraries} MTL semantic-validation limit.");
        var librariesByObj = new Dictionary<string, HashSet<string>>(PathComparer());
        var usedMaterials = new Dictionary<string, HashSet<string>>(PathComparer());
        var materialLibraryReferences = new List<PreparedPackageMaterialLibraryReference>();
        var materialLibraryReferenceKeys = new HashSet<string>(PathComparer());
        var skeletalFiles = files.Where(path =>
            path.EndsWith(".psskel.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        var paletteFiles = files.Where(path =>
            path.EndsWith(".pspalette.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (skeletalFiles.Length > MaximumSkeletalAssets || paletteFiles.Length > MaximumSkeletalAssets)
            throw new InvalidDataException($"Package exceeds the {MaximumSkeletalAssets} skeletal interchange/palette sidecar limit.");

        var skeletalByKey = skeletalFiles.ToDictionary(
            path => SkeletalPairKey(root, path, ".psskel.json"), PathComparer());
        var paletteByKey = paletteFiles.ToDictionary(
            path => SkeletalPairKey(root, path, ".pspalette.json"), PathComparer());
        var issues = new List<string>();
        int omittedIssues = 0;
        int references = 0;
        int skeletalChecked = 0;
        int palettesChecked = 0;
        int skinnedStreamPackagesChecked = 0;
        int skeletalMaterialBindingsChecked = 0;

        void AddIssue(string message)
        {
            if (issues.Count < MaximumIssues - 1) issues.Add(message);
            else omittedIssues++;
        }

        void CountReference()
        {
            references = checked(references + 1);
            if (references > MaximumReferences)
                throw new InvalidDataException($"Package exceeds the {MaximumReferences:N0} semantic-reference limit.");
        }

        foreach (string key in skeletalByKey.Keys.Union(paletteByKey.Keys, PathComparer()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool hasSkeleton = skeletalByKey.TryGetValue(key, out string? skeletalPath);
            bool hasPalette = paletteByKey.TryGetValue(key, out string? palettePath);
            if (!hasSkeleton)
            {
                AddIssue($"{Relative(root, palettePath!)}: palette partition has no matching .psskel.json source.");
                continue;
            }
            if (!hasPalette)
            {
                AddIssue($"{Relative(root, skeletalPath!)}: skeletal interchange has no matching .pspalette.json sidecar.");
                continue;
            }

            try
            {
                SkeletalInterchangeLoadResult loaded =
                    new SkeletalInterchangeFileService().Load(skeletalPath!, cancellationToken);
                _ = new SkeletalPalettePartitionFileService().Load(
                    palettePath!, loaded.Document.Mesh, cancellationToken);
                skeletalChecked++;
                palettesChecked++;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or InvalidOperationException or System.Text.Json.JsonException or OverflowException)
            {
                AddIssue($"{Relative(root, skeletalPath!)}: skeletal interchange/palette validation failed: {ex.Message}");
            }
        }

        string[] skinnedStreamManifests = files
            .Where(path => Path.GetFileName(path).Equals(
                Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (skinnedStreamManifests.Length > MaximumSkinnedStreamPackages)
            throw new InvalidDataException($"Package exceeds the {MaximumSkinnedStreamPackages} skinned vertex-stream package limit.");

        foreach (string streamManifestPath in skinnedStreamManifests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativeManifest = Relative(root, streamManifestPath);
            string streamDirectory = Path.GetDirectoryName(streamManifestPath)!;
            try
            {
                Xbox360SkinnedVertexStreamVerification streamVerification =
                    new Xbox360SkinnedVertexStreamPackageWriter().Verify(streamDirectory, cancellationToken);
                if (!streamVerification.IsValid)
                {
                    AddIssue($"{relativeManifest}: skinned vertex-stream payload verification failed: " +
                        string.Join("; ", streamVerification.Issues.Take(12)));
                    continue;
                }

                using var manifestStream = new FileStream(
                    streamManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (manifestStream.Length is <= 0 or > 64L * 1024 * 1024)
                    throw new InvalidDataException("Skinned vertex-stream manifest is outside the supported size limit.");
                using JsonDocument manifestDocument = JsonDocument.Parse(manifestStream);
                JsonElement manifestRoot = manifestDocument.RootElement;
                string skeletalFileName = ReadRequiredManifestFileName(manifestRoot, "sourceSkeletalFile");
                string paletteFileName = ReadRequiredManifestFileName(manifestRoot, "sourcePaletteFile");
                string skeletalHash = ReadRequiredManifestHash(manifestRoot, "sourceSkeletalSha256");
                string paletteHash = ReadRequiredManifestHash(manifestRoot, "sourcePaletteSha256");
                string sourceDirectory = Path.GetDirectoryName(streamDirectory)!;
                string sourceSkeletalPath = Path.Combine(sourceDirectory, skeletalFileName);
                string sourcePalettePath = Path.Combine(sourceDirectory, paletteFileName);

                if (!File.Exists(sourceSkeletalPath) || !File.Exists(sourcePalettePath))
                    throw new InvalidDataException("Skinned stream source skeletal interchange or palette sidecar is missing beside its stream package.");
                if (HasReparsePointInPath(sourceSkeletalPath) || HasReparsePointInPath(sourcePalettePath))
                    throw new InvalidDataException("Skinned stream source sidecar traverses a symbolic link or reparse point.");
                if (!string.Equals(HashFile(sourceSkeletalPath, cancellationToken), skeletalHash, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(HashFile(sourcePalettePath, cancellationToken), paletteHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Skinned stream source sidecar hashes do not match the manifest.");
                if (!skeletalByKey.ContainsKey(SkeletalPairKey(root, sourceSkeletalPath, ".psskel.json")) ||
                    !paletteByKey.ContainsKey(SkeletalPairKey(root, sourcePalettePath, ".pspalette.json")))
                    throw new InvalidDataException("Skinned stream source sidecars are not part of a recognized skeletal/palette pair.");

                skinnedStreamPackagesChecked++;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or InvalidOperationException or JsonException or OverflowException)
            {
                AddIssue($"{relativeManifest}: skinned vertex-stream package validation failed: {ex.Message}");
            }
        }

        string[] skeletalMaterialBindingFiles = files
            .Where(path => Path.GetFileName(path).Equals("material-bindings.json", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (skeletalMaterialBindingFiles.Length > MaximumSkeletalMaterialBindings)
            throw new InvalidDataException($"Package exceeds the {MaximumSkeletalMaterialBindings} skeletal material-binding sidecar limit.");

        foreach (string bindingPath in skeletalMaterialBindingFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativeBinding = Relative(root, bindingPath);
            try
            {
                var bindingInfo = new FileInfo(bindingPath);
                if (bindingInfo.Length is <= 0 or > 16L * 1024 * 1024)
                    throw new InvalidDataException("Skeletal material-binding sidecar is outside the 16-MiB limit.");
                using JsonDocument bindingJson = JsonDocument.Parse(File.ReadAllBytes(bindingPath),
                    new JsonDocumentOptions { MaxDepth = 32 });
                JsonElement bindingRoot = bindingJson.RootElement;
                bool hasBindingSchema =
                    bindingRoot.TryGetProperty("schema", out JsonElement bindingSchema) ||
                    bindingRoot.TryGetProperty("Schema", out bindingSchema);
                if (hasBindingSchema &&
                    bindingSchema.ValueKind == JsonValueKind.String &&
                    string.Equals(bindingSchema.GetString(),
                        "PortingStudio.Xbox360MaterialBindings.v1", StringComparison.Ordinal))
                    continue;
                if (!hasBindingSchema || bindingSchema.ValueKind != JsonValueKind.String ||
                    !string.Equals(bindingSchema.GetString(),
                        SkeletalMaterialBindingFileService.CurrentSchema, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        "material-bindings.json has an unsupported or missing schema; expected a skeletal sidecar or a recognized Xbox 360 shader-binding manifest.");
                string sourceHash = ReadRequiredManifestHash(bindingRoot, "sourceSha256");
                string sourceFileName = ReadRequiredManifestFileName(bindingRoot, "sourceFile");
                if (!bindingRoot.TryGetProperty("materialCount", out JsonElement materialCountValue) ||
                    !materialCountValue.TryGetInt32(out int materialCount) || materialCount is < 0 or > 16384 ||
                    !bindingRoot.TryGetProperty("materialManifest", out JsonElement materialManifestValue) ||
                    materialManifestValue.ValueKind != JsonValueKind.String ||
                    materialManifestValue.GetString() != "materials/materials.json")
                    throw new InvalidDataException("Skeletal material-binding sidecar has invalid material manifest metadata.");

                string materialManifestPath = Path.Combine(root, "materials", "materials.json");
                if (!File.Exists(materialManifestPath) || HasReparsePointInPath(materialManifestPath))
                    throw new InvalidDataException("Skeletal material-binding sidecar references a missing or unsafe materials/materials.json.");
                using JsonDocument materialJson = JsonDocument.Parse(File.ReadAllBytes(materialManifestPath),
                    new JsonDocumentOptions { MaxDepth = 32 });
                JsonElement materialRoot = materialJson.RootElement;
                if (materialRoot.ValueKind != JsonValueKind.Object ||
                    HasDuplicateProperties(materialRoot) ||
                    !materialRoot.TryGetProperty("schemaVersion", out JsonElement materialSchema) ||
                    !materialSchema.TryGetInt32(out int materialSchemaVersion) || materialSchemaVersion != 1 ||
                    !materialRoot.TryGetProperty("sourceFile", out JsonElement materialSourceFile) ||
                    materialSourceFile.ValueKind != JsonValueKind.String ||
                    !string.Equals(materialSourceFile.GetString(), sourceFileName, StringComparison.Ordinal) ||
                    !materialRoot.TryGetProperty("sourceSha256", out JsonElement materialHash) ||
                    materialHash.ValueKind != JsonValueKind.String ||
                    !string.Equals(materialHash.GetString(), sourceHash, StringComparison.OrdinalIgnoreCase) ||
                    !materialRoot.TryGetProperty("materialCount", out JsonElement extractedCount) ||
                    !extractedCount.TryGetInt32(out int extractedMaterialCount) ||
                    extractedMaterialCount != materialCount ||
                    !materialRoot.TryGetProperty("materials", out JsonElement materialArray) ||
                    materialArray.ValueKind != JsonValueKind.Array ||
                    materialArray.GetArrayLength() != materialCount)
                    throw new InvalidDataException("Skeletal material-binding and extracted material manifests do not identify the same GLB source/material set.");

                SkeletalMaterialBindingLoadResult bindingLoad =
                    new SkeletalMaterialBindingFileService().Load(
                        bindingPath, sourceHash, materialCount, cancellationToken);
                string bindingDirectory = Path.GetDirectoryName(bindingPath)!;
                string[] pairedSkeletalFiles = skeletalFiles
                    .Where(path => string.Equals(
                        Path.GetDirectoryName(path), bindingDirectory,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    .ToArray();
                if (pairedSkeletalFiles.Length != 1)
                    throw new InvalidDataException(
                        "Skeletal material-binding sidecar must have exactly one sibling skeletal interchange.");
                SkeletalInterchangeLoadResult skeletalLoad =
                    new SkeletalInterchangeFileService().Load(
                        pairedSkeletalFiles[0], cancellationToken);
                GlbSkeletalPrimitiveMaterialBinding lastBinding = bindingLoad.Bindings[^1];
                long boundVertexEnd = checked((long)lastBinding.VertexStart + lastBinding.VertexCount);
                long boundIndexEnd = checked((long)lastBinding.IndexStart + lastBinding.IndexCount);
                if (boundVertexEnd != skeletalLoad.Document.Mesh.Positions.Count ||
                    boundIndexEnd != skeletalLoad.Document.Mesh.TriangleIndices.Count)
                    throw new InvalidDataException(
                        "Skeletal material-binding primitive ranges do not cover the complete sibling skeletal interchange geometry.");
                skeletalMaterialBindingsChecked++;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or InvalidOperationException or JsonException or OverflowException)
            {
                AddIssue($"{relativeBinding}: skeletal material-binding validation failed: {ex.Message}");
            }
        }

        foreach (string objPath in objFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var libraries = new HashSet<string>(PathComparer());
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            usedMaterials[objPath] = used;

            foreach (string line in ReadBoundedLines(objPath, cancellationToken, AddIssue))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryTokenize(line, out List<string> tokens, out string? tokenError))
                {
                    if (tokenError != null) AddIssue($"{Relative(root, objPath)}: {tokenError}");
                    continue;
                }
                if (tokens.Count == 0) continue;
                if (tokens[0].Equals("mtllib", StringComparison.OrdinalIgnoreCase))
                {
                    if (tokens.Count < 2)
                    {
                        AddIssue($"{Relative(root, objPath)}: empty mtllib declaration.");
                        continue;
                    }
                    foreach (string name in tokens.Skip(1))
                    {
                        CountReference();
                        if (!TryResolve(root, Path.GetDirectoryName(objPath)!, name, out string resolved, out string reason))
                        {
                            AddIssue($"{Relative(root, objPath)}: unsafe material-library reference '{name}' ({reason}).");
                            continue;
                        }
                        if (!File.Exists(resolved))
                        {
                            AddIssue($"{Relative(root, objPath)}: missing material library '{name}'.");
                            continue;
                        }
                        if (!Path.GetExtension(resolved).Equals(".mtl", StringComparison.OrdinalIgnoreCase))
                            AddIssue($"{Relative(root, objPath)}: material library '{name}' does not have an .mtl extension.");
                        else
                        {
                            libraries.Add(resolved);
                            string objRelative = Relative(root, objPath).Replace('\\', '/');
                            string libraryRelative = Relative(root, resolved).Replace('\\', '/');
                            if (materialLibraryReferenceKeys.Add(objRelative + "\0" + libraryRelative))
                                materialLibraryReferences.Add(new(objRelative, libraryRelative));
                        }
                    }
                }
                else if (tokens[0].Equals("usemtl", StringComparison.OrdinalIgnoreCase))
                {
                    if (tokens.Count < 2) AddIssue($"{Relative(root, objPath)}: empty usemtl declaration.");
                    else used.Add(string.Join(" ", tokens.Skip(1)));
                }
            }

            librariesByObj[objPath] = libraries;
            if (used.Count > 0 && libraries.Count == 0)
                AddIssue($"{Relative(root, objPath)}: uses materials but references no material library.");
        }

        var materialNamesByLibrary = new Dictionary<string, HashSet<string>>(PathComparer());
        foreach (string materialPath in materialFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in ReadBoundedLines(materialPath, cancellationToken, AddIssue))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryTokenize(line, out List<string> tokens, out string? tokenError))
                {
                    if (tokenError != null) AddIssue($"{Relative(root, materialPath)}: {tokenError}");
                    continue;
                }
                if (tokens.Count == 0) continue;
                string command = tokens[0];
                if (command.Equals("newmtl", StringComparison.OrdinalIgnoreCase))
                {
                    if (tokens.Count < 2) AddIssue($"{Relative(root, materialPath)}: empty newmtl declaration.");
                    else
                    {
                        string materialName = string.Join(" ", tokens.Skip(1));
                        if (!names.Add(materialName))
                            AddIssue($"{Relative(root, materialPath)}: material '{materialName}' is declared more than once in the same MTL library.");
                    }
                    continue;
                }

                if (!IsTextureMapCommand(command)) continue;
                CountReference();
                if (!TryGetMapFilename(tokens, out string? textureName))
                {
                    AddIssue($"{Relative(root, materialPath)}: malformed or empty texture-map declaration '{command}'.");
                    continue;
                }
                if (!TryResolve(root, Path.GetDirectoryName(materialPath)!, textureName!, out string texturePath, out string reason))
                {
                    AddIssue($"{Relative(root, materialPath)}: unsafe texture reference '{textureName}' ({reason}).");
                    continue;
                }
                if (!File.Exists(texturePath))
                    AddIssue($"{Relative(root, materialPath)}: missing texture '{textureName}'.");
            }
            materialNamesByLibrary[materialPath] = names;
        }

        foreach (var pair in usedMaterials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (librariesByObj.TryGetValue(pair.Key, out HashSet<string>? libraries))
            {
                foreach (string library in libraries)
                    if (materialNamesByLibrary.TryGetValue(library, out HashSet<string>? names))
                        available.UnionWith(names);
            }
            foreach (string name in pair.Value)
                if (!available.Contains(name))
                    AddIssue($"{Relative(root, pair.Key)}: material '{name}' is not defined by its referenced MTL libraries.");
        }

        if (omittedIssues > 0)
            issues.Add($"Additional semantic issues omitted: {omittedIssues:N0}.");
        return new PreparedPackageSemanticValidationResult(
            objFiles.Length, materialFiles.Length, references, issues, skeletalChecked, palettesChecked,
            skinnedStreamPackagesChecked, skeletalMaterialBindingsChecked,
            materialLibraryReferences
                .OrderBy(reference => reference.ObjRelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(reference => reference.MaterialLibraryRelativePath, StringComparer.OrdinalIgnoreCase)
                .ToArray());
    }

    private static string SkeletalPairKey(string root, string path, string suffix)
    {
        string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        string fileName = Path.GetFileName(relative);
        string stem = fileName[..^suffix.Length];
        string directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? string.Empty;
        return directory.Length == 0 ? stem : directory + "/" + stem;
    }

    private static bool HasDuplicateProperties(JsonElement value)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!names.Add(property.Name)) return true;
        return false;
    }

    private static string ReadRequiredManifestFileName(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Skinned stream manifest is missing {propertyName}.");
        string name = value.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) ||
            !string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal) ||
            name.Contains(':') || name.Contains('\\') || name.Contains('/') || name.Contains('\0'))
            throw new InvalidDataException($"Skinned stream manifest contains an unsafe {propertyName} value.");
        return name;
    }

    private static string ReadRequiredManifestHash(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Skinned stream manifest is missing {propertyName}.");
        string hash = value.GetString() ?? string.Empty;
        if (hash.Length != 64 || hash.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException($"Skinned stream manifest contains an invalid {propertyName} value.");
        return hash;
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int bytesRead;
        while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, bytesRead);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static IEnumerable<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        int visited = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++visited > MaximumEntries)
                    throw new InvalidDataException($"Package exceeds the {MaximumEntries:N0}-entry semantic-validation limit.");
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"Package contains a symbolic link or reparse point: {entry}");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else yield return entry;
            }
        }
    }

    private static IEnumerable<string> ReadBoundedLines(
        string path, CancellationToken cancellationToken, Action<string> issue)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumTextFileBytes)
        {
            issue($"{Path.GetFileName(path)} exceeds the {MaximumTextFileBytes / (1024 * 1024)} MB semantic-validation limit.");
            yield break;
        }
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        int lineCount = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++lineCount > MaximumLines)
            {
                issue($"{Path.GetFileName(path)} exceeds the {MaximumLines:N0}-line semantic-validation limit.");
                yield break;
            }
            if (line.Length > MaximumLineLength)
            {
                issue($"{Path.GetFileName(path)} contains a line longer than {MaximumLineLength:N0} characters.");
                continue;
            }
            yield return line;
        }
    }

    private static bool TryTokenize(string raw, out List<string> tokens, out string? error)
    {
        tokens = [];
        error = null;
        bool quoted = false;
        var current = new System.Text.StringBuilder();
        foreach (char ch in raw)
        {
            if (ch == '"') { quoted = !quoted; continue; }
            if (ch == '#' && !quoted) break;
            if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (quoted) { error = "unterminated quoted path or token"; return false; }
        if (current.Length > 0) tokens.Add(current.ToString());
        return true;
    }

    private static bool IsTextureMapCommand(string command) =>
        command.StartsWith("map_", StringComparison.OrdinalIgnoreCase) ||
        command.Equals("bump", StringComparison.OrdinalIgnoreCase) ||
        command.Equals("map_bump", StringComparison.OrdinalIgnoreCase) ||
        command.Equals("norm", StringComparison.OrdinalIgnoreCase) ||
        command.Equals("disp", StringComparison.OrdinalIgnoreCase) ||
        command.Equals("decal", StringComparison.OrdinalIgnoreCase) ||
        command.Equals("refl", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetMapFilename(IReadOnlyList<string> tokens, out string? filename)
    {
        filename = null;
        int index = 1;
        while (index < tokens.Count && tokens[index].StartsWith("-", StringComparison.Ordinal))
        {
            string option = tokens[index++].ToLowerInvariant();
            if (option is "-o" or "-s" or "-t")
            {
                int consumed = 0;
                while (index < tokens.Count && consumed < 3 &&
                       double.TryParse(tokens[index], System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out double value) &&
                       double.IsFinite(value))
                { index++; consumed++; }
                if (consumed == 0) return false;
            }
            else
            {
                int count = option == "-mm" ? 2 : 1;
                if (index + count > tokens.Count) return false;
                for (int i = 0; i < count; i++)
                {
                    string argument = tokens[index];
                    bool numeric = double.TryParse(argument,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double numericValue) && double.IsFinite(numericValue);
                    if (argument.StartsWith("-", StringComparison.Ordinal) &&
                        !((option is "-mm" or "-bm") && numeric))
                        return false;
                    index++;
                }
            }
        }
        if (index >= tokens.Count) return false;
        filename = string.Join(" ", tokens.Skip(index));
        return !string.IsNullOrWhiteSpace(filename);
    }

    private static bool TryResolve(
        string root, string baseDirectory, string reference,
        out string resolved, out string reason)
    {
        resolved = string.Empty;
        reason = "path is rooted or invalid";
        if (string.IsNullOrWhiteSpace(reference) || Path.IsPathRooted(reference) ||
            reference.Contains(':') || reference.Contains('\0'))
            return false;
        try
        {
            string portable = reference.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            string candidate = Path.GetFullPath(Path.Combine(baseDirectory, portable));
            if (!IsWithin(root, candidate)) { reason = "path escapes the package root"; return false; }
            if (HasReparsePointInPath(candidate)) { reason = "path traverses a symbolic link or reparse point"; return false; }
            resolved = candidate;
            reason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        { reason = ex.Message; return false; }
    }

    private static bool HasReparsePointInPath(string path)
    {
        string full = Path.GetFullPath(path);
        string? volume = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(volume)) return true;
        string current = volume;
        foreach (string segment in full[volume.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
        }
        return false;
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string Relative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    private static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
