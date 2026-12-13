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
        string fullOutput = Path.GetFullPath(outputDirectory);
        Xbox360MaterialShaderGenerator.WritePackage(package, fullOutput, cancellationToken);
        string manifestPath = Path.Combine(fullOutput, "asset-pipeline-manifest.json");
        string temporaryManifest = manifestPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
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
            File.Move(temporaryManifest, manifestPath, false);
        }
        finally
        {
            try { if (File.Exists(temporaryManifest)) File.Delete(temporaryManifest); } catch { }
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
