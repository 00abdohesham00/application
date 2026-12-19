namespace PortingStudio.Services;

public sealed record PreparedPackageGeometryPipelineResult(
    string PackageRoot,
    PreparedPackageMeshConversionResult MeshConversion,
    PreparedPackageMaterialShaderBatchResult MaterialShaders,
    PreparedPackageDdsTextureBatchResult Textures,
    PreparedPackageVertexStreamBatchResult VertexStreams,
    Xbox360PreparedPackageReadinessReport Readiness,
    DateTimeOffset CompletedUtc);

/// <summary>
/// Runs the prepared-package static geometry path as one user operation:
/// OBJ -> read-back-validated PSMB -> independently verified vertex/index
/// stream packages -> aggregate readiness audit. Outputs remain intermediate
/// formats and are not native Xbox 360 resources.
/// </summary>
public sealed class PreparedPackageGeometryPipelineService
{
    public async Task<PreparedPackageGeometryPipelineResult> ConvertAsync(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Prepared package directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(root, "Geometry pipeline package root");

        // Validate the complete source dependency graph before publishing any
        // geometry output. This catches missing MTL/texture and malformed
        // supported skeletal sidecars before the conversion stages begin.
        PreparedPackageSemanticValidationResult semantic =
            new PreparedPackageSemanticValidator().Validate(root, cancellationToken);
        if (!semantic.IsValid)
            throw new InvalidDataException(
                "Prepared-package semantic preflight failed; geometry outputs were not created: " +
                string.Join("; ", semantic.Issues.Take(64)));

        string preparationRoot = Path.Combine(root, "Xbox360-Preparation");
        string meshOutput = Path.Combine(preparationRoot, "IntermediateMeshes");
        string materialOutput = Path.Combine(preparationRoot, "MaterialShaders");
        string textureOutput = Path.Combine(preparationRoot, "TextureMipPackages");
        string vertexOutput = Path.Combine(preparationRoot, "VertexStreams");
        if (File.Exists(preparationRoot) || Directory.Exists(meshOutput) ||
            File.Exists(meshOutput) || Directory.Exists(materialOutput) || File.Exists(materialOutput) ||
            Directory.Exists(textureOutput) || File.Exists(textureOutput) ||
            Directory.Exists(vertexOutput) || File.Exists(vertexOutput))
            throw new IOException(
                "The prepared package already contains geometry pipeline outputs. Use a fresh package or audit the existing outputs.");

        bool meshPublished = false;
        bool materialPublished = false;
        bool texturePublished = false;
        bool vertexPublished = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageMeshConversionResult meshes =
                await new PreparedPackageMeshConversionService().ConvertAsync(root, cancellationToken)
                    .ConfigureAwait(false);
            meshPublished = true;

            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageMeshConversionVerificationResult meshVerification =
                new PreparedPackageMeshConversionReportVerifier().Verify(root, cancellationToken);
            if (!meshVerification.IsValid ||
                meshVerification.FilesVerified != meshes.ModelsConverted)
                throw new InvalidDataException(
                    "The PSMB batch did not pass independent report verification: " +
                    string.Join("; ", meshVerification.Issues.Take(32)));

            PreparedPackageMaterialShaderBatchResult materialShaders =
                await new PreparedPackageMaterialShaderBatchService()
                    .GenerateAsync(root, meshes, cancellationToken).ConfigureAwait(false);
            materialPublished = materialShaders.PackagesGenerated > 0;

            PreparedPackageDdsTextureBatchResult textures =
                await new PreparedPackageDdsTextureBatchService()
                    .ConvertAsync(root, cancellationToken).ConfigureAwait(false);
            texturePublished = textures.SourcesDiscovered > 0;

            PreparedPackageVertexStreamBatchResult streams =
                await new PreparedPackageVertexStreamBatchService().ConvertAsync(root, cancellationToken)
                    .ConfigureAwait(false);
            vertexPublished = true;

            cancellationToken.ThrowIfCancellationRequested();
            PreparedPackageVertexStreamBatchVerificationResult streamVerification =
                new PreparedPackageVertexStreamBatchReportVerifier().Verify(root, cancellationToken);
            if (!streamVerification.IsValid ||
                streamVerification.PackagesVerified != streams.ModelsConverted)
                throw new InvalidDataException(
                    "The vertex-stream batch did not pass independent report verification: " +
                    string.Join("; ", streamVerification.Issues.Take(32)));

            Xbox360PreparedPackageReadinessReport readiness =
                new Xbox360PreparedPackageReadinessAuditor().Audit(root, cancellationToken);
            bool meshPass = readiness.Findings.Any(finding =>
                finding.Category == "Intermediate mesh conversion" && finding.Status == "PASS");
            bool vertexPass = readiness.Findings.Any(finding =>
                finding.Category == "Vertex-stream batch reconciliation" && finding.Status == "PASS");
            bool materialPass = materialShaders.PackagesGenerated == 0 ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "Material and shader bindings" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "Material and shader bindings" && finding.Status == "FAIL"));
            bool texturePass = textures.SourcesDiscovered == 0 ||
                (readiness.Findings.Any(finding =>
                    finding.Category == "DDS texture batch reconciliation" && finding.Status == "PASS") &&
                 !readiness.Findings.Any(finding =>
                    finding.Category == "DDS texture batch reconciliation" && finding.Status == "FAIL"));
            if (!meshPass || !vertexPass || !materialPass || !texturePass)
                throw new InvalidDataException(
                    "The aggregate package readiness audit did not confirm both geometry stages. " +
                    string.Join("; ", readiness.Findings
                        .Where(finding => finding.Status == "FAIL")
                        .Select(finding => finding.Category + ": " + finding.Summary)
                        .Take(32)));

            return new PreparedPackageGeometryPipelineResult(
                root, meshes, materialShaders, textures, streams, readiness, DateTimeOffset.UtcNow);
        }
        catch
        {
            // Only remove output directories that this invocation successfully
            // published. Never recursively clean the user's original package.
            if (texturePublished && Directory.Exists(textureOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(textureOutput, "Geometry pipeline rollback output");
                    Directory.Delete(textureOutput, true);
                }
                catch { }
            }
            if (materialPublished && Directory.Exists(materialOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(materialOutput, "Geometry pipeline rollback output");
                    Directory.Delete(materialOutput, true);
                }
                catch { }
            }
            if (vertexPublished && Directory.Exists(vertexOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(vertexOutput, "Geometry pipeline rollback output");
                    Directory.Delete(vertexOutput, true);
                }
                catch { }
            }
            if (meshPublished && Directory.Exists(meshOutput))
            {
                try
                {
                    FileSystemPathSafety.RejectReparsePoints(meshOutput, "Geometry pipeline rollback output");
                    Directory.Delete(meshOutput, true);
                }
                catch { }
            }
            throw;
        }
    }
}
