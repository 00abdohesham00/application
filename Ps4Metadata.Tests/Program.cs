using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using PortingStudio.Services;

static Ps4SfoEntry StringEntry(string key, string value) => new(key, 0x0204,
    (uint)(value.Length + 1), (uint)(value.Length + 1), "string", value);

var report = new Ps4SfoReport("fixture.sfo", 0x101, 7,
    [StringEntry("TITLE", "Example"), StringEntry("TITLE_01", "Localized"),
     StringEntry("CONTENT_ID", "CONTENT-A"), StringEntry("APP_VER", "01.00"),
     new("APP_TYPE", 0x0404, 4, 4, "integer", "3"),
     new("SYSTEM_VER", 0x0404, 4, 4, "integer", "123"), StringEntry("TITLE_ID", "CUSA00001")], []);
var metadata = report.Metadata;
if (metadata.Title != "Example" || metadata.LocalizedTitles["TITLE_01"] != "Localized" ||
    metadata.ContentId != "CONTENT-A" || metadata.ApplicationTypeName != "Demo app" ||
    metadata.SystemVersion != "123" || metadata.ApplicationVersion != "01.00")
    throw new Exception("Common metadata fields were not interpreted correctly.");

var duplicate = report with { Entries = [StringEntry("CONTENT_ID", "A"), StringEntry("CONTENT_ID", "B")] };
if (duplicate.Metadata.ContentId is not null || duplicate.Metadata.Notes.Count == 0)
    throw new Exception("Duplicate identities must remain ambiguous.");

var firmwareReport = report with
{
    Entries = report.Entries.Select(entry => entry.Key == "SYSTEM_VER"
        ? entry with { Value = "84213760" }
        : entry).ToArray()
};
if (firmwareReport.Metadata.SystemVersionRaw != 0x05050000 ||
    firmwareReport.Metadata.SystemVersionDisplay != "5.05")
    throw new Exception("PS4 SYSTEM_VER 0x05050000 must be displayed as firmware 5.05.");
var rootFirmwareReport = report with
{
    Entries = report.Entries.Append(
        new Ps4SfoEntry("SYSTEM_ROOT_VER", 0x0404, 4, 4, "integer", "108134400")).ToArray()
};
if (rootFirmwareReport.Metadata.SystemRootVersionRaw != 0x06720000 ||
    rootFirmwareReport.Metadata.SystemRootVersionDisplay != "6.72")
    throw new Exception("PS4 SYSTEM_ROOT_VER 0x06720000 must be displayed as firmware 6.72.");

if (Ps4PkgContentTypes.Describe(0x1A) != "PS4 game data" ||
    Ps4PkgContentTypes.Describe(0x1B) != "PS4 additional content" ||
    Ps4PkgContentTypes.Describe(0x1C) != "PS4 additional license" ||
    Ps4PkgContentTypes.Describe(0x1E) != "PS4 delta patch" ||
    !Ps4PkgContentTypes.Describe(0xFE).Contains("0xFE"))
    throw new Exception("Package content types must preserve unknown values.");


static byte[] BuildSfoFixture()
{
    var entries = new (string Key, ushort Format, byte[] Value)[]
    {
        ("TITLE", 0x0204, Encoding.UTF8.GetBytes("Example\0")),
        ("TITLE_01", 0x0204, Encoding.UTF8.GetBytes("Localized\0")),
        ("CONTENT_ID", 0x0204, Encoding.UTF8.GetBytes("CONTENT-A\0")),
        ("APP_TYPE", 0x0404, new byte[] { 3, 0, 0, 0 }),
        ("TITLE_ID", 0x0204, Encoding.UTF8.GetBytes("CUSA00001\0"))
    };
    byte[] keys = entries.SelectMany(entry => Encoding.UTF8.GetBytes(entry.Key + "\0")).ToArray();
    int keyTableOffset = 20 + entries.Length * 16;
    int dataTableOffset = keyTableOffset + keys.Length;
    int dataLength = entries.Sum(entry => entry.Value.Length);
    byte[] bytes = new byte[dataTableOffset + dataLength];
    bytes[0] = 0;
    bytes[1] = (byte)'P';
    bytes[2] = (byte)'S';
    bytes[3] = (byte)'F';
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0x101);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)keyTableOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)dataTableOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)entries.Length);
    int keyOffset = 0;
    int dataOffset = 0;
    for (int index = 0; index < entries.Length; index++)
    {
        int record = 20 + index * 16;
        var entry = entries[index];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(record), (ushort)keyOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(record + 2), entry.Format);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(record + 4), (uint)entry.Value.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(record + 8), (uint)entry.Value.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(record + 12), (uint)dataOffset);
        keyOffset += Encoding.UTF8.GetByteCount(entry.Key) + 1;
        entry.Value.CopyTo(bytes, dataTableOffset + dataOffset);
        dataOffset += entry.Value.Length;
    }
    keys.CopyTo(bytes, keyTableOffset);
    return bytes;
}

static byte[] BuildPkgFixture(uint contentType)
{
    byte[] bytes = new byte[0x5A0];
    bytes[0] = 0x7F;
    bytes[1] = (byte)'C';
    bytes[2] = (byte)'N';
    bytes[3] = (byte)'T';
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x74), contentType);
    Encoding.ASCII.GetBytes("UP0000-CUSA00001_00-EXAMPLE000000001").CopyTo(bytes, 0x40);
    BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(0x430), (ulong)bytes.Length);
    return bytes;
}

string tempRoot = Path.Combine(Path.GetTempPath(), "Ps4Metadata.Tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);
try
{
    string sfoPath = Path.Combine(tempRoot, "param.sfo");
    File.WriteAllBytes(sfoPath, BuildSfoFixture());
    Ps4SfoReport parsedSfo = new Ps4SfoInspector().Inspect(sfoPath);
    if (parsedSfo.Metadata.Title != "Example" ||
        parsedSfo.Metadata.LocalizedTitles["TITLE_01"] != "Localized" ||
        parsedSfo.Metadata.ApplicationTypeName != "Demo app" ||
        parsedSfo.Metadata.ContentId != "CONTENT-A")
        throw new Exception("Binary PARAM.SFO parser did not return expected metadata.");
    string sfoExportPath = Path.Combine(tempRoot, "param.sfo.metadata.json");
    Ps4SfoMetadataExportReport exportedSfo =
        new Ps4SfoMetadataReportFileService().Export(sfoPath, sfoExportPath);
    var sfoReportService = new Ps4SfoMetadataReportFileService();
    Ps4SfoMetadataExportReport verifiedSfo =
        sfoReportService.VerifyAgainstSource(sfoExportPath, sfoPath);
    if (verifiedSfo.SourceSha256 != exportedSfo.SourceSha256 ||
        verifiedSfo.Metadata.Title != "Example")
        throw new Exception("PARAM.SFO report did not verify against its original source.");

    string tamperedSfoReportPath = Path.Combine(tempRoot, "tampered-sfo-report.json");
    string tamperedSfoJson = File.ReadAllText(sfoExportPath).Replace(
        "\"title\": \"Example\"", "\"title\": \"Tampered\"", StringComparison.Ordinal);
    if (tamperedSfoJson == File.ReadAllText(sfoExportPath))
        throw new Exception("PARAM.SFO tamper fixture did not find the exported title field.");
    File.WriteAllText(tamperedSfoReportPath, tamperedSfoJson);
    bool tamperedSfoReportRejected = false;
    try { _ = sfoReportService.VerifyAgainstSource(tamperedSfoReportPath, sfoPath); }
    catch (InvalidDataException) { tamperedSfoReportRejected = true; }
    if (!tamperedSfoReportRejected)
        throw new Exception("PARAM.SFO verification accepted altered metadata in the saved JSON report.");

    string tamperedSourceDirectory = Path.Combine(tempRoot, "tampered-source");
    Directory.CreateDirectory(tamperedSourceDirectory);
    string tamperedSourcePath = Path.Combine(tamperedSourceDirectory, "param.sfo");
    byte[] tamperedSourceBytes = File.ReadAllBytes(sfoPath);
    int changedByte = Array.IndexOf(tamperedSourceBytes, (byte)'E');
    if (changedByte < 0) throw new Exception("PARAM.SFO source tamper fixture could not find a byte to change.");
    tamperedSourceBytes[changedByte] ^= 1;
    File.WriteAllBytes(tamperedSourcePath, tamperedSourceBytes);
    bool tamperedSourceRejected = false;
    try { _ = sfoReportService.VerifyAgainstSource(sfoExportPath, tamperedSourcePath); }
    catch (InvalidDataException) { tamperedSourceRejected = true; }
    if (!tamperedSourceRejected)
        throw new Exception("PARAM.SFO verification accepted a source file with a different SHA-256.");

    string afterSfoDirectory = Path.Combine(tempRoot, "after-sfo");
    Directory.CreateDirectory(afterSfoDirectory);
    string afterSfoPath = Path.Combine(afterSfoDirectory, "param-after.sfo");
    byte[] afterSfoBytes = BuildSfoFixture();
    int afterDataTableOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(afterSfoBytes.AsSpan(12)));
    afterSfoBytes[afterDataTableOffset] = (byte)'C';
    File.WriteAllBytes(afterSfoPath, afterSfoBytes);
    string afterSfoReportPath = Path.Combine(afterSfoDirectory, "param-after.sfo.metadata.json");
    Ps4SfoMetadataExportReport afterSfoReport =
        sfoReportService.Export(afterSfoPath, afterSfoReportPath);
    Ps4SfoMetadataComparisonReport sfoComparison =
        new Ps4SfoMetadataComparisonService().CompareSavedReports(sfoExportPath, afterSfoReportPath);
    if (sfoComparison.FieldChanges.Count != 1 ||
        sfoComparison.FieldChanges[0].Field != "Title" ||
        sfoComparison.FieldChanges[0].Before != "Example" ||
        sfoComparison.FieldChanges[0].After != "Cxample" ||
        sfoComparison.EntriesChanged != 1 || sfoComparison.EntriesUnchanged != 4 ||
        sfoComparison.EntriesAdded != 0 || sfoComparison.EntriesRemoved != 0 ||
        sfoComparison.EntriesAmbiguous != 0)
        throw new Exception("PARAM.SFO comparison did not identify the changed title and raw entry.");

    string comparisonReportPath = Path.Combine(tempRoot, "sfo-comparison.json");
    var comparisonReportService = new Ps4SfoMetadataComparisonReportFileService();
    Ps4SfoMetadataComparisonExportReport savedComparison =
        comparisonReportService.Write(comparisonReportPath, sfoComparison);
    Ps4SfoMetadataComparisonExportReport reopenedComparison =
        comparisonReportService.Read(comparisonReportPath);
    if (savedComparison.Comparison.EntriesChanged != 1 ||
        reopenedComparison.Comparison.FieldChanges.Single().Field != "Title" ||
        !reopenedComparison.Scope.Contains("Verify each source report separately", StringComparison.Ordinal))
        throw new Exception("PARAM.SFO comparison report did not round-trip with its explicit scope.");

    bool comparisonOverwriteRejected = false;
    try { _ = comparisonReportService.Write(comparisonReportPath, sfoComparison); }
    catch (IOException) { comparisonOverwriteRejected = true; }
    if (!comparisonOverwriteRejected)
        throw new Exception("PARAM.SFO comparison report export must not overwrite an existing report without explicit authorization.");
    _ = comparisonReportService.Write(comparisonReportPath, sfoComparison, overwriteExisting: true);
    if (comparisonReportService.Read(comparisonReportPath).Comparison.EntriesChanged != 1)
        throw new Exception("PARAM.SFO comparison report did not replace an existing report after explicit authorization.");

    string tamperedComparisonPath = Path.Combine(tempRoot, "tampered-sfo-comparison.json");
    string comparisonJson = File.ReadAllText(comparisonReportPath);
    File.WriteAllText(tamperedComparisonPath,
        comparisonJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal));
    bool tamperedComparisonRejected = false;
    try { _ = comparisonReportService.Read(tamperedComparisonPath); }
    catch (InvalidDataException) { tamperedComparisonRejected = true; }
    if (!tamperedComparisonRejected)
        throw new Exception("PARAM.SFO comparison reader accepted an unsupported schema version.");

    using (var cancelledComparisonWrite = new CancellationTokenSource())
    {
        cancelledComparisonWrite.Cancel();
        bool cancellationObserved = false;
        try
        {
            _ = comparisonReportService.Write(
                Path.Combine(tempRoot, "cancelled-sfo-comparison.json"),
                sfoComparison, cancellationToken: cancelledComparisonWrite.Token);
        }
        catch (OperationCanceledException) { cancellationObserved = true; }
        if (!cancellationObserved)
            throw new Exception("PARAM.SFO comparison report writer did not observe cancellation.");
    }

    Ps4SfoMetadataExportReport duplicateKeyReport = exportedSfo with
    {
        Entries = exportedSfo.Entries.Append(exportedSfo.Entries[0]).ToArray(),
        EntryCount = exportedSfo.EntryCount + 1
    };
    Ps4SfoMetadataComparisonReport duplicateKeyComparison =
        new Ps4SfoMetadataComparisonService().Compare(duplicateKeyReport, afterSfoReport);
    if (duplicateKeyComparison.EntriesAmbiguous != 1)
        throw new Exception("PARAM.SFO comparison must mark duplicate entry keys as ambiguous.");

    using (JsonDocument exportedDocument = JsonDocument.Parse(File.ReadAllBytes(sfoExportPath)))
    {
        JsonElement exportedRoot = exportedDocument.RootElement;
        if (exportedSfo.SchemaVersion != 1 ||
            exportedSfo.SourceFileName != "param.sfo" ||
            exportedSfo.SourceLength != new FileInfo(sfoPath).Length ||
            exportedSfo.SourceSha256 != Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sfoPath))) ||
            exportedSfo.Metadata.Title != "Example" ||
            exportedSfo.Metadata.TitleId != "CUSA00001" ||
            exportedSfo.Entries.Count != parsedSfo.EntryCount ||
            exportedRoot.GetProperty("schemaVersion").GetInt32() != 1 ||
            exportedRoot.GetProperty("sourceSha256").GetString() != exportedSfo.SourceSha256 ||
            exportedRoot.TryGetProperty("sourcePath", out _))
            throw new Exception("PARAM.SFO JSON export did not preserve metadata and source fingerprint safely.");
    }

    bool sfoOverwriteRejected = false;
    try { _ = new Ps4SfoMetadataReportFileService().Export(sfoPath, sfoPath); }
    catch (InvalidDataException) { sfoOverwriteRejected = true; }
    if (!sfoOverwriteRejected)
        throw new Exception("PARAM.SFO JSON export must not overwrite its source.");

    using (var cancelledSfoExport = new CancellationTokenSource())
    {
        cancelledSfoExport.Cancel();
        bool sfoExportCancellationObserved = false;
        try
        {
            _ = new Ps4SfoMetadataReportFileService().Export(
                sfoPath, Path.Combine(tempRoot, "cancelled-sfo-report.json"), cancelledSfoExport.Token);
        }
        catch (OperationCanceledException) { sfoExportCancellationObserved = true; }
        if (!sfoExportCancellationObserved)
            throw new Exception("PARAM.SFO metadata report export did not observe cancellation.");
    }


    byte[] invalidMagicSfo = BuildSfoFixture();
    invalidMagicSfo[1] = (byte)'X';
    string invalidMagicSfoPath = Path.Combine(tempRoot, "invalid-magic.sfo");
    File.WriteAllBytes(invalidMagicSfoPath, invalidMagicSfo);
    bool invalidMagicSfoRejected = false;
    try { new Ps4SfoInspector().Inspect(invalidMagicSfoPath); }
    catch (InvalidDataException) { invalidMagicSfoRejected = true; }
    if (!invalidMagicSfoRejected)
        throw new Exception("PARAM.SFO parser must reject an invalid magic value.");

    byte[] unknownFormatSfo = BuildSfoFixture();
    BinaryPrimitives.WriteUInt16LittleEndian(unknownFormatSfo.AsSpan(20 + 2), 0x7777);
    string unknownFormatPath = Path.Combine(tempRoot, "unknown-format.sfo");
    File.WriteAllBytes(unknownFormatPath, unknownFormatSfo);
    Ps4SfoReport unknownFormatReport = new Ps4SfoInspector().Inspect(unknownFormatPath);
    Ps4SfoEntry unknownFormatEntry = unknownFormatReport.Entries[0];
    if (unknownFormatEntry.Type != "unknown-0x7777" ||
        unknownFormatEntry.Value != Convert.ToHexString(Encoding.UTF8.GetBytes("Example\0")) ||
        !unknownFormatReport.Warnings.Any(warning =>
            warning.Contains("unrecognized format 0x7777", StringComparison.Ordinal)))
        throw new Exception("Unknown PARAM.SFO formats must remain inspectable as warned raw bytes.");

    void AssertSfoRejected(string name, byte[] fixture)
    {
        string malformedPath = Path.Combine(tempRoot, name + ".sfo");
        File.WriteAllBytes(malformedPath, fixture);
        bool rejected = false;
        try { new Ps4SfoInspector().Inspect(malformedPath); }
        catch (InvalidDataException) { rejected = true; }
        if (!rejected)
            throw new Exception($"Malformed PARAM.SFO fixture '{name}' was not rejected.");
    }

    byte[] invalidUtf8Key = BuildSfoFixture();
    int keyTableOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(invalidUtf8Key.AsSpan(8)));
    invalidUtf8Key[keyTableOffset] = 0xFF;
    AssertSfoRejected("invalid-utf8-key", invalidUtf8Key);

    byte[] unterminatedKey = BuildSfoFixture();
    int dataTableOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(unterminatedKey.AsSpan(12)));
    unterminatedKey[dataTableOffset - 1] = (byte)'X';
    AssertSfoRejected("unterminated-key", unterminatedKey);

    byte[] unterminatedString = BuildSfoFixture();
    int firstValueOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(
        unterminatedString.AsSpan(20 + 12)));
    int firstValueLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(
        unterminatedString.AsSpan(20 + 4)));
    unterminatedString[dataTableOffset + firstValueOffset + firstValueLength - 1] = (byte)'X';
    AssertSfoRejected("unterminated-string", unterminatedString);

    byte[] malformedInteger = BuildSfoFixture();
    BinaryPrimitives.WriteUInt32LittleEndian(malformedInteger.AsSpan(20 + 3 * 16 + 4), 3);
    AssertSfoRejected("malformed-integer-length", malformedInteger);

    byte[] embeddedNulString = BuildSfoFixture();
    int embeddedNulDataOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(embeddedNulString.AsSpan(12)));
    embeddedNulString[embeddedNulDataOffset + 1] = 0;
    AssertSfoRejected("embedded-nul-string", embeddedNulString);

    byte[] invalidUtf8Value = BuildSfoFixture();
    int invalidUtf8DataOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(invalidUtf8Value.AsSpan(12)));
    invalidUtf8Value[invalidUtf8DataOffset] = 0xFF;
    AssertSfoRejected("invalid-utf8-value", invalidUtf8Value);

    byte[] zeroLengthString = BuildSfoFixture();
    BinaryPrimitives.WriteUInt32LittleEndian(zeroLengthString.AsSpan(20 + 4), 0);
    AssertSfoRejected("zero-length-string", zeroLengthString);

    byte[] inconsistentStringCapacity = BuildSfoFixture();
    BinaryPrimitives.WriteUInt32LittleEndian(inconsistentStringCapacity.AsSpan(20 + 8), 1);
    AssertSfoRejected("string-length-exceeds-capacity", inconsistentStringCapacity);

    byte[] outOfRangeValue = BuildSfoFixture();
    BinaryPrimitives.WriteUInt32LittleEndian(outOfRangeValue.AsSpan(20 + 12), uint.MaxValue);
    AssertSfoRejected("out-of-range-value", outOfRangeValue);

    byte[] outOfRangeKey = BuildSfoFixture();
    BinaryPrimitives.WriteUInt16LittleEndian(outOfRangeKey.AsSpan(20), ushort.MaxValue);
    AssertSfoRejected("out-of-range-key", outOfRangeKey);

    byte[] excessiveEntryCount = BuildSfoFixture();
    BinaryPrimitives.WriteUInt32LittleEndian(excessiveEntryCount.AsSpan(16), 4097);
    AssertSfoRejected("excessive-entry-count", excessiveEntryCount);

    byte[] duplicateBinaryKey = BuildSfoFixture();
    BinaryPrimitives.WriteUInt16LittleEndian(duplicateBinaryKey.AsSpan(20 + 16), 0);
    string duplicateBinaryPath = Path.Combine(tempRoot, "duplicate-key.sfo");
    File.WriteAllBytes(duplicateBinaryPath, duplicateBinaryKey);
    Ps4SfoReport duplicateBinaryReport = new Ps4SfoInspector().Inspect(duplicateBinaryPath);
    if (!duplicateBinaryReport.Warnings.Any(warning =>
            warning.Contains("Duplicate SFO key 'TITLE'", StringComparison.Ordinal)) ||
        duplicateBinaryReport.Entries.Count(entry => entry.Key == "TITLE") != 2)
        throw new Exception("Binary duplicate SFO keys must be reported rather than silently hidden.");

    string pkgPath = Path.Combine(tempRoot, "sample.pkg");
    File.WriteAllBytes(pkgPath, BuildPkgFixture(0x1E));
    Ps4PkgHeaderReport parsedPkg = new Ps4PkgHeaderInspector().Inspect(pkgPath);
    if (parsedPkg.ContentTypeName != "PS4 delta patch" ||
        parsedPkg.DeclaredPackageSize != (ulong)new FileInfo(pkgPath).Length ||
        parsedPkg.InvalidEntryRangeCount != 0)
        throw new Exception("Binary PKG header parser did not return expected content metadata.");

    byte[] invalidMagicPkg = BuildPkgFixture(0x1A);
    invalidMagicPkg[0] = 0;
    string invalidMagicPkgPath = Path.Combine(tempRoot, "invalid-magic.pkg");
    File.WriteAllBytes(invalidMagicPkgPath, invalidMagicPkg);
    bool invalidMagicRejected = false;
    try { new Ps4PkgHeaderInspector().Inspect(invalidMagicPkgPath); }
    catch (InvalidDataException) { invalidMagicRejected = true; }
    if (!invalidMagicRejected)
        throw new Exception("PKG parser must reject an invalid package magic value.");

    byte[] invalidTablePkg = BuildPkgWithEntries(false, false,
        (0x1000u, 0u, Encoding.ASCII.GetBytes("metadata")));
    BinaryPrimitives.WriteUInt32BigEndian(invalidTablePkg.AsSpan(0x18), uint.MaxValue);
    string invalidTablePath = Path.Combine(tempRoot, "invalid-entry-table.pkg");
    File.WriteAllBytes(invalidTablePath, invalidTablePkg);
    Ps4PkgHeaderReport invalidTableReport = new Ps4PkgHeaderInspector().Inspect(invalidTablePath);
    if (!invalidTableReport.Warnings.Any(warning =>
            warning.Contains("entry table extends beyond", StringComparison.OrdinalIgnoreCase)))
        throw new Exception("PKG parser must report an entry table that extends beyond the file.");
    bool invalidTableReadRejected = false;
    try { new Ps4PkgHeaderInspector().ReadEntries(invalidTablePath); }
    catch (InvalidDataException) { invalidTableReadRejected = true; }
    if (!invalidTableReadRejected)
        throw new Exception("PKG entry enumeration must reject an out-of-range entry table.");

    byte[] inconsistentHeaderPkg = BuildPkgWithEntries(false, true,
        (0x9999u, 0u, Encoding.ASCII.GetBytes("first payload")),
        (0x9998u, 0u, Encoding.ASCII.GetBytes("second payload")));
    BinaryPrimitives.WriteUInt16BigEndian(inconsistentHeaderPkg.AsSpan(0x16), 7);
    BinaryPrimitives.WriteUInt64BigEndian(inconsistentHeaderPkg.AsSpan(0x430),
        (ulong)inconsistentHeaderPkg.Length + 1);
    string inconsistentHeaderPath = Path.Combine(tempRoot, "inconsistent-header.pkg");
    File.WriteAllBytes(inconsistentHeaderPath, inconsistentHeaderPkg);
    Ps4PkgHeaderReport inconsistentHeaderReport =
        new Ps4PkgHeaderInspector().Inspect(inconsistentHeaderPath);
    if (!inconsistentHeaderReport.Warnings.Any(warning =>
            warning.Contains("secondary 16-bit entry-count", StringComparison.Ordinal)) ||
        !inconsistentHeaderReport.Warnings.Any(warning =>
            warning.Contains("differs from actual file size", StringComparison.Ordinal)) ||
        inconsistentHeaderReport.InvalidEntryRangeCount == 0 ||
        !inconsistentHeaderReport.Warnings.Any(warning =>
            warning.Contains("payload range(s) overlap", StringComparison.Ordinal)) ||
        inconsistentHeaderReport.EntryPreview[0].KnownName != "entry-id-0x9999")
        throw new Exception("PKG parser must preserve unknown IDs and report header and payload inconsistencies.");
}
finally
{
    Directory.Delete(tempRoot, recursive: true);
}


    string extractionRoot = Path.Combine(Path.GetTempPath(), "Ps4Metadata.ExtractionTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(extractionRoot);
try
{
    string extractionPkg = Path.Combine(extractionRoot, "extractable.pkg");
        byte[] extractionPayload = Encoding.ASCII.GetBytes("public plaintext metadata");
        File.WriteAllBytes(extractionPkg, BuildPkgWithEntries(false, false,
            (0x1000u, 0u, extractionPayload),
            (0x9999u, 0u, Encoding.ASCII.GetBytes("untrusted name table path"))));
        string extractionOutput = Path.Combine(extractionRoot, "extracted");
        Ps4PkgMetadataExtractionResult extraction = new Ps4PkgUnencryptedMetadataExtractor()
            .Extract(extractionPkg, extractionOutput);
        string copiedMetadata = Path.Combine(extractionOutput, "param.sfo");
        if (!File.Exists(copiedMetadata) ||
            !File.ReadAllBytes(copiedMetadata).SequenceEqual(extractionPayload) ||
            extraction.Report.ExtractedEntries.Count != 1 ||
            extraction.Report.SkippedEntries.Count != 1 ||
            !File.Exists(extraction.ReportPath))
            throw new Exception("Safe PKG metadata extraction did not copy only the fixed allowlist path.");

        Ps4PkgMetadataVerificationReport extractionVerification =
            new Ps4PkgMetadataExtractionVerifier().Verify(extractionOutput);
        if (!extractionVerification.IsValid || extractionVerification.EntriesVerified != 1 ||
            extractionVerification.BytesVerified != extractionPayload.Length)
            throw new Exception("PKG metadata extraction read-back verification failed.");

        byte[] sfoPayload = BuildSfoFixture();
        string sfoPkg = Path.Combine(extractionRoot, "sfo-metadata.pkg");
        File.WriteAllBytes(sfoPkg, BuildPkgWithEntries(false, false, (0x1000u, 0u, sfoPayload)));
        string sfoOutput = Path.Combine(extractionRoot, "sfo-metadata-output");
        new Ps4PkgUnencryptedMetadataExtractor().Extract(sfoPkg, sfoOutput);
        Ps4SfoReport extractedSfo = new Ps4SfoInspector().Inspect(Path.Combine(sfoOutput, "param.sfo"));
        if (extractedSfo.Metadata.Title != "Example" ||
            extractedSfo.Metadata.TitleId != "CUSA00001" ||
            extractedSfo.Metadata.LocalizedTitles["TITLE_01"] != "Localized" ||
            extractedSfo.Metadata.ContentId != "CONTENT-A" ||
            extractedSfo.Metadata.ApplicationTypeName != "Demo app")
            throw new Exception("Extracted PARAM.SFO was not parsed into expected title metadata.");

        Ps4PkgMetadataSourceVerificationReport sourceVerification =
            new Ps4PkgMetadataExtractionVerifier().VerifyAgainstPackage(extractionOutput, extractionPkg);
        if (!sourceVerification.IsValid || sourceVerification.SourceEntriesMatched != 2 ||
            sourceVerification.SourceBytesHashed != extractionPayload.Length)
            throw new Exception("PKG metadata extraction did not verify its plaintext payload against the original source package.");

        // A source-matching report must not be able to hide an eligible plaintext
        // metadata entry by changing its classification from extracted to skipped.
        string falselySkippedOutput = Path.Combine(extractionRoot, "falsely-skipped-eligible-entry");
        CopyDirectory(extractionOutput, falselySkippedOutput);
        string falselySkippedReportPath = Path.Combine(
            falselySkippedOutput, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        JsonNode falselySkippedReport = JsonNode.Parse(File.ReadAllText(falselySkippedReportPath))!;
        JsonArray falselySkippedEntries = (JsonArray)falselySkippedReport["skippedEntries"]!;
        falselySkippedEntries.Add(new JsonObject
        {
            ["entryId"] = 0x1000,
            ["entryName"] = "param.sfo",
            ["reason"] = "Entry is not in the conservative plaintext metadata allowlist."
        });
        falselySkippedReport["extractedEntries"] = new JsonArray();
        falselySkippedReport["bytesWritten"] = 0;
        File.WriteAllText(falselySkippedReportPath, falselySkippedReport.ToJsonString());
        File.Delete(Path.Combine(falselySkippedOutput, "param.sfo"));
        Ps4PkgMetadataVerificationReport falselySkippedOutputVerification =
            new Ps4PkgMetadataExtractionVerifier().Verify(falselySkippedOutput);
        Ps4PkgMetadataSourceVerificationReport falselySkippedSourceVerification =
            new Ps4PkgMetadataExtractionVerifier().VerifyAgainstPackage(falselySkippedOutput, extractionPkg);
        if (!falselySkippedOutputVerification.IsValid || falselySkippedSourceVerification.IsValid ||
            !falselySkippedSourceVerification.Issues.Any(issue =>
                issue.Contains("incorrectly reported as skipped", StringComparison.Ordinal)))
            throw new Exception("PKG provenance verifier accepted an eligible plaintext entry falsely classified as skipped.");

        string duplicateSkippedPkg = Path.Combine(extractionRoot, "duplicate-skipped-entries.pkg");
        var duplicateSkippedEntries = Enumerable.Range(0, 10_000)
            .Select(_ => (0x9999u, 0u, new byte[] { 0x5A }))
            .ToArray();
        File.WriteAllBytes(duplicateSkippedPkg, BuildPkgWithEntries(false, false, duplicateSkippedEntries));
        string duplicateSkippedOutput = Path.Combine(extractionRoot, "duplicate-skipped-output");
        _ = new Ps4PkgUnencryptedMetadataExtractor().Extract(duplicateSkippedPkg, duplicateSkippedOutput);
        Ps4PkgMetadataSourceVerificationReport duplicateSkippedVerification =
            new Ps4PkgMetadataExtractionVerifier().VerifyAgainstPackage(duplicateSkippedOutput, duplicateSkippedPkg);
        if (!duplicateSkippedVerification.IsValid ||
            duplicateSkippedVerification.SourceEntriesMatched != duplicateSkippedEntries.Length ||
            duplicateSkippedVerification.SourceBytesHashed != 0)
            throw new Exception("PKG provenance verification did not efficiently and deterministically match a large set of duplicate skipped entry IDs.");

        string wrongSourcePkg = Path.Combine(extractionRoot, "wrong-source.pkg");
        File.WriteAllBytes(wrongSourcePkg, BuildPkgWithEntries(false, false,
            (0x1000u, 0u, Encoding.ASCII.GetBytes("other plain text metadata")),
            (0x9999u, 0u, Encoding.ASCII.GetBytes("untrusted name table path"))));
        Ps4PkgMetadataSourceVerificationReport wrongSourceVerification =
            new Ps4PkgMetadataExtractionVerifier().VerifyAgainstPackage(extractionOutput, wrongSourcePkg);
        if (wrongSourceVerification.IsValid ||
            !wrongSourceVerification.Issues.Any(issue => issue.Contains("SHA-256", StringComparison.Ordinal)))
            throw new Exception("PKG extraction provenance verification accepted a different source payload with matching metadata IDs.");

        string corruptedMetadata = Path.Combine(extractionRoot, "corrupted-metadata");
        CopyDirectory(extractionOutput, corruptedMetadata);
        File.WriteAllText(Path.Combine(corruptedMetadata, "param.sfo"), "tampered");
        Ps4PkgMetadataVerificationReport corruptedVerification =
            new Ps4PkgMetadataExtractionVerifier().Verify(corruptedMetadata);
        if (corruptedVerification.IsValid ||
            !corruptedVerification.Issues.Any(issue => issue.Contains("Size mismatch", StringComparison.Ordinal)))
            throw new Exception("PKG metadata verifier did not detect a tampered extracted file.");

        string sameSizeTamper = Path.Combine(extractionRoot, "same-size-tamper");
        CopyDirectory(extractionOutput, sameSizeTamper);
        byte[] changedBytes = File.ReadAllBytes(Path.Combine(sameSizeTamper, "param.sfo"));
        changedBytes[0] ^= 0x01;
        File.WriteAllBytes(Path.Combine(sameSizeTamper, "param.sfo"), changedBytes);
        Ps4PkgMetadataVerificationReport hashMismatchVerification =
            new Ps4PkgMetadataExtractionVerifier().Verify(sameSizeTamper);
        if (hashMismatchVerification.IsValid ||
            !hashMismatchVerification.Issues.Any(issue => issue.Contains("SHA-256 mismatch", StringComparison.Ordinal)))
            throw new Exception("PKG metadata verifier did not detect same-size payload tampering.");

        string unsafeManifestDirectory = Path.Combine(extractionRoot, "unsafe-manifest-path");
        CopyDirectory(extractionOutput, unsafeManifestDirectory);
        string unsafeManifestPath = Path.Combine(unsafeManifestDirectory, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        string unsafeManifest = File.ReadAllText(unsafeManifestPath)
            .Replace("\"relativePath\":", "\"unexpectedField\": true,\n      \"relativePath\":", StringComparison.Ordinal);
        File.WriteAllText(unsafeManifestPath, unsafeManifest);
        bool unsafeManifestRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(unsafeManifestDirectory); }
        catch (InvalidDataException) { unsafeManifestRejected = true; }
        if (!unsafeManifestRejected)
            throw new Exception("PKG metadata verifier accepted a path-traversal manifest entry.");

        string oversizedSkippedReason = Path.Combine(extractionRoot, "oversized-skipped-reason");
        CopyDirectory(extractionOutput, oversizedSkippedReason);
        string oversizedReasonManifestPath = Path.Combine(
            oversizedSkippedReason, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        JsonNode oversizedReasonManifest = JsonNode.Parse(File.ReadAllText(oversizedReasonManifestPath))!;
        oversizedReasonManifest["skippedEntries"]![0]!["reason"] = new string('R', 4097);
        File.WriteAllText(oversizedReasonManifestPath, oversizedReasonManifest.ToJsonString());
        bool oversizedSkippedReasonRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(oversizedSkippedReason); }
        catch (InvalidDataException) { oversizedSkippedReasonRejected = true; }
        if (!oversizedSkippedReasonRejected)
            throw new Exception("PKG metadata verifier accepted an oversized skipped-entry reason.");

        string missingLimitations = Path.Combine(extractionRoot, "missing-limitations");
        CopyDirectory(extractionOutput, missingLimitations);
        string missingLimitationsPath = Path.Combine(
            missingLimitations, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        JsonNode missingLimitationsManifest = JsonNode.Parse(File.ReadAllText(missingLimitationsPath))!;
        missingLimitationsManifest["limitations"] = new JsonArray();
        File.WriteAllText(missingLimitationsPath, missingLimitationsManifest.ToJsonString());
        bool missingLimitationsRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(missingLimitations); }
        catch (InvalidDataException) { missingLimitationsRejected = true; }
        if (!missingLimitationsRejected)
            throw new Exception("PKG metadata verifier accepted a report with no declared limitations.");

        string mismatchedEntryId = Path.Combine(extractionRoot, "mismatched-entry-id");
        CopyDirectory(extractionOutput, mismatchedEntryId);
        string mismatchedEntryIdPath = Path.Combine(
            mismatchedEntryId, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        JsonNode mismatchedEntryIdManifest = JsonNode.Parse(File.ReadAllText(mismatchedEntryIdPath))!;
        mismatchedEntryIdManifest["extractedEntries"]![0]!["entryId"] = 0x9999;
        File.WriteAllText(mismatchedEntryIdPath, mismatchedEntryIdManifest.ToJsonString());
        bool mismatchedEntryIdRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(mismatchedEntryId); }
        catch (InvalidDataException) { mismatchedEntryIdRejected = true; }
        if (!mismatchedEntryIdRejected)
            throw new Exception("PKG metadata verifier accepted a manifest entry ID mapped to the wrong allowlist path.");

        string extraMetadata = Path.Combine(extractionRoot, "extra-metadata");
        CopyDirectory(extractionOutput, extraMetadata);
        File.WriteAllText(Path.Combine(extraMetadata, "unlisted.bin"), "unexpected");
        Ps4PkgMetadataVerificationReport extraVerification =
            new Ps4PkgMetadataExtractionVerifier().Verify(extraMetadata);
        if (extraVerification.IsValid ||
            !extraVerification.Issues.Any(issue => issue.Contains("Unexpected file", StringComparison.Ordinal)))
            throw new Exception("PKG metadata verifier did not detect unlisted output files.");

        string duplicateReport = Path.Combine(extractionRoot, "duplicate-report");
        CopyDirectory(extractionOutput, duplicateReport);
        string duplicateReportPath = Path.Combine(duplicateReport, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        string duplicateReportJson = File.ReadAllText(duplicateReportPath)
            .Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1,\n  \"SchemaVersion\": 1,", StringComparison.Ordinal);
        File.WriteAllText(duplicateReportPath, duplicateReportJson);
        bool duplicateReportRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(duplicateReport); }
        catch (InvalidDataException ex) { duplicateReportRejected = ex.Message.Contains("duplicate or case-variant", StringComparison.OrdinalIgnoreCase); }
        if (!duplicateReportRejected)
            throw new Exception("PS4 PKG metadata verifier did not reject duplicate case-variant report properties.");

        string unknownReport = Path.Combine(extractionRoot, "unknown-report");
        CopyDirectory(extractionOutput, unknownReport);
        string unknownReportPath = Path.Combine(unknownReport, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        string unknownReportJson = File.ReadAllText(unknownReportPath)
            .Replace("\"relativePath\":", "\"unexpectedField\": true,\n      \"relativePath\":", StringComparison.Ordinal);
        File.WriteAllText(unknownReportPath, unknownReportJson);
        bool unknownReportRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(unknownReport); }
        catch (InvalidDataException ex) { unknownReportRejected = ex.Message.Contains("unsupported JSON property", StringComparison.OrdinalIgnoreCase); }
        if (!unknownReportRejected)
            throw new Exception("PS4 PKG metadata verifier did not reject an unknown nested report property.");

        string wrongRootReport = Path.Combine(extractionRoot, "wrong-root-report");
        CopyDirectory(extractionOutput, wrongRootReport);
        File.WriteAllText(Path.Combine(wrongRootReport, Ps4PkgUnencryptedMetadataExtractor.ReportFileName), "[]");
        bool wrongRootRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(wrongRootReport); }
        catch (InvalidDataException ex) { wrongRootRejected = ex.Message.Contains("root must be a JSON object", StringComparison.OrdinalIgnoreCase); }
        if (!wrongRootRejected)
            throw new Exception("PS4 PKG metadata verifier accepted a non-object JSON root.");

        string commentedReport = Path.Combine(extractionRoot, "commented-report");
        CopyDirectory(extractionOutput, commentedReport);
        string commentedReportPath = Path.Combine(commentedReport, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        string commentedReportJson = File.ReadAllText(commentedReportPath)
            .Replace("{", "{\n  // comments are not part of the report schema\n", StringComparison.Ordinal);
        File.WriteAllText(commentedReportPath, commentedReportJson);
        bool commentsRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(commentedReport); }
        catch (JsonException) { commentsRejected = true; }
        if (!commentsRejected)
            throw new Exception("PS4 PKG metadata verifier accepted comments in its JSON report.");

        string missingSummaryField = Path.Combine(extractionRoot, "missing-summary-field");
        CopyDirectory(extractionOutput, missingSummaryField);
        string missingSummaryPath = Path.Combine(missingSummaryField, Ps4PkgUnencryptedMetadataExtractor.ReportFileName);
        JsonObject missingSchemaDocument = JsonNode.Parse(File.ReadAllText(missingSummaryPath)) as JsonObject
            ?? throw new Exception("PS4 metadata report fixture did not parse as a JSON object.");
        missingSchemaDocument.Remove("schemaVersion");
        File.WriteAllText(missingSummaryPath,
            missingSchemaDocument.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        bool missingSummaryRejected = false;
        try { new Ps4PkgMetadataExtractionVerifier().Verify(missingSummaryField); }
        catch (InvalidDataException ex) { missingSummaryRejected = ex.Message.Contains("missing required JSON property", StringComparison.OrdinalIgnoreCase); }
        if (!missingSummaryRejected)
            throw new Exception("PS4 PKG metadata verifier accepted a report with a missing required schema field.");

        string emptyFolderMetadata = Path.Combine(extractionRoot, "empty-folder-metadata");
        CopyDirectory(extractionOutput, emptyFolderMetadata);
        Directory.CreateDirectory(Path.Combine(emptyFolderMetadata, "unexpected-empty-folder"));
        Ps4PkgMetadataVerificationReport emptyFolderVerification =
            new Ps4PkgMetadataExtractionVerifier().Verify(emptyFolderMetadata);
        if (emptyFolderVerification.IsValid ||
            !emptyFolderVerification.Issues.Any(issue => issue.Contains("Unexpected directory", StringComparison.Ordinal)))
            throw new Exception("PKG metadata verifier did not detect an unexpected empty directory.");

        string nestedPkg = Path.Combine(extractionRoot, "nested.pkg");
        byte[] nestedPayload = Encoding.ASCII.GetBytes("nested PlayGo metadata");
        File.WriteAllBytes(nestedPkg, BuildPkgWithEntries(false, false,
            (0x1008u, 0u, nestedPayload)));
        string nestedOutput = Path.Combine(extractionRoot, "nested-output");
        Ps4PkgMetadataExtractionResult nestedExtraction =
            new Ps4PkgUnencryptedMetadataExtractor().Extract(nestedPkg, nestedOutput);
        Ps4PkgMetadataVerificationReport nestedVerification =
            new Ps4PkgMetadataExtractionVerifier().Verify(nestedOutput);
        if (!nestedVerification.IsValid ||
            !File.ReadAllBytes(Path.Combine(nestedOutput, "app", "playgo-chunk.dat"))
                .SequenceEqual(nestedPayload))
            throw new Exception("PKG metadata verifier failed for an allowlisted nested output path.");
        
        string encryptedPkg = Path.Combine(extractionRoot, "encrypted.pkg");
        File.WriteAllBytes(encryptedPkg, BuildPkgWithEntries(false, false,
            (0x1000u, 0x80000000u, extractionPayload)));
        string encryptedOutput = Path.Combine(extractionRoot, "encrypted-output");
        Ps4PkgMetadataExtractionResult encryptedExtraction = new Ps4PkgUnencryptedMetadataExtractor()
            .Extract(encryptedPkg, encryptedOutput);
        if (encryptedExtraction.Report.ExtractedEntries.Count != 0 ||
            encryptedExtraction.Report.SkippedEntries.Count != 1 ||
            Directory.EnumerateFiles(encryptedOutput, "*", SearchOption.AllDirectories)
                .Any(path => !Path.GetFileName(path).Equals(Ps4PkgUnencryptedMetadataExtractor.ReportFileName, StringComparison.Ordinal)))
            throw new Exception("Encrypted PKG metadata entry was not safely skipped.");
        
        string invalidRangePkg = Path.Combine(extractionRoot, "invalid-range.pkg");
        File.WriteAllBytes(invalidRangePkg, BuildPkgWithEntries(true, false,
            (0x1000u, 0u, extractionPayload)));
        string invalidRangeOutput = Path.Combine(extractionRoot, "invalid-range-output");
        bool invalidRangeRejected = false;
        try { new Ps4PkgUnencryptedMetadataExtractor().Extract(invalidRangePkg, invalidRangeOutput); }
        catch (InvalidDataException) { invalidRangeRejected = true; }
        if (!invalidRangeRejected || Directory.Exists(invalidRangeOutput))
            throw new Exception("Invalid PKG entry ranges must be rejected before creating output.");

        string overlappingPkg = Path.Combine(extractionRoot, "overlapping.pkg");
        File.WriteAllBytes(overlappingPkg, BuildPkgWithEntries(false, true,
            (0x1000u, 0u, extractionPayload),
            (0x1001u, 0u, Encoding.ASCII.GetBytes("overlapping payload"))));
        string overlappingOutput = Path.Combine(extractionRoot, "overlapping-output");
        bool overlappingRejected = false;
        try { new Ps4PkgUnencryptedMetadataExtractor().Extract(overlappingPkg, overlappingOutput); }
        catch (InvalidDataException) { overlappingRejected = true; }
        if (!overlappingRejected || Directory.Exists(overlappingOutput))
            throw new Exception("Overlapping PKG payload ranges must be rejected before creating output.");
        
        string duplicatePkg = Path.Combine(extractionRoot, "duplicate.pkg");
        File.WriteAllBytes(duplicatePkg, BuildPkgWithEntries(false, false,
            (0x1000u, 0u, extractionPayload),
            (0x1000u, 0u, Encoding.ASCII.GetBytes("second copy"))));
        string duplicateOutput = Path.Combine(extractionRoot, "duplicate-output");
        bool duplicateRejected = false;
        try { new Ps4PkgUnencryptedMetadataExtractor().Extract(duplicatePkg, duplicateOutput); }
        catch (InvalidDataException) { duplicateRejected = true; }
        if (!duplicateRejected ||
            Directory.EnumerateFileSystemEntries(duplicateOutput).Any())
            throw new Exception("Duplicate allowlisted destinations must fail without publishing partial output.");

        string protectedOutput = Path.Combine(extractionRoot, "protected-output");
        Directory.CreateDirectory(protectedOutput);
        string protectedFile = Path.Combine(protectedOutput, "keep.txt");
        File.WriteAllText(protectedFile, "do not overwrite");
        bool nonEmptyOutputRejected = false;
        try { new Ps4PkgUnencryptedMetadataExtractor().Extract(extractionPkg, protectedOutput); }
        catch (IOException) { nonEmptyOutputRejected = true; }
        if (!nonEmptyOutputRejected || File.ReadAllText(protectedFile) != "do not overwrite" ||
            Directory.EnumerateFileSystemEntries(protectedOutput).Count() != 1)
            throw new Exception("Extraction must refuse non-empty output folders without changing existing files.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        string cancelledOutput = Path.Combine(extractionRoot, "cancelled-output");
        bool cancellationObserved = false;
        try { new Ps4PkgUnencryptedMetadataExtractor().Extract(extractionPkg, cancelledOutput, cancelled.Token); }
        catch (OperationCanceledException) { cancellationObserved = true; }
        if (!cancellationObserved || Directory.Exists(cancelledOutput))
            throw new Exception("Pre-cancelled extraction must stop before creating output.");
    
    
    
}
finally
{
    try { Directory.Delete(extractionRoot, recursive: true); }
    catch { }
}

    static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    static byte[] BuildPkgWithEntries(
        bool corruptFirstEntryOffset,
        bool overlapSecondEntry,
        params (uint Id, uint Flags1, byte[] Payload)[] entries)
    {
        const int headerSize = 0x5A0;
        const int entrySize = 0x20;
        int payloadStart = checked(headerSize + entries.Length * entrySize);
        int totalPayloadBytes = entries.Sum(entry => entry.Payload.Length);
        byte[] bytes = new byte[checked(payloadStart + totalPayloadBytes)];
        bytes[0] = 0x7F;
        bytes[1] = (byte)'C';
        bytes[2] = (byte)'N';
        bytes[3] = (byte)'T';
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x0C), (uint)entries.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x10), (uint)entries.Length);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x16), checked((ushort)entries.Length));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x18), headerSize);
        Encoding.ASCII.GetBytes("UP0000-CUSA00001_00-EXAMPLE000000001").CopyTo(bytes, 0x40);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(0x430), (ulong)bytes.Length);
        int payloadOffset = payloadStart;
        for (int index = 0; index < entries.Length; index++)
        {
            int record = headerSize + index * entrySize;
            var entry = entries[index];
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(record), entry.Id);
            // Deliberately hostile name-table offsets must not influence the fixed ID-to-path mapping.
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(record + 4), 0xFFFFFFF0);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(record + 8), entry.Flags1);
            uint entryPayloadOffset = overlapSecondEntry && index == 1
                ? (uint)payloadStart
                : (uint)payloadOffset;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(record + 0x10),
                corruptFirstEntryOffset && index == 0 ? 0xFFFFFFF0 : entryPayloadOffset);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(record + 0x14), (uint)entry.Payload.Length);
            entry.Payload.CopyTo(bytes, payloadOffset);
            payloadOffset += entry.Payload.Length;
        }
        return bytes;
    }

Console.WriteLine("PS4 metadata interpretation and binary parser checks passed.");
