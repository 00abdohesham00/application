using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageMaterialShaderBatchVerificationReport(
    bool IsValid,
    int PackagesVerified,
    int MaterialsVerified,
    int ShaderFilesVerified,
    int TexturesVerified,
    long TextureBytesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Reconciles a material-shader batch report with its original OBJ/MTL/PSMB
/// sources, each generated material package, and the exact published directory
/// inventory. Shader verification proves source/binding package integrity only;
/// it does not prove XDK compilation or Xbox 360 runtime compatibility.
/// </summary>
public sealed class PreparedPackageMaterialShaderBatchVerifier
{
    private const int MaximumReportBytes = 4 * 1024 * 1024;
    private const int MaximumPackages = 256;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public PreparedPackageMaterialShaderBatchVerificationReport Verify(
        string packageRoot, CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        int packagesVerified = 0, materialsVerified = 0, shaderFilesVerified = 0, texturesVerified = 0;
        long textureBytesVerified = 0;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
            cancellationToken.ThrowIfCancellationRequested();
            string root = Path.GetFullPath(packageRoot);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("Prepared package directory does not exist.");
            FileSystemPathSafety.RejectReparsePoints(root, "Material-shader batch verification root");

            string outputRoot = Path.Combine(root, "Xbox360-Preparation", "MaterialShaders");
            FileSystemPathSafety.RejectReparsePoints(outputRoot, "Material-shader batch output directory");
            string reportPath = Path.Combine(outputRoot, "material-shader-batch-report.json");
            FileSystemPathSafety.RejectReparsePoints(reportPath, "Material-shader batch report");
            using var stream = new FileStream(reportPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                32 * 1024, FileOptions.SequentialScan);
            if (stream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("Material-shader batch report must be between 1 byte and 4 MiB.");
            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.Length != bytes.LongLength)
                throw new IOException("Material-shader batch report changed while being read.");

            using (JsonDocument document = JsonDocument.Parse(bytes,
                new JsonDocumentOptions { MaxDepth = 24, CommentHandling = JsonCommentHandling.Disallow }))
                RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            PreparedPackageMaterialShaderBatchReport report =
                JsonSerializer.Deserialize<PreparedPackageMaterialShaderBatchReport>(bytes, JsonOptions)
                ?? throw new InvalidDataException("Material-shader batch report is empty.");
            if (!string.Equals(report.Schema, "PortingStudio.PreparedPackageMaterialShaderBatch.v1",
                    StringComparison.Ordinal) ||
                report.GeneratedUtc == default ||
                report.Items is null || report.Limitations is null)
                throw new InvalidDataException("Material-shader batch report header or collections are invalid.");
            if (report.MaterialLibrariesDiscovered is < 1 or > MaximumPackages ||
                report.PackagesGenerated != report.Items.Count ||
                report.PackagesGenerated is < 1 or > MaximumPackages)
                issues.Add("Material-shader batch report counts do not reconcile.");
            if (issues.Count > 0)
                return Result();

            StringComparer comparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var sourcePairs = new HashSet<string>(comparer);
            var packagePaths = new HashSet<string>(comparer);
            var expectedDirectories = new HashSet<string>(comparer);

            foreach (PreparedPackageMaterialShaderItem item in report.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string obj = ResolveRelative(root, item.SourceObjRelativePath, "OBJ source");
                string mtl = ResolveRelative(root, item.MaterialLibraryRelativePath, "MTL source");
                string psmb = ResolveRelative(root, item.PsmbRelativePath, "PSMB source");
                string output = ResolveRelative(root, item.OutputRelativePath, "Material-shader package");

                if (!Path.GetExtension(obj).Equals(".obj", StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetExtension(mtl).Equals(".mtl", StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetExtension(psmb).Equals(".psmb", StringComparison.OrdinalIgnoreCase))
                    issues.Add("Material-shader batch contains a source path with an unexpected extension.");
                string sourcePair = item.SourceObjRelativePath.Replace('\\', '/') + "\n" +
                    item.MaterialLibraryRelativePath.Replace('\\', '/');
                if (!sourcePairs.Add(sourcePair))
                    issues.Add("Material-shader batch contains a duplicate OBJ/MTL source pair.");
                if (!packagePaths.Add(item.OutputRelativePath.Replace('\\', '/')))
                    issues.Add("Material-shader batch contains a duplicate output package path.");
                string normalizedOutput = item.OutputRelativePath.Replace('\\', '/');
                const string outputPrefix = "Xbox360-Preparation/MaterialShaders/";
                if (!normalizedOutput.StartsWith(outputPrefix, StringComparison.Ordinal))
                    issues.Add($"Material-shader package is outside its designated output directory: {item.OutputRelativePath}");
                else
                {
                    string remainder = normalizedOutput[outputPrefix.Length..];
                    if (remainder.Length == 0 || remainder.Contains('/'))
                        issues.Add($"Material-shader package path must name one direct child directory: {item.OutputRelativePath}");
                }

                foreach (string source in new[] { obj, mtl, psmb })
                {
                    FileSystemPathSafety.RejectReparsePoints(source, "Material-shader source asset");
                    if (!File.Exists(source))
                        issues.Add($"Material-shader source asset is missing: {Path.GetRelativePath(root, source)}");
                }

                if (item.MatchedSubmeshes is < 1 or > 1_000_000 ||
                    item.Materials is < 1 or > 100_000 ||
                    item.ShaderFiles is < 1 or > 200_000 ||
                    item.BundledTextures is < 0 or > 100_000 ||
                    item.BundledTextureBytes is < 0 or > 512L * 1024 * 1024)
                {
                    issues.Add($"Material-shader package report metadata is invalid: {item.OutputRelativePath}");
                    continue;
                }

                FileSystemPathSafety.RejectReparsePoints(output, "Material-shader package directory");
                if (!Directory.Exists(output))
                {
                    issues.Add($"Material-shader package directory is missing: {item.OutputRelativePath}");
                    continue;
                }
                expectedDirectories.Add(Path.GetFullPath(output));
                try
                {
                    Xbox360MaterialAssetPackageVerificationResult package =
                        Xbox360MaterialAssetPackageVerifier.Verify(output, cancellationToken);
                    VerifySourceIdentity(output, "Mtl", mtl, cancellationToken);
                    VerifySourceIdentity(output, "Psmb", psmb, cancellationToken);
                    Xbox360MaterialShaderSourceVerificationReport regeneratedShaders =
                        new Xbox360MaterialShaderSourceVerifier().Verify(output, mtl, root, cancellationToken);
                    if (!regeneratedShaders.IsValid)
                        throw new InvalidDataException(
                            "Generated HLSL/bindings do not match the original MTL source: " +
                            string.Join("; ", regeneratedShaders.Issues.Take(16)));
                    if (package.MaterialsVerified != item.Materials ||
                        package.ShaderFilesVerified != item.ShaderFiles ||
                        package.TexturesVerified != item.BundledTextures ||
                        package.TextureBytesVerified != item.BundledTextureBytes ||
                        regeneratedShaders.MaterialsVerified != package.MaterialsVerified ||
                        regeneratedShaders.ShaderFilesVerified != package.ShaderFilesVerified ||
                        regeneratedShaders.TexturesVerified != package.TexturesVerified ||
                        regeneratedShaders.TextureBytesVerified != package.TextureBytesVerified ||
                        item.MatchedSubmeshes > package.SubmeshesVerified)
                        throw new InvalidDataException(
                            "Verified material/shader/texture/submesh totals do not match the batch report.");
                    packagesVerified++;
                    materialsVerified = checked(materialsVerified + package.MaterialsVerified);
                    shaderFilesVerified = checked(shaderFilesVerified + package.ShaderFilesVerified);
                    texturesVerified = checked(texturesVerified + package.TexturesVerified);
                    textureBytesVerified = checked(textureBytesVerified + package.TextureBytesVerified);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    InvalidDataException or ArgumentException or InvalidOperationException or
                    JsonException or OverflowException or NotSupportedException)
                {
                    issues.Add($"{item.OutputRelativePath}: {ex.Message}");
                }
            }

            string[] actualDirectories = Directory.EnumerateDirectories(outputRoot)
                .Select(Path.GetFullPath).ToArray();
            if (actualDirectories.Length != expectedDirectories.Count ||
                actualDirectories.Any(path => !expectedDirectories.Contains(path)))
                issues.Add("Material-shader output contains missing or unexpected package directories.");
            string[] rootFiles = Directory.EnumerateFiles(outputRoot).ToArray();
            if (rootFiles.Length != 1 ||
                !string.Equals(Path.GetFileName(rootFiles[0]), "material-shader-batch-report.json",
                    StringComparison.Ordinal))
                issues.Add("Material-shader output contains unexpected root-level files.");

            return Result();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or InvalidOperationException or
            JsonException or OverflowException or NotSupportedException)
        {
            issues.Add(ex.Message);
            return Result();
        }

        PreparedPackageMaterialShaderBatchVerificationReport Result() => new(
            issues.Count == 0, packagesVerified, materialsVerified, shaderFilesVerified,
            texturesVerified, textureBytesVerified, issues.ToArray());
    }

    private static void VerifySourceIdentity(
        string packageDirectory, string sourceKind, string sourcePath,
        CancellationToken cancellationToken)
    {
        string manifestPath = Path.Combine(packageDirectory, "asset-pipeline-manifest.json");
        using var manifestStream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read,
            FileShare.Read, 32 * 1024, FileOptions.SequentialScan);
        using JsonDocument manifest = JsonDocument.Parse(manifestStream,
            new JsonDocumentOptions { MaxDepth = 32 });
        JsonElement root = manifest.RootElement;
        string fileNameProperty = sourceKind == "Mtl" ? "MtlFileName" : "PsmbFileName";
        if (!root.TryGetProperty(fileNameProperty, out JsonElement fileNameElement) ||
            fileNameElement.ValueKind != JsonValueKind.String ||
            !string.Equals(fileNameElement.GetString(), Path.GetFileName(sourcePath), StringComparison.Ordinal))
            throw new InvalidDataException($"Material package {sourceKind} filename does not match its batch source.");

        if (!root.TryGetProperty("SourceAssets", out JsonElement assets) ||
            !assets.TryGetProperty(sourceKind, out JsonElement record) ||
            !record.TryGetProperty("FileName", out JsonElement recordName) ||
            recordName.ValueKind != JsonValueKind.String ||
            !string.Equals(recordName.GetString(), Path.GetFileName(sourcePath), StringComparison.Ordinal) ||
            !record.TryGetProperty("Bytes", out JsonElement bytesElement) ||
            !bytesElement.TryGetInt64(out long expectedBytes) ||
            !record.TryGetProperty("Sha256", out JsonElement hashElement) ||
            hashElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Material package {sourceKind} source identity record is incomplete.");

        string expectedHash = hashElement.GetString()!;
        if (expectedBytes < 0 || expectedHash.Length != 64 || !expectedHash.All(Uri.IsHexDigit))
            throw new InvalidDataException($"Material package {sourceKind} source identity record is invalid.");

        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        long initialLength = source.Length;
        if (initialLength != expectedBytes)
            throw new InvalidDataException($"Material package {sourceKind} source byte length changed after generation.");
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total = checked(total + read);
            if (total > initialLength)
                throw new IOException($"Material package {sourceKind} source grew during verification.");
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (total != initialLength || source.Length != initialLength)
            throw new IOException($"Material package {sourceKind} source changed during verification.");
        string actualHash = Convert.ToHexString(hash.GetHashAndReset());
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actualHash), Convert.FromHexString(expectedHash)))
            throw new InvalidDataException($"Material package {sourceKind} source SHA-256 changed after generation.");
    }

    private static string ResolveRelative(string root, string relative, string description)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Contains(':') || relative.Contains('\\'))
            throw new InvalidDataException($"{description} path is empty, rooted or malformed.");
        string[] segments = relative.Split('/');
        if (segments.Any(segment => segment.Length == 0 || segment is "." or ".."))
            throw new InvalidDataException($"{description} path contains an unsafe segment.");
        string full = Path.GetFullPath(Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        string check = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(check) || check == ".." ||
            check.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            check.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException($"{description} path escapes the prepared package.");
        return full;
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
                if (!names.Add(property.Name))
                    throw new InvalidDataException(
                        $"Material-shader batch report contains duplicate JSON property '{path}.{property.Name}'.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement child in element.EnumerateArray())
                RejectDuplicateProperties(child, path + "[" + index++ + "]", cancellationToken);
        }
    }
}
