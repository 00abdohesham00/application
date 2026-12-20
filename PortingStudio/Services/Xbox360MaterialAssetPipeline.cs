using System.Text.Json;
using System.Text;
using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed class Xbox360MaterialAssetPipeline
{
    private readonly MtlMaterialConversionService _materials = new();
    private readonly IndexedMeshBufferReader _meshes = new();
    private readonly Xbox360MaterialShaderGenerator _shaders = new();

    public Xbox360MaterialAssetPipelineResult GenerateAndWrite(
        string mtlPath, string psmbPath, string outputDirectory,
        string? assetRootDirectory = null,
        Xbox360ShaderGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mtlPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(psmbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        // Capture source identities before parsing, then compare them again after both
        // readers finish. This prevents a package manifest from describing one revision
        // while the material bindings or mesh were actually parsed from another.
        Xbox360SourceAssetRecord mtlSourceRecord = ComputeSourceAssetRecord(mtlPath, "MTL", cancellationToken);
        Xbox360SourceAssetRecord psmbSourceRecord = ComputeSourceAssetRecord(psmbPath, "PSMB", cancellationToken);

        MaterialConversionResult parsed = _materials.Inspect(mtlPath, assetRootDirectory, cancellationToken);
        IReadOnlyList<ConvertedMaterialDescription> descriptions = parsed.MaterialDescriptions
            ?? throw new InvalidDataException("MTL inspection returned no material descriptions.");
        IndexedMeshBufferDocument mesh = _meshes.Read(psmbPath, cancellationToken);

        Xbox360SourceAssetRecord verifiedMtlRecord = ComputeSourceAssetRecord(mtlPath, "MTL", cancellationToken);
        Xbox360SourceAssetRecord verifiedPsmbRecord = ComputeSourceAssetRecord(psmbPath, "PSMB", cancellationToken);
        if (!SameSourceRevision(mtlSourceRecord, verifiedMtlRecord))
            throw new IOException("The MTL source changed during material inspection; no package was written.");
        if (!SameSourceRevision(psmbSourceRecord, verifiedPsmbRecord))
            throw new IOException("The PSMB source changed during mesh inspection; no package was written.");
        Xbox360ShaderPackage package = _shaders.Generate(descriptions, options, cancellationToken);

        var shadersByName = package.Materials.ToDictionary(x => x.MaterialName, StringComparer.OrdinalIgnoreCase);
        int matched = 0, normalMapped = 0;
        var warnings = new List<string>(parsed.Warnings);
        foreach (Xbox360MaterialBinding materialBinding in package.Materials)
        {
            foreach (string reviewItem in materialBinding.ReviewItems)
                warnings.Add($"Material '{materialBinding.MaterialName}': {reviewItem}");
        }
        var submeshBindings = new List<Xbox360SubmeshMaterialBinding>(mesh.Submeshes.Count);
        for (int index = 0; index < mesh.Submeshes.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IndexedMeshSubmesh submesh = mesh.Submeshes[index];
            if (!shadersByName.TryGetValue(submesh.MaterialName, out Xbox360MaterialBinding? binding))
            {
                warnings.Add($"PSMB submesh '{submesh.MaterialName}' has no matching MTL material.");
                submeshBindings.Add(new(index, submesh.MaterialName, false, null, null, false,
                    submesh.Vertices.Count, submesh.Indices.Count / 3));
                continue;
            }
            matched++;
            if (binding.RequiresTangents)
            {
                normalMapped++;
                if (mesh.Version < 2 || submesh.Tangents is null || submesh.Tangents.Count != submesh.Vertices.Count)
                    throw new InvalidDataException($"Normal-mapped submesh '{submesh.MaterialName}' requires a complete PSMB v2 tangent frame. Re-export the OBJ as PSMB v2.");
            }
            submeshBindings.Add(new(index, submesh.MaterialName, true, binding.VertexShader,
                binding.PixelShader, binding.RequiresTangents, submesh.Vertices.Count,
                submesh.Indices.Count / 3));
        }

        if (mesh.Submeshes.Count == 0)
            throw new InvalidDataException("The PSMB file contains no submeshes to bind.");
        if (matched == 0)
            throw new InvalidDataException(
                "No PSMB submesh material names match the supplied MTL library. No shader package was written; check that the OBJ, MTL and PSMB exports come from the same asset revision.");

        cancellationToken.ThrowIfCancellationRequested();
        string assetRoot = Path.GetFullPath(assetRootDirectory ??
            Path.GetDirectoryName(Path.GetFullPath(mtlPath))!);
        FileSystemPathSafety.RejectReparsePoints(assetRoot, "Material asset root");
        var bundledTextures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bundledTextureLengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long bundledTextureBytes = 0;
        int nextTextureId = 0;
        var bundledMaterials = new List<Xbox360MaterialBinding>(package.Materials.Count);
        foreach (Xbox360MaterialBinding materialBinding in package.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConvertedMaterialDescription sourceMaterial = descriptions[materialBinding.SourceIndex];
            var samplers = new List<Xbox360SamplerBinding>(materialBinding.Samplers.Count);
            foreach (Xbox360SamplerBinding sampler in materialBinding.Samplers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MaterialTextureReference? texture = sourceMaterial.Textures.FirstOrDefault(candidate =>
                    candidate.Property.Equals(sampler.Property, StringComparison.OrdinalIgnoreCase) &&
                    candidate.RelativePath.Equals(sampler.RelativePath, StringComparison.Ordinal));
                if (texture is null || !texture.Exists || string.IsNullOrWhiteSpace(texture.ResolvedPath))
                    throw new InvalidDataException(
                        $"Material '{materialBinding.MaterialName}' sampler '{sampler.Property}' has no safely resolved source texture.");

                string sourceTexture = Path.GetFullPath(texture.ResolvedPath);
                string rootPrefix = assetRoot.EndsWith(Path.DirectorySeparatorChar)
                    ? assetRoot : assetRoot + Path.DirectorySeparatorChar;
                if (!sourceTexture.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !sourceTexture.Equals(assetRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Texture '{texture.RelativePath}' resolves outside the selected asset root.");
                FileSystemPathSafety.RejectReparsePoints(sourceTexture, "Source texture");

                if (!bundledTextures.TryGetValue(sourceTexture, out string? packagePath))
                {
                    var info = new FileInfo(sourceTexture);
                    if (info.Length < 0 || info.Length > 512L * 1024 * 1024 ||
                        bundledTextureBytes > 512L * 1024 * 1024 - info.Length)
                        throw new InvalidDataException("Bundled source textures exceed the 512 MiB package limit.");

                    string extension = Path.GetExtension(sourceTexture).ToLowerInvariant();
                    if (extension.Length > 16 || extension.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '.'))
                        extension = ".bin";
                    string fileName = $"texture_{nextTextureId++:D4}{extension}";
                    packagePath = $"textures/{fileName}";
                    bundledTextures.Add(sourceTexture, packagePath);
                    bundledTextureLengths.Add(sourceTexture, info.Length);
                    bundledTextureBytes = checked(bundledTextureBytes + info.Length);
                }
                samplers.Add(sampler with { RelativePath = packagePath });
            }
            bundledMaterials.Add(materialBinding with { Samplers = samplers });
        }
        package = package with
        {
            Materials = bundledMaterials,
            Limitations = package.Limitations.Concat(new[]
            {
                "Referenced source textures are bundled unchanged under textures/; this is not Xenos tiling, endian conversion, mip packing or native GPU texture output."
            }).ToArray()
        };

        string fullOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string parentDirectory = Path.GetDirectoryName(fullOutput)
            ?? throw new InvalidDataException("Shader package output has no parent directory.");
        // Check existing ancestors before creation so a linked parent is never traversed.
        FileSystemPathSafety.RejectReparsePoints(parentDirectory, "Shader package output");
        Directory.CreateDirectory(parentDirectory);
        // Recheck after creation to detect a path replaced during the create operation.
        FileSystemPathSafety.RejectReparsePoints(parentDirectory, "Shader package output");
        if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
            throw new IOException("Shader package output already exists; choose a new directory.");

        // Build the complete package, including both manifests, under a sibling staging
        // directory. The final output path becomes visible only after every file is ready.
        string stagingDirectory = fullOutput + ".staging-" + Guid.NewGuid().ToString("N");
        string stagedManifest = Path.Combine(stagingDirectory, "asset-pipeline-manifest.json");
        string temporaryManifest = stagedManifest + ".tmp-" + Guid.NewGuid().ToString("N");
        string manifestPath = Path.Combine(fullOutput, "asset-pipeline-manifest.json");
        try
        {
            Xbox360MaterialShaderGenerator.WritePackage(package, stagingDirectory, cancellationToken);
            string stagedTextureDirectory = Path.Combine(stagingDirectory, "textures");
            if (bundledTextures.Count > 0) Directory.CreateDirectory(stagedTextureDirectory);
            long copiedTextureBytes = 0;
            var textureFileRecords = new List<Xbox360BundledTextureRecord>(bundledTextures.Count);
            foreach (var (sourceTexture, packagePath) in bundledTextures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string destination = Path.Combine(stagingDirectory, packagePath.Replace('/', Path.DirectorySeparatorChar));
                using var input = new FileStream(sourceTexture, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.SequentialScan);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[128 * 1024];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    copiedTextureBytes = checked(copiedTextureBytes + read);
                    if (copiedTextureBytes > 512L * 1024 * 1024)
                        throw new InvalidDataException("Bundled source textures exceed the 512 MiB package limit.");
                    output.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                }
                long expectedLength = bundledTextureLengths[sourceTexture];
                if (input.Length != expectedLength || output.Length != expectedLength)
                    throw new IOException($"Source texture '{Path.GetFileName(sourceTexture)}' changed while it was being bundled.");
                textureFileRecords.Add(new Xbox360BundledTextureRecord(
                    packagePath, Path.GetFileName(sourceTexture), output.Length,
                    Convert.ToHexString(hash.GetHashAndReset())));
            }
            if (copiedTextureBytes != bundledTextureBytes)
                throw new IOException("Bundled texture byte count changed during package generation.");

            var manifest = new
            {
                Schema = "PortingStudio.Xbox360MaterialAssetPipeline.v1",
                GeneratedUtc = DateTimeOffset.UtcNow,
                MtlFileName = Path.GetFileName(mtlPath),
                PsmbFileName = Path.GetFileName(psmbPath),
                SourceIntegrityAlgorithm = "SHA-256",
                SourceAssets = new { Mtl = mtlSourceRecord, Psmb = psmbSourceRecord },
                PsmbVersion = mesh.Version,
                Submeshes = submeshBindings,
                MatchedSubmeshes = matched,
                NormalMappedSubmeshes = normalMapped,
                BundledTextures = bundledTextures.Count,
                BundledTextureBytes = bundledTextureBytes,
                TextureIntegrityAlgorithm = "SHA-256",
                TextureFiles = textureFileRecords,
                Materials = package.Materials,
                Warnings = warnings,
                Limitations = package.Limitations
            };
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(temporaryManifest,
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryManifest, stagedManifest, false);
            cancellationToken.ThrowIfCancellationRequested();

            // Verify every referenced shader and every bundled texture hash while
            // the package is still isolated in staging; publish only a verified tree.
            _ = Xbox360MaterialAssetPackageVerifier.Verify(stagingDirectory, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
                throw new IOException("Shader package output appeared during generation; refusing to overwrite it.");
            Directory.Move(stagingDirectory, fullOutput);
        }
        finally
        {
            try { if (File.Exists(temporaryManifest)) File.Delete(temporaryManifest); } catch { }
            try { if (Directory.Exists(stagingDirectory)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    stagingDirectory, "Material asset pipeline staging cleanup"); } catch { }
        }

        return new(fullOutput, manifestPath, mesh.Version, mesh.Submeshes.Count,
            matched, normalMapped, package.Shaders.Count, package.Materials.Count,
            warnings, package.Limitations, bundledTextures.Count, bundledTextureBytes);
    }
    private static bool SameSourceRevision(
        Xbox360SourceAssetRecord before,
        Xbox360SourceAssetRecord after) =>
        before.Bytes == after.Bytes &&
        string.Equals(before.Sha256, after.Sha256, StringComparison.Ordinal);

    private static Xbox360SourceAssetRecord ComputeSourceAssetRecord(
        string path, string assetType, CancellationToken cancellationToken)
    {
        string fullPath = Path.GetFullPath(path);
        FileSystemPathSafety.RejectReparsePoints(fullPath, assetType + " source");
        var info = new FileInfo(fullPath);
        if (!info.Exists)
            throw new FileNotFoundException(assetType + " source file was not found.", fullPath);
        const long MaximumSourceAssetBytes = 512L * 1024 * 1024;
        if (info.Length < 0 || info.Length > MaximumSourceAssetBytes)
            throw new InvalidDataException(assetType + " source exceeds the 512 MiB integrity-hash limit.");

        long expectedLength = info.Length;
        using var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        long total = 0;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total = checked(total + read);
            if (total > MaximumSourceAssetBytes)
                throw new InvalidDataException(assetType + " source grew beyond the 512 MiB integrity-hash limit.");
            hash.AppendData(buffer, 0, read);
        }

        if (total != expectedLength || input.Length != expectedLength)
            throw new IOException(assetType + " source changed while its integrity hash was calculated.");

        cancellationToken.ThrowIfCancellationRequested();
        return new Xbox360SourceAssetRecord(
            Path.GetFileName(fullPath), total, Convert.ToHexString(hash.GetHashAndReset()));
    }

}

public sealed record Xbox360SubmeshMaterialBinding(
    int SubmeshIndex, string MaterialName, bool HasMaterialBinding,
    string? VertexShader, string? PixelShader, bool RequiresTangents,
    int VertexCount, int TriangleCount);

public sealed record Xbox360MaterialAssetPipelineResult(
    string OutputDirectory, string ManifestPath, ushort PsmbVersion, int Submeshes,
    int MatchedSubmeshes, int NormalMappedSubmeshes,
    int ShaderFiles, int Materials, IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Limitations, int BundledTextures = 0, long BundledTextureBytes = 0);


public sealed record Xbox360BundledTextureRecord(
    string PackagePath, string SourceFileName, long Bytes, string Sha256);

public sealed record Xbox360SourceAssetRecord(string FileName, long Bytes, string Sha256);
