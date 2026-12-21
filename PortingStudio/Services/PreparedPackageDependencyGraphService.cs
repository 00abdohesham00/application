using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record PreparedPackageDependencyNode(
    string RelativePath,
    string Kind,
    long SizeBytes,
    string? Sha256 = null);

public sealed record PreparedPackageDependencyEdge(
    string SourcePath,
    string Relationship,
    string Reference,
    string? ResolvedTargetPath,
    bool Resolved);

public sealed record PreparedPackageDependencyGraph(
    string Schema,
    DateTimeOffset GeneratedUtc,
    string PackageRootName,
    bool IsDependencyClosed,
    int UnresolvedReferenceCount,
    IReadOnlyList<PreparedPackageDependencyNode> Nodes,
    IReadOnlyList<PreparedPackageDependencyEdge> Edges,
    IReadOnlyList<string> Warnings,
    string? MaterialShaderPlanRelativePath = null,
    int MaterialsPlanned = 0,
    int MaterialsRequiringManualReview = 0,
    string? MaterialShaderPlanSha256 = null);

public sealed record PreparedPackageDependencyGraphResult(
    string OutputPath,
    int FilesInventoried,
    int ModelsAnalyzed,
    int MaterialLibrariesAnalyzed,
    int EdgesAnalyzed,
    int UnresolvedReferences,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Builds a read-only semantic dependency graph for prepared asset packages.
/// It validates OBJ-to-MTL and MTL-to-texture references against the final package
/// tree and paired skeletal intermediates; it does not certify target-console compatibility.
/// </summary>
public sealed class PreparedPackageDependencyGraphService
{
    private const int MaximumPackageFiles = 100_000;
    private const int MaximumModels = 256;
    private const int MaximumMaterialLibraries = 256;
    private const long MaximumPackageBytes = 4L * 1024 * 1024 * 1024;
    private const long MaximumObjBytes = 512L * 1024 * 1024;
    private const int MaximumObjLines = 4_000_000;
    private const int MaximumObjLineLength = 8 * 1024 * 1024;
    private const int MaximumReferencesPerObj = 256;
    private const int MaximumWarnings = 10_000;
    private const int MaximumEdges = 1_000_000;

    public PreparedPackageDependencyGraphResult AnalyzeAndWrite(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        List<string> files = EnumerateFilesSafely(root, cancellationToken);
        if (files.Count > MaximumPackageFiles)
            throw new InvalidDataException($"Prepared package exceeds the {MaximumPackageFiles:N0}-file dependency-analysis limit.");

        long totalBytes = 0;
        var nodes = new List<PreparedPackageDependencyNode>(files.Count);
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = ToRelative(root, file);
            string extension = Path.GetExtension(file).ToLowerInvariant();
            long size;
            string sha256;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1024 * 1024, FileOptions.SequentialScan))
            {
                size = stream.Length;
                totalBytes = checked(totalBytes + size);
                if (totalBytes > MaximumPackageBytes)
                    throw new InvalidDataException("Prepared package exceeds the 4 GiB dependency-analysis limit.");
                sha256 = ComputeSha256(stream, cancellationToken);
            }
            nodes.Add(new(relative, extension.Length > 0 ? extension[1..] : "file", size, sha256));
        }

        var objFileList = new List<string>();
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetExtension(file).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                objFileList.Add(file);
        }
        objFileList.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(
            ToRelative(root, left), ToRelative(root, right)));
        string[] objFiles = objFileList.ToArray();
        if (objFiles.Length > MaximumModels)
            throw new InvalidDataException($"Prepared package contains more than {MaximumModels} OBJ models.");

        var edges = new List<PreparedPackageDependencyEdge>();
        var warnings = new List<string>();
        var materialLibraries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int unresolved = 0;

        foreach (string objPath in objFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativeObj = ToRelative(root, objPath);
            if (new FileInfo(objPath).Length > MaximumObjBytes)
                throw new InvalidDataException($"OBJ exceeds the 512 MiB dependency-analysis limit: {relativeObj}");

            int lineNumber = 0;
            int references = 0;
            foreach (string raw in File.ReadLines(objPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                if (lineNumber > MaximumObjLines)
                    throw new InvalidDataException($"OBJ exceeds the {MaximumObjLines:N0}-line dependency-analysis limit: {relativeObj}");
                if (raw.Length > MaximumObjLineLength)
                    throw new InvalidDataException($"OBJ line {lineNumber} exceeds the dependency-analysis line limit: {relativeObj}");

                if (!TryTokenizeObjLine(raw, out string[] tokens))
                {
                    if (ContainsDirective(raw, "mtllib"))
                    {
                        unresolved++;
                        AddWarning(warnings, $"{relativeObj}:{lineNumber}: malformed quoted mtllib reference could not be analyzed.");
                    }
                    continue;
                }
                if (tokens.Length == 0 ||
                    !tokens[0].Equals("mtllib", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (tokens.Length < 2)
                {
                    unresolved++;
                    AddWarning(warnings, $"{relativeObj}:{lineNumber}: mtllib declaration has no library path.");
                    continue;
                }

                foreach (string reference in tokens.Skip(1))
                {
                    if (++references > MaximumReferencesPerObj)
                        throw new InvalidDataException($"OBJ exceeds the {MaximumReferencesPerObj} material-reference limit: {relativeObj}");

                    if (TryResolve(root, Path.GetDirectoryName(objPath)!, reference,
                        out string resolvedPath, out string reason))
                    {
                        string relativeMtl = ToRelative(root, resolvedPath);
                        AddEdge(edges, new(relativeObj, "mtllib", reference, relativeMtl, true));
                        materialLibraries.TryAdd(relativeMtl, resolvedPath);
                    }
                    else
                    {
                        unresolved++;
                        AddEdge(edges, new(relativeObj, "mtllib", reference, null, false));
                        AddWarning(warnings, $"{relativeObj}:{lineNumber}: material library '{reference}' is unresolved: {reason}");
                    }
                }
            }
        }

        if (materialLibraries.Count > MaximumMaterialLibraries)
            throw new InvalidDataException($"Prepared package references more than {MaximumMaterialLibraries} material libraries.");

        var materialInspector = new MtlMaterialConversionService();
        var shaderPlanningMaterials = new List<ConvertedMaterialDescription>();
        foreach (var entry in materialLibraries.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            MaterialConversionResult material = materialInspector.Inspect(entry.Value, root, cancellationToken);
            foreach (string warning in material.Warnings)
                AddWarning(warnings, $"{entry.Key}: {warning}");

            IReadOnlyList<ConvertedMaterialDescription> descriptions =
                material.MaterialDescriptions ?? Array.Empty<ConvertedMaterialDescription>();
            shaderPlanningMaterials.AddRange(descriptions);

            foreach (MaterialTextureReference texture in
                descriptions.SelectMany(description => description.Textures))
            {
                if (texture.Exists && !string.IsNullOrWhiteSpace(texture.ResolvedPath))
                {
                    string relativeTexture = ToRelative(root, texture.ResolvedPath);
                    AddEdge(edges, new(entry.Key, texture.Property, texture.RelativePath, relativeTexture, true));
                }
                else
                {
                    unresolved++;
                    AddEdge(edges, new(entry.Key, texture.Property, texture.RelativePath, null, false));
                    AddWarning(warnings, $"{entry.Key}: texture reference '{texture.RelativePath}' ({texture.Property}) is missing or was rejected.");
                }
            }
        }

        AddGlbMaterialDependencies(root, edges, warnings, ref unresolved, cancellationToken);
        AddSkeletalDependencies(root, files, edges, warnings, ref unresolved, cancellationToken);
        AddTtGamesTextureSheetCropDependencies(root, files, edges, warnings, ref unresolved, cancellationToken);

        string outputDirectory = Path.Combine(root, "Xbox360-Preparation", "Dependencies");
        string outputPath = Path.Combine(outputDirectory, "dependency-graph.json");
        string shaderPlanPath = Path.Combine(outputDirectory, "material-shader-translation-plan.json");
        if (File.Exists(outputPath) || Directory.Exists(outputPath) ||
            File.Exists(shaderPlanPath) || Directory.Exists(shaderPlanPath))
            throw new IOException("Dependency and material-plan outputs already exist; use a fresh prepared package.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Dependency graph output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Dependency graph output directory");

        MaterialShaderTranslationPlanResult shaderPlan =
            new MaterialShaderTranslationPlanner().CreateAndWrite(
                shaderPlanningMaterials, shaderPlanPath, cancellationToken, root);
        AddWarning(warnings,
            $"Material shader translation plan written to {Path.GetRelativePath(root, shaderPlan.OutputPath).Replace('\\', '/')} for {shaderPlan.Plan.MaterialsPlanned:N0} materials; this is planning metadata, not native shader bytecode.");

        var graph = new PreparedPackageDependencyGraph(
            "PortingStudio.PreparedPackageDependencyGraph.v2",
            DateTimeOffset.UtcNow,
            new DirectoryInfo(root).Name,
            unresolved == 0,
            unresolved,
            nodes,
            edges,
            warnings,
            Path.GetRelativePath(root, shaderPlan.OutputPath).Replace('\\', '/'),
            shaderPlan.Plan.MaterialsPlanned,
            shaderPlan.Plan.MaterialsRequiringManualReview,
            HashFile(shaderPlan.OutputPath, cancellationToken));

        string temporaryPath = outputPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, graph, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, outputPath, overwrite: false);
        }
        catch
        {
            try { if (File.Exists(shaderPlan.OutputPath)) File.Delete(shaderPlan.OutputPath); } catch { }
            throw;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }

        return new(outputPath, nodes.Count, objFiles.Length, materialLibraries.Count,
            edges.Count, unresolved, warnings);
    }

    private static void AddGlbMaterialDependencies(
        string root,
        List<PreparedPackageDependencyEdge> edges,
        List<string> warnings,
        ref int unresolved,
        CancellationToken cancellationToken)
    {
        string manifestPath = Path.Combine(root, "materials", "materials.json");
        if (!File.Exists(manifestPath)) return;
        const string relativeManifest = "materials/materials.json";
        try
        {
            FileSystemPathSafety.RejectReparsePoints(manifestPath, "GLB material dependency manifest");
            var manifestInfo = new FileInfo(manifestPath);
            if (manifestInfo.Length is <= 0 or > 64L * 1024 * 1024)
                throw new InvalidDataException("GLB material manifest is outside the 64-MiB dependency-analysis limit.");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifestPath),
                new JsonDocumentOptions { MaxDepth = 48 });
            JsonElement manifest = document.RootElement;
            if (manifest.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("GLB material manifest root must be an object.");
            if (HasDuplicateProperties(manifest))
                throw new InvalidDataException("GLB material manifest contains duplicate or case-variant properties.");
            if (!manifest.TryGetProperty("schemaVersion", out JsonElement schema) ||
                !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1 ||
                !manifest.TryGetProperty("sourceFile", out JsonElement sourceFile) ||
                sourceFile.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(sourceFile.GetString()) ||
                !string.Equals(sourceFile.GetString(), Path.GetFileName(sourceFile.GetString()), StringComparison.Ordinal) ||
                !manifest.TryGetProperty("sourceSha256", out JsonElement sourceHash) ||
                sourceHash.ValueKind != JsonValueKind.String ||
                sourceHash.GetString() is not string sourceHashText ||
                sourceHashText.Length != 64 ||
                sourceHashText.Any(character => !Uri.IsHexDigit(character)) ||
                !manifest.TryGetProperty("materialCount", out JsonElement countElement) ||
                !countElement.TryGetInt32(out int materialCount) || materialCount is < 0 or > 16384 ||
                !manifest.TryGetProperty("materials", out JsonElement materials) ||
                materials.ValueKind != JsonValueKind.Array || materials.GetArrayLength() != materialCount ||
                !manifest.TryGetProperty("images", out JsonElement images) ||
                images.ValueKind != JsonValueKind.Array || images.GetArrayLength() > 4096)
                throw new InvalidDataException("GLB material manifest schema, source identity, material count or image inventory is invalid.");

            var imageInventory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var verifiedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalImageBytes = 0;
            string materialDirectory = Path.GetDirectoryName(manifestPath)!;
            foreach (JsonElement image in images.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (image.ValueKind != JsonValueKind.Object || HasDuplicateProperties(image) ||
                    (!image.TryGetProperty("fileName", out JsonElement fileElement) &&
                     !image.TryGetProperty("FileName", out fileElement)) ||
                    fileElement.ValueKind != JsonValueKind.String ||
                    (!image.TryGetProperty("byteLength", out JsonElement lengthElement) &&
                     !image.TryGetProperty("ByteLength", out lengthElement)) ||
                    !lengthElement.TryGetInt32(out int byteLength) || byteLength is <= 0 or > 64 * 1024 * 1024 ||
                    (!image.TryGetProperty("sha256", out JsonElement hashElement) &&
                     !image.TryGetProperty("Sha256", out hashElement)) ||
                    hashElement.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("GLB material image inventory entry is malformed.");
                string fileName = fileElement.GetString() ?? string.Empty;
                string expectedHash = hashElement.GetString() ?? string.Empty;
                totalImageBytes = checked(totalImageBytes + byteLength);
                if (totalImageBytes > 512L * 1024 * 1024)
                    throw new InvalidDataException("GLB material image inventory exceeds the 512-MiB aggregate payload limit.");
                if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName) ||
                    !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal) ||
                    fileName.Contains(':') || fileName.Contains('/') || fileName.Contains('\\') ||
                    expectedHash.Length != 64 || expectedHash.Any(c => !Uri.IsHexDigit(c)) ||
                    !imageInventory.TryAdd(fileName, expectedHash))
                    throw new InvalidDataException("GLB material image inventory contains an unsafe, duplicate or invalid file reference.");

                string imagePath = Path.Combine(materialDirectory, fileName);
                if (!File.Exists(imagePath))
                {
                    unresolved++;
                    AddEdge(edges, new(relativeManifest, "image-payload", fileName, null, false));
                    AddWarning(warnings, $"{relativeManifest}: extracted image '{fileName}' is missing.");
                    continue;
                }
                FileSystemPathSafety.RejectReparsePoints(imagePath, "GLB extracted image dependency");
                var imageInfo = new FileInfo(imagePath);
                if (imageInfo.Length != byteLength ||
                    !string.Equals(HashFile(imagePath, cancellationToken), expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    unresolved++;
                    AddEdge(edges, new(relativeManifest, "image-payload", fileName, null, false));
                    AddWarning(warnings, $"{relativeManifest}: extracted image '{fileName}' does not match its declared size/hash.");
                    continue;
                }
                verifiedImages.Add(fileName);
                AddEdge(edges, new(relativeManifest, "image-payload", fileName,
                    ToRelative(root, imagePath), true));
            }

            for (int materialIndex = 0; materialIndex < materials.GetArrayLength(); materialIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonElement material = materials[materialIndex];
                if (material.ValueKind != JsonValueKind.Object || HasDuplicateProperties(material))
                    throw new InvalidDataException($"GLB material {materialIndex} must be an unambiguous JSON object.");
                if (!material.TryGetProperty("textures", out JsonElement textures)) continue;
                if (textures.ValueKind != JsonValueKind.Object || HasDuplicateProperties(textures))
                    throw new InvalidDataException($"GLB material {materialIndex} texture slots must be an unambiguous object.");
                foreach (JsonProperty slot in textures.EnumerateObject())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (slot.Value.ValueKind != JsonValueKind.Object || HasDuplicateProperties(slot.Value) ||
                        !slot.Value.TryGetProperty("file", out JsonElement fileElement) ||
                        fileElement.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException($"GLB material {materialIndex} texture slot '{slot.Name}' has no extracted image file.");
                    string fileName = fileElement.GetString() ?? string.Empty;
                    if (!imageInventory.ContainsKey(fileName) || !verifiedImages.Contains(fileName))
                    {
                        unresolved++;
                        AddEdge(edges, new(relativeManifest, "texture-slot:" + slot.Name,
                            fileName, null, false));
                        AddWarning(warnings, $"{relativeManifest}: material {materialIndex} texture slot '{slot.Name}' references an image that is absent from the inventory or failed payload verification.");
                        continue;
                    }
                    string imagePath = Path.Combine(materialDirectory, fileName);
                    bool exists = File.Exists(imagePath);
                    AddEdge(edges, new(relativeManifest, "texture-slot:" + slot.Name,
                        fileName, exists ? ToRelative(root, imagePath) : null, exists));
                    if (!exists)
                    {
                        unresolved++;
                        AddWarning(warnings, $"{relativeManifest}: material {materialIndex} texture slot '{slot.Name}' references missing image '{fileName}'.");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or JsonException or OverflowException)
        {
            unresolved++;
            AddWarning(warnings, $"{relativeManifest}: GLB material/image dependency validation failed: {ex.Message}");
        }
    }

    private static void AddTtGamesTextureSheetCropDependencies(
        string root,
        IReadOnlyList<string> packageFiles,
        List<PreparedPackageDependencyEdge> edges,
        List<string> warnings,
        ref int unresolved,
        CancellationToken cancellationToken)
    {
        const string manifestName = "crops-manifest.json";
        const long maximumManifestBytes = 64L * 1024 * 1024;
        string[] manifests = packageFiles
            .Where(path => Path.GetFileName(path).Equals(manifestName, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        foreach (string manifestPath in manifests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativeManifest = ToRelative(root, manifestPath);
            try
            {
                FileSystemPathSafety.RejectReparsePoints(manifestPath, "TSH crop manifest");
                var manifestInfo = new FileInfo(manifestPath);
                if (manifestInfo.Length is <= 0 or > maximumManifestBytes)
                    throw new InvalidDataException("TSH crop manifest is outside the 64-MiB validation limit.");

                using JsonDocument document = JsonDocument.Parse(
                    File.ReadAllBytes(manifestPath), new JsonDocumentOptions { MaxDepth = 32 });
                JsonElement manifest = document.RootElement;
                if (manifest.ValueKind != JsonValueKind.Object || HasDuplicateProperties(manifest) ||
                    !manifest.TryGetProperty("schemaVersion", out JsonElement schema) ||
                    !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1 ||
                    !manifest.TryGetProperty("format", out JsonElement format) ||
                    format.ValueKind != JsonValueKind.String ||
                    format.GetString() != "tt-games-tsh-crop-png-extraction" ||
                    !manifest.TryGetProperty("atlasFile", out JsonElement atlasNameElement) ||
                    atlasNameElement.ValueKind != JsonValueKind.String ||
                    !manifest.TryGetProperty("atlasSha256", out JsonElement atlasHashElement) ||
                    atlasHashElement.ValueKind != JsonValueKind.String ||
                    !manifest.TryGetProperty("cropsWritten", out JsonElement cropCountElement) ||
                    !cropCountElement.TryGetInt32(out int declaredCropCount) ||
                    !manifest.TryGetProperty("totalBytesWritten", out JsonElement totalBytesElement) ||
                    !totalBytesElement.TryGetInt64(out long declaredTotalBytes) || declaredTotalBytes <= 0 ||
                    !manifest.TryGetProperty("totalPixelsWritten", out JsonElement totalPixelsElement) ||
                    !totalPixelsElement.TryGetInt64(out long declaredTotalPixels) || declaredTotalPixels <= 0 ||
                    !manifest.TryGetProperty("crops", out JsonElement crops) ||
                    crops.ValueKind != JsonValueKind.Array || crops.GetArrayLength() is < 1 or > TtGamesTextureSheetCropExtractionService.MaximumCropEntries ||
                    declaredCropCount != crops.GetArrayLength())
                    throw new InvalidDataException("TSH crop manifest schema or required fields are invalid.");

                string atlasName = atlasNameElement.GetString() ?? string.Empty;
                string atlasHash = atlasHashElement.GetString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(atlasName) || Path.IsPathRooted(atlasName) ||
                    !string.Equals(atlasName, Path.GetFileName(atlasName), StringComparison.Ordinal) ||
                    atlasName.Contains(':') || atlasName.Contains('/') || atlasName.Contains('\\') ||
                    atlasHash.Length != 64 || atlasHash.Any(character => !Uri.IsHexDigit(character)))
                    throw new InvalidDataException("TSH crop manifest atlas identity is unsafe or malformed.");

                string manifestDirectory = Path.GetDirectoryName(manifestPath)!;
                if (TryResolve(root, manifestDirectory, atlasName, out string atlasPath, out string atlasReason) &&
                    string.Equals(HashFile(atlasPath, cancellationToken), atlasHash, StringComparison.OrdinalIgnoreCase))
                {
                    AddEdge(edges, new(relativeManifest, "tsh-atlas", atlasName, ToRelative(root, atlasPath), true));
                }
                else
                {
                    unresolved++;
                    AddEdge(edges, new(relativeManifest, "tsh-atlas", atlasName, null, false));
                    AddWarning(warnings, $"{relativeManifest}: TSH atlas '{atlasName}' is missing or its SHA-256 does not match: {atlasReason}");
                }

                var entryIndices = new HashSet<int>();
                long verifiedTotalBytes = 0;
                long verifiedTotalPixels = 0;
                foreach (JsonElement crop in crops.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (crop.ValueKind != JsonValueKind.Object || HasDuplicateProperties(crop) ||
                        !crop.TryGetProperty("EntryIndex", out JsonElement indexElement) ||
                        !indexElement.TryGetInt32(out int entryIndex) || entryIndex < 0 || !entryIndices.Add(entryIndex) ||
                        !crop.TryGetProperty("FileName", out JsonElement fileElement) || fileElement.ValueKind != JsonValueKind.String ||
                        !crop.TryGetProperty("FileBytes", out JsonElement bytesElement) || !bytesElement.TryGetInt64(out long fileBytes) || fileBytes <= 0 ||
                        !crop.TryGetProperty("Width", out JsonElement widthElement) || !widthElement.TryGetInt32(out int cropWidth) || cropWidth is < 1 or > 8192 ||
                        !crop.TryGetProperty("Height", out JsonElement heightElement) || !heightElement.TryGetInt32(out int cropHeight) || cropHeight is < 1 or > 8192 ||
                        !crop.TryGetProperty("Sha256", out JsonElement hashElement) || hashElement.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException("TSH crop manifest contains a malformed or duplicate crop entry.");

                    verifiedTotalBytes = checked(verifiedTotalBytes + fileBytes);
                    verifiedTotalPixels = checked(verifiedTotalPixels + (long)cropWidth * cropHeight);
                    string fileName = fileElement.GetString() ?? string.Empty;
                    string expectedHash = hashElement.GetString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName) ||
                        !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal) ||
                        fileName.Contains(':') || fileName.Contains('/') || fileName.Contains('\\') ||
                        expectedHash.Length != 64 || expectedHash.Any(character => !Uri.IsHexDigit(character)))
                        throw new InvalidDataException($"TSH crop entry {entryIndex} contains an unsafe filename or invalid SHA-256.");

                    if (TryResolve(root, manifestDirectory, fileName, out string cropPath, out string cropReason) &&
                        new FileInfo(cropPath).Length == fileBytes &&
                        string.Equals(HashFile(cropPath, cancellationToken), expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        AddEdge(edges, new(relativeManifest, "tsh-crop-png", fileName, ToRelative(root, cropPath), true));
                    }
                    else
                    {
                        unresolved++;
                        AddEdge(edges, new(relativeManifest, "tsh-crop-png", fileName, null, false));
                        AddWarning(warnings, $"{relativeManifest}: TSH crop PNG '{fileName}' is missing or failed size/hash verification: {cropReason}");
                    }
                }
                if (verifiedTotalBytes != declaredTotalBytes || verifiedTotalPixels != declaredTotalPixels)
                    throw new InvalidDataException("TSH crop manifest aggregate byte/pixel totals do not match its crop entries.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or InvalidOperationException or JsonException or OverflowException)
            {
                unresolved++;
                AddWarning(warnings, $"{relativeManifest}: TSH crop dependency validation failed: {ex.Message}");
            }
        }
    }

    private static bool HasDuplicateProperties(JsonElement value)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!names.Add(property.Name)) return true;
        return false;
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        int bytesRead;
        while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, bytesRead);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AddSkeletalDependencies(
        string root,
        IReadOnlyList<string> packageFiles,
        List<PreparedPackageDependencyEdge> edges,
        List<string> warnings,
        ref int unresolved,
        CancellationToken cancellationToken)
    {
        const string skeletalSuffix = ".psskel.json";
        string[] skeletalFiles = packageFiles
            .Where(path => path.EndsWith(skeletalSuffix, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        foreach (string skeletalPath in skeletalFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativeSkeleton = ToRelative(root, skeletalPath);
            string parent = Path.GetDirectoryName(skeletalPath)!;
            string materialBindingPath = Path.Combine(parent, "material-bindings.json");
            if (File.Exists(materialBindingPath))
            {
                string relativeBinding = ToRelative(root, materialBindingPath);
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(materialBindingPath, "Skeletal material-binding dependency");
                    var bindingInfo = new FileInfo(materialBindingPath);
                    if (bindingInfo.Length is <= 0 or > 16L * 1024 * 1024)
                        throw new InvalidDataException("Skeletal material-binding sidecar is outside the 16-MiB limit.");
                    using JsonDocument bindingDocument = JsonDocument.Parse(File.ReadAllBytes(materialBindingPath),
                        new JsonDocumentOptions { MaxDepth = 32 });
                    JsonElement bindingRoot = bindingDocument.RootElement;
                    if (!bindingRoot.TryGetProperty("sourceSha256", out JsonElement hashElement) ||
                        hashElement.ValueKind != JsonValueKind.String ||
                        !bindingRoot.TryGetProperty("materialCount", out JsonElement countElement) ||
                        !countElement.TryGetInt32(out int materialCount) || materialCount < 0 ||
                        !bindingRoot.TryGetProperty("materialManifest", out JsonElement manifestElement) ||
                        manifestElement.ValueKind != JsonValueKind.String ||
                        manifestElement.GetString() != "materials/materials.json")
                        throw new InvalidDataException("Skeletal material-binding sidecar has invalid source/material manifest metadata.");

                    string sourceHash = hashElement.GetString()!;
                    SkeletalMaterialBindingLoadResult bindingLoad =
                        new SkeletalMaterialBindingFileService().Load(
                            materialBindingPath, sourceHash, materialCount, cancellationToken);
                    SkeletalInterchangeLoadResult skeletalLoad =
                        new SkeletalInterchangeFileService().Load(skeletalPath, cancellationToken);
                    GlbSkeletalPrimitiveMaterialBinding lastBinding = bindingLoad.Bindings[^1];
                    long boundVertexEnd = checked((long)lastBinding.VertexStart + lastBinding.VertexCount);
                    long boundIndexEnd = checked((long)lastBinding.IndexStart + lastBinding.IndexCount);
                    if (boundVertexEnd != skeletalLoad.Document.Mesh.Positions.Count ||
                        boundIndexEnd != skeletalLoad.Document.Mesh.TriangleIndices.Count)
                        throw new InvalidDataException(
                            "Skeletal material-binding primitive ranges do not cover the complete sibling skeletal interchange geometry.");
                    string materialManifestPath = Path.Combine(root, "materials", "materials.json");
                    if (!File.Exists(materialManifestPath))
                        throw new InvalidDataException("Skeletal material-binding material manifest is missing.");
                    FileSystemPathSafety.RejectReparsePoints(materialManifestPath, "Skeletal material-binding material manifest");
                    var materialInfo = new FileInfo(materialManifestPath);
                    if (materialInfo.Length is <= 0 or > 16L * 1024 * 1024)
                        throw new InvalidDataException("Extracted material manifest is outside the 16-MiB dependency-analysis limit.");
                    using JsonDocument materialDocument = JsonDocument.Parse(File.ReadAllBytes(materialManifestPath),
                        new JsonDocumentOptions { MaxDepth = 32 });
                    JsonElement materialRoot = materialDocument.RootElement;
                    if (materialRoot.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("Skeletal material manifest root must be an object.");
                    if (HasDuplicateProperties(materialRoot))
                        throw new InvalidDataException("Skeletal material manifest contains duplicate or case-variant properties.");
                    if (!materialRoot.TryGetProperty("schemaVersion", out JsonElement schemaElement) ||
                        !schemaElement.TryGetInt32(out int manifestSchema) || manifestSchema != 1 ||
                        !materialRoot.TryGetProperty("sourceFile", out JsonElement manifestSourceFile) ||
                        manifestSourceFile.ValueKind != JsonValueKind.String ||
                        !string.Equals(manifestSourceFile.GetString(),
                            bindingLoad.Document.SourceFile, StringComparison.Ordinal) ||
                        !materialRoot.TryGetProperty("sourceSha256", out JsonElement materialHash) ||
                        materialHash.ValueKind != JsonValueKind.String ||
                        !string.Equals(materialHash.GetString(), sourceHash, StringComparison.OrdinalIgnoreCase) ||
                        !materialRoot.TryGetProperty("materialCount", out JsonElement extractedCount) ||
                        !extractedCount.TryGetInt32(out int extractedMaterialCount) ||
                        extractedMaterialCount != materialCount ||
                        !materialRoot.TryGetProperty("materials", out JsonElement materialArray) ||
                        materialArray.ValueKind != JsonValueKind.Array ||
                        materialArray.GetArrayLength() != materialCount)
                        throw new InvalidDataException("Material manifest schema/source/hash/count does not match the skeletal material-binding sidecar.");

                    AddEdge(edges, new(relativeSkeleton, "primitive-material-bindings",
                        Path.GetFileName(materialBindingPath), relativeBinding, true));
                    AddEdge(edges, new(relativeBinding, "material-manifest",
                        "materials/materials.json", ToRelative(root, materialManifestPath), true));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                    ArgumentException or InvalidOperationException or JsonException or OverflowException)
                {
                    unresolved++;
                    AddEdge(edges, new(relativeSkeleton, "primitive-material-bindings",
                        Path.GetFileName(materialBindingPath), null, false));
                    AddWarning(warnings, $"{relativeBinding}: skeletal material-binding dependency validation failed: {ex.Message}");
                }
            }

            string palettePath = skeletalPath[..^skeletalSuffix.Length] + ".pspalette.json";
            string relativePalette = ToRelative(root, palettePath);
            if (File.Exists(palettePath))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(palettePath, "Skeletal palette dependency");
                    SkeletalInterchangeLoadResult skeletalLoad =
                        new SkeletalInterchangeFileService().Load(skeletalPath, cancellationToken);
                    SkeletalPalettePartitionLoadResult paletteLoad =
                        new SkeletalPalettePartitionFileService().Load(
                            palettePath, skeletalLoad.Document.Mesh, cancellationToken);
                    AddEdge(edges, new(relativeSkeleton, "palette-partition",
                        Path.GetFileName(palettePath), relativePalette, true));
                    _ = paletteLoad;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                    ArgumentException or InvalidOperationException or JsonException or OverflowException)
                {
                    unresolved++;
                    AddEdge(edges, new(relativeSkeleton, "palette-partition",
                        Path.GetFileName(palettePath), null, false));
                    AddWarning(warnings, $"{relativeSkeleton}: paired skeletal palette sidecar failed source-consistency validation: {ex.Message}");
                }
            }
            else
            {
                unresolved++;
                AddEdge(edges, new(relativeSkeleton, "palette-partition",
                    Path.GetFileName(palettePath), null, false));
                AddWarning(warnings, $"{relativeSkeleton}: paired skeletal palette sidecar is missing.");
            }

            string[] streamManifestCandidates =
            [
                Path.Combine(parent, "SkinnedVertexStreams", Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName),
                Path.Combine(parent, "skinned-vertex-streams", Xbox360SkinnedVertexStreamPackageWriter.ManifestFileName)
            ];
            string? streamManifestPath = streamManifestCandidates.FirstOrDefault(File.Exists);
            if (streamManifestPath is null)
                continue;

            FileSystemPathSafety.RejectReparsePoints(streamManifestPath, "Skinned stream dependency manifest");
            string relativeStreamManifest = ToRelative(root, streamManifestPath);
            AddEdge(edges, new(relativeSkeleton, "skinned-vertex-streams",
                Path.GetFileName(Path.GetDirectoryName(streamManifestPath)!), relativeStreamManifest, true));

            string streamDirectory = Path.GetDirectoryName(streamManifestPath)!;
            Xbox360SkinnedVertexStreamVerification verification;
            try
            {
                verification = new Xbox360SkinnedVertexStreamPackageWriter()
                    .Verify(streamDirectory, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                unresolved++;
                AddWarning(warnings, $"{relativeStreamManifest}: skinned stream package could not be verified: {ex.Message}");
                continue;
            }

            if (!verification.IsValid)
            {
                unresolved++;
                AddWarning(warnings, $"{relativeStreamManifest}: skinned stream package verification failed: " +
                    string.Join("; ", verification.Issues.Take(8)));
                continue;
            }

            try
            {
                using var stream = new FileStream(streamManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > 64L * 1024 * 1024)
                    throw new InvalidDataException("Skinned stream manifest is outside the supported size limit.");
                using JsonDocument document = JsonDocument.Parse(stream);
                JsonElement batches = document.RootElement.GetProperty("batches");
                foreach (JsonElement batch in batches.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AddStreamPayloadDependency(root, streamDirectory, relativeStreamManifest,
                        batch, "vertexRelativePath", "vertex-payload", edges, warnings, ref unresolved);
                    AddStreamPayloadDependency(root, streamDirectory, relativeStreamManifest,
                        batch, "indexRelativePath", "index-payload", edges, warnings, ref unresolved);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                unresolved++;
                AddWarning(warnings, $"{relativeStreamManifest}: skinned stream payload references could not be read: {ex.Message}");
            }
        }
    }

    private static void AddStreamPayloadDependency(
        string root,
        string streamDirectory,
        string relativeManifest,
        JsonElement batch,
        string propertyName,
        string relationship,
        List<PreparedPackageDependencyEdge> edges,
        List<string> warnings,
        ref int unresolved)
    {
        if (!batch.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            unresolved++;
            AddEdge(edges, new(relativeManifest, relationship, propertyName, null, false));
            AddWarning(warnings, $"{relativeManifest}: batch is missing its {propertyName} reference.");
            return;
        }

        string reference = value.GetString()!;
        if (TryResolve(root, streamDirectory, reference, out string target, out string reason))
        {
            AddEdge(edges, new(relativeManifest, relationship, reference, ToRelative(root, target), true));
            return;
        }

        unresolved++;
        AddEdge(edges, new(relativeManifest, relationship, reference, null, false));
        AddWarning(warnings, $"{relativeManifest}: {relationship} '{reference}' is unresolved: {reason}");
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static List<string> EnumerateFilesSafely(string root, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Prepared package contains a symbolic link or reparse point: {entry}");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }
                if (files.Count >= MaximumPackageFiles)
                    throw new InvalidDataException($"Prepared package exceeds the {MaximumPackageFiles:N0}-file dependency-analysis limit.");
                files.Add(Path.GetFullPath(entry));
            }
        }
        return files.OrderBy(path => ToRelative(root, path), StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool TryResolve(
        string root,
        string baseDirectory,
        string reference,
        out string resolved,
        out string reason)
    {
        resolved = string.Empty;
        reason = "file does not exist";
        if (string.IsNullOrWhiteSpace(reference) || Path.IsPathRooted(reference))
        {
            reason = "empty or absolute paths are not allowed";
            return false;
        }

        try
        {
            string candidate = Path.GetFullPath(Path.Combine(baseDirectory, reference));
            if (!IsWithin(root, candidate))
            {
                reason = "path escapes the prepared package root";
                return false;
            }
            FileSystemPathSafety.RejectReparsePoints(candidate, "Package dependency");
            if (!File.Exists(candidate))
                return false;
            resolved = candidate;
            reason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static bool TryTokenizeObjLine(string raw, out string[] tokens)
    {
        var values = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool hasToken = false;

        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == '"' )
            {
                quoted = !quoted;
                hasToken = true;
                continue;
            }
            if (ch == '#' && !quoted)
                break;
            if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (hasToken)
                {
                    values.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            if (ch == '\\' && quoted && i + 1 < raw.Length && raw[i + 1] == '"')
            {
                current.Append('"');
                i++;
                hasToken = true;
                continue;
            }
            current.Append(ch);
            hasToken = true;
        }

        if (quoted)
        {
            tokens = Array.Empty<string>();
            return false;
        }
        if (hasToken)
            values.Add(current.ToString());
        tokens = values.ToArray();
        return true;
    }

    private static bool ContainsDirective(string raw, string directive)
    {
        string trimmed = raw.TrimStart();
        return trimmed.StartsWith(directive + " ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith(directive + "\t", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative == "." ||
            (!Path.IsPathRooted(relative) &&
             relative != ".." &&
             !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
             !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static string ToRelative(string root, string path)
        => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static void AddEdge(
        List<PreparedPackageDependencyEdge> edges,
        PreparedPackageDependencyEdge edge)
    {
        if (edges.Count >= MaximumEdges)
            throw new InvalidDataException($"Dependency graph exceeds the {MaximumEdges:N0}-edge safety limit.");
        edges.Add(edge);
    }

    private static void AddWarning(List<string> warnings, string warning)
    {
        if (warnings.Count < MaximumWarnings)
            warnings.Add(warning);
        else if (warnings.Count == MaximumWarnings)
            warnings.Add("Additional dependency-graph warnings were omitted after reaching the safety limit.");
    }
}
