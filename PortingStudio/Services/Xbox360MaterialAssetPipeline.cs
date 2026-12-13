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
        foreach (IndexedMeshSubmesh submesh in mesh.Submeshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!shadersByName.TryGetValue(submesh.MaterialName, out Xbox360MaterialBinding? binding))
            {
                warnings.Add($"PSMB submesh '{submesh.MaterialName}' has no matching MTL material.");
                continue;
            }
            matched++;
            if (!binding.RequiresTangents) continue;
            normalMapped++;
            if (mesh.Version < 2 || submesh.Tangents is null || submesh.Tangents.Count != submesh.Vertices.Count)
                throw new InvalidDataException($"Normal-mapped submesh '{submesh.MaterialName}' requires a complete PSMB v2 tangent frame. Re-export the OBJ as PSMB v2.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        Xbox360MaterialShaderGenerator.WritePackage(package, outputDirectory, cancellationToken);
        return new(Path.GetFullPath(outputDirectory), mesh.Version, mesh.Submeshes.Count,
            matched, normalMapped, package.Shaders.Count, package.Materials.Count,
            warnings, package.Limitations);
    }
}

public sealed record Xbox360MaterialAssetPipelineResult(
    string OutputDirectory, ushort PsmbVersion, int Submeshes,
    int MatchedSubmeshes, int NormalMappedSubmeshes,
    int ShaderFiles, int Materials, IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Limitations);
