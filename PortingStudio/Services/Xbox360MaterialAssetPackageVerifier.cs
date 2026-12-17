using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360MaterialAssetPackageVerificationResult(
    string PackageDirectory,
    int MaterialsVerified,
    int ShaderFilesVerified,
    int TexturesVerified,
    long TextureBytesVerified,
    int SubmeshesVerified);

/// <summary>
/// Verifies the structure, referenced shader files and SHA-256 texture payloads
/// of an Xbox 360 material asset package. It does not certify XDK compilation,
/// Xenos texture layout or runtime compatibility.
/// </summary>
public static class Xbox360MaterialAssetPackageVerifier
{
    private const long MaximumManifestBytes = 64L * 1024 * 1024;
    private const long MaximumTextureBytes = 512L * 1024 * 1024;
    private const int MaximumMaterials = 100_000;
    private const int MaximumTextures = 100_000;
    private const int MaximumSubmeshes = 1_000_000;

    public static Xbox360MaterialAssetPackageVerificationResult Verify(
        string packageDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageDirectory));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Xbox 360 material package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "Xbox 360 material package root");

        string manifestPath = ResolvePackageFile(root, "asset-pipeline-manifest.json", "package manifest");
        using JsonDocument manifestDocument = ParseJson(manifestPath, "Material package manifest", cancellationToken);
        JsonElement manifest = manifestDocument.RootElement;
        if (manifest.ValueKind != JsonValueKind.Object ||
            ReadString(manifest, "Schema") != "PortingStudio.Xbox360MaterialAssetPipeline.v1")
            throw new InvalidDataException("Material package manifest schema is unsupported.");
        if (!manifest.TryGetProperty("GeneratedUtc", out JsonElement generated) ||
            generated.ValueKind != JsonValueKind.String ||
            !DateTimeOffset.TryParse(generated.GetString(), out _))
            throw new InvalidDataException("Material package manifest timestamp is missing or invalid.");
        if (ReadString(manifest, "SourceIntegrityAlgorithm") != "SHA-256" ||
            ReadString(manifest, "TextureIntegrityAlgorithm") != "SHA-256")
            throw new InvalidDataException("Material package declares an unsupported integrity algorithm.");

        ValidateSourceRecord(manifest.GetProperty("SourceAssets").GetProperty("Mtl"), "MTL");
        ValidateSourceRecord(manifest.GetProperty("SourceAssets").GetProperty("Psmb"), "PSMB");

        JsonElement textureFiles = manifest.GetProperty("TextureFiles");
        if (textureFiles.ValueKind != JsonValueKind.Array || textureFiles.GetArrayLength() > MaximumTextures)
            throw new InvalidDataException("Material package texture inventory is invalid or oversized.");
        var texturePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long textureBytes = 0;
        int texturesVerified = 0;
        foreach (JsonElement texture in textureFiles.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativePath = ReadString(texture, "PackagePath");
            if (!IsSafeTexturePackagePath(relativePath) || !texturePaths.Add(relativePath))
                throw new InvalidDataException("Material package contains an unsafe or duplicate texture path.");
            long expectedBytes = ReadInt64(texture, "Bytes");
            string expectedHash = ReadString(texture, "Sha256");
            if (expectedBytes is < 0 or > MaximumTextureBytes || !IsSha256(expectedHash))
                throw new InvalidDataException("Material package texture metadata has an invalid size or SHA-256 digest.");

            string payloadPath = ResolvePackageFile(root, relativePath, "bundled texture");
            (long actualBytes, string actualHash) = HashFile(payloadPath, cancellationToken);
            if (actualBytes != expectedBytes)
                throw new InvalidDataException($"Bundled texture '{relativePath}' length does not match its manifest.");
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualHash), Convert.FromHexString(expectedHash)))
                throw new InvalidDataException($"Bundled texture '{relativePath}' SHA-256 digest does not match.");
            textureBytes = checked(textureBytes + expectedBytes);
            if (textureBytes > MaximumTextureBytes)
                throw new InvalidDataException("Verified material textures exceed the 512 MiB package limit.");
            texturesVerified++;
        }

        if (ReadInt32(manifest, "BundledTextures") != texturesVerified ||
            ReadInt64(manifest, "BundledTextureBytes") != textureBytes)
            throw new InvalidDataException("Material package texture totals do not match the verified payload inventory.");

        JsonElement manifestMaterials = manifest.GetProperty("Materials");
        if (manifestMaterials.ValueKind != JsonValueKind.Array ||
            manifestMaterials.GetArrayLength() is < 1 or > MaximumMaterials)
            throw new InvalidDataException("Material package material bindings are missing or oversized.");

        string bindingsPath = ResolvePackageFile(root, "material-bindings.json", "shader bindings manifest");
        using JsonDocument bindingsDocument = ParseJson(bindingsPath, "Shader bindings manifest", cancellationToken);
        JsonElement bindingsRoot = bindingsDocument.RootElement;
        if (ReadString(bindingsRoot, "Schema") != "PortingStudio.Xbox360MaterialBindings.v1")
            throw new InvalidDataException("Shader bindings manifest schema is unsupported.");
        JsonElement bindings = bindingsRoot.GetProperty("Materials");
        if (bindings.ValueKind != JsonValueKind.Array ||
            bindings.GetArrayLength() != manifestMaterials.GetArrayLength())
            throw new InvalidDataException("Pipeline and shader bindings manifests disagree on material count.");

        var shaderFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var materialBindings = new Dictionary<string, (string Pixel, string Vertex)>(
            StringComparer.OrdinalIgnoreCase);
        JsonElement.ArrayEnumerator manifestMaterialItems = manifestMaterials.EnumerateArray();
        JsonElement.ArrayEnumerator bindingItems = bindings.EnumerateArray();
        int materialIndex = 0;
        while (manifestMaterialItems.MoveNext() && bindingItems.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonElement manifestMaterial = manifestMaterialItems.Current;
            JsonElement binding = bindingItems.Current;
            string materialName = ReadString(binding, "MaterialName");
            string manifestMaterialName = ReadString(manifestMaterial, "MaterialName");
            string pixelShader = ReadString(binding, "PixelShader");
            string vertexShader = ReadString(binding, "VertexShader");
            if (!string.Equals(materialName, manifestMaterialName, StringComparison.Ordinal) ||
                !string.Equals(pixelShader, ReadString(manifestMaterial, "PixelShader"), StringComparison.Ordinal) ||
                !string.Equals(vertexShader, ReadString(manifestMaterial, "VertexShader"), StringComparison.Ordinal) ||
                !materialBindings.TryAdd(materialName, (pixelShader, vertexShader)))
                throw new InvalidDataException("Pipeline and shader manifests disagree on a material name or shader assignment.");
            if (!IsSafeShaderFileName(pixelShader) || !IsSafeShaderFileName(vertexShader))
                throw new InvalidDataException("Shader bindings contain an unsafe shader filename.");
            shaderFiles.Add(pixelShader);
            shaderFiles.Add(vertexShader);
            materialIndex++;
        }
        if (materialIndex != manifestMaterials.GetArrayLength() ||
            materialIndex != bindings.GetArrayLength())
            throw new InvalidDataException("Material binding manifests have inconsistent material inventories.");

        foreach (string shader in shaderFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string shaderPath = ResolvePackageFile(root, shader, "generated shader");
            FileInfo shaderInfo = new(shaderPath);
            if (shaderInfo.Length is <= 0 or > 2 * 1024 * 1024)
                throw new InvalidDataException($"Generated shader '{shader}' is empty or exceeds the 2 MiB limit.");
            using var reader = new StreamReader(shaderPath, detectEncodingFromByteOrderMarks: false);
            string firstLine = reader.ReadLine() ?? string.Empty;
            if (!firstLine.Contains("Generated by Porting Studio", StringComparison.Ordinal))
                throw new InvalidDataException($"Generated shader '{shader}' does not contain the expected generator marker.");
        }

        JsonElement submeshes = manifest.GetProperty("Submeshes");
        if (submeshes.ValueKind != JsonValueKind.Array ||
            submeshes.GetArrayLength() > MaximumSubmeshes ||
            ReadInt32(manifest, "SubmeshesCount", submeshes.GetArrayLength()) != submeshes.GetArrayLength())
            throw new InvalidDataException("Material package submesh inventory is invalid.");
        int matchedSubmeshes = 0;
        foreach (JsonElement submesh in submeshes.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string materialName = ReadString(submesh, "MaterialName");
            if (!submesh.TryGetProperty("HasMaterialBinding", out JsonElement hasBinding) ||
                hasBinding.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Material package contains an invalid submesh binding record.");
            if (hasBinding.GetBoolean())
            {
                matchedSubmeshes++;
                if (!materialBindings.TryGetValue(materialName, out var materialShaders) ||
                    !string.Equals(ReadString(submesh, "PixelShader"), materialShaders.Pixel, StringComparison.Ordinal) ||
                    !string.Equals(ReadString(submesh, "VertexShader"), materialShaders.Vertex, StringComparison.Ordinal))
                    throw new InvalidDataException($"Submesh '{materialName}' does not reference its declared material shader binding.");
            }
            else if (submesh.TryGetProperty("PixelShader", out JsonElement pixel) &&
                         pixel.ValueKind != JsonValueKind.Null ||
                     submesh.TryGetProperty("VertexShader", out JsonElement vertex) &&
                         vertex.ValueKind != JsonValueKind.Null)
            {
                throw new InvalidDataException("An unbound submesh unexpectedly references a generated shader.");
            }
        }
        if (ReadInt32(manifest, "MatchedSubmeshes") != matchedSubmeshes || matchedSubmeshes == 0)
            throw new InvalidDataException("Material package matched-submesh total is inconsistent or empty.");

        cancellationToken.ThrowIfCancellationRequested();
        FileSystemPathSafety.RejectReparsePoints(root, "Xbox 360 material package root");
        return new(root, bindings.GetArrayLength(), shaderFiles.Count, texturesVerified,
            textureBytes, submeshes.GetArrayLength());
    }

    private static JsonDocument ParseJson(string path, string label, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaximumManifestBytes)
                throw new InvalidDataException(label + " is empty or exceeds the 64 MiB limit.");
            JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
            try
            {
                RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(label + " JSON is malformed.", ex);
        }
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
                        $"Material package JSON contains duplicate property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                RejectDuplicateProperties(item, $"{path}[{index++}]", cancellationToken);
            }
        }
    }

    private static void ValidateSourceRecord(JsonElement record, string label)
    {
        string fileName = ReadString(record, "FileName");
        long bytes = ReadInt64(record, "Bytes");
        string hash = ReadString(record, "Sha256");
        if (string.IsNullOrWhiteSpace(fileName) || fileName != Path.GetFileName(fileName) ||
            fileName.IndexOfAny(['/', '\\', ':']) >= 0 ||
            bytes is < 0 or > MaximumTextureBytes || !IsSha256(hash))
            throw new InvalidDataException($"Material package {label} source integrity record is invalid.");
    }

    private static string ResolvePackageFile(string root, string relativePath, string label)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) ||
            relativePath.Contains('\\') || relativePath.Contains(':') ||
            relativePath.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException($"Material package {label} path is unsafe.");
        string path = Path.GetFullPath(Path.Combine(root,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Material package {label} escapes its package directory.");
        FileSystemPathSafety.RejectReparsePoints(path, label);
        if (!File.Exists(path))
            throw new InvalidDataException($"Material package {label} is missing.");
        return path;
    }

    private static bool IsSafeTexturePackagePath(string path)
    {
        string[] parts = path.Split('/');
        return parts.Length == 2 && parts[0] == "textures" &&
            parts[1].StartsWith("texture_", StringComparison.Ordinal) &&
            parts[1].Length <= 64 && parts[1] == Path.GetFileName(parts[1]) &&
            parts[1].IndexOfAny(['\\', ':']) < 0;
    }

    private static bool IsSafeShaderFileName(string name) =>
        name == "vs_basic.hlsl" || name == "vs_tangent.hlsl" ||
        (name.StartsWith("ps_", StringComparison.Ordinal) &&
         name.EndsWith(".hlsl", StringComparison.Ordinal) &&
         name.Length is 10 or 11 &&
         name.AsSpan(3, name.Length - 8).ToString().All(Uri.IsHexDigit));

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);

    private static string ReadString(JsonElement owner, string property)
    {
        if (!owner.TryGetProperty(property, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"Material package manifest property '{property}' is missing or invalid.");
        return value.GetString()!;
    }

    private static long ReadInt64(JsonElement owner, string property)
    {
        if (!owner.TryGetProperty(property, out JsonElement value) ||
            !value.TryGetInt64(out long number))
            throw new InvalidDataException($"Material package manifest property '{property}' is missing or invalid.");
        return number;
    }

    private static int ReadInt32(JsonElement owner, string property, int? fallback = null)
    {
        if (!owner.TryGetProperty(property, out JsonElement value))
        {
            if (fallback.HasValue) return fallback.Value;
            throw new InvalidDataException($"Material package manifest property '{property}' is missing or invalid.");
        }
        if (!value.TryGetInt32(out int number))
            throw new InvalidDataException($"Material package manifest property '{property}' is missing or invalid.");
        return number;
    }

    private static (long Bytes, string Sha256) HashFile(
        string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (stream.Length is < 0 or > MaximumTextureBytes)
            throw new InvalidDataException("Bundled texture exceeds the 512 MiB verification limit.");

        long expectedLength = stream.Length;
        long totalBytes = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            totalBytes = checked(totalBytes + read);
            if (totalBytes > MaximumTextureBytes || totalBytes > expectedLength)
                throw new IOException("Bundled texture changed or exceeded its declared size during verification.");
            hash.AppendData(buffer, 0, read);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (totalBytes != expectedLength || stream.Length != expectedLength)
            throw new IOException("Bundled texture changed while its integrity hash was calculated.");
        return (totalBytes, Convert.ToHexString(hash.GetHashAndReset()));
    }
}
