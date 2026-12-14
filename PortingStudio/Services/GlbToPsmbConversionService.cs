namespace PortingStudio.Services;

public sealed record GlbGeometryImportSummary(
    int MeshesImported,
    int PrimitivesImported,
    int VerticesWritten,
    int TrianglesWritten,
    IReadOnlyList<string> Warnings);

public sealed record GlbToPsmbConversionResult(
    string SourceGlbPath,
    string OutputPsmbPath,
    GlbGeometryImportSummary GeometryImport,
    IndexedMeshVerifiedExportResult MeshExport,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Converts the supported embedded GLB triangle subset through OBJ into a
/// read-back-validated PSMB intermediate. PSMB is not an Xbox 360-native format.
/// </summary>
public sealed class GlbToPsmbConversionService
{
    public GlbToPsmbConversionResult Convert(
        string glbPath,
        string outputPsmbPath,
        MeshCoordinateTransform? transform = null,
        IndexedMeshExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(glbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPsmbPath);

        string source = Path.GetFullPath(glbPath);
        string destination = Path.GetFullPath(outputPsmbPath);
        if (!Path.GetExtension(destination).Equals(".psmb", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The output file must use the .psmb extension.", nameof(outputPsmbPath));
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("GLB conversion cannot overwrite its source file.");
        if (!File.Exists(source))
            throw new FileNotFoundException("The GLB source was not found.", source);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("The PSMB output already exists.");

        FileSystemPathSafety.RejectReparsePoints(source, "GLB conversion source");
        FileSystemPathSafety.RejectReparsePoints(destination, "GLB conversion output path");

        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidOperationException("The PSMB output directory could not be determined.");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB conversion output directory");

        string staging = Path.Combine(parent, ".portingstudio-glb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        string temporaryObj = Path.Combine(staging, "geometry.obj");
        string temporaryPsmb = Path.Combine(staging, "geometry.psmb");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            GlbGeometryImportResult geometry = new GlbGeometryImporter()
                .ExportObj(source, temporaryObj, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            IndexedMeshVerifiedExportResult mesh = new IndexedMeshBufferExporter()
                .ExportWithReadBackValidation(
                    temporaryObj, temporaryPsmb, transform, options, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("The PSMB output was created by another process during conversion.");

            // Same-directory rename publishes only the fully read-back-validated file.
            File.Move(temporaryPsmb, destination);
            IndexedMeshExportResult published = mesh.Export with { OutputPath = destination };
            var publishedMesh = mesh with { Export = published };
            var warnings = geometry.Warnings
                .Concat(mesh.ValidationIssues)
                .Append("The PSMB output is an application-defined intermediate, not an Xbox 360-native mesh resource.")
                .Append("GLB scene-node transforms, materials, skins, morph targets and animations are not converted.")
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var geometrySummary = new GlbGeometryImportSummary(
                geometry.MeshesImported,
                geometry.PrimitivesImported,
                geometry.VerticesWritten,
                geometry.TrianglesWritten,
                geometry.Warnings);
            return new GlbToPsmbConversionResult(
                source, destination, geometrySummary, publishedMesh, warnings);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, true);
            }
            catch
            {
                // Staging cleanup must not mask the conversion result or original failure.
            }
        }
    }
}
