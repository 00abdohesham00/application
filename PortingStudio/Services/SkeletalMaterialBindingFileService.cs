using System.Text.Json;

namespace PortingStudio.Services;

public sealed record SkeletalMaterialBindingDocument(
    int SchemaVersion,
    string Schema,
    string SourceFile,
    string SourceSha256,
    string MaterialManifest,
    int MaterialCount,
    IReadOnlyList<GlbSkeletalPrimitiveMaterialBinding> Bindings);

public sealed record SkeletalMaterialBindingLoadResult(
    SkeletalMaterialBindingDocument Document,
    IReadOnlyList<GlbSkeletalPrimitiveMaterialBinding> Bindings);

/// <summary>
/// Persists and verifies per-primitive material references for an imported
/// skinned GLB. This links extracted PBR metadata but creates no native resources.
/// </summary>
public sealed class SkeletalMaterialBindingFileService
{
    public const string CurrentSchema = "PortingStudio.SkeletalMaterialBindings.v1";
    private const long MaximumFileBytes = 16L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 32
    };

    public void Save(string path, string sourceFile, string sourceSha256, string materialManifestPath,
        IReadOnlyList<GlbSkeletalPrimitiveMaterialBinding> bindings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(materialManifestPath);
        ArgumentNullException.ThrowIfNull(bindings);
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceSha256.Length != 64 || !sourceSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Skeletal material-binding source SHA-256 is invalid.");

        string manifestPath = Path.GetFullPath(materialManifestPath);
        if (!File.Exists(manifestPath)) throw new FileNotFoundException("Extracted GLB material manifest was not found.", manifestPath);
        FileSystemPathSafety.RejectReparsePoints(manifestPath, "Skeletal material-binding material manifest");
        var manifestInfo = new FileInfo(manifestPath);
        if (manifestInfo.Length is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException("Extracted GLB material manifest is empty or exceeds 16 MiB.");
        using JsonDocument materialDocument = JsonDocument.Parse(File.ReadAllBytes(manifestPath),
            new JsonDocumentOptions { MaxDepth = 32 });
        JsonElement materialRoot = materialDocument.RootElement;
        if (materialRoot.ValueKind != JsonValueKind.Object ||
            HasDuplicateProperties(materialRoot) ||
            !materialRoot.TryGetProperty("schemaVersion", out JsonElement schemaElement) ||
            !schemaElement.TryGetInt32(out int manifestSchema) || manifestSchema != 1 ||
            !materialRoot.TryGetProperty("sourceFile", out JsonElement sourceFileElement) ||
            sourceFileElement.ValueKind != JsonValueKind.String ||
            !string.Equals(sourceFileElement.GetString(), Path.GetFileName(sourceFile), StringComparison.Ordinal) ||
            !materialRoot.TryGetProperty("sourceSha256", out JsonElement manifestHash) ||
            manifestHash.ValueKind != JsonValueKind.String ||
            !string.Equals(manifestHash.GetString(), sourceSha256, StringComparison.OrdinalIgnoreCase) ||
            !materialRoot.TryGetProperty("materialCount", out JsonElement countElement) ||
            !countElement.TryGetInt32(out int materialCount) || materialCount is < 0 or > 16384 ||
            !materialRoot.TryGetProperty("materials", out JsonElement materialArray) ||
            materialArray.ValueKind != JsonValueKind.Array || materialArray.GetArrayLength() != materialCount)
            throw new InvalidDataException("Extracted material manifest schema, source hash or material count is invalid.");

        ValidateBindings(bindings, materialCount);
        var document = new SkeletalMaterialBindingDocument(
            1, CurrentSchema, Path.GetFileName(sourceFile), sourceSha256.ToUpperInvariant(),
            "materials/materials.json", materialCount, bindings.ToArray());
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(document, Options);
        if (payload.Length == 0 || payload.LongLength > MaximumFileBytes)
            throw new InvalidDataException("Skeletal material-binding sidecar exceeds the 16-MiB limit.");

        string output = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("Skeletal material-binding output directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(directory, "Skeletal material-binding output directory");
        if (File.Exists(output)) FileSystemPathSafety.RejectReparsePoints(output, "Skeletal material-binding output");
        string temporary = Path.Combine(directory, "." + Path.GetFileName(output) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(payload);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, output, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public SkeletalMaterialBindingLoadResult Load(string path, string expectedSourceSha256,
        int expectedMaterialCount, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSourceSha256);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Skeletal material-binding sidecar was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Skeletal material-binding input");
        var info = new FileInfo(fullPath);
        if (info.Length is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException("Skeletal material-binding sidecar is empty or exceeds 16 MiB.");
        using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(fullPath), new JsonDocumentOptions { MaxDepth = 32 });
        ValidateStrictJson(json.RootElement);
        SkeletalMaterialBindingDocument? document = json.RootElement.Deserialize<SkeletalMaterialBindingDocument>(Options);
        if (expectedSourceSha256.Length != 64 || !expectedSourceSha256.All(Uri.IsHexDigit) ||
            expectedMaterialCount is < 0 or > 16384 ||
            document is null || document.SchemaVersion != 1 || document.Schema != CurrentSchema ||
            string.IsNullOrWhiteSpace(document.SourceFile) ||
            document.SourceFile is "." or ".." ||
            document.SourceFile.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
            document.SourceSha256 is null ||
            !string.Equals(document.SourceSha256, expectedSourceSha256, StringComparison.OrdinalIgnoreCase) ||
            document.MaterialCount != expectedMaterialCount || document.Bindings is null ||
            document.MaterialManifest != "materials/materials.json")
            throw new InvalidDataException("Skeletal material-binding sidecar schema, source hash or material count is invalid.");
        ValidateBindings(document.Bindings, expectedMaterialCount);
        return new SkeletalMaterialBindingLoadResult(document, document.Bindings);
    }

    private static bool HasDuplicateProperties(JsonElement value)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!names.Add(property.Name)) return true;
        return false;
    }

    private static void ValidateStrictJson(JsonElement root)
    {
        ValidateObject(root,
            new[] { "schemaVersion", "schema", "sourceFile", "sourceSha256", "materialManifest", "materialCount", "bindings" },
            new[] { "schemaVersion", "schema", "sourceFile", "sourceSha256", "materialManifest", "materialCount", "bindings" },
            "Skeletal material-binding root");

        JsonElement bindings = root.GetProperty("bindings");
        if (bindings.ValueKind != JsonValueKind.Array || bindings.GetArrayLength() is < 1 or > 16384)
            throw new InvalidDataException("Skeletal material-binding bindings must be an array with 1 to 16384 entries.");
        int index = 0;
        foreach (JsonElement binding in bindings.EnumerateArray())
        {
            ValidateObject(binding,
                new[] { "primitiveIndex", "materialIndex", "vertexStart", "vertexCount", "indexStart", "indexCount" },
                new[] { "primitiveIndex", "materialIndex", "vertexStart", "vertexCount", "indexStart", "indexCount" },
                $"Skeletal material binding {index}");
            index++;
        }
    }

    private static void ValidateObject(
        JsonElement value, IReadOnlyCollection<string> allowed,
        IReadOnlyCollection<string> required, string description)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{description} must be a JSON object.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                throw new InvalidDataException($"{description} contains duplicate or case-variant property '{property.Name}'.");
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"{description} contains unknown property '{property.Name}'.");
        }
        foreach (string name in required)
            if (!seen.Contains(name))
                throw new InvalidDataException($"{description} is missing required property '{name}'.");
    }

    private static void ValidateBindings(IReadOnlyList<GlbSkeletalPrimitiveMaterialBinding> bindings, int materialCount)
    {
        if (materialCount is < 0 or > 16384 || bindings.Count is < 1 or > 16384)
            throw new InvalidDataException("Skeletal material-binding material or primitive count is outside supported limits.");
        for (int i = 0; i < bindings.Count; i++)
        {
            GlbSkeletalPrimitiveMaterialBinding binding = bindings[i];
            if (binding is null)
                throw new InvalidDataException($"Skeletal material binding {i} is null.");
            if (i == 0 && (binding.VertexStart != 0 || binding.IndexStart != 0))
                throw new InvalidDataException("Skeletal primitive material-binding ranges must begin at zero.");
            if (binding.PrimitiveIndex != i ||
                (binding.MaterialIndex is int material && (material < 0 || material >= materialCount)) ||
                binding.VertexStart < 0 || binding.VertexCount <= 0 ||
                binding.IndexStart < 0 || binding.IndexCount <= 0 || binding.IndexCount % 3 != 0)
                throw new InvalidDataException($"Skeletal primitive material binding {i} contains invalid indices or ranges.");
            if (i > 0)
            {
                GlbSkeletalPrimitiveMaterialBinding previous = bindings[i - 1];
                if ((long)binding.VertexStart != (long)previous.VertexStart + previous.VertexCount ||
                    (long)binding.IndexStart != (long)previous.IndexStart + previous.IndexCount)
                    throw new InvalidDataException("Skeletal primitive material-binding vertex/index ranges must be contiguous and ordered.");
            }
        }
    }
}
