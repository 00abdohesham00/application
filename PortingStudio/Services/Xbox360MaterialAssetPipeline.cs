using System.Text.Json;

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

        MaterialConversionResult parsed = _materials.Inspect(mtlPath, assetRootDirectory, cancellationToken);
        IReadOnlyList<ConvertedMaterialDescription> descriptions = parsed.MaterialDescriptions
            ?? throw new InvalidDataException("MTL inspection returned no material descriptions.");
        IndexedMeshBufferDocument mesh = _meshes.Read(psmbPath, cancellationToken);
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
        string fullOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string parentDirectory = Path.GetDirectoryName(fullOutput)
            ?? throw new InvalidDataException("Shader package output has no parent directory.");
        Directory.CreateDirectory(parentDirectory);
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
            var manifest = new
            {
                Schema = "PortingStudio.Xbox360MaterialAssetPipeline.v1",
                GeneratedUtc = DateTimeOffset.UtcNow,
                MtlFileName = Path.GetFileName(mtlPath),
                PsmbFileName = Path.GetFileName(psmbPath),
                PsmbVersion = mesh.Version,
                Submeshes = submeshBindings,
                MatchedSubmeshes = matched,
                NormalMappedSubmeshes = normalMapped,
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
            if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
                throw new IOException("Shader package output appeared during generation; refusing to overwrite it.");
            Directory.Move(stagingDirectory, fullOutput);
        }
        finally
        {
            try { if (File.Exists(temporaryManifest)) File.Delete(temporaryManifest); } catch { }
            try { if (Directory.Exists(stagingDirectory)) Directory.Delete(stagingDirectory, true); } catch { }
        }

        return new(fullOutput, manifestPath, mesh.Version, mesh.Submeshes.Count,
            matched, normalMapped, package.Shaders.Count, package.Materials.Count,
            warnings, package.Limitations);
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
    IReadOnlyList<string> Limitations);
