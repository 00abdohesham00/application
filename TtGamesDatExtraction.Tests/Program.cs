using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Cryptography;
using System.Text.Json;
using System.Buffers.Binary;
using System.IO.Compression;
using PortingStudio.Services;

string root = Path.Combine(Path.GetTempPath(), "TtGamesOpaqueExtraction_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int passed = 0, failed = 0;
try
{
    byte[] payload = Enumerable.Range(0, 512).Select(value => (byte)(value % 251)).ToArray();
    string dat = Path.Combine(root, "GAME.DAT");
    File.WriteAllBytes(dat, payload);

    string cc4HeaderPath = Path.Combine(root, "GAME.HDR");
    File.WriteAllBytes(cc4HeaderPath, BuildCc4Header(128, 4, 4));
    TtGamesDatHeaderReport cc4Report =
        new TtGamesDatHeaderInspector().Inspect(dat, cc4HeaderPath);
    Check("Recognizes a bounded CC4/0TAD companion header and decodes its physical record range",
        cc4Report.Format == "CC4/0TAD" && cc4Report.FormatVersion == 2 &&
        cc4Report.FileCount == 1 && cc4Report.PhysicalRecords is { Count: 1 } validRecords &&
        validRecords[0].PayloadOffset == 128 && validRecords[0].StoredSize == 4 &&
        validRecords[0].UnpackedSize == 4 && validRecords[0].IsWithinDatBounds);
    foreach (int recordType in new[] { -13, -12, -10, -9 })
    {
        uint expectedOffset = recordType == -9 ? 384u : 128u;
        File.WriteAllBytes(cc4HeaderPath, BuildCc4Header(expectedOffset, 4, 8, recordType));
        TtGamesDatHeaderReport typedRecordReport =
            new TtGamesDatHeaderInspector().Inspect(dat, cc4HeaderPath);
        TtGamesDatPhysicalRecord? typedRecord = typedRecordReport.PhysicalRecords?.SingleOrDefault();
        Check($"Decodes CC4 physical record layout type {recordType} including compressed-size metadata",
            typedRecord is not null && typedRecord.PayloadOffset == expectedOffset &&
            typedRecord.StoredSize == 4 && typedRecord.UnpackedSize == 8 &&
            typedRecord.IsCompressed && typedRecord.IsWithinDatBounds &&
            typedRecordReport.PhysicalRecordType == recordType &&
            typedRecordReport.PhysicalRecordCount == 1 &&
            typedRecordReport.PhysicalRecordSizeBytes == (recordType == -10 ? 12 : 16) &&
            !string.IsNullOrWhiteSpace(typedRecordReport.PhysicalRecordLayout));
    }
    string namedHeaderPath = Path.Combine(root, "NAMED.HDR");
    File.WriteAllBytes(namedHeaderPath, BuildCc4NamedHeader());
    TtGamesDatHeaderReport namedCc4Report =
        new TtGamesDatHeaderInspector().Inspect(dat, namedHeaderPath);
    Check("Resolves CC4v2 name-graph paths and maps logical files through Chunk2 index hints",
        namedCc4Report.LogicalFiles is { Count: 1 } namedFiles &&
        namedFiles[0].ArchivePath == "characters\\hero.mesh" &&
        namedFiles[0].PhysicalRecordIndex == 0 &&
        namedFiles[0].HasResolvedName &&
        namedFiles[0].MappingMethod == "chunk2-index-hint");
    File.WriteAllBytes(cc4HeaderPath, BuildCc4Header(510, 8, 8));
    TtGamesDatHeaderReport outOfBoundsCc4 =
        new TtGamesDatHeaderInspector().Inspect(dat, cc4HeaderPath);
    Check("Flags CC4 physical payload ranges that extend beyond the DAT file",
        outOfBoundsCc4.PhysicalRecords is { Count: 1 } outOfBoundsRecords &&
        !outOfBoundsRecords[0].IsWithinDatBounds &&
        outOfBoundsCc4.Warnings.Any(warning => warning.Contains("outside the DAT file bounds", StringComparison.OrdinalIgnoreCase)));
    File.WriteAllBytes(cc4HeaderPath, BuildCc4Header(128, 4, 4)[..^1]);
    ExpectFailure("Rejects a truncated CC4 physical record table", () =>
        new TtGamesDatHeaderInspector().Inspect(dat, cc4HeaderPath), typeof(InvalidDataException));
    using (var cancelledHeaderInspection = new CancellationTokenSource())
    {
        cancelledHeaderInspection.Cancel();
        ExpectFailure("Observes cancellation before CC4 header inspection", () =>
            new TtGamesDatHeaderInspector().Inspect(dat, cc4HeaderPath, cancelledHeaderInspection.Token),
            typeof(OperationCanceledException));
    }
    string output = Path.Combine(root, "extracted");
    var records = new[]
    {
        new TtGamesDatPhysicalRecord(7, 100, 32, 64, true, true),
        new TtGamesDatPhysicalRecord(2, 8, 16, 16, false, true)
    };

    TtGamesDatOpaqueExtractionReport report =
        new TtGamesDatOpaqueRecordExtractor().Extract(dat, records, output);
    byte[] record2 = File.ReadAllBytes(Path.Combine(output, "record-00000002.bin"));
    byte[] record7 = File.ReadAllBytes(Path.Combine(output, "record-00000007.bin"));
    Check("Copies selected record byte ranges verbatim and orders output by physical index",
        record2.SequenceEqual(payload.AsSpan(8, 16).ToArray()) &&
        record7.SequenceEqual(payload.AsSpan(100, 32).ToArray()) &&
        report.Records.Select(item => item.Index).SequenceEqual(new uint[] { 2, 7 }));
    Check("Writes SHA-256 hashes that match the exact copied bytes",
        report.Records.Single(item => item.Index == 2).Sha256 ==
            Convert.ToHexString(SHA256.HashData(record2)) &&
        report.Records.Single(item => item.Index == 7).Sha256 ==
            Convert.ToHexString(SHA256.HashData(record7)));
    using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")));
    Check("Manifest labels records as opaque stored bytes and does not claim decoded assets",
        manifest.RootElement.GetProperty("interpretation").GetString()!.Contains("not confirmed decoded assets", StringComparison.Ordinal) &&
        report.Limitation.Contains("no decompression", StringComparison.OrdinalIgnoreCase));

    var verifier = new TtGamesDatOpaqueExtractionVerifier();
    var validVerification = verifier.Verify(output);
    Check("Verifier accepts a complete extraction with matching record sizes and SHA-256 hashes",
        validVerification.IsValid && validVerification.RecordsDeclared == 2 &&
        validVerification.RecordsVerified == 2 && validVerification.BytesVerified == 48);

    string duplicateManifestDirectory = Path.Combine(root, "duplicate-manifest");
    Directory.CreateDirectory(duplicateManifestDirectory);
    string duplicatePropertyManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"format\":", "\"Format\":\"unexpected\",\"format\":", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(duplicateManifestDirectory, "manifest.json"), duplicatePropertyManifest);
    ExpectFailure("Rejects case-variant duplicate manifest properties", () =>
        verifier.Verify(duplicateManifestDirectory), typeof(InvalidDataException));

    string unknownRootDirectory = Path.Combine(root, "unknown-root-property");
    Directory.CreateDirectory(unknownRootDirectory);
    string unknownRootManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"records\": [", "\"unexpected\": true,\n  \"records\": [", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(unknownRootDirectory, "manifest.json"), unknownRootManifest);
    ExpectFailure("Rejects unknown root manifest properties", () =>
        verifier.Verify(unknownRootDirectory), typeof(InvalidDataException));

    string unknownRecordDirectory = Path.Combine(root, "unknown-record-property");
    Directory.CreateDirectory(unknownRecordDirectory);
    string unknownRecordManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"Index\": 2,", "\"Index\": 2,\n      \"Unexpected\": true,", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(unknownRecordDirectory, "manifest.json"), unknownRecordManifest);
    ExpectFailure("Rejects unknown record manifest properties", () =>
        verifier.Verify(unknownRecordDirectory), typeof(InvalidDataException));
    string unsafeSourceDirectory = Path.Combine(root, "unsafe-source-name");
    Directory.CreateDirectory(unsafeSourceDirectory);
    string unsafeSourceManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"sourceFile\": \"GAME.DAT\"", "\"sourceFile\": \"../GAME.DAT\"", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(unsafeSourceDirectory, "manifest.json"), unsafeSourceManifest);
    ExpectFailure("Rejects source filenames containing directory traversal", () =>
        verifier.Verify(unsafeSourceDirectory), typeof(InvalidDataException));

    string negativeLengthDirectory = Path.Combine(root, "negative-source-length");
    Directory.CreateDirectory(negativeLengthDirectory);
    string negativeLengthManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"sourceLength\": 512", "\"sourceLength\": -1", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(negativeLengthDirectory, "manifest.json"), negativeLengthManifest);
    ExpectFailure("Rejects negative source lengths", () =>
        verifier.Verify(negativeLengthDirectory), typeof(InvalidDataException));

    string outOfSourceRangeDirectory = Path.Combine(root, "out-of-source-range");
    Directory.CreateDirectory(outOfSourceRangeDirectory);
    string outOfSourceRangeManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"PayloadOffset\": 100", "\"PayloadOffset\": 500", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(outOfSourceRangeDirectory, "manifest.json"), outOfSourceRangeManifest);
    ExpectFailure("Rejects record ranges beyond the declared source length", () =>
        verifier.Verify(outOfSourceRangeDirectory), typeof(InvalidDataException));
    string inconsistentManifestDirectory = Path.Combine(root, "inconsistent-manifest");
    Directory.CreateDirectory(inconsistentManifestDirectory);
    string inconsistentManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"bytesWritten\": 48", "\"bytesWritten\": 47", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(inconsistentManifestDirectory, "manifest.json"), inconsistentManifest);
    ExpectFailure("Rejects manifest aggregate byte totals that disagree with record sizes", () =>
        verifier.Verify(inconsistentManifestDirectory), typeof(InvalidDataException));

    using (var cancelledVerification = new CancellationTokenSource())
    {
        cancelledVerification.Cancel();
        ExpectFailure("Observes cancellation before manifest verification", () =>
            verifier.Verify(output, cancelledVerification.Token), typeof(OperationCanceledException));
    }

    string excessiveDepthDirectory = Path.Combine(root, "excessive-json-depth");
    Directory.CreateDirectory(excessiveDepthDirectory);
    string deeplyNestedValue = new string('[', 40) + "0" + new string(']', 40);
    string excessiveDepthManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("\"records\": [", "\"nested\": " + deeplyNestedValue + ",\n  \"records\": [", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(excessiveDepthDirectory, "manifest.json"), excessiveDepthManifest);
    ExpectFailure("Rejects manifests whose JSON nesting exceeds the verifier depth limit", () =>
        verifier.Verify(excessiveDepthDirectory), typeof(JsonException));

    string wrongRootDirectory = Path.Combine(root, "wrong-root-kind");
    Directory.CreateDirectory(wrongRootDirectory);
    File.WriteAllText(Path.Combine(wrongRootDirectory, "manifest.json"), "[]");
    ExpectFailure("Rejects a manifest whose JSON root is not an object", () =>
        verifier.Verify(wrongRootDirectory), typeof(InvalidDataException));
    string invalidHashDirectory = Path.Combine(root, "invalid-hash-manifest");
    Directory.CreateDirectory(invalidHashDirectory);
    string invalidHashManifest = File.ReadAllText(Path.Combine(output, "manifest.json"));
    string validRecordHash = report.Records.Single(item => item.Index == 2).Sha256;
    invalidHashManifest = invalidHashManifest.Replace(validRecordHash, new string('Z', 64), StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(invalidHashDirectory, "manifest.json"), invalidHashManifest);
    ExpectFailure("Rejects non-hexadecimal SHA-256 manifest values", () =>
        verifier.Verify(invalidHashDirectory), typeof(InvalidDataException));

    File.WriteAllBytes(Path.Combine(output, "record-00000002.bin"), new byte[15]);
    var sizeMismatchVerification = verifier.Verify(output);
    Check("Verifier detects record files whose stored size differs from the manifest",
        !sizeMismatchVerification.IsValid &&
        sizeMismatchVerification.Issues.Any(issue => issue.Code == "size-mismatch"));
    File.WriteAllBytes(Path.Combine(output, "record-00000002.bin"), record2);

    File.WriteAllBytes(Path.Combine(output, "record-00000002.bin"), new byte[16]);
    var tamperedVerification = verifier.Verify(output);
    Check("Verifier detects a record whose bytes were modified after extraction",
        !tamperedVerification.IsValid &&
        tamperedVerification.Issues.Any(issue => issue.Code == "hash-mismatch"));
    File.WriteAllBytes(Path.Combine(output, "record-00000002.bin"), record2);

    File.Delete(Path.Combine(output, "record-00000007.bin"));
    var missingVerification = verifier.Verify(output);
    Check("Verifier detects a record file missing from the extraction folder",
        !missingVerification.IsValid &&
        missingVerification.Issues.Any(issue => issue.Code == "missing-file"));
    File.WriteAllBytes(Path.Combine(output, "record-00000007.bin"), record7);

    File.WriteAllBytes(Path.Combine(output, "record-99999999.bin"), new byte[] { 1, 2, 3 });
    var extraVerification = verifier.Verify(output);
    Check("Verifier detects unlisted binary files in the extraction folder",
        !extraVerification.IsValid &&
        extraVerification.Issues.Any(issue => issue.Code == "unlisted-file"));
    File.Delete(Path.Combine(output, "record-99999999.bin"));

    File.WriteAllText(Path.Combine(output, "unexpected.txt"), "unlisted");
    var extraTextVerification = verifier.Verify(output);
    Check("Verifier detects unlisted non-binary files", !extraTextVerification.IsValid &&
        extraTextVerification.Issues.Any(issue => issue.Code == "unlisted-file"));
    File.Delete(Path.Combine(output, "unexpected.txt"));

    string nestedDirectory = Path.Combine(output, "unexpected-folder");
    Directory.CreateDirectory(nestedDirectory);
    File.WriteAllText(Path.Combine(nestedDirectory, "hidden.bin"), "unlisted");
    var nestedVerification = verifier.Verify(output);
    Check("Verifier detects unexpected nested directories and their files", !nestedVerification.IsValid &&
        nestedVerification.Issues.Any(issue => issue.Code == "unlisted-directory") &&
        nestedVerification.Issues.Any(issue => issue.Code == "unlisted-file"));
    Directory.Delete(nestedDirectory, recursive: true);

    string unsafeManifestDirectory = Path.Combine(root, "unsafe-manifest");
    Directory.CreateDirectory(unsafeManifestDirectory);
    string unsafeManifest = File.ReadAllText(Path.Combine(output, "manifest.json"))
        .Replace("record-00000002.bin", "../outside.bin", StringComparison.Ordinal);
    File.WriteAllText(Path.Combine(unsafeManifestDirectory, "manifest.json"), unsafeManifest);
    ExpectFailure("Rejects manifest filenames that attempt directory traversal", () =>
        verifier.Verify(unsafeManifestDirectory), typeof(InvalidDataException));

    ExpectFailure("Rejects output overwrite", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat, records, output), typeof(IOException));

    string symlinkTarget = Path.Combine(root, "symlink-target");
    string symlinkParent = Path.Combine(root, "symlink-parent");
    Directory.CreateDirectory(symlinkTarget);
    bool symlinkCreated = false;
    try
    {
        Directory.CreateSymbolicLink(symlinkParent, symlinkTarget);
        symlinkCreated = true;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
    {
        Console.WriteLine("SKIP symbolic-link parent regression (link creation unavailable): " + ex.GetType().Name);
    }
    if (symlinkCreated)
    {
        string linkedOutput = Path.Combine(symlinkParent, "should-not-exist");
        ExpectFailure("Rejects a symbolic-link output parent before creating anything through it", () =>
            new TtGamesDatOpaqueRecordExtractor().Extract(dat, records, linkedOutput), typeof(InvalidDataException));
        Check("Symbolic-link parent rejection creates no destination under the link target",
            !Directory.Exists(Path.Combine(symlinkTarget, "should-not-exist")));
        Directory.Delete(symlinkParent);
    }
    ExpectFailure("Rejects duplicate record indexes", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat,
            [records[0], records[0]], Path.Combine(root, "duplicate")), typeof(InvalidDataException));
    ExpectFailure("Rejects records marked outside DAT bounds", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat,
            [new TtGamesDatPhysicalRecord(9, 500, 20, 20, false, false)],
            Path.Combine(root, "out-of-bounds")), typeof(InvalidDataException));
    ExpectFailure("Rejects ranges that became out of bounds after inspection", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat,
            [new TtGamesDatPhysicalRecord(10, 500, 20, 20, false, true)],
            Path.Combine(root, "changed-source")), typeof(InvalidDataException));
    ExpectFailure("Rejects an individual record larger than the per-record limit", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat,
            [new TtGamesDatPhysicalRecord(11, 0, TtGamesDatOpaqueRecordExtractor.MaximumRecordBytes + 1, 1, true, true)],
            Path.Combine(root, "oversized-record")), typeof(InvalidDataException));
    var aggregateLimitRecords = Enumerable.Range(0, 5)
        .Select(index => new TtGamesDatPhysicalRecord(
            (uint)index, 0, TtGamesDatOpaqueRecordExtractor.MaximumRecordBytes,
            1, true, true)).ToArray();
    ExpectFailure("Rejects aggregate stored bytes above the extraction limit", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat, aggregateLimitRecords,
            Path.Combine(root, "oversized-total")), typeof(InvalidDataException));
    var tooManyRecords = Enumerable.Range(0, TtGamesDatOpaqueRecordExtractor.MaximumRecords + 1)
        .Select(index => new TtGamesDatPhysicalRecord((uint)index, 0, 0, 0, false, true)).ToArray();
    ExpectFailure("Rejects record inventories above the extraction count limit", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat, tooManyRecords,
            Path.Combine(root, "too-many-records")), typeof(InvalidDataException));
    string rollbackOutput = Path.Combine(root, "rollback");
    ExpectFailure("Removes staged files when a later source range fails revalidation", () =>
        new TtGamesDatOpaqueRecordExtractor().Extract(dat,
            [new TtGamesDatPhysicalRecord(1, 8, 8, 8, false, true),
             new TtGamesDatPhysicalRecord(2, 500, 20, 20, false, true)],
            rollbackOutput), typeof(InvalidDataException));
    Check("Failed extraction publishes no destination and removes its partial staging directory",
        !Directory.Exists(rollbackOutput) &&
        !Directory.EnumerateDirectories(root, ".rollback.*.partial").Any());
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        ExpectFailure("Observes cancellation before creating output", () =>
            new TtGamesDatOpaqueRecordExtractor().Extract(dat, records,
                Path.Combine(root, "cancelled"), cancelled.Token), typeof(OperationCanceledException));
        Check("Cancellation leaves no output directory", !Directory.Exists(Path.Combine(root, "cancelled")));
    }


    // End-to-end synthetic CC4 preparation pipeline: HDR metadata + DAT payload.
    byte[] pipelineHdr = BuildCc4NamedHeader();
    string pipelineHdrPath = Path.Combine(root, "pipeline-source.hdr");
    File.WriteAllBytes(pipelineHdrPath, pipelineHdr);
    byte[] pipelineDat = new byte[132];
    new byte[] { 0x4C, 0x45, 0x47, 0x4F }.CopyTo(pipelineDat, 128);
    string pipelineDatPath = Path.Combine(root, "pipeline-source.dat");
    File.WriteAllBytes(pipelineDatPath, pipelineDat);
    string pipelineOutput = Path.Combine(root, "pipeline-output");
    TtGamesDatPreparationPipelineResult pipeline =
        new TtGamesDatPreparationPipelineService().Prepare(
            pipelineDatPath, pipelineOutput, pipelineHdrPath);
    using (JsonDocument pipelineReport = JsonDocument.Parse(
        File.ReadAllText(pipeline.PipelineReportPath)))
    {
        Check("Runs the combined CC4 preparation pipeline through decoded and logical outputs",
            pipeline.PhysicalRecordsDiscovered == 1 &&
            pipeline.DecodedRecordsWritten == 1 &&
            pipeline.DecodedRecordsVerified == 1 &&
            pipeline.StoredSourceRangesVerified == 1 &&
            pipeline.LogicalFilesWritten == 1 &&
            pipeline.LogicalFilesVerified == 1 &&
            File.Exists(Path.Combine(pipelineOutput, "decoded-records", "record-00000000.decoded.bin")) &&
            File.Exists(Path.Combine(pipelineOutput, "decoded-records", "asset-identification.json")) &&
            File.Exists(Path.Combine(pipelineOutput, "resolved-files", "characters", "hero.mesh")) &&
            new TtGamesDatDecodedRecordVerifier().Verify(
                Path.Combine(pipelineOutput, "decoded-records"), pipelineDatPath).IsValid);
        Check("Writes a pipeline manifest with explicit stage status and limitations",
            pipelineReport.RootElement.GetProperty("format").GetString() ==
                "tt-games-cc4-preparation-pipeline" &&
            pipelineReport.RootElement.GetProperty("stages").GetArrayLength() == 6 &&
            pipelineReport.RootElement.GetProperty("warnings").GetArrayLength() >= 3);
    }
    ExpectFailure("Refuses to overwrite an existing CC4 preparation pipeline output", () =>
        new TtGamesDatPreparationPipelineService().Prepare(
            pipelineDatPath, pipelineOutput, pipelineHdrPath), typeof(IOException));
    using (var cancelledPipeline = new CancellationTokenSource())
    {
        cancelledPipeline.Cancel();
        string cancelledPipelineOutput = Path.Combine(root, "cancelled-pipeline-output");
        ExpectFailure("Observes cancellation before CC4 preparation pipeline work", () =>
            new TtGamesDatPreparationPipelineService().Prepare(
                pipelineDatPath, cancelledPipelineOutput, pipelineHdrPath, cancelledPipeline.Token),
            typeof(OperationCanceledException));
        Check("Cancelled CC4 preparation pipeline publishes no destination",
            !Directory.Exists(cancelledPipelineOutput));
    }

    byte[] unsupportedPipelineDat = File.ReadAllBytes(pipelineDatPath);
    unsupportedPipelineDat[128] ^= 0x7f;
    string unsupportedPipelineDatPath = Path.Combine(root, "unsupported-pipeline-source.dat");
    File.WriteAllBytes(unsupportedPipelineDatPath, unsupportedPipelineDat);
    string failedPipelineOutput = Path.Combine(root, "failed-pipeline-output");
    ExpectFailure("Rolls back a CC4 pipeline failure after staging has been created", () =>
        new TtGamesDatPreparationPipelineService().Prepare(
            unsupportedPipelineDatPath, failedPipelineOutput, pipelineHdrPath), typeof(Exception));
    Check("Failed CC4 pipeline publishes no destination and removes its partial staging directory",
        !Directory.Exists(failedPipelineOutput) &&
        !Directory.EnumerateDirectories(root, ".failed-pipeline-output.*.partial").Any());

    // TGA validation covers the entire image stream, not only plausible header fields.
    byte[] tgaRgb = new byte[18 + 2 * 2 * 3];
    tgaRgb[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRgb.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRgb.AsSpan(14, 2), 2);
    tgaRgb[16] = 24;
    tgaRgb[17] = 0x20;
    for (int i = 18; i < tgaRgb.Length; i++) tgaRgb[i] = (byte)i;
    string tgaRgbPath = Path.Combine(root, "valid-rgb.tga");
    File.WriteAllBytes(tgaRgbPath, tgaRgb);
    TgaTextureInspectionReport tgaRgbReport =
        new TgaTextureInspector().Inspect(tgaRgbPath);
    Check("Validates complete uncompressed true-color TGA pixel streams",
        tgaRgbReport.Width == 2 && tgaRgbReport.Height == 2 &&
        tgaRgbReport.PixelDepth == 24 && tgaRgbReport.PixelCount == 4 &&
        !tgaRgbReport.IsRunLengthEncoded && tgaRgbReport.PixelDataBytes == 12);

    byte[] tgaRle = new byte[18 + 4];
    tgaRle[2] = 10;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRle.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRle.AsSpan(14, 2), 2);
    tgaRle[16] = 24;
    tgaRle[17] = 0x20;
    tgaRle[18] = 0x83;
    tgaRle[19] = 0x11; tgaRle[20] = 0x22; tgaRle[21] = 0x33;
    string tgaRlePath = Path.Combine(root, "valid-rle.tga");
    File.WriteAllBytes(tgaRlePath, tgaRle);
    TgaTextureInspectionReport tgaRleReport =
        new TgaTextureInspector().Inspect(tgaRlePath);
    Check("Walks TGA RLE packets and validates expanded pixel totals",
        tgaRleReport.IsRunLengthEncoded && tgaRleReport.PixelCount == 4 &&
        tgaRleReport.PixelDataBytes == 4);

    byte[] tgaUnsupportedOptionalMap = (byte[])tgaRgb.Clone();
    tgaUnsupportedOptionalMap[1] = 1;
    string tgaUnsupportedOptionalMapPath = Path.Combine(root, "unsupported-optional-map.tga");
    File.WriteAllBytes(tgaUnsupportedOptionalMapPath, tgaUnsupportedOptionalMap);
    ExpectFailure("Reports optional color maps on true-color TGA as unsupported", () =>
        new TgaTextureInspector().Inspect(tgaUnsupportedOptionalMapPath), typeof(NotSupportedException));

    byte[] tgaInterleaved = (byte[])tgaRgb.Clone();
    tgaInterleaved[17] = 0x40;
    string tgaInterleavedPath = Path.Combine(root, "interleaved.tga");
    File.WriteAllBytes(tgaInterleavedPath, tgaInterleaved);
    ExpectFailure("Rejects unsupported interleaved TGA scan ordering", () =>
        new TgaTextureInspector().Inspect(tgaInterleavedPath), typeof(NotSupportedException));

    byte[] tgaRleOverrun = (byte[])tgaRle.Clone();
    tgaRleOverrun[18] = 0x84;
    string tgaRleOverrunPath = Path.Combine(root, "rle-overrun.tga");
    File.WriteAllBytes(tgaRleOverrunPath, tgaRleOverrun);
    ExpectFailure("Rejects TGA RLE packets that expand beyond image dimensions", () =>
        new TgaTextureInspector().Inspect(tgaRleOverrunPath), typeof(InvalidDataException));
    byte[] tgaTruncated = tgaRgb[..^1];
    string tgaTruncatedPath = Path.Combine(root, "truncated.tga");
    File.WriteAllBytes(tgaTruncatedPath, tgaTruncated);
    ExpectFailure("Rejects truncated uncompressed TGA pixel streams", () =>
        new TgaTextureInspector().Inspect(tgaTruncatedPath), typeof(InvalidDataException));

    byte[] tgaIndexed = new byte[18 + 3 + 2];
    tgaIndexed[1] = 1;
    tgaIndexed[2] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed.AsSpan(3, 2), 5);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed.AsSpan(5, 2), 1);
    tgaIndexed[7] = 24;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed.AsSpan(14, 2), 1);
    tgaIndexed[16] = 8;
    tgaIndexed[18] = 0x10; tgaIndexed[19] = 0x20; tgaIndexed[20] = 0x30;
    tgaIndexed[21] = 5; tgaIndexed[22] = 5;
    string tgaIndexedPath = Path.Combine(root, "valid-indexed.tga");
    File.WriteAllBytes(tgaIndexedPath, tgaIndexed);
    Check("Validates indexed TGA pixels against a non-zero color-map origin",
        new TgaTextureInspector().Inspect(tgaIndexedPath).HasColorMap);
    TgaDecodedTexture decodedRgb = new TgaTextureDecoder().Decode(tgaRgbPath);
    Check("Decodes true-color TGA pixels into BGRA32",
        decodedRgb.Width == 2 && decodedRgb.Height == 2 &&
        decodedRgb.BgraPixels.AsSpan(0, 4).SequenceEqual(new byte[] { 18, 19, 20, 255 }));

    TgaDecodedTexture decodedRle = new TgaTextureDecoder().Decode(tgaRlePath);
    Check("Decodes repeated TGA RLE packets into the expected BGRA pixels",
        decodedRle.BgraPixels.Length == 16 &&
        decodedRle.BgraPixels.AsSpan(0, 4).SequenceEqual(new byte[] { 0x11, 0x22, 0x33, 255 }) &&
        decodedRle.BgraPixels.AsSpan(12, 4).SequenceEqual(new byte[] { 0x11, 0x22, 0x33, 255 }));

    tgaIndexed[21] = 4;
    string tgaBadIndexPath = Path.Combine(root, "palette-index-out-of-range.tga");
    File.WriteAllBytes(tgaBadIndexPath, tgaIndexed);
    ExpectFailure("Rejects indexed TGA pixels that reference outside the declared color map", () =>
        new TgaTextureInspector().Inspect(tgaBadIndexPath), typeof(InvalidDataException));

    TgaDecodedTexture decodedIndexed = new TgaTextureDecoder().Decode(tgaIndexedPath);
    Check("Decodes indexed TGA pixels using the declared non-zero palette origin",
        decodedIndexed.BgraPixels.AsSpan(0, 4).SequenceEqual(new byte[] { 0x10, 0x20, 0x30, 255 }));

    byte[] tgaIndexed16 = new byte[18 + 3 + 2];
    tgaIndexed16[1] = 1; tgaIndexed16[2] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed16.AsSpan(3, 2), 256);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed16.AsSpan(5, 2), 1);
    tgaIndexed16[7] = 24;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed16.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed16.AsSpan(14, 2), 1);
    tgaIndexed16[16] = 16;
    tgaIndexed16[18] = 0xAA; tgaIndexed16[19] = 0xBB; tgaIndexed16[20] = 0xCC;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexed16.AsSpan(21, 2), 256);
    string tgaIndexed16Path = Path.Combine(root, "indexed-16-bit-index.tga");
    File.WriteAllBytes(tgaIndexed16Path, tgaIndexed16);
    Check("Decodes 16-bit indexed TGA pixels with palette origins above 255",
        new TgaTextureDecoder().Decode(tgaIndexed16Path).BgraPixels.AsSpan()
            .SequenceEqual(new byte[] { 0xAA, 0xBB, 0xCC, 255 }));

    byte[] tgaGray = new byte[19];
    tgaGray[2] = 3;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaGray.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaGray.AsSpan(14, 2), 1);
    tgaGray[16] = 8;
    tgaGray[18] = 0x7F;
    string tgaGrayPath = Path.Combine(root, "grayscale.tga");
    File.WriteAllBytes(tgaGrayPath, tgaGray);
    TgaDecodedTexture decodedGray = new TgaTextureDecoder().Decode(tgaGrayPath);
    Check("Decodes grayscale TGA pixels to opaque RGBA color channels",
        decodedGray.BgraPixels.AsSpan().SequenceEqual(new byte[] { 0x7F, 0x7F, 0x7F, 255 }));

    string convertedTgaPngPath = Path.Combine(root, "converted-from-tga.png");
    TgaPngConversionReport tgaPngReport =
        new TgaPngConversionService().Convert(tgaRgbPath, convertedTgaPngPath);
    PngStructuralInspectionReport convertedTgaPng =
        new PngStructuralInspector().Inspect(convertedTgaPngPath);
    Check("Converts decoded TGA pixels to a structurally verified PNG with SHA-256 provenance",
        convertedTgaPng.Width == 2 && convertedTgaPng.Height == 2 &&
        tgaPngReport.OutputSha256.Length == 64 &&
        tgaPngReport.OutputBytes == new FileInfo(convertedTgaPngPath).Length);
    ExpectFailure("Refuses to overwrite an existing TGA-to-PNG conversion destination", () =>
        new TgaPngConversionService().Convert(tgaRgbPath, convertedTgaPngPath), typeof(IOException));
    using (var cancelledTgaConversion = new CancellationTokenSource())
    {
        cancelledTgaConversion.Cancel();
        ExpectFailure("Honors cancellation before starting TGA-to-PNG conversion", () =>
            new TgaPngConversionService().Convert(tgaRgbPath,
                Path.Combine(root, "cancelled-tga.png"), cancelledTgaConversion.Token),
            typeof(OperationCanceledException));
    }

    byte[] tgaBottomOrigin = new byte[18 + 6];
    tgaBottomOrigin[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaBottomOrigin.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaBottomOrigin.AsSpan(14, 2), 2);
    tgaBottomOrigin[16] = 24;
    tgaBottomOrigin[18] = 1; tgaBottomOrigin[19] = 2; tgaBottomOrigin[20] = 3;
    tgaBottomOrigin[21] = 4; tgaBottomOrigin[22] = 5; tgaBottomOrigin[23] = 6;
    string tgaBottomOriginPath = Path.Combine(root, "bottom-origin.tga");
    File.WriteAllBytes(tgaBottomOriginPath, tgaBottomOrigin);
    TgaDecodedTexture decodedBottomOrigin = new TgaTextureDecoder().Decode(tgaBottomOriginPath);
    Check("Normalizes bottom-origin TGA images to top-left output orientation",
        decodedBottomOrigin.BgraPixels.AsSpan(0, 4).SequenceEqual(new byte[] { 4, 5, 6, 255 }) &&
        decodedBottomOrigin.BgraPixels.AsSpan(4, 4).SequenceEqual(new byte[] { 1, 2, 3, 255 }));

    byte[] tgaRawRle = new byte[18 + 1 + 6];
    tgaRawRle[2] = 10;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRawRle.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRawRle.AsSpan(14, 2), 1);
    tgaRawRle[16] = 24; tgaRawRle[17] = 0x20;
    tgaRawRle[18] = 1;
    tgaRawRle[19] = 1; tgaRawRle[20] = 2; tgaRawRle[21] = 3;
    tgaRawRle[22] = 4; tgaRawRle[23] = 5; tgaRawRle[24] = 6;
    string tgaRawRlePath = Path.Combine(root, "raw-rle.tga");
    File.WriteAllBytes(tgaRawRlePath, tgaRawRle);
    Check("Decodes literal TGA RLE packets as well as repeated packets",
        new TgaTextureDecoder().Decode(tgaRawRlePath).BgraPixels.AsSpan()
            .SequenceEqual(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255 }));

    byte[] tga16Alpha = new byte[20];
    tga16Alpha[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(tga16Alpha.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(tga16Alpha.AsSpan(14, 2), 1);
    tga16Alpha[16] = 16; tga16Alpha[17] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(tga16Alpha.AsSpan(18, 2), 0xFC00);
    string tga16AlphaPath = Path.Combine(root, "truecolor-16-alpha.tga");
    File.WriteAllBytes(tga16AlphaPath, tga16Alpha);
    Check("Decodes 16-bit 5:5:5 TGA color and the one-bit alpha channel",
        new TgaTextureDecoder().Decode(tga16AlphaPath).BgraPixels.AsSpan()
            .SequenceEqual(new byte[] { 0, 0, 255, 255 }));

    byte[] tga32Alpha = new byte[22];
    tga32Alpha[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(tga32Alpha.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(tga32Alpha.AsSpan(14, 2), 1);
    tga32Alpha[16] = 32; tga32Alpha[17] = 8;
    tga32Alpha[18] = 3; tga32Alpha[19] = 2; tga32Alpha[20] = 1; tga32Alpha[21] = 0x7F;
    string tga32AlphaPath = Path.Combine(root, "truecolor-32-alpha.tga");
    File.WriteAllBytes(tga32AlphaPath, tga32Alpha);
    Check("Preserves 8-bit alpha in 32-bit TGA true-color pixels",
        new TgaTextureDecoder().Decode(tga32AlphaPath).BgraPixels.AsSpan()
            .SequenceEqual(new byte[] { 3, 2, 1, 0x7F }));

    byte[] tgaRightOrigin = new byte[18 + 6];
    tgaRightOrigin[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRightOrigin.AsSpan(12, 2), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaRightOrigin.AsSpan(14, 2), 1);
    tgaRightOrigin[16] = 24; tgaRightOrigin[17] = 0x30;
    tgaRightOrigin[18] = 1; tgaRightOrigin[19] = 2; tgaRightOrigin[20] = 3;
    tgaRightOrigin[21] = 4; tgaRightOrigin[22] = 5; tgaRightOrigin[23] = 6;
    string tgaRightOriginPath = Path.Combine(root, "right-origin.tga");
    File.WriteAllBytes(tgaRightOriginPath, tgaRightOrigin);
    Check("Normalizes right-origin TGA images to left-to-right output orientation",
        new TgaTextureDecoder().Decode(tgaRightOriginPath).BgraPixels.AsSpan()
            .SequenceEqual(new byte[] { 4, 5, 6, 255, 1, 2, 3, 255 }));

    byte[] tgaIndexedAlpha = new byte[18 + 4 + 1];
    tgaIndexedAlpha[1] = 1; tgaIndexedAlpha[2] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexedAlpha.AsSpan(5, 2), 1);
    tgaIndexedAlpha[7] = 32;
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexedAlpha.AsSpan(12, 2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(tgaIndexedAlpha.AsSpan(14, 2), 1);
    tgaIndexedAlpha[16] = 8; tgaIndexedAlpha[17] = 8;
    tgaIndexedAlpha[18] = 0x11; tgaIndexedAlpha[19] = 0x22;
    tgaIndexedAlpha[20] = 0x33; tgaIndexedAlpha[21] = 0x44;
    tgaIndexedAlpha[22] = 0;
    string tgaIndexedAlphaPath = Path.Combine(root, "indexed-alpha.tga");
    File.WriteAllBytes(tgaIndexedAlphaPath, tgaIndexedAlpha);
    Check("Accepts and decodes alpha-bearing indexed TGA palettes",
        new TgaTextureInspector().Inspect(tgaIndexedAlphaPath).PixelCount == 1 &&
        new TgaTextureDecoder().Decode(tgaIndexedAlphaPath).BgraPixels.AsSpan()
            .SequenceEqual(new byte[] { 0x11, 0x22, 0x33, 0x44 }));

    string tgaDecodedDirectory = Path.Combine(root, "tga-decoded-records");
    Directory.CreateDirectory(tgaDecodedDirectory);
    File.WriteAllBytes(Path.Combine(tgaDecodedDirectory, "record-00000001.decoded.bin"), tgaRgb);
    TtGamesDecodedAssetInventoryReport tgaInventory =
        new TtGamesDecodedAssetIdentifier().Identify(tgaDecodedDirectory);
    Check("Promotes TGA signature candidates only after full structural validation",
        tgaInventory.Findings.Single().DetectedFormat == "TGA image (structurally validated)" &&
        tgaInventory.Findings.Single().Confidence == "high");

    byte[] tshV4 = BuildTsh(version: 4, includeVectorTag: true);
    TtGamesTextureSheetDocument tshDocument =
        new TtGamesTextureSheetReader().Read(tshV4);
    Check("Reads TT Games NuTextureSheet version 4 and its DDS atlas",
        tshDocument.Version == 4 && tshDocument.HasVectorTag &&
        tshDocument.AtlasWidth == 64 && tshDocument.AtlasHeight == 64 &&
        tshDocument.Entries.Count == 2 && tshDocument.AtlasDdsBytes.Length == 128 + 2048);
    Check("Preserves TSH UVs, crop bounds, trims, FourCC and little-endian name hash",
        tshDocument.Entries[0].MinU == 0f && tshDocument.Entries[0].MaxV == 0.5f &&
        tshDocument.Entries[0].MinX == 0 && tshDocument.Entries[0].Width == 32 &&
        tshDocument.Entries[0].CompressionFourCc == "DXT1" &&
        tshDocument.Entries[0].TrimTop == 1 && tshDocument.Entries[0].TrimBottom == 2 &&
        tshDocument.Entries[0].TrimRight == -3 && tshDocument.Entries[0].TrimLeft == -4 &&
        tshDocument.Entries[0].NameHash == 0x12345678u);

    TtGamesTextureSheetDocument tshV5 =
        new TtGamesTextureSheetReader().Read(BuildTsh(version: 5, includeVectorTag: false));
    Check("Accepts documented TSH version 5 variant without the ROTV vector tag",
        tshV5.Version == 5 && !tshV5.HasVectorTag &&
        tshV5.Warnings.Any(warning => warning.Contains("omitted the ROTV", StringComparison.Ordinal)));

    string tshSourcePath = Path.Combine(root, "BATMAN3_TEXTURES.TSH");
    File.WriteAllBytes(tshSourcePath, tshV4);
    string cancelledTshOutputPath = Path.Combine(root, "cancelled-tsh-extracted");
    using (var cancelledTshExtraction = new CancellationTokenSource())
    {
        cancelledTshExtraction.Cancel();
        ExpectFailure("Observes cancellation before reading/extracting a TSH source", () =>
            new TtGamesTextureSheetExtractionService().Extract(
                tshSourcePath, cancelledTshOutputPath, cancelledTshExtraction.Token),
            typeof(OperationCanceledException));
        Check("Cancelled TSH source extraction publishes no destination",
            !Directory.Exists(cancelledTshOutputPath));
    }
    string tshOutputPath = Path.Combine(root, "tsh-extracted");
    TtGamesTextureSheetExtractionResult tshExtraction =
        new TtGamesTextureSheetExtractionService().Extract(tshSourcePath, tshOutputPath);
    DdsTextureInspectionReport extractedAtlas =
        new DdsTextureInspector().Inspect(tshExtraction.AtlasPath);
    using JsonDocument tshMetadata = JsonDocument.Parse(File.ReadAllText(tshExtraction.MetadataPath));
    Check("Extracts the embedded TSH DDS atlas and verifies its dimensions and bytes",
        File.Exists(tshExtraction.AtlasPath) && extractedAtlas.Width == 64 &&
        extractedAtlas.Height == 64 && tshExtraction.EntriesExtracted == 2 &&
        new FileInfo(tshExtraction.AtlasPath).Length == tshExtraction.AtlasBytes);
    Check("Writes TSH crop/trim metadata with source and atlas SHA-256 provenance",
        tshMetadata.RootElement.GetProperty("schemaVersion").GetInt32() == 1 &&
        tshMetadata.RootElement.GetProperty("entries").GetArrayLength() == 2 &&
        tshMetadata.RootElement.GetProperty("sourceSha256").GetString() ==
            Convert.ToHexString(SHA256.HashData(tshV4)).ToLowerInvariant() &&
        tshMetadata.RootElement.GetProperty("atlasSha256").GetString() == tshExtraction.AtlasSha256);
    ExpectFailure("Refuses to overwrite an existing TSH extraction destination", () =>
        new TtGamesTextureSheetExtractionService().Extract(tshSourcePath, tshOutputPath),
        typeof(IOException));


    string cropOutputPath = Path.Combine(root, "tsh-crops");
    TtGamesTextureSheetCropExtractionReport cropExtraction =
        new TtGamesTextureSheetCropExtractionService().Extract(
            tshExtraction.AtlasPath, tshExtraction.Entries, cropOutputPath);
    TtGamesTextureSheetExtractedCrop firstCrop =
        cropExtraction.Crops.Single(crop => crop.EntryIndex == 0);
    PngStructuralInspectionReport firstCropPng =
        new PngStructuralInspector().Inspect(Path.Combine(cropOutputPath, firstCrop.FileName));
    using JsonDocument cropManifest = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(cropOutputPath, "crops-manifest.json")));
    Check("Decodes TSH atlas and extracts each crop rectangle into a standalone PNG",
        cropExtraction.CropsWritten == 2 && firstCrop.Width == 32 &&
        firstCrop.Height == 32 && firstCropPng.Width == 32 && firstCropPng.Height == 32 &&
        firstCropPng.Warnings.Count == 0);
    Check("Writes a crop manifest with file hashes, atlas format and aggregate pixel totals",
        cropManifest.RootElement.GetProperty("crops").GetArrayLength() == 2 &&
        cropManifest.RootElement.GetProperty("atlasFormat").GetString() is not null &&
        cropManifest.RootElement.GetProperty("atlasSha256").GetString() ==
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tshExtraction.AtlasPath))).ToLowerInvariant() &&
        cropManifest.RootElement.GetProperty("totalPixelsWritten").GetInt64() == 2048 &&
        cropExtraction.TotalPixelsWritten == 2048 &&
        cropExtraction.Crops.All(crop => crop.Sha256.Length == 64));
    JsonElement firstCropMetadata = cropManifest.RootElement.GetProperty("crops").EnumerateArray()
        .Single(crop => crop.GetProperty("EntryIndex").GetInt32() == 0);
    Check("Preserves TSH UV, trim and compression metadata beside each extracted crop",
        firstCropMetadata.GetProperty("MinU").GetSingle() == firstCrop.MinU &&
        firstCropMetadata.GetProperty("MaxV").GetSingle() == firstCrop.MaxV &&
        firstCropMetadata.TryGetProperty("TrimTop", out _) &&
        firstCropMetadata.TryGetProperty("TrimLeft", out _) &&
        firstCropMetadata.GetProperty("CompressionFourCc").GetString() is not null);
    string legacyAtlasPath = Path.Combine(root, "legacy-rgb-atlas.dds");
    File.WriteAllBytes(legacyAtlasPath, BuildLegacyRgbaDds(64, 64));
    string legacyCropOutput = Path.Combine(root, "legacy-rgb-tsh-crops");
    TtGamesTextureSheetCropExtractionReport legacyCropExtraction =
        new TtGamesTextureSheetCropExtractionService().Extract(
            legacyAtlasPath, tshExtraction.Entries, legacyCropOutput);
    Check("Extracts TSH crops from legacy mask-based 32-bit RGB DDS atlases",
        legacyCropExtraction.CropsWritten == 2 &&
        legacyCropExtraction.SourceFormat.StartsWith("Legacy DDS RGB32", StringComparison.Ordinal) &&
        new PngStructuralInspector().Inspect(
            Path.Combine(legacyCropOutput, legacyCropExtraction.Crops[0].FileName)).Warnings.Count == 0);
    string legacy565Path = Path.Combine(root, "legacy-rgb565.dds");
    File.WriteAllBytes(legacy565Path, BuildLegacyRgbDds(
        64, 64, 16, 0xF800, 0x07E0, 0x001F, 0,
        static (_, _) => 0xF800));
    DdsLegacyRgbDecodedTexture legacy565 =
        new DdsLegacyRgbDecoder().DecodeTopMip(legacy565Path);
    Check("Decodes legacy RGB565 DDS masks with opaque alpha expansion",
        legacy565.Width == 64 && legacy565.Height == 64 &&
        legacy565.RgbaPixels[0] == 255 && legacy565.RgbaPixels[1] == 0 &&
        legacy565.RgbaPixels[2] == 0 && legacy565.RgbaPixels[3] == 255);

    string legacy24Path = Path.Combine(root, "legacy-rgb24.dds");
    File.WriteAllBytes(legacy24Path, BuildLegacyRgbDds(
        64, 64, 24, 0xFF0000, 0x00FF00, 0x0000FF, 0,
        static (_, _) => 0x00FF00));
    DdsLegacyRgbDecodedTexture legacy24 =
        new DdsLegacyRgbDecoder().DecodeTopMip(legacy24Path);
    Check("Decodes packed 24-bit legacy RGB DDS rows",
        legacy24.Width == 64 && legacy24.RgbaPixels[0] == 0 &&
        legacy24.RgbaPixels[1] == 255 && legacy24.RgbaPixels[2] == 0 &&
        legacy24.RgbaPixels[3] == 255);

    string legacy24CropOutput = Path.Combine(root, "legacy-rgb24-tsh-crops");
    TtGamesTextureSheetCropExtractionReport legacy24Crop =
        new TtGamesTextureSheetCropExtractionService().Extract(
            legacy24Path, tshExtraction.Entries, legacy24CropOutput);
    Check("Routes legacy 24-bit RGB DDS atlases through TSH crop extraction",
        legacy24Crop.CropsWritten == 2 && legacy24Crop.SourceFormat.Contains("RGB24", StringComparison.Ordinal));

    byte[] overlappingLegacyMasks = BuildLegacyRgbaDds(64, 64);
    BinaryPrimitives.WriteUInt32LittleEndian(overlappingLegacyMasks.AsSpan(96), 0x00FF0000);
    string overlappingLegacyPath = Path.Combine(root, "overlapping-legacy-rgb.dds");
    File.WriteAllBytes(overlappingLegacyPath, overlappingLegacyMasks);
    ExpectFailure("Rejects overlapping channel masks in legacy RGB DDS atlases", () =>
        new DdsLegacyRgbDecoder().DecodeTopMip(overlappingLegacyPath), typeof(InvalidDataException));
    ExpectFailure("Refuses to overwrite an existing TSH crop output directory", () =>
        new TtGamesTextureSheetCropExtractionService().Extract(
            tshExtraction.AtlasPath, tshExtraction.Entries, cropOutputPath),
        typeof(IOException));
    ExpectFailure("Rejects a TSH crop rectangle that extends outside the decoded DDS atlas", () =>
        new TtGamesTextureSheetCropExtractionService().Extract(
            tshExtraction.AtlasPath,
            tshExtraction.Entries.Select(entry => entry with { MinX = 60 }).ToArray(),
            Path.Combine(root, "invalid-tsh-crops")),
        typeof(InvalidDataException));
    ExpectFailure("Rejects non-finite UV metadata supplied directly to the TSH crop service", () =>
        new TtGamesTextureSheetCropExtractionService().Extract(
            tshExtraction.AtlasPath,
            tshExtraction.Entries.Select((entry, index) => index == 0
                ? entry with { MinU = float.NaN }
                : entry).ToArray(),
            Path.Combine(root, "invalid-tsh-uv-crops")),
        typeof(InvalidDataException));
    ExpectFailure("Rejects out-of-range normalized UV metadata supplied directly to the TSH crop service", () =>
        new TtGamesTextureSheetCropExtractionService().Extract(
            tshExtraction.AtlasPath,
            tshExtraction.Entries.Select((entry, index) => index == 0
                ? entry with { MaxV = 1.5f }
                : entry).ToArray(),
            Path.Combine(root, "invalid-tsh-uv-range-crops")),
        typeof(InvalidDataException));
    ExpectFailure("Rejects malformed compression FourCC metadata supplied directly to the TSH crop service", () =>
        new TtGamesTextureSheetCropExtractionService().Extract(
            tshExtraction.AtlasPath,
            tshExtraction.Entries.Select((entry, index) => index == 0
                ? entry with { CompressionFourCc = "DXT\n" }
                : entry).ToArray(),
            Path.Combine(root, "invalid-tsh-fourcc-crops")),
        typeof(InvalidDataException));
    ExpectFailure("Rejects duplicate TSH crop entry indices before writing output", () =>
        new TtGamesTextureSheetCropExtractionService().Extract(
            tshExtraction.AtlasPath,
            new[] { tshExtraction.Entries[0], tshExtraction.Entries[0] with { NameHash = 0x12345678 } },
            Path.Combine(root, "duplicate-index-tsh-crops")),
        typeof(InvalidDataException));
    using (var cancelledCropExtraction = new CancellationTokenSource())
    {
        cancelledCropExtraction.Cancel();
        string cancelledCropOutput = Path.Combine(root, "cancelled-tsh-crops");
        ExpectFailure("Observes cancellation before TSH crop extraction", () =>
            new TtGamesTextureSheetCropExtractionService().Extract(
                tshExtraction.AtlasPath, tshExtraction.Entries,
                cancelledCropOutput, cancelledCropExtraction.Token),
            typeof(OperationCanceledException));
        Check("Cancelled TSH crop extraction publishes no destination",
            !Directory.Exists(cancelledCropOutput));
    }

    byte[] unsupportedTshVersion = BuildTsh(version: 11, includeVectorTag: true);
    ExpectFailure("Rejects TSH versions outside the explicitly supported v4/v5 scope", () =>
        new TtGamesTextureSheetReader().Read(unsupportedTshVersion), typeof(NotSupportedException));
    byte[] invalidTshUv = BuildTsh(version: 4, includeVectorTag: true, invalidUv: true);
    ExpectFailure("Rejects non-finite TSH UV metadata", () =>
        new TtGamesTextureSheetReader().Read(invalidTshUv), typeof(InvalidDataException));
    byte[] invalidTshCrop = BuildTsh(version: 4, includeVectorTag: true, invalidCrop: true);
    ExpectFailure("Rejects TSH crop rectangles outside the DDS atlas", () =>
        new TtGamesTextureSheetReader().Read(invalidTshCrop), typeof(InvalidDataException));
    byte[] truncatedTsh = tshV4[..^64];
    string truncatedTshPath = Path.Combine(root, "truncated.TSH");
    File.WriteAllBytes(truncatedTshPath, truncatedTsh);
    ExpectFailure("Rejects a TSH file whose embedded DDS atlas payload is truncated", () =>
        new TtGamesTextureSheetExtractionService().Extract(
            truncatedTshPath, Path.Combine(root, "truncated-tsh-output")),
        typeof(InvalidDataException));
    byte[] missingTshResourceSignature = (byte[])tshV4.Clone();
    "BAD!"u8.CopyTo(missingTshResourceSignature.AsSpan(12, 4));
    ExpectFailure("Rejects a TSH without its paired HSER resource-header signature", () =>
        new TtGamesTextureSheetReader().Read(missingTshResourceSignature), typeof(InvalidDataException));
    using (var cancelledTshRead = new CancellationTokenSource())
    {
        cancelledTshRead.Cancel();
        ExpectFailure("Observes cancellation before TSH parsing", () =>
            new TtGamesTextureSheetReader().Read(tshV4, cancelledTshRead.Token),
            typeof(OperationCanceledException));
    }
    using (var cancelledTshExtract = new CancellationTokenSource())
    {
        cancelledTshExtract.Cancel();
        string cancelledTshOutput = Path.Combine(root, "tsh-cancelled");
        ExpectFailure("Observes cancellation before TSH extraction", () =>
            new TtGamesTextureSheetExtractionService().Extract(
                tshSourcePath, cancelledTshOutput, cancelledTshExtract.Token),
            typeof(OperationCanceledException));
        Check("Cancelled TSH extraction publishes no destination",
            !Directory.Exists(cancelledTshOutput));
    }


    var datRecordDecompressor = new TtGamesDatRecordDecompressor();
    byte[] lz2kLiteralPayload = BuildLz2kSingleLiteralPayload((byte)'A', 4);
    byte[] lz2kLiteralChunk = BuildLz2kChunk(lz2kLiteralPayload, 4);
    var lz2kLiteralRecord = new TtGamesDatPhysicalRecord(
        7, 0, (uint)lz2kLiteralChunk.Length, 4, true, true);
    TtGamesDatRecordDecompressionReport lz2kLiteralResult =
        datRecordDecompressor.Decompress(lz2kLiteralRecord, lz2kLiteralChunk);
    Check("Decodes a TT Games LZ2K single-symbol literal block",
        lz2kLiteralResult.Compression == "LZ2K" &&
        lz2kLiteralResult.ChunksDecoded == 1 &&
        lz2kLiteralResult.Data.SequenceEqual("AAAA"u8.ToArray()));

    byte[] lz2kRepeatPayload = BuildLz2kRepeatDistanceOnePayload(includeInitialLiteral: true);
    byte[] lz2kRepeatChunk = BuildLz2kChunk(lz2kRepeatPayload, 4);
    var lz2kRepeatRecord = new TtGamesDatPhysicalRecord(
        8, 0, (uint)lz2kRepeatChunk.Length, 4, true, true);
    TtGamesDatRecordDecompressionReport lz2kRepeatResult =
        datRecordDecompressor.Decompress(lz2kRepeatRecord, lz2kRepeatChunk);
    Check("Decodes LZ2K distance-one overlapping repeats correctly",
        lz2kRepeatResult.Data.SequenceEqual("AAAA"u8.ToArray()));

    byte[] dfltInput = Enumerable.Repeat((byte)0x5A, 1024).ToArray();
    byte[] dfltChunk = BuildDfltChunk(dfltInput);
    var dfltRecord = new TtGamesDatPhysicalRecord(
        9, 0, (uint)dfltChunk.Length, (uint)dfltInput.Length, true, true);
    TtGamesDatRecordDecompressionReport dfltResult =
        datRecordDecompressor.Decompress(dfltRecord, dfltChunk);
    Check("Decodes a TT Games DFLT raw-DEFLATE chunk to its declared size",
        dfltResult.Compression == "DFLT" &&
        dfltResult.Data.SequenceEqual(dfltInput));

    byte[] lz2kFirstChunk = BuildLz2kChunk(
        BuildLz2kSingleLiteralPayload((byte)'A', 2), 2);
    byte[] dfltSecondChunk = BuildDfltChunk("BBB"u8.ToArray());
    byte[] mixedChunks = lz2kFirstChunk.Concat(dfltSecondChunk).ToArray();
    var mixedRecord = new TtGamesDatPhysicalRecord(
        10, 0, (uint)mixedChunks.Length, 5, true, true);
    TtGamesDatRecordDecompressionReport mixedResult =
        datRecordDecompressor.Decompress(mixedRecord, mixedChunks);
    Check("Decodes mixed LZ2K and DFLT chunks in one TT Games record",
        mixedResult.Compression == "mixed (DFLT/LZ2K)" &&
        mixedResult.ChunksDecoded == 2 &&
        mixedResult.Data.SequenceEqual("AABBB"u8.ToArray()));

    byte[] rawChunk = BuildLz2kChunk("RAWW"u8.ToArray(), 4);
    var rawChunkRecord = new TtGamesDatPhysicalRecord(
        11, 0, (uint)rawChunk.Length, 4, true, true);
    TtGamesDatRecordDecompressionReport rawChunkResult =
        datRecordDecompressor.Decompress(rawChunkRecord, rawChunk);
    Check("Copies equal-sized raw payload chunks without invoking a codec",
        rawChunkResult.Data.SequenceEqual("RAWW"u8.ToArray()));

    byte[] rawRecordBytes = { 1, 2, 3, 4, 5 };
    var rawRecord = new TtGamesDatPhysicalRecord(
        12, 0, (uint)rawRecordBytes.Length, (uint)rawRecordBytes.Length, false, true);
    TtGamesDatRecordDecompressionReport rawRecordResult =
        datRecordDecompressor.Decompress(rawRecord, rawRecordBytes);
    Check("Preserves uncompressed TT Games DAT records byte-for-byte",
        rawRecordResult.Compression == "none" &&
        rawRecordResult.Data.SequenceEqual(rawRecordBytes));

    byte[] invalidBackReferenceChunk = BuildLz2kChunk(
        BuildLz2kRepeatDistanceOnePayload(includeInitialLiteral: false), 3);
    var invalidBackReferenceRecord = new TtGamesDatPhysicalRecord(
        13, 0, (uint)invalidBackReferenceChunk.Length, 3, true, true);
    ExpectFailure("Rejects LZ2K back-references before any history has been decoded", () =>
        datRecordDecompressor.Decompress(invalidBackReferenceRecord, invalidBackReferenceChunk),
        typeof(InvalidDataException));

    var overrunRepeatRecord = new TtGamesDatPhysicalRecord(
        14, 0, (uint)lz2kRepeatChunk.Length, 2, true, true);
    ExpectFailure("Rejects LZ2K repeat tokens that exceed the declared record output size", () =>
        datRecordDecompressor.Decompress(overrunRepeatRecord, lz2kRepeatChunk),
        typeof(InvalidDataException));

    byte[] truncatedLz2kChunk = lz2kLiteralChunk[..^1];
    var truncatedLz2kRecord = new TtGamesDatPhysicalRecord(
        15, 0, (uint)truncatedLz2kChunk.Length, 4, true, true);
    ExpectFailure("Rejects truncated TT Games LZ2K chunk payloads", () =>
        datRecordDecompressor.Decompress(truncatedLz2kRecord, truncatedLz2kChunk),
        typeof(InvalidDataException));

    byte[] unknownCodecChunk = new byte[12];
    "LZMA"u8.CopyTo(unknownCodecChunk);
    BinaryPrimitives.WriteUInt32LittleEndian(unknownCodecChunk.AsSpan(4), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(unknownCodecChunk.AsSpan(8), 4);
    var unknownCodecRecord = new TtGamesDatPhysicalRecord(
        16, 0, (uint)unknownCodecChunk.Length, 4, true, true);
    ExpectFailure("Rejects unsupported TT Games compression signatures explicitly", () =>
        datRecordDecompressor.Decompress(unknownCodecRecord, unknownCodecChunk),
        typeof(NotSupportedException));

    var outOfBoundsRecord = new TtGamesDatPhysicalRecord(
        17, 0, (uint)lz2kLiteralChunk.Length, 4, true, false);
    ExpectFailure("Refuses to decode a DAT record that failed source-bound validation", () =>
        datRecordDecompressor.Decompress(outOfBoundsRecord, lz2kLiteralChunk),
        typeof(InvalidDataException));

    using (var cancelledDatDecode = new CancellationTokenSource())
    {
        cancelledDatDecode.Cancel();
        ExpectFailure("Observes cancellation before TT Games DAT decompression", () =>
            datRecordDecompressor.Decompress(
                lz2kLiteralRecord, lz2kLiteralChunk, cancelledDatDecode.Token),
            typeof(OperationCanceledException));
    }


    string decodedDatPath = Path.Combine(root, "synthetic-decoded-source.dat");
    byte[] decodedDatBytes = lz2kLiteralChunk.Concat(dfltChunk).ToArray();
    File.WriteAllBytes(decodedDatPath, decodedDatBytes);
    var decodedRecords = new[]
    {
        new TtGamesDatPhysicalRecord(
            20, 0, (uint)lz2kLiteralChunk.Length, 4, true, true),
        new TtGamesDatPhysicalRecord(
            21, (ulong)lz2kLiteralChunk.Length, (uint)dfltChunk.Length,
            (uint)dfltInput.Length, true, true)
    };
    var decodedLogicalNames = new[]
    {
        new TtGamesDatLogicalFile(7, "Characters/hero.mesh", 20, true, "chunk2-index-hint"),
        new TtGamesDatLogicalFile(8, "Textures/hero.tsh", 21, true, "name-crc")
    };
    string decodedOutputPath = Path.Combine(root, "decoded-dat-output");
    TtGamesDatDecodedExtractionReport decodedExtraction =
        new TtGamesDatDecodedRecordExtractor().Extract(
            decodedDatPath, decodedRecords, decodedOutputPath, CancellationToken.None, decodedLogicalNames);
    TtGamesDatDecodedVerificationReport decodedVerification =
        new TtGamesDatDecodedRecordVerifier().Verify(decodedOutputPath, decodedDatPath);
    Check("Verifies decoded DAT outputs and re-hashes their original stored source ranges",
        decodedVerification.IsValid && decodedVerification.RecordsExpected == 2 &&
        decodedVerification.RecordsVerified == 2 &&
        decodedVerification.StoredSourceRangesVerified == 2);
        byte[] decodedFirst = File.ReadAllBytes(
        Path.Combine(decodedOutputPath, "record-00000020.decoded.bin"));
    byte[] decodedSecond = File.ReadAllBytes(
        Path.Combine(decodedOutputPath, "record-00000021.decoded.bin"));
    using JsonDocument decodedManifest = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(decodedOutputPath, "manifest.json")));
    Check("Extracts and decompresses bounded CC4 DAT records into separate decoded files",
        decodedExtraction.RecordsWritten == 2 &&
        decodedFirst.SequenceEqual("AAAA"u8.ToArray()) &&
        decodedSecond.SequenceEqual(dfltInput) &&
        decodedExtraction.UnpackedBytesWritten == 4 + dfltInput.Length &&
        decodedExtraction.Records.Single(item => item.Index == 20).LogicalFiles?.Single().ArchivePath == "Characters/hero.mesh" &&
        decodedExtraction.Records.Single(item => item.Index == 21).LogicalFiles?.Single().MappingMethod == "name-crc");
    Check("Writes decoded DAT manifest with codec names and stored/output SHA-256 hashes",
        decodedManifest.RootElement.GetProperty("records").GetArrayLength() == 2 &&
        decodedManifest.RootElement.GetProperty("records")[0].GetProperty("compression").GetString() == "LZ2K" &&
        decodedManifest.RootElement.GetProperty("records")[1].GetProperty("compression").GetString() == "DFLT" &&
        decodedManifest.RootElement.GetProperty("records")[0].GetProperty("outputSha256").GetString()?.Length == 64 &&
        decodedManifest.RootElement.GetProperty("records")[0].GetProperty("logicalFiles")[0].GetProperty("archivePath").GetString() == "Characters/hero.mesh" &&
        decodedManifest.RootElement.GetProperty("records")[1].GetProperty("logicalFiles")[0].GetProperty("mappingMethod").GetString() == "name-crc");
    string decodedTamperPath = Path.Combine(decodedOutputPath, "record-00000020.decoded.bin");
    byte[] originalDecodedPayload = File.ReadAllBytes(decodedTamperPath);
    originalDecodedPayload[0] ^= 0x01;
    File.WriteAllBytes(decodedTamperPath, originalDecodedPayload);
    TtGamesDatDecodedVerificationReport tamperedDecodedVerification =
        new TtGamesDatDecodedRecordVerifier().Verify(decodedOutputPath, decodedDatPath);
    Check("Rejects decoded DAT payload tampering against the extraction manifest",
        !tamperedDecodedVerification.IsValid &&
        tamperedDecodedVerification.Issues.Any(issue => issue.Code == "output-hash-mismatch"));
    originalDecodedPayload[0] ^= 0x01;
    File.WriteAllBytes(decodedTamperPath, originalDecodedPayload);
    byte[] originalDecodedSource = File.ReadAllBytes(decodedDatPath);
    originalDecodedSource[0] ^= 0x01;
    File.WriteAllBytes(decodedDatPath, originalDecodedSource);
    TtGamesDatDecodedVerificationReport tamperedSourceVerification =
        new TtGamesDatDecodedRecordVerifier().Verify(decodedOutputPath, decodedDatPath);
    Check("Rejects changes to original DAT stored ranges using recorded provenance hashes",
        !tamperedSourceVerification.IsValid &&
        tamperedSourceVerification.Issues.Any(issue => issue.Code == "stored-hash-mismatch"));
    originalDecodedSource[0] ^= 0x01;
    File.WriteAllBytes(decodedDatPath, originalDecodedSource);
    string unexpectedDecodedFile = Path.Combine(decodedOutputPath, "unexpected.bin");
    File.WriteAllText(unexpectedDecodedFile, "unlisted");
    TtGamesDatDecodedVerificationReport extraDecodedFileVerification =
        new TtGamesDatDecodedRecordVerifier().Verify(decodedOutputPath, decodedDatPath);
    Check("Rejects unlisted files in decoded DAT output directories",
        !extraDecodedFileVerification.IsValid &&
        extraDecodedFileVerification.Issues.Any(issue => issue.Code == "unlisted-entry"));
    File.Delete(unexpectedDecodedFile);
        ExpectFailure("Refuses to overwrite an existing decoded DAT extraction directory", () =>
        new TtGamesDatDecodedRecordExtractor().Extract(
            decodedDatPath, decodedRecords, decodedOutputPath),
        typeof(IOException));

    string unsupportedDatPath = Path.Combine(root, "unsupported-decoded-source.dat");
    File.WriteAllBytes(unsupportedDatPath, unknownCodecChunk);
    var unsupportedDecodedRecord = new TtGamesDatPhysicalRecord(
        22, 0, (uint)unknownCodecChunk.Length, 4, true, true);
    string unsupportedDecodedOutput = Path.Combine(root, "unsupported-decoded-output");
    ExpectFailure("Aborts decoded DAT extraction on an unsupported codec and removes staged output", () =>
        new TtGamesDatDecodedRecordExtractor().Extract(
            unsupportedDatPath, new[] { unsupportedDecodedRecord }, unsupportedDecodedOutput),
        typeof(NotSupportedException));
    Check("Unsupported-codec failure publishes no partial decoded DAT directory",
        !Directory.Exists(unsupportedDecodedOutput));

    string invalidBoundsOutput = Path.Combine(root, "invalid-bounds-decoded-output");
    var invalidBoundsDecodedRecord = new TtGamesDatPhysicalRecord(
        23, 0, (uint)lz2kLiteralChunk.Length, 4, true, false);
    ExpectFailure("Refuses decoded extraction when the DAT inspector marked a record out of bounds", () =>
        new TtGamesDatDecodedRecordExtractor().Extract(
            decodedDatPath, new[] { invalidBoundsDecodedRecord }, invalidBoundsOutput),
        typeof(InvalidDataException));
    Check("Out-of-bounds decoded record publishes no output directory",
        !Directory.Exists(invalidBoundsOutput));

    using (var cancelledDecodedExtraction = new CancellationTokenSource())
    {
        cancelledDecodedExtraction.Cancel();
        string cancelledDecodedOutput = Path.Combine(root, "cancelled-decoded-output");
        ExpectFailure("Observes cancellation before decoded DAT extraction", () =>
            new TtGamesDatDecodedRecordExtractor().Extract(
                decodedDatPath, decodedRecords, cancelledDecodedOutput,
                cancelledDecodedExtraction.Token),
            typeof(OperationCanceledException));
        Check("Cancelled decoded DAT extraction publishes no output directory",
            !Directory.Exists(cancelledDecodedOutput));
    }

    byte[] decodedTshBytes = BuildTsh(4, true);
    string decodedTshDatPath = Path.Combine(root, "decoded-tsh-source.dat");
    File.WriteAllBytes(decodedTshDatPath, decodedTshBytes);
    string decodedTshOutputPath = Path.Combine(root, "decoded-tsh-output");
    var decodedTshRecord = new TtGamesDatPhysicalRecord(
        50, 0, (uint)decodedTshBytes.Length, (uint)decodedTshBytes.Length, false, true);
    var decodedTshLogicalName = new[]
    {
        new TtGamesDatLogicalFile(15, "Textures/character.tsh", 50, true, "chunk2-index-hint")
    };
    new TtGamesDatDecodedRecordExtractor().Extract(
        decodedTshDatPath, new[] { decodedTshRecord }, decodedTshOutputPath,
        CancellationToken.None, decodedTshLogicalName);
    TtGamesDecodedAssetInventoryReport endToEndTshInventory =
        new TtGamesDecodedAssetIdentifier().Identify(decodedTshOutputPath);
    Check("Carries a decoded TSH from DAT extraction through structural identification with source mapping",
        endToEndTshInventory.FilesInspected == 1 &&
        endToEndTshInventory.Findings.Single().DetectedFormat == "TT Games NuTextureSheet v4" &&
        endToEndTshInventory.Findings.Single().SourceManifestVerified &&
        endToEndTshInventory.Findings.Single().SourcePayloadOffset == 0 &&
        endToEndTshInventory.Findings.Single().SourceLogicalFiles?.Single().ArchivePath == "Textures/character.tsh");

    const int delayedTshTablePadding = 70 * 1024;
    byte[] delayedTsh = new byte[decodedTshBytes.Length + delayedTshTablePadding];
    decodedTshBytes.AsSpan(0, 32).CopyTo(delayedTsh);
    decodedTshBytes.AsSpan(32).CopyTo(delayedTsh.AsSpan(32 + delayedTshTablePadding));
    int delayedInnerHeaderOffset = 32 + delayedTshTablePadding;
    BinaryPrimitives.WriteUInt32BigEndian(delayedTsh.AsSpan(0, 4), (uint)(delayedTsh.Length - 4));
    BinaryPrimitives.WriteUInt32BigEndian(delayedTsh.AsSpan(delayedInnerHeaderOffset, 4),
        (uint)(delayedTsh.Length - delayedInnerHeaderOffset));
    string delayedTshDirectory = Path.Combine(root, "delayed-tsh-signature");
    Directory.CreateDirectory(delayedTshDirectory);
    File.WriteAllBytes(Path.Combine(delayedTshDirectory, "record-00000043.decoded.bin"), delayedTsh);
    TtGamesDecodedAssetInventoryReport delayedTshInventory =
        new TtGamesDecodedAssetIdentifier().Identify(delayedTshDirectory);
    Check("Structurally validates a TSH table beyond the 64 KiB signature prefix using the bounded reader search",
        delayedTshInventory.Findings.Single().DetectedFormat == "TT Games NuTextureSheet v4" &&
        delayedTshInventory.Findings.Single().SuggestedExtension == ".tsh");

    string identifiedDirectory = Path.Combine(root, "identified-decoded-assets");
    Directory.CreateDirectory(identifiedDirectory);
    byte[] pngSignature = File.ReadAllBytes(Path.Combine(cropOutputPath, firstCrop.FileName));
    byte[] malformedPng = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13 };
    byte[] glbJson = System.Text.Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"}}");
    int glbJsonPaddedLength = (glbJson.Length + 3) & ~3;
    byte[] glbSignature = new byte[20 + glbJsonPaddedLength];
    "glTF"u8.CopyTo(glbSignature);
    BinaryPrimitives.WriteUInt32LittleEndian(glbSignature.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(glbSignature.AsSpan(8), (uint)glbSignature.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(glbSignature.AsSpan(12), (uint)glbJsonPaddedLength);
    "JSON"u8.CopyTo(glbSignature.AsSpan(16));
    glbJson.CopyTo(glbSignature, 20);
    glbSignature.AsSpan(20 + glbJson.Length).Fill(0x20);
    byte[] malformedGlb = new byte[16];
    "glTF"u8.CopyTo(malformedGlb);
    BinaryPrimitives.WriteUInt32LittleEndian(malformedGlb.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(malformedGlb.AsSpan(8), 16);
    byte[] tshForDds = BuildTsh(4, true);
    byte[] malformedTsh = BuildTsh(4, true);
    BinaryPrimitives.WriteUInt32BigEndian(malformedTsh.AsSpan(32 + 8 + 16), 0);
    int embeddedDdsOffset = 32 + 8 + 20 + 2 * 56;
    byte[] ddsSignature = tshForDds.AsSpan(embeddedDdsOffset).ToArray();
    byte[] malformedDds = new byte[16];
    "DDS "u8.CopyTo(malformedDds);
    byte[] rgbDds = (byte[])ddsSignature.Clone();
    Array.Resize(ref rgbDds, 128 + 64 * 64 * 4);
    BinaryPrimitives.WriteUInt32LittleEndian(rgbDds.AsSpan(80), 0x41);
    BinaryPrimitives.WriteUInt32LittleEndian(rgbDds.AsSpan(88), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(rgbDds.AsSpan(92), 0x00ff0000);
    BinaryPrimitives.WriteUInt32LittleEndian(rgbDds.AsSpan(96), 0x0000ff00);
    BinaryPrimitives.WriteUInt32LittleEndian(rgbDds.AsSpan(100), 0x000000ff);
    BinaryPrimitives.WriteUInt32LittleEndian(rgbDds.AsSpan(104), 0xff000000);
    byte[] truncatedDdsPayload = ddsSignature[..^64];
    byte[] malformedGlbChunk = new byte[glbSignature.Length + 8];
    glbSignature.CopyTo(malformedGlbChunk, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(malformedGlbChunk.AsSpan(8), (uint)malformedGlbChunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(malformedGlbChunk.AsSpan(glbSignature.Length), 100);
    "BIN "u8.CopyTo(malformedGlbChunk.AsSpan(glbSignature.Length + 4));
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000031.decoded.bin"), pngSignature);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000040.decoded.bin"), malformedTsh);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000041.decoded.bin"), malformedPng);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000032.decoded.bin"), glbSignature);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000034.decoded.bin"), BuildTsh(4, true));
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000035.decoded.bin"), malformedGlb);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000036.decoded.bin"), ddsSignature);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000037.decoded.bin"), malformedDds);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000038.decoded.bin"), malformedGlbChunk);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000039.decoded.bin"), rgbDds);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000042.decoded.bin"), truncatedDdsPayload);
    byte[] nonTshNuResource = new byte[64];
    ".CC4"u8.CopyTo(nonTshNuResource.AsSpan(4));
    "HSERHSER"u8.CopyTo(nonTshNuResource.AsSpan(12));
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000044.decoded.bin"), nonTshNuResource);
    File.WriteAllBytes(Path.Combine(identifiedDirectory, "record-00000033.decoded.bin"), new byte[] { 1, 2, 3, 4, 5 });
    string pngOutputHash = Convert.ToHexString(SHA256.HashData(pngSignature)).ToLowerInvariant();
    string fakeStoredHash = new string('a', 64);
    File.WriteAllText(Path.Combine(identifiedDirectory, "manifest.json"), JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        format = "tt-games-cc4-decoded-record-inventory",
        sourceLength = 16384L,
        records = new object[]
        {
            new { index = 31, fileName = "record-00000031.decoded.bin", payloadOffset = 4096UL,
                storedSize = 512U, unpackedSize = (uint)pngSignature.Length, compression = "ZLIB",
                chunksDecoded = 2, storedSha256 = fakeStoredHash, outputSha256 = pngOutputHash,
                logicalFiles = new[]
                {
                    new { logicalIndex = 7U, archivePath = "Characters/hero.png",
                        physicalRecordIndex = 31U, hasResolvedName = true, mappingMethod = "chunk2-index-hint" }
                } },
            new { index = 32, fileName = "record-00000032.decoded.bin", payloadOffset = 8192UL,
                storedSize = 256U, unpackedSize = (uint)glbSignature.Length, compression = "LZ2K",
                chunksDecoded = 1, storedSha256 = fakeStoredHash, outputSha256 = new string('b', 64) },
            new { index = 999, fileName = "record-00000999.decoded.bin", payloadOffset = 12288UL,
                storedSize = 100U, unpackedSize = 100U, compression = "ZLIB",
                chunksDecoded = 1, storedSha256 = fakeStoredHash, outputSha256 = fakeStoredHash }
        }
    }));
    TtGamesDecodedAssetInventoryReport assetInventory =
        new TtGamesDecodedAssetIdentifier().Identify(identifiedDirectory);
    Check("Counts all decoded records and recognized signatures",
        assetInventory.FilesInspected == 13 && assetInventory.RecognizedFiles == 12 &&
        assetInventory.UnknownFiles == 1);
    Check("Restores verified DAT source provenance and rejects manifest mismatches",
        assetInventory.Findings.Single(item => item.RecordIndex == 31).SourceManifestVerified &&
        assetInventory.Findings.Single(item => item.RecordIndex == 31).SourcePayloadOffset == 4096 &&
        assetInventory.Findings.Single(item => item.RecordIndex == 31).SourceStoredSize == 512 &&
        assetInventory.Findings.Single(item => item.RecordIndex == 31).SourceCompression == "ZLIB" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 31).SourceChunksDecoded == 2 &&
        assetInventory.Findings.Single(item => item.RecordIndex == 31).SourceLogicalFiles?.Single().ArchivePath == "Characters/hero.png" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 31).SourceLogicalFiles?.Single().MappingMethod == "chunk2-index-hint" &&
        !assetInventory.Findings.Single(item => item.RecordIndex == 32).SourceManifestVerified &&
        assetInventory.Warnings.Any(warning => warning.Contains("Record 32 does not match", StringComparison.Ordinal)) &&
        assetInventory.Warnings.Any(warning => warning.Contains("1 decoded manifest record(s) have no matching", StringComparison.Ordinal)));
    Check("Recognizes valid PNG and structurally valid GLB v2",
        assetInventory.Findings.Single(item => item.RecordIndex == 31).DetectedFormat == "PNG image (structurally validated)" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 31).Assessment.Contains("chunk CRC are valid", StringComparison.Ordinal) &&
        assetInventory.Findings.Single(item => item.RecordIndex == 32).SuggestedExtension == ".glb" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 32).Assessment.Contains("glTF 2.x asset declaration", StringComparison.Ordinal));
    Check("Keeps non-TSH CC4/HSER resources as candidates instead of falsely labeling them malformed TSH",
        assetInventory.Findings.Single(item => item.RecordIndex == 44).DetectedFormat == "TT Games NuResource candidate");
    Check("Fully parses TT Games NuTextureSheet v4 crop-table metadata",
        assetInventory.Findings.Single(item => item.RecordIndex == 34).DetectedFormat == "TT Games NuTextureSheet v4" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 34).Assessment.Contains("2 crop entries", StringComparison.Ordinal));
    Check("Rejects malformed GLB and DDS headers",
        assetInventory.Findings.Single(item => item.RecordIndex == 35).DetectedFormat == "Malformed GLB candidate" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 37).DetectedFormat == "Malformed DDS candidate" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 42).DetectedFormat == "Malformed DDS candidate" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 40).DetectedFormat == "Malformed TT Games NuTextureSheet candidate" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 41).DetectedFormat == "Malformed PNG candidate");
    Check("Walks the complete GLB chunk table and rejects an out-of-bounds trailing chunk",
        assetInventory.Findings.Single(item => item.RecordIndex == 38).DetectedFormat == "Malformed GLB candidate" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 38).Assessment.Contains("extends beyond", StringComparison.Ordinal));
    Check("Recognizes compressed and RGB DDS pixel layouts",
        assetInventory.Findings.Single(item => item.RecordIndex == 36).DetectedFormat == "DDS (structurally validated)" &&
        assetInventory.Findings.Single(item => item.RecordIndex == 36).Assessment.Contains("passed metadata/payload-bound checks", StringComparison.Ordinal) &&
        assetInventory.Findings.Single(item => item.RecordIndex == 39).DetectedFormat == "DDS (structurally validated)");
    Check("Asset category totals reconcile with inventory file and byte totals",
        assetInventory.Categories.Sum(item => item.Files) == assetInventory.FilesInspected &&
        assetInventory.Categories.Sum(item => item.Bytes) == assetInventory.BytesInspected &&
        assetInventory.Categories.Single(item => item.DetectedFormat == "DDS (structurally validated)").Files == 2);
    Check("Identification leaves the original decoded PNG bytes unchanged",
        File.ReadAllBytes(Path.Combine(identifiedDirectory, "record-00000031.decoded.bin")).SequenceEqual(pngSignature));
    Check("Writes a decoded asset inventory with exact file sizes and SHA-256 provenance",
        File.Exists(assetInventory.ReportPath) &&
        assetInventory.Findings.All(item => item.Sha256.Length == 64) &&
        assetInventory.BytesInspected == pngSignature.Length + glbSignature.Length + BuildTsh(4, true).Length +
            malformedGlb.Length + ddsSignature.Length + malformedDds.Length + malformedGlbChunk.Length +
            rgbDds.Length + malformedTsh.Length + malformedPng.Length + truncatedDdsPayload.Length + 5 + nonTshNuResource.Length &&
        JsonDocument.Parse(File.ReadAllText(assetInventory.ReportPath)).RootElement
            .GetProperty("interpretation").GetString()!.Contains("full structural checks for DDS, PNG, GLB and supported TT Games TSH", StringComparison.Ordinal) &&
        JsonDocument.Parse(File.ReadAllText(assetInventory.ReportPath)).RootElement
            .GetProperty("categories").GetArrayLength() == assetInventory.Categories.Count &&
        JsonDocument.Parse(File.ReadAllText(assetInventory.ReportPath)).RootElement
            .GetProperty("decodedManifestMatches").GetInt32() == 1 &&
        JsonDocument.Parse(File.ReadAllText(assetInventory.ReportPath)).RootElement
            .GetProperty("logicalFilenameHints").GetInt32() == 1);
    using (var cancelledAssetIdentification = new CancellationTokenSource())
    {
        cancelledAssetIdentification.Cancel();
        ExpectFailure("Observes cancellation before decoded asset identification", () =>
            new TtGamesDecodedAssetIdentifier().Identify(
                identifiedDirectory, cancelledAssetIdentification.Token),
            typeof(OperationCanceledException));
    }
    ExpectFailure("Rejects a missing decoded-record directory", () =>
        new TtGamesDecodedAssetIdentifier().Identify(Path.Combine(root, "missing-decoded-records")),
        typeof(DirectoryNotFoundException));

    string logicalDatPath = Path.Combine(root, "logical-record-source.dat");
    File.WriteAllBytes(logicalDatPath, new byte[] { 10, 11, 12, 13, 20, 21, 22, 23 });
    var logicalPhysicalRecords = new[]
    {
        new TtGamesDatPhysicalRecord(40, 0, 4, 4, false, true),
        new TtGamesDatPhysicalRecord(41, 4, 4, 4, false, true)
    };
    var logicalEntries = new[]
    {
        new TtGamesDatLogicalFile(0, "textures/hero.bin", 40, true, "chunk2-index-hint"),
        new TtGamesDatLogicalFile(1, "unresolved-name", 41, false, "unresolved"),
        new TtGamesDatLogicalFile(2, "fallback-name.bin", 41, true, "file-id-order-fallback")
    };
    string logicalOutput = Path.Combine(root, "logical-extracted");
    TtGamesDatLogicalExtractionReport logicalExtraction =
        new TtGamesDatLogicalFileExtractor().Extract(
            logicalDatPath, logicalEntries, logicalPhysicalRecords, logicalOutput);
    Check("Reconstructs safe logical CC4 paths using resolved physical-record mappings",
        logicalExtraction.FilesWritten == 1 && logicalExtraction.UnresolvedNamesSkipped == 1 &&
        logicalExtraction.UnresolvedMappingsSkipped == 1 &&
        File.ReadAllBytes(Path.Combine(logicalOutput, "textures", "hero.bin"))
            .SequenceEqual(new byte[] { 10, 11, 12, 13 }));
    Check("Writes logical extraction provenance including mapping method and output SHA-256",
        logicalExtraction.Files.Single().MappingMethod == "chunk2-index-hint" &&
        logicalExtraction.UnresolvedMappingsSkipped == 1 &&
        logicalExtraction.Files.Single().Sha256.Length == 64 &&
        File.Exists(Path.Combine(logicalOutput, "logical-extraction-manifest.json")));
    TtGamesDatLogicalVerificationReport logicalVerification =
        new TtGamesDatLogicalExtractionVerifier().Verify(logicalOutput);
    Check("Verifies logical CC4 files, manifest totals and output SHA-256 values",
        logicalVerification.IsValid && logicalVerification.FilesExpected == 1 &&
        logicalVerification.FilesVerified == 1);
    string verifiedLogicalFile = Path.Combine(logicalOutput, "textures", "hero.bin");
    byte[] originalLogicalBytes = File.ReadAllBytes(verifiedLogicalFile);
    originalLogicalBytes[0] ^= 0x01;
    File.WriteAllBytes(verifiedLogicalFile, originalLogicalBytes);
    TtGamesDatLogicalVerificationReport tamperedLogicalVerification =
        new TtGamesDatLogicalExtractionVerifier().Verify(logicalOutput);
    Check("Rejects tampering in a resolved logical CC4 output file",
        !tamperedLogicalVerification.IsValid &&
        tamperedLogicalVerification.Issues.Any(issue => issue.Code == "hash-mismatch"));

    string logicalExternalDirectory = Path.Combine(root, "logical-verifier-external");
    Directory.CreateDirectory(logicalExternalDirectory);
    File.WriteAllText(Path.Combine(logicalExternalDirectory, "outside-sentinel.txt"), "must-not-be-traversed");
    string logicalDirectoryLink = Path.Combine(logicalOutput, "external-link");
    Directory.CreateSymbolicLink(logicalDirectoryLink, logicalExternalDirectory);
    TtGamesDatLogicalVerificationReport reparseVerification =
        new TtGamesDatLogicalExtractionVerifier().Verify(logicalOutput);
    Check("Rejects reparse points without traversing outside logical extraction output",
        !reparseVerification.IsValid &&
        reparseVerification.Issues.Any(issue => issue.Code == "reparse-point") &&
        !reparseVerification.Issues.Any(issue => issue.Path.Contains("outside-sentinel.txt", StringComparison.Ordinal)));
    Directory.Delete(logicalDirectoryLink);
    Directory.Delete(logicalExternalDirectory, true);
    originalLogicalBytes[0] ^= 0x01;
    File.WriteAllBytes(verifiedLogicalFile, originalLogicalBytes);
    ExpectFailure("Refuses to overwrite an existing logical CC4 extraction directory", () =>
        new TtGamesDatLogicalFileExtractor().Extract(
            logicalDatPath, logicalEntries, logicalPhysicalRecords, logicalOutput),
        typeof(IOException));
    string traversalOutput = Path.Combine(root, "logical-traversal-output");
    ExpectFailure("Rejects traversal in resolved logical CC4 archive paths", () =>
        new TtGamesDatLogicalFileExtractor().Extract(
            logicalDatPath,
            new[] { new TtGamesDatLogicalFile(0, "../escape.bin", 40, true, "chunk2-index-hint") },
            logicalPhysicalRecords, traversalOutput),
        typeof(InvalidDataException));
    Check("Unsafe logical CC4 paths publish no output directory", !Directory.Exists(traversalOutput));
    string reservedLogicalOutput = Path.Combine(root, "logical-reserved-name-output");
    ExpectFailure("Rejects Windows reserved device names in resolved logical archive paths", () =>
        new TtGamesDatLogicalFileExtractor().Extract(
            logicalDatPath,
            new[] { new TtGamesDatLogicalFile(0, "textures/CON.dds", 40, true, "chunk2-index-hint") },
            logicalPhysicalRecords, reservedLogicalOutput),
        typeof(InvalidDataException));
    Check("Windows reserved logical names publish no output directory",
        !Directory.Exists(reservedLogicalOutput));
    string duplicateLogicalOutput = Path.Combine(root, "logical-duplicate-output");
    ExpectFailure("Rejects duplicate resolved logical paths before writing output", () =>
        new TtGamesDatLogicalFileExtractor().Extract(
            logicalDatPath,
            new[]
            {
                new TtGamesDatLogicalFile(0, "same.bin", 40, true, "chunk2-index-hint"),
                new TtGamesDatLogicalFile(1, "same.bin", 41, true, "name-crc")
            },
            logicalPhysicalRecords, duplicateLogicalOutput),
        typeof(InvalidDataException));
    Check("Duplicate logical paths publish no output directory", !Directory.Exists(duplicateLogicalOutput));
    string missingPhysicalOutput = Path.Combine(root, "logical-missing-physical-output");
    ExpectFailure("Rejects logical entries that reference a missing physical record", () =>
        new TtGamesDatLogicalFileExtractor().Extract(
            logicalDatPath,
            new[] { new TtGamesDatLogicalFile(0, "missing.bin", 999, true, "chunk2-index-hint") },
            logicalPhysicalRecords, missingPhysicalOutput),
        typeof(InvalidDataException));
    using (var cancelledLogicalExtraction = new CancellationTokenSource())
    {
        cancelledLogicalExtraction.Cancel();
        string cancelledLogicalOutput = Path.Combine(root, "logical-cancelled-output");
        ExpectFailure("Observes cancellation before logical CC4 extraction", () =>
            new TtGamesDatLogicalFileExtractor().Extract(
                logicalDatPath, logicalEntries, logicalPhysicalRecords,
                cancelledLogicalOutput, cancelledLogicalExtraction.Token),
            typeof(OperationCanceledException));
        Check("Cancelled logical CC4 extraction publishes no output directory",
            !Directory.Exists(cancelledLogicalOutput));
    }


    // Small, explicit sample-kit export: copies only selected files, hashes them,
    // and verifies the exact published file set without scanning the source tree.
    string kitSourceA = Path.Combine(root, "sample-source-a.bin");
    string kitSourceB = Path.Combine(root, "sample-source-b.tga");
    byte[] kitBytesA = Enumerable.Range(0, 4096).Select(value => (byte)(value * 7)).ToArray();
    byte[] kitBytesB = Enumerable.Range(0, 2048).Select(value => (byte)(value * 11)).ToArray();
    File.WriteAllBytes(kitSourceA, kitBytesA);
    File.WriteAllBytes(kitSourceB, kitBytesB);
    string kitOutput = Path.Combine(root, "sample-kit");
    PortingSampleKitResult kitResult = new PortingSampleKitService().Create(
        new[]
        {
            new PortingSampleKitInput(kitSourceA, "sample-dat.bin", "Small DAT range fixture"),
            new PortingSampleKitInput(kitSourceB, "texture-sample.tga", "TGA decoder fixture")
        }, kitOutput);
    PortingSampleKitVerificationReport kitVerification =
        new PortingSampleKitVerifier().Verify(kitOutput);
    Check("Sample-kit exporter copies only selected inputs and records byte provenance",
        kitResult.Manifest.FileCount == 2 && kitResult.Manifest.TotalBytes == kitBytesA.Length + kitBytesB.Length &&
        kitResult.Manifest.Files.All(item => item.Sha256.Length == 64) &&
        File.ReadAllBytes(Path.Combine(kitOutput, "sample-dat.bin")).SequenceEqual(kitBytesA) &&
        File.ReadAllBytes(Path.Combine(kitOutput, "texture-sample.tga")).SequenceEqual(kitBytesB) &&
        kitVerification.IsValid && kitVerification.FilesVerified == 2);
    Xbox360PreparedPackageReadinessReport kitReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(kitOutput);
    Check("Prepared-package readiness audit includes verified authorized sample-kit evidence",
        kitReadiness.Findings.Any(finding =>
            finding.Category == "Authorized sample-kit evidence" &&
            finding.Status == "PASS" &&
            finding.Summary.Contains("sample-kit payload inventory", StringComparison.OrdinalIgnoreCase)));
    byte[] tamperedKitFile = File.ReadAllBytes(Path.Combine(kitOutput, "sample-dat.bin"));
    tamperedKitFile[0] ^= 0xFF;
    File.WriteAllBytes(Path.Combine(kitOutput, "sample-dat.bin"), tamperedKitFile);
    PortingSampleKitVerificationReport tamperedKitVerification =
        new PortingSampleKitVerifier().Verify(kitOutput);
    Check("Sample-kit verifier detects payload tampering",
        !tamperedKitVerification.IsValid &&
        tamperedKitVerification.Issues.Any(issue => issue.Contains("SHA-256 mismatch", StringComparison.Ordinal)));
    Xbox360PreparedPackageReadinessReport tamperedKitReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(kitOutput);
    Check("Prepared-package readiness audit fails tampered authorized sample-kit evidence",
        tamperedKitReadiness.Findings.Any(finding =>
            finding.Category == "Authorized sample-kit evidence" &&
            finding.Status == "FAIL"));
    // Verify that the aggregate readiness auditor discovers and checks a TGA-derived
    // Xenos surface package, not merely the standalone TGA package verifier.
    string tinyTgaPath = Path.Combine(root, "tiny-xenos-source.tga");
    byte[] tinyTga =
    [
        0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 0, 1, 0, 24, 0,
        30, 20, 10
    ];
    File.WriteAllBytes(tinyTgaPath, tinyTga);
    string tgaXenosPackage = Path.Combine(root, "tga-xenos-package");
    TgaXbox360TexturePackageResult tgaXenosResult =
        new TgaXbox360TexturePackageBuilder().Build(
            tinyTgaPath, tgaXenosPackage, 32, Xbox360TextureEndianMode.None);
    TgaXbox360TextureVerificationReport tgaXenosVerification =
        new TgaXbox360TexturePackageVerifier().Verify(tgaXenosResult.ManifestPath);
    Check("TGA-to-Xenos surface package is independently verifiable",
        tgaXenosVerification.IsValid && !tgaXenosVerification.SourceVerified &&
        !tgaXenosVerification.ConversionReplayed);
    Xbox360PreparedPackageReadinessReport tgaXenosReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(tgaXenosPackage);
    Check("Prepared-package readiness audit discovers TGA-to-Xenos surface packages",
        tgaXenosReadiness.Findings.Any(finding =>
            finding.Category == "TGA to Xenos surface package" &&
            finding.Status == "PASS"));
    byte[] tamperedTgaSurface = File.ReadAllBytes(tgaXenosResult.TextureDataPath);
    tamperedTgaSurface[0] ^= 0x01;
    File.WriteAllBytes(tgaXenosResult.TextureDataPath, tamperedTgaSurface);
    Xbox360PreparedPackageReadinessReport tamperedTgaReadiness =
        new Xbox360PreparedPackageReadinessAuditor().Audit(tgaXenosPackage);
    Check("Prepared-package readiness audit detects tampered TGA-to-Xenos surface payloads",
        tamperedTgaReadiness.Findings.Any(finding =>
            finding.Category == "TGA to Xenos surface package" &&
            finding.Status == "FAIL"));

    ExpectFailure("Sample-kit exporter refuses an existing destination", () =>
        new PortingSampleKitService().Create(
            new[] { new PortingSampleKitInput(kitSourceA, "sample.bin", "fixture") }, kitOutput),
        typeof(IOException));
    ExpectFailure("Sample-kit exporter rejects path traversal output names", () =>
        new PortingSampleKitService().Create(
            new[] { new PortingSampleKitInput(kitSourceA, "../escape.bin", "fixture") },
            Path.Combine(root, "unsafe-kit")),
        typeof(InvalidDataException));
    using (var cancelledKit = new CancellationTokenSource())
    {
        cancelledKit.Cancel();
        string cancelledKitOutput = Path.Combine(root, "cancelled-kit");
        ExpectFailure("Sample-kit exporter observes cancellation before staging", () =>
            new PortingSampleKitService().Create(
                new[] { new PortingSampleKitInput(kitSourceA, "sample.bin", "fixture") },
                cancelledKitOutput, cancelledKit.Token),
            typeof(OperationCanceledException));
        Check("Cancelled sample-kit export publishes no output",
            !Directory.Exists(cancelledKitOutput));
    }

    Console.WriteLine($"RESULT: {passed} passed, {failed} failed");
    Environment.ExitCode = failed == 0 ? 0 : 1;
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}


byte[] BuildCc4NamedHeader()
{
    const int headerOffset = 4;
    const int namesOffset = headerOffset + 32;
    byte[] names = System.Text.Encoding.UTF8.GetBytes("characters\0hero.mesh\0");
    const int namesCount = 2;
    const int entrySize = 12;
    int entriesOffset = namesOffset + names.Length + 4;
    int tableOffset = entriesOffset + namesCount * entrySize;
    const int physicalRecordSize = 12;
    byte[] result = new byte[tableOffset + 8 + physicalRecordSize + 4];

    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4, 4), (uint)(result.Length - 4));
    ".CC4"u8.CopyTo(result.AsSpan(8));
    "0TAD"u8.CopyTo(result.AsSpan(12));
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(20), 2);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(24), 1);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(28), namesCount);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(32), (uint)names.Length);
    names.CopyTo(result, namesOffset);

    int entry = entriesOffset;
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(entry), 0);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(entry + 4), 0);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(entry + 6), 0);
    BinaryPrimitives.WriteInt16BigEndian(result.AsSpan(entry + 8), 0);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(entry + 10), 0);

    entry += entrySize;
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(entry), 11);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(entry + 4), 0);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(entry + 6), 0);
    BinaryPrimitives.WriteInt16BigEndian(result.AsSpan(entry + 8), 0);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(entry + 10), 1);

    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(tableOffset), unchecked((uint)-10));
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(tableOffset + 4), 1);
    int physical = tableOffset + 8;
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(physical), 128);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(physical + 4), 4);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(physical + 8), 4);
    return result;
}

byte[] BuildCc4Header(
    uint payloadOffset, uint storedSize, uint unpackedSize, int recordType = 0)
{
    int recordSize = recordType == -10 ? 12 : 16;
    byte[] header = new byte[48 + recordSize];
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)(header.Length - 4));
    ".CC4"u8.CopyTo(header.AsSpan(8));
    "0TAD"u8.CopyTo(header.AsSpan(12));
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), 2);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), 1);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(28), 0);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(32), 0);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(40), unchecked((uint)recordType));
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(44), 1);

    Span<byte> record = header.AsSpan(48, recordSize);
    if (recordType <= -13)
    {
        BinaryPrimitives.WriteUInt16BigEndian(record, unpackedSize != storedSize ? (ushort)1 : (ushort)0);
        BinaryPrimitives.WriteUInt32BigEndian(record[4..], payloadOffset);
        BinaryPrimitives.WriteUInt32BigEndian(record[8..], storedSize);
        BinaryPrimitives.WriteUInt32BigEndian(record[12..], unpackedSize);
    }
    else if (recordType <= -11)
    {
        BinaryPrimitives.WriteUInt64BigEndian(record, payloadOffset);
        BinaryPrimitives.WriteUInt32BigEndian(record[8..], storedSize);
        uint packedSize = unpackedSize | (unpackedSize != storedSize ? 0x80000000u : 0u);
        BinaryPrimitives.WriteUInt32BigEndian(record[12..], packedSize);
    }
    else if (recordType == -10)
    {
        BinaryPrimitives.WriteUInt32BigEndian(record, payloadOffset);
        BinaryPrimitives.WriteUInt32BigEndian(record[4..], storedSize);
        uint packedSize = unpackedSize | (unpackedSize != storedSize ? 0x80000000u : 0u);
        BinaryPrimitives.WriteUInt32BigEndian(record[8..], packedSize);
    }
    else
    {
        BinaryPrimitives.WriteUInt32BigEndian(record, payloadOffset >> 8);
        BinaryPrimitives.WriteUInt32BigEndian(record[4..], storedSize);
        BinaryPrimitives.WriteUInt32BigEndian(record[8..], unpackedSize);
        record[12] = unpackedSize != storedSize ? (byte)1 : (byte)0;
        record[15] = (byte)(payloadOffset & 0xff);
    }

    return header;
}




byte[] BuildLz2kSingleLiteralPayload(byte value, int literalCount)
{
    var bits = new List<int>();
    void Put(uint number, int count)
    {
        for (int bit = count - 1; bit >= 0; bit--)
            bits.Add((int)((number >> bit) & 1));
    }

    Put((uint)literalCount, 16); // token count in this LZ2K block
    Put(0, 5); Put(0, 5);        // code-length dictionary: single symbol 0
    Put(0, 9); Put(value, 9);    // literal dictionary: single literal symbol
    Put(0, 4); Put(0, 4);        // offset dictionary: single symbol 0
    while ((bits.Count & 7) != 0) bits.Add(0);
    byte[] result = new byte[bits.Count / 8];
    for (int i = 0; i < bits.Count; i++)
        result[i >> 3] |= (byte)(bits[i] << (7 - (i & 7)));
    return result;
}

byte[] BuildLz2kRepeatDistanceOnePayload(bool includeInitialLiteral)
{
    var bits = new List<int>();
    void Put(uint number, int count)
    {
        for (int bit = count - 1; bit >= 0; bit--)
            bits.Add((int)((number >> bit) & 1));
    }

    Put(includeInitialLiteral ? 2u : 1u, 16); // LZ tokens
    Put(4, 5);       // four code-length symbols are described
    Put(1, 3);       // symbol 0: one-bit code
    Put(0, 3);       // symbol 1: unused
    Put(0, 3);       // symbol 2: unused
    Put(0, 2);       // no skipped symbols after segment one
    Put(1, 3);       // symbol 3: one-bit code
    Put(257, 9);     // literal/length symbols 0 through 256
    for (int symbol = 0; symbol <= 256; symbol++)
        Put(symbol is 65 or 256 ? 1u : 0u, 1); // code-length symbol 3 or 0
    Put(0, 4); Put(0, 4); // offset dictionary: only offset symbol zero (distance 1)
    if (includeInitialLiteral)
        Put(0, 1); // literal 'A' is first among the one-bit literal codes
    Put(1, 1);     // repeat symbol 256 => length 3, offset symbol zero => distance 1
    while ((bits.Count & 7) != 0) bits.Add(0);
    byte[] result = new byte[bits.Count / 8];
    for (int i = 0; i < bits.Count; i++)
        result[i >> 3] |= (byte)(bits[i] << (7 - (i & 7)));
    return result;
}

byte[] BuildLz2kChunk(byte[] payload, uint unpackedSize)
{
    byte[] result = new byte[12 + payload.Length];
    "LZ2K"u8.CopyTo(result);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), unpackedSize);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)payload.Length);
    payload.CopyTo(result, 12);
    return result;
}

byte[] BuildDfltChunk(byte[] unpacked)
{
    using var compressed = new MemoryStream();
    using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        deflate.Write(unpacked);
    byte[] payload = compressed.ToArray();
    byte[] result = new byte[12 + payload.Length];
    "DFLT"u8.CopyTo(result);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)payload.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)unpacked.Length);
    payload.CopyTo(result, 12);
    return result;
}

byte[] BuildTsh(
    int version,
    bool includeVectorTag,
    bool invalidUv = false,
    bool invalidCrop = false)
{
    byte[] dds = new byte[128 + (64 / 4) * (64 / 4) * 8];
    "DDS "u8.CopyTo(dds);
    BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(4), 124);
    BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(8), 0x0002100Fu);
    BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(12), 64);
    BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(16), 64);
    BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(28), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(76), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(80), 4);
    "DXT1"u8.CopyTo(dds.AsSpan(84));
    for (int i = 128; i < dds.Length; i++)
        dds[i] = (byte)(i * 13);

    const int innerHeaderOffset = 32;
    const int tableOffset = innerHeaderOffset + 8;
    const int entryCount = 2;
    byte[] result = new byte[tableOffset + 20 + entryCount * 56 + dds.Length];
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)(result.Length - 4));
    ".CC4"u8.CopyTo(result.AsSpan(4));
    "HSERHSER"u8.CopyTo(result.AsSpan(12));
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(innerHeaderOffset, 4),
        (uint)(result.Length - innerHeaderOffset));
    ".CC4"u8.CopyTo(result.AsSpan(innerHeaderOffset + 4));
    "HSXT"u8.CopyTo(result.AsSpan(tableOffset));
    "HSXT"u8.CopyTo(result.AsSpan(tableOffset + 4));
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(tableOffset + 8), (uint)version);
    if (includeVectorTag)
        "ROTV"u8.CopyTo(result.AsSpan(tableOffset + 12));
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(tableOffset + 16), entryCount);

    for (int index = 0; index < entryCount; index++)
    {
        Span<byte> entry = result.AsSpan(tableOffset + 20 + index * 56, 56);
        WriteTshFloat(entry, 0, invalidUv && index == 0 ? float.NaN : index == 0 ? 0f : 0.5f);
        WriteTshFloat(entry, 4, index == 0 ? 0f : 0.5f);
        WriteTshFloat(entry, 8, index == 0 ? 0.5f : 1f);
        WriteTshFloat(entry, 12, index == 0 ? 0.5f : 1f);
        BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(16, 4),
            invalidCrop && index == 0 ? 60u : index == 0 ? 0u : 32u);
        BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(20, 4), index == 0 ? 0u : 32u);
        BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(24, 4), 32);
        BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(28, 4), 32);
        "DXT1"u8.CopyTo(entry.Slice(32, 4));
        BinaryPrimitives.WriteInt32BigEndian(entry.Slice(36, 4), 1 + index);
        BinaryPrimitives.WriteInt32BigEndian(entry.Slice(40, 4), 2 + index);
        BinaryPrimitives.WriteInt32BigEndian(entry.Slice(44, 4), -3 - index);
        BinaryPrimitives.WriteInt32BigEndian(entry.Slice(48, 4), -4 - index);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(52, 4), 0x12345678u + (uint)index);
    }
    dds.CopyTo(result, tableOffset + 20 + entryCount * 56);
    return result;
}

void WriteTshFloat(Span<byte> destination, int offset, float value) =>
    BinaryPrimitives.WriteInt32BigEndian(
        destination.Slice(offset, 4), BitConverter.SingleToInt32Bits(value));

void Check(string name, bool condition)
{
    if (condition) { passed++; Console.WriteLine($"PASS {name}"); }
    else { failed++; Console.WriteLine($"FAIL {name}"); }
}

void ExpectFailure(string name, Action action, Type expected)
{
    try { action(); Check(name, false); }
    catch (Exception ex) when (expected.IsInstanceOfType(ex)) { Check(name, true); }
}
byte[] BuildLegacyRgbaDds(int width, int height) =>
    BuildLegacyRgbDds(width, height, 32,
        0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000,
        static (x, y) => 0xFF000000u | ((uint)x & 0xFFu) << 16 |
            ((uint)y & 0xFFu) << 8 | 0x55u);

byte[] BuildLegacyRgbDds(
    int width, int height, int bits, uint redMask, uint greenMask,
    uint blueMask, uint alphaMask, Func<int, int, uint> pixelFactory)
{
    int bytesPerPixel = bits / 8;
    int pitch = checked(width * bytesPerPixel);
    byte[] bytes = new byte[checked(128 + pitch * height)];
    "DDS "u8.CopyTo(bytes);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 124);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0x0002100F);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)height);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), (uint)pitch);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(76), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), alphaMask == 0 ? 0x40u : 0x41u);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(88), (uint)bits);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(92), redMask);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(96), greenMask);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(100), blueMask);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(104), alphaMask);
    for (int y = 0; y < height; y++)
    for (int x = 0; x < width; x++)
    {
        uint pixel = pixelFactory(x, y);
        Span<byte> target = bytes.AsSpan(128 + y * pitch + x * bytesPerPixel, bytesPerPixel);
        for (int b = 0; b < bytesPerPixel; b++)
            target[b] = (byte)(pixel >> (b * 8));
    }
    return bytes;
}

