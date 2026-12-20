using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbToPsmbAuditManifest(int SchemaVersion, string SourceFileName, long SourceLengthBytes, string SourceSha256, string OutputFileName, long OutputLengthBytes, string OutputSha256, int MeshesImported, int PrimitivesImported, int VerticesWritten, int TrianglesWritten, bool ProductionReaderValidationPassed, IReadOnlyList<string> Limitations);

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
    IReadOnlyList<string> Warnings,
    string AuditManifestPath,
    GlbToPsmbAuditManifest AuditManifest);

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
        string auditPath = destination + ".json";
        if (File.Exists(destination) || Directory.Exists(destination) || File.Exists(auditPath) || Directory.Exists(auditPath))
            throw new IOException("The PSMB output or its audit manifest already exists.");

        FileSystemPathSafety.RejectReparsePoints(source, "GLB conversion source");
        FileSystemPathSafety.RejectReparsePoints(destination, "GLB conversion output path");
        FileSystemPathSafety.RejectReparsePoints(auditPath, "GLB conversion audit output path");

        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidOperationException("The PSMB output directory could not be determined.");
        // Reject linked ancestors before directory creation, then verify the
        // created path again before placing staging files beneath it.
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB conversion output directory");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "GLB conversion output directory");

        string sourceHashBefore = HashFile(source, cancellationToken);
        long sourceLength = new FileInfo(source).Length;
        string staging = Path.Combine(parent, ".portingstudio-glb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "GLB conversion staging directory");
        string temporaryObj = Path.Combine(staging, "geometry.obj");
        string temporaryPsmb = Path.Combine(staging, "geometry.psmb");
        string temporaryAudit = Path.Combine(staging, "geometry.psmb.json");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            GlbGeometryImportResult geometry = new GlbGeometryImporter()
                .ExportObj(source, temporaryObj, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            IndexedMeshVerifiedExportResult mesh = new IndexedMeshBufferExporter()
                .ExportWithReadBackValidation(
                    temporaryObj, temporaryPsmb, transform, options, cancellationToken);
            if (!mesh.IsValid)
                throw new InvalidDataException("The generated PSMB did not pass production-reader validation: " +
                    string.Join("; ", mesh.ValidationIssues));

            cancellationToken.ThrowIfCancellationRequested();
            string sourceHashAfter = HashFile(source, cancellationToken);
            if (!string.Equals(sourceHashBefore, sourceHashAfter, StringComparison.Ordinal))
                throw new IOException("The GLB source changed during conversion; no output was published.");

            string outputHash = HashFile(temporaryPsmb, cancellationToken);
            long outputLength = new FileInfo(temporaryPsmb).Length;
            string[] limitations =
            [
                "PSMB is an application-defined intermediate, not an Xbox 360-native mesh resource.",
                "GLB material properties, skins, morph targets and animations are not embedded in the PSMB mesh payload. Primitive material indices are retained as stable submesh labels; use the GLB material extraction workflow to generate the matching MTL and embedded images.",
                "Only embedded FLOAT POSITION, supported FLOAT/normalized-integer NORMAL and TEXCOORD_0 attributes, and unsigned-byte/short/int indices are decoded; triangle lists, strips and fans are normalized to triangle lists. Sparse accessor overrides are supported.",
                "COLOR_0 vertex colors, TANGENT frames, TEXCOORD_1 and higher UV sets, and custom vertex attributes are omitted from the OBJ/PSMB geometry payload."
            ];
            var audit = new GlbToPsmbAuditManifest(
                1, Path.GetFileName(source), sourceLength, sourceHashBefore,
                Path.GetFileName(destination), outputLength, outputHash,
                geometry.MeshesImported, geometry.PrimitivesImported,
                geometry.VerticesWritten, geometry.TrianglesWritten,
                mesh.IsValid, limitations);
            string auditJson = JsonSerializer.Serialize(audit, new JsonSerializerOptions { WriteIndented = true });
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(temporaryAudit, auditJson, new System.Text.UTF8Encoding(false));

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(destination) || Directory.Exists(destination) ||
                File.Exists(auditPath) || Directory.Exists(auditPath))
                throw new IOException("The PSMB output or its audit manifest was created by another process during conversion.");

            bool meshPublished = false;
            try
            {
                File.Move(temporaryPsmb, destination);
                meshPublished = true;
                File.Move(temporaryAudit, auditPath);
            }
            catch
            {
                if (meshPublished && File.Exists(destination))
                    File.Delete(destination);
                throw;
            }

            IndexedMeshExportResult published = mesh.Export with { OutputPath = destination };
            var publishedMesh = mesh with { Export = published };
            var warnings = geometry.Warnings
                .Concat(mesh.ValidationIssues)
                .Concat(limitations)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var geometrySummary = new GlbGeometryImportSummary(
                geometry.MeshesImported,
                geometry.PrimitivesImported,
                geometry.VerticesWritten,
                geometry.TrianglesWritten,
                geometry.Warnings);
            return new GlbToPsmbConversionResult(
                source, destination, geometrySummary, publishedMesh, warnings, auditPath, audit);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "GLB-to-PSMB staging cleanup");
            }
            catch
            {
                // Staging cleanup must not mask the conversion result or original failure.
            }
        }
    }
    
    private static string HashFile(string path, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return System.Convert.ToHexString(hash.GetHashAndReset());
    }

}
