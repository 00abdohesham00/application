using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record Xbox360MaterialShaderSourceVerificationReport(
    bool IsValid,
    int MaterialsVerified,
    int ShaderFilesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Regenerates the deterministic HLSL and material bindings from the original MTL
/// and compares them byte-for-byte with a generated material-shader package.
/// This verifies application-defined shader source provenance, not XDK compilation.
/// </summary>
public sealed class Xbox360MaterialShaderSourceVerifier
{
    private const long MaximumBindingsBytes = 64L * 1024 * 1024;
    private const long MaximumShaderBytes = 2L * 1024 * 1024;
    private const long MaximumAggregateShaderBytes = 32L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
        MaxDepth = 32
    };

    public Xbox360MaterialShaderSourceVerificationReport Verify(
        string packageDirectory,
        string sourceMtlPath,
        string? assetRootDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        int materialsVerified = 0;
        int shaderFilesVerified = 0;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
            ArgumentException.ThrowIfNullOrWhiteSpace(sourceMtlPath);
            cancellationToken.ThrowIfCancellationRequested();
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageDirectory));
            string mtl = Path.GetFullPath(sourceMtlPath);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("Material shader package directory does not exist.");
            if (!File.Exists(mtl))
                throw new FileNotFoundException("Original MTL source was not found.", mtl);
            FileSystemPathSafety.RejectReparsePoints(root, "Source-aware material shader package");
            FileSystemPathSafety.RejectReparsePoints(mtl, "Source-aware MTL input");
            string sourceHash = HashFile(mtl, cancellationToken);

            MaterialConversionResult inspection = new MtlMaterialConversionService().Inspect(
                mtl, assetRootDirectory ?? Path.GetDirectoryName(mtl), cancellationToken);
            IReadOnlyList<ConvertedMaterialDescription> descriptions =
                inspection.MaterialDescriptions
                ?? throw new InvalidDataException("MTL inspection returned no material descriptions.");
            Xbox360ShaderPackage expected = new Xbox360MaterialShaderGenerator().Generate(
                descriptions, cancellationToken: cancellationToken);
            expected = expected with
            {
                Limitations = expected.Limitations.Concat(new[]
                {
                    "Referenced source textures are bundled unchanged under textures/; this is not Xenos tiling, endian conversion, mip packing or native GPU texture output."
                }).ToArray()
            };
            if (expected.Materials.Count is < 1 or > 100_000 ||
                expected.Shaders.Count is < 1 or > 1024)
                throw new InvalidDataException("Regenerated material or shader inventory is outside supported bounds.");

            string bindingsPath = Path.Combine(root, "material-bindings.json");
            FileSystemPathSafety.RejectReparsePoints(bindingsPath, "Material shader bindings manifest");
            var bindingsInfo = new FileInfo(bindingsPath);
            if (!bindingsInfo.Exists || bindingsInfo.Length is <= 0 or > MaximumBindingsBytes)
                throw new InvalidDataException("Material shader bindings manifest is missing or exceeds its size limit.");
            using JsonDocument bindingsDocument = JsonDocument.Parse(
                File.ReadAllBytes(bindingsPath),
                new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
            JsonElement bindingsRoot = bindingsDocument.RootElement;
            if (bindingsRoot.ValueKind != JsonValueKind.Object ||
                !bindingsRoot.TryGetProperty("Schema", out JsonElement schema) ||
                schema.GetString() != "PortingStudio.Xbox360MaterialBindings.v1" ||
                !bindingsRoot.TryGetProperty("Materials", out JsonElement materialElement) ||
                materialElement.ValueKind != JsonValueKind.Array ||
                !bindingsRoot.TryGetProperty("Limitations", out JsonElement limitationsElement) ||
                limitationsElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Material shader bindings manifest schema or collections are invalid.");

            Xbox360MaterialBinding[] actualMaterials =
                JsonSerializer.Deserialize<Xbox360MaterialBinding[]>(
                    materialElement.GetRawText(), JsonOptions)
                ?? throw new InvalidDataException("Material shader bindings manifest contains no material records.");
            string expectedBindings = JsonSerializer.Serialize(expected.Materials, JsonOptions);
            string actualBindings = JsonSerializer.Serialize(actualMaterials, JsonOptions);
            if (!string.Equals(actualBindings, expectedBindings, StringComparison.Ordinal))
                throw new InvalidDataException("Material shader bindings differ from bindings regenerated from the original MTL source.");
            string[] actualLimitations = JsonSerializer.Deserialize<string[]>(
                limitationsElement.GetRawText(), JsonOptions) ?? [];
            if (!actualLimitations.SequenceEqual(expected.Limitations, StringComparer.Ordinal))
                throw new InvalidDataException("Material shader limitations differ from the source-derived generator output.");
            materialsVerified = actualMaterials.Length;

            StringComparer pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var expectedNames = new HashSet<string>(expected.Shaders.Keys, pathComparer);
            string[] actualNames = Directory.EnumerateFiles(root, "*.hlsl", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName).Where(name => name is not null).Cast<string>().ToArray();
            if (actualNames.Length != expectedNames.Count ||
                actualNames.Any(name => !expectedNames.Remove(name)) ||
                expectedNames.Count != 0)
                throw new InvalidDataException("Generated shader file inventory differs from the source-derived shader inventory.");

            long aggregateShaderBytes = 0;
            foreach ((string name, string expectedSource) in expected.Shaders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string shaderPath = Path.Combine(root, name);
                FileSystemPathSafety.RejectReparsePoints(shaderPath, "Source-aware generated shader");
                var shaderInfo = new FileInfo(shaderPath);
                if (!shaderInfo.Exists || shaderInfo.Length is <= 0 or > MaximumShaderBytes)
                    throw new InvalidDataException($"Generated shader '{name}' is missing or exceeds its size limit.");
                aggregateShaderBytes = checked(aggregateShaderBytes + shaderInfo.Length);
                if (aggregateShaderBytes > MaximumAggregateShaderBytes)
                    throw new InvalidDataException("Generated shader files exceed the aggregate source-verification limit.");
                string actualSource = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(shaderPath));
                if (!string.Equals(actualSource, expectedSource, StringComparison.Ordinal))
                    throw new InvalidDataException($"Generated shader '{name}' differs from HLSL regenerated from the original MTL source.");
                shaderFilesVerified++;
            }

            if (!string.Equals(HashFile(mtl, cancellationToken), sourceHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Original MTL source changed during source-aware shader verification.");
            FileSystemPathSafety.RejectReparsePoints(root, "Source-aware material shader package");
            return new(true, materialsVerified, shaderFilesVerified, issues.AsReadOnly());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or JsonException or ArgumentException or
            InvalidOperationException or OverflowException or NotSupportedException or
            System.Security.SecurityException or DecoderFallbackException)
        {
            issues.Add(ex.Message);
            return new(false, materialsVerified, shaderFilesVerified, issues.AsReadOnly());
        }
    }

    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
