using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDatPreparationPipelineResult(
    string SourceFile,
    string OutputDirectory,
    string HeaderFormat,
    long SourceBytes,
    int PhysicalRecordsDiscovered,
    int LogicalFilesDiscovered,
    int DecodedRecordsWritten,
    int DecodedRecordsVerified,
    int StoredSourceRangesVerified,
    int RecognizedAssets,
    int UnknownAssets,
    int LogicalFilesWritten,
    int LogicalFilesVerified,
    string PipelineReportPath,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Runs the supported CC4 preparation stages as one staged operation:
/// metadata inspection, record decompression, signature inventory and
/// conservative resolved-path extraction. It does not decode proprietary
/// mesh/animation resources or decrypt PS4 packages.
/// </summary>
public sealed class TtGamesDatPreparationPipelineService
{
    public const string ReportFileName = "preparation-pipeline.json";

    public TtGamesDatPreparationPipelineResult Prepare(
        string datPath,
        string outputDirectory,
        string? hdrPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(datPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("TT Games DAT source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "TT Games DAT source");

        string? headerSource = string.IsNullOrWhiteSpace(hdrPath)
            ? (File.Exists(Path.ChangeExtension(source, ".hdr"))
                ? Path.ChangeExtension(source, ".hdr")
                : null)
            : Path.GetFullPath(hdrPath);
        if (headerSource is not null)
        {
            if (!File.Exists(headerSource))
                throw new FileNotFoundException("TT Games HDR metadata source was not found.", headerSource);
            FileSystemPathSafety.RejectReparsePoints(headerSource, "TT Games HDR source");
        }

        string destination = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Preparation output already exists; existing files are never overwritten.");
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidDataException("Preparation output must have a verifiable parent directory.");
        FileSystemPathSafety.RejectReparsePoints(parent, "DAT preparation output parent");
        Directory.CreateDirectory(parent);
        FileSystemPathSafety.RejectReparsePoints(parent, "DAT preparation output parent");

        // Hold read-only handles for the complete pipeline so the DAT/HDR cannot
        // be modified between metadata inspection and payload extraction.
        using var datReadLock = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.RandomAccess);
        using FileStream? hdrReadLock = headerSource is null ? null : new FileStream(
            headerSource, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.RandomAccess);
        long sourceLength = datReadLock.Length;
        long headerLength = hdrReadLock?.Length ?? 0;

        string staging = Path.Combine(
            parent, "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".partial");
        Directory.CreateDirectory(staging);
        FileSystemPathSafety.RejectReparsePoints(staging, "DAT preparation staging directory");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            TtGamesDatHeaderReport header = new TtGamesDatHeaderInspector().Inspect(
                source, headerSource, cancellationToken);
            if (!string.Equals(header.Format, "CC4/0TAD", StringComparison.Ordinal))
                throw new NotSupportedException(
                    $"The combined preparation pipeline currently requires a structurally recognized CC4/0TAD archive; detected '{header.Format}'.");
            if (header.PhysicalRecords is not { Count: > 0 } physicalRecords)
                throw new InvalidDataException("CC4 inspection did not expose any physical records.");
            if (header.PhysicalRecordsOmitted != 0)
                throw new InvalidDataException(
                    "CC4 physical record inventory was truncated by the inspector safety cap; full preparation is refused.");
            if (header.LogicalFilesOmitted != 0)
                throw new InvalidDataException(
                    "CC4 logical filename inventory was truncated by the inspector safety cap; full preparation is refused.");

            IReadOnlyList<TtGamesDatLogicalFile> logicalFiles =
                header.LogicalFiles ?? Array.Empty<TtGamesDatLogicalFile>();
            string decodedDirectory = Path.Combine(staging, "decoded-records");
            TtGamesDatDecodedExtractionReport decoded =
                new TtGamesDatDecodedRecordExtractor().Extract(
                    source, physicalRecords, decodedDirectory, cancellationToken, logicalFiles);
            TtGamesDatDecodedVerificationReport decodedVerification =
                new TtGamesDatDecodedRecordVerifier().Verify(
                    decodedDirectory, source, cancellationToken);
            if (!decodedVerification.IsValid ||
                decodedVerification.RecordsVerified != decoded.RecordsWritten ||
                decodedVerification.StoredSourceRangesVerified != decoded.RecordsWritten)
            {
                string issues = string.Join("; ", decodedVerification.Issues.Select(issue =>
                    issue.Code + ": " + issue.Message));
                throw new InvalidDataException(
                    "Decoded DAT output/provenance verification failed before asset identification. " + issues);
            }

            cancellationToken.ThrowIfCancellationRequested();
            TtGamesDecodedAssetInventoryReport inventory =
                new TtGamesDecodedAssetIdentifier().Identify(decodedDirectory, cancellationToken);
            TtGamesDatDecodedVerificationReport finalDecodedVerification =
                new TtGamesDatDecodedRecordVerifier().Verify(
                    decodedDirectory, source, cancellationToken);
            if (!finalDecodedVerification.IsValid ||
                finalDecodedVerification.RecordsVerified != decoded.RecordsWritten ||
                finalDecodedVerification.StoredSourceRangesVerified != decoded.RecordsWritten)
            {
                string issues = string.Join("; ", finalDecodedVerification.Issues.Select(issue =>
                    issue.Code + ": " + issue.Message));
                throw new InvalidDataException(
                    "Decoded records failed their post-inventory integrity check. " + issues);
            }

            cancellationToken.ThrowIfCancellationRequested();
            TtGamesDatLogicalExtractionReport? logical = null;
            string logicalDirectory = Path.Combine(staging, "resolved-files");
            bool hasSupportedMappings = logicalFiles.Any(item =>
                item.HasResolvedName &&
                item.MappingMethod is "chunk2-index-hint" or "name-crc");
            if (hasSupportedMappings)
            {
                logical = new TtGamesDatLogicalFileExtractor().Extract(
                    source, logicalFiles, physicalRecords, logicalDirectory, cancellationToken);
            }
            TtGamesDatLogicalVerificationReport? logicalVerification = logical is null
                ? null
                : new TtGamesDatLogicalExtractionVerifier().Verify(logicalDirectory, cancellationToken);
            if (logical is not null && logicalVerification is not null &&
                (!logicalVerification.IsValid ||
                 logicalVerification.FilesVerified != logical.FilesWritten))
            {
                string issues = string.Join("; ", logicalVerification.Issues.Select(issue =>
                    issue.Code + ": " + issue.Message));
                throw new InvalidDataException(
                    "Resolved logical-file verification failed before publication. " + issues);
            }

            var warnings = new List<string>
            {
                "CC4 logical-to-physical mapping is research-derived and must be validated against authorized samples from the exact game build.",
                "Asset identification is signature-based triage; unknown payloads remain unknown and proprietary mesh/animation decoding is not implied.",
                "Encrypted PS4 PKG/PFS content, unsupported TT Games codecs, native XPR/XG serialization and game-runtime compatibility are outside this pipeline."
            };
            if (logical is null)
                warnings.Add("No logical files had a resolved name and a supported chunk2-index-hint/name-crc mapping; the resolved-files stage was skipped.");
            warnings.AddRange(header.Warnings);
            warnings.AddRange(decoded.Warnings);
            warnings.AddRange(inventory.Warnings);
            if (logical is not null)
                warnings.AddRange(logical.Warnings);

            var report = new
            {
                schemaVersion = 1,
                format = "tt-games-cc4-preparation-pipeline",
                createdUtc = DateTimeOffset.UtcNow,
                sourceFile = Path.GetFileName(source),
                sourceBytes = sourceLength,
                headerSourceFile = headerSource is null ? null : Path.GetFileName(headerSource),
                headerSourceBytes = headerLength,
                headerFormat = header.Format,
                physicalRecordsDiscovered = physicalRecords.Count,
                logicalFilesDiscovered = logicalFiles.Count,
                decodedRecordsWritten = decoded.RecordsWritten,
                decodedRecordsVerified = decodedVerification.RecordsVerified,
                storedSourceRangesVerified = decodedVerification.StoredSourceRangesVerified,
                decodedBytesWritten = decoded.UnpackedBytesWritten,
                recognizedAssets = inventory.RecognizedFiles,
                unknownAssets = inventory.UnknownFiles,
                logicalFilesWritten = logical?.FilesWritten ?? 0,
                logicalFilesVerified = logicalVerification?.FilesVerified ?? 0,
                stages = new object[]
                {
                    new { name = "cc4-metadata-inspection", directory = (string?)null, status = "completed" },
                    new { name = "decoded-records", directory = "decoded-records", status = "completed" },
                    new { name = "decoded-output-and-source-range-verification", directory = "decoded-records", status = "completed" },
                    new { name = "asset-identification", directory = "decoded-records", report = "decoded-records/asset-identification.json", status = "completed" },
                    new { name = "resolved-logical-files", directory = logical is null ? null : "resolved-files", status = logical is null ? "skipped-no-supported-mappings" : "completed" },
                    new { name = "resolved-logical-file-verification", directory = logical is null ? null : "resolved-files", status = logical is null ? "skipped-no-supported-mappings" : "completed" }
                },
                warnings
            };
            string reportPath = Path.Combine(staging, ReportFileName);
            using (var output = new FileStream(
                reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(output, report, new JsonSerializerOptions { WriteIndented = true });
                output.Flush(true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (datReadLock.Length != sourceLength ||
                (hdrReadLock is not null && hdrReadLock.Length != headerLength))
                throw new IOException("DAT or HDR source length changed while the preparation pipeline was running.");
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("Preparation destination appeared while the pipeline was running.");
            Directory.Move(staging, destination);

            return new(
                Path.GetFileName(source), destination, header.Format, sourceLength,
                physicalRecords.Count, logicalFiles.Count, decoded.RecordsWritten,
                decodedVerification.RecordsVerified, decodedVerification.StoredSourceRangesVerified,
                inventory.RecognizedFiles, inventory.UnknownFiles,
                logical?.FilesWritten ?? 0, logicalVerification?.FilesVerified ?? 0,
                Path.Combine(destination, ReportFileName), warnings.AsReadOnly());
        }
        catch
        {
            // Keep rollback best-effort, but do not recursively traverse a
            // staging path that may have been replaced by a reparse point.
            try
            {
                if (Directory.Exists(staging))
                {
                    FileSystemPathSafety.RejectReparsePoints(
                        staging, "TT Games DAT preparation staging cleanup");
                    Directory.Delete(staging, true);
                }
            }
            catch { /* Preserve the original preparation failure. */ }
            throw;
        }
    }
}