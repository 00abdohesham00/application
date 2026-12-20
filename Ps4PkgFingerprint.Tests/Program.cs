using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PortingStudio.Services;

string root = Path.Combine(Path.GetTempPath(), "Ps4PkgFingerprint-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    string path = Path.Combine(root, "fingerprint.pkg");
    byte[] first = Encoding.ASCII.GetBytes("plain metadata bytes");
    byte[] encrypted = Encoding.ASCII.GetBytes("encrypted bytes are hashed verbatim");
    byte[] bytes = BuildPkg((0x1000u, 0u, first), (0x9999u, 0x80000000u, encrypted));
    File.WriteAllBytes(path, bytes);

    Ps4PkgFingerprintReport report = new Ps4PkgEntryFingerprintService().Fingerprint(path);
    if (report.EntryCount != 2 || report.EncryptedEntryCount != 1 ||
        report.BytesHashed != first.Length + encrypted.Length)
        throw new Exception("PKG fingerprint summary counts are incorrect.");
    if (report.Entries[0].RawPayloadSha256 != Convert.ToHexString(SHA256.HashData(first)) ||
        report.Entries[1].RawPayloadSha256 != Convert.ToHexString(SHA256.HashData(encrypted)) ||
        !report.Entries[1].IsEncrypted)
        throw new Exception("PKG raw entry fingerprints or encryption flags are incorrect.");
    if (report.Limitations.Count < 3)
        throw new Exception("Fingerprint report must state its security and compatibility limitations.");

    string fingerprintReportPath = Path.Combine(root, "fingerprint-report.json");
    var reportFiles = new Ps4PkgFingerprintReportFileService();
    reportFiles.WriteAtomicAsync(fingerprintReportPath, report).GetAwaiter().GetResult();
    Ps4PkgFingerprintReport reopenedReport = reportFiles.Read(fingerprintReportPath);
    if (reopenedReport.EntryCount != report.EntryCount ||
        reopenedReport.BytesHashed != report.BytesHashed ||
        reopenedReport.Entries[0].RawPayloadSha256 != report.Entries[0].RawPayloadSha256)
        throw new Exception("PKG fingerprint report did not survive validated JSON round-trip.");

    Ps4PkgFingerprintReport verifiedSavedReport =
        reportFiles.VerifyAgainstPackage(fingerprintReportPath, path);
    if (verifiedSavedReport.EntryCount != report.EntryCount)
        throw new Exception("PKG fingerprint report did not verify against its original source package.");

    string alteredHashReport = Path.Combine(root, "altered-hash-report.json");
    string alteredJson = File.ReadAllText(fingerprintReportPath);
    string originalHash = report.Entries[0].RawPayloadSha256;
    char replacementHashChar = originalHash[0] == 'A' ? 'B' : 'A';
    string alteredHash = replacementHashChar + originalHash[1..];
    File.WriteAllText(alteredHashReport, alteredJson.Replace(originalHash, alteredHash, StringComparison.Ordinal));
    bool alteredHashRejected = false;
    try { _ = reportFiles.VerifyAgainstPackage(alteredHashReport, path); }
    catch (InvalidDataException) { alteredHashRejected = true; }
    if (!alteredHashRejected)
        throw new Exception("PKG fingerprint report accepted a valid-format but incorrect payload hash.");

    string duplicatePropertyReport = Path.Combine(root, "duplicate-property-report.json");
    File.WriteAllText(duplicatePropertyReport,
        File.ReadAllText(fingerprintReportPath).Replace(
            "\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1",
            StringComparison.Ordinal));
    bool duplicatePropertyRejected = false;
    try { _ = reportFiles.Read(duplicatePropertyReport); }
    catch (InvalidDataException) { duplicatePropertyRejected = true; }
    if (!duplicatePropertyRejected)
        throw new Exception("PKG fingerprint report reader accepted duplicate JSON properties.");

    string unknownPropertyReport = Path.Combine(root, "unknown-property-report.json");
    File.WriteAllText(unknownPropertyReport,
        File.ReadAllText(fingerprintReportPath).Replace(
            "\"schemaVersion\": 1", "\"schemaVersion\": 1, \"untrustedExtra\": true",
            StringComparison.Ordinal));
    bool unknownPropertyRejected = false;
    try { _ = reportFiles.Read(unknownPropertyReport); }
    catch (InvalidDataException) { unknownPropertyRejected = true; }
    if (!unknownPropertyRejected)
        throw new Exception("PKG fingerprint report reader accepted an unsupported JSON property.");

    var beforeInventory = new Ps4PkgFingerprintReport(
        1, "before.pkg", 1024, "CONTENT-A", 5, 20, 1,
        new Ps4PkgEntryFingerprint[]
        {
            new(0x1000, "param.sfo", 100, 3, false, new string('A', 64)),
            new(0x1001, "playgo-chunk.dat", 200, 4, true, new string('B', 64)),
            new(0x1002, "playgo-chunk.sha", 300, 5, false, new string('C', 64)),
            new(0x2000, "duplicate-a", 400, 4, false, new string('D', 64)),
            new(0x2000, "duplicate-b", 500, 4, false, new string('E', 64))
        }, new[] { "Raw payload hashes only." });
    var afterInventory = new Ps4PkgFingerprintReport(
        1, "after.pkg", 2048, "CONTENT-A", 5, 19, 1,
        new Ps4PkgEntryFingerprint[]
        {
            new(0x1000, "param.sfo", 150, 3, false, new string('A', 64)),
            new(0x1001, "playgo-chunk.dat", 250, 4, true, new string('F', 64)),
            new(0x1003, "new-entry", 350, 4, false, new string('7', 64)),
            new(0x2000, "duplicate-a", 450, 4, false, new string('D', 64)),
            new(0x2000, "duplicate-b", 550, 4, false, new string('E', 64))
        }, new[] { "Raw payload hashes only." });
    var comparisonService = new Ps4PkgFingerprintComparisonService();
    Ps4PkgFingerprintComparisonReport comparison =
        comparisonService.Compare(beforeInventory, afterInventory);
    if (comparison.EntryIdsCompared != 5 || comparison.UnchangedEntries != 1 ||
        comparison.ChangedEntries != 1 || comparison.AddedEntries != 1 ||
        comparison.RemovedEntries != 1 || comparison.AmbiguousEntries != 1 ||
        comparison.Changes.Single(change => change.EntryId == 0x1000).Change != "Unchanged")
        throw new Exception("PS4 PKG comparison did not classify unchanged, changed, added, removed and ambiguous IDs correctly.");

    var renamedInventory = afterInventory with
    {
        Entries = afterInventory.Entries.Select((entry, index) => index == 0
            ? entry with { EntryName = "renamed-param.sfo" }
            : entry).ToArray()
    };
    Ps4PkgFingerprintComparisonReport renamedComparison =
        comparisonService.Compare(beforeInventory, renamedInventory);
    if (renamedComparison.ChangedEntries != 2 ||
        renamedComparison.Changes.Single(change => change.EntryId == 0x1000).Change != "Changed" ||
        !renamedComparison.Changes.Single(change => change.EntryId == 0x1000).Explanation.Contains("name/label", StringComparison.Ordinal))
        throw new Exception("PS4 PKG comparison did not report entry-label changes.");

    var invalidInventory = afterInventory with
    {
        Entries = afterInventory.Entries.Select((entry, index) => index == 0
            ? entry with { RawPayloadSha256 = "not-a-hash" }
            : entry).ToArray()
    };
    bool invalidComparisonRejected = false;
    try { comparisonService.Compare(beforeInventory, invalidInventory); }
    catch (InvalidDataException) { invalidComparisonRejected = true; }
    if (!invalidComparisonRejected)
        throw new Exception("PS4 PKG comparison accepted an invalid SHA-256 value.");

    var missingLimitations = afterInventory with { Limitations = Array.Empty<string>() };
    bool missingLimitationsRejected = false;
    try { comparisonService.Compare(beforeInventory, missingLimitations); }
    catch (InvalidDataException) { missingLimitationsRejected = true; }
    if (!missingLimitationsRejected)
        throw new Exception("PS4 PKG comparison accepted an inventory without its required limitations.");

    var unsafeSourceName = afterInventory with { SourceFileName = "../outside.pkg" };
    bool unsafeSourceNameRejected = false;
    try { comparisonService.Compare(beforeInventory, unsafeSourceName); }
    catch (InvalidDataException) { unsafeSourceNameRejected = true; }
    if (!unsafeSourceNameRejected)
        throw new Exception("PS4 PKG comparison accepted a path-like source filename.");

    var oversizedEntryName = afterInventory with
    {
        Entries = afterInventory.Entries.Select((entry, index) => index == 0
            ? entry with { EntryName = new string('N', 257) }
            : entry).ToArray()
    };
    bool oversizedEntryNameRejected = false;
    try { comparisonService.Compare(beforeInventory, oversizedEntryName); }
    catch (InvalidDataException) { oversizedEntryNameRejected = true; }
    if (!oversizedEntryNameRejected)
        throw new Exception("PS4 PKG comparison accepted an oversized entry name.");

    using var cancelledComparison = new CancellationTokenSource();
    cancelledComparison.Cancel();
    bool comparisonCancellationObserved = false;
    try { comparisonService.Compare(beforeInventory, afterInventory, cancelledComparison.Token); }
    catch (OperationCanceledException) { comparisonCancellationObserved = true; }
    if (!comparisonCancellationObserved)
        throw new Exception("PS4 PKG comparison did not observe cancellation.");

    string updatedPackagePath = Path.Combine(root, "fingerprint-updated.pkg");
    byte[] changedMetadataPayload = Encoding.ASCII.GetBytes("updated plaintext metadata payload");
    File.WriteAllBytes(updatedPackagePath,
        BuildPkg((0x1000u, 0u, changedMetadataPayload), (0x9999u, 0x80000000u, encrypted)));
    Ps4PkgFingerprintReport actualBefore =
        new Ps4PkgEntryFingerprintService().Fingerprint(path);
    Ps4PkgFingerprintReport actualAfter =
        new Ps4PkgEntryFingerprintService().Fingerprint(updatedPackagePath);
    Ps4PkgFingerprintComparisonReport actualComparison =
        comparisonService.Compare(actualBefore, actualAfter);
    if (actualComparison.ChangedEntries != 1 || actualComparison.UnchangedEntries != 1 ||
        actualComparison.Changes.Single(change => change.EntryId == 0x1000).Change != "Changed" ||
        actualComparison.Changes.Single(change => change.EntryId == 0x9999).Change != "Unchanged")
        throw new Exception("PS4 PKG comparison did not correctly compare two real fingerprint-service outputs.");

    string beforeSavedReport = Path.Combine(root, "before-saved-fingerprints.json");
    string afterSavedReport = Path.Combine(root, "after-saved-fingerprints.json");
    reportFiles.WriteAtomicAsync(beforeSavedReport, actualBefore).GetAwaiter().GetResult();
    reportFiles.WriteAtomicAsync(afterSavedReport, actualAfter).GetAwaiter().GetResult();
    Ps4PkgFingerprintComparisonReport savedReportComparison =
        reportFiles.CompareSavedReports(beforeSavedReport, afterSavedReport);
    if (savedReportComparison.ChangedEntries != 1 ||
        savedReportComparison.UnchangedEntries != 1)
        throw new Exception("Saved PKG fingerprint reports did not compare to the same result as live source fingerprints.");

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    bool cancellationObserved = false;
    try { new Ps4PkgEntryFingerprintService().Fingerprint(path, cancelled.Token); }
    catch (OperationCanceledException) { cancellationObserved = true; }
    if (!cancellationObserved)
        throw new Exception("Pre-cancelled PKG fingerprinting must stop immediately.");

    string malformed = Path.Combine(root, "bad-range.pkg");
    byte[] invalid = BuildPkg((0x1000u, 0u, first));
    BinaryPrimitives.WriteUInt32BigEndian(invalid.AsSpan(0x5A0 + 0x10), uint.MaxValue);
    File.WriteAllBytes(malformed, invalid);
    bool malformedRejected = false;
    try { new Ps4PkgEntryFingerprintService().Fingerprint(malformed); }
    catch (InvalidDataException) { malformedRejected = true; }
    if (!malformedRejected)
        throw new Exception("PKG fingerprinting must reject invalid payload ranges.");

    string overlapping = Path.Combine(root, "overlapping-entry-ranges.pkg");
    byte[] overlappingBytes = BuildPkg(
        (0x1000u, 0u, first),
        (0x1001u, 0u, encrypted));
    uint firstPayloadOffset = BinaryPrimitives.ReadUInt32BigEndian(
        overlappingBytes.AsSpan(0x5A0 + 0x10, 4));
    BinaryPrimitives.WriteUInt32BigEndian(
        overlappingBytes.AsSpan(0x5A0 + 0x20 + 0x10, 4), firstPayloadOffset);
    File.WriteAllBytes(overlapping, overlappingBytes);
    bool overlappingRangesRejected = false;
    try { _ = new Ps4PkgHeaderInspector().ReadEntries(overlapping); }
    catch (InvalidDataException) { overlappingRangesRejected = true; }
    if (!overlappingRangesRejected)
        throw new Exception("PKG entry enumeration must reject overlapping payload ranges.");

    // End-to-end source-intake test: a synthetic PKG with a valid plaintext
    // PARAM.SFO is inventoried and identified without opening encrypted content.
    string intakePkgPath = Path.Combine(root, "source-intake.pkg");
    byte[] paramSfo = BuildSfo(
        ("TITLE", "Synthetic Test Game"),
        ("TITLE_ID", "CUSA00001"),
        ("CONTENT_ID", "UP0000-CUSA00001_00-EXAMPLE000000001"),
        ("APP_VER", "01.00"));
    File.WriteAllBytes(intakePkgPath, BuildPkg(
        (0x1000u, 0u, paramSfo),
        (0x9999u, 0x80000000u, encrypted)));
    Ps4PkgSourceIntakeReport intake =
        new Ps4PkgSourceIntakeService().Inspect(intakePkgPath);
    if (intake.Entries.Count != 2 || intake.PlaintextEntryCount != 1 ||
        intake.EncryptedEntryCount != 1 || intake.TitleMetadata?.Title != "Synthetic Test Game" ||
        intake.TitleMetadata.TitleId != "CUSA00001" ||
        intake.TitleMetadata.ContentId != intake.Header.ContentId)
        throw new Exception("PS4 PKG source intake did not inventory entries and interpret PARAM.SFO identity correctly.");
    if (intake.Limitations.Count < 4 ||
        intake.Warnings.Any(warning => warning.Contains("differs from the PKG header", StringComparison.Ordinal)))
        throw new Exception("PS4 PKG source intake limitations or content-ID consistency checks are incorrect.");

    using var cancelledIntake = new CancellationTokenSource();
    cancelledIntake.Cancel();
    bool intakeCancellationObserved = false;
    try { _ = new Ps4PkgSourceIntakeService().Inspect(intakePkgPath, cancelledIntake.Token); }
    catch (OperationCanceledException) { intakeCancellationObserved = true; }
    if (!intakeCancellationObserved)
        throw new Exception("Pre-cancelled PS4 PKG source intake must stop immediately.");

    string intakeReportPath = Path.Combine(root, "source-intake.json");
    var intakeFiles = new Ps4PkgSourceIntakeReportFileService();
    intakeFiles.WriteAtomic(intakeReportPath, intake);
    Ps4PkgSourceIntakeDocument reopenedIntake = intakeFiles.Read(intakeReportPath);
    if (reopenedIntake.Schema != Ps4PkgSourceIntakeReportFileService.Schema ||
        reopenedIntake.Report.TitleMetadata?.TitleId != "CUSA00001" ||
        reopenedIntake.Report.Entries.Count != intake.Entries.Count)
        throw new Exception("PKG source intake report did not survive validated JSON round-trip.");
    _ = intakeFiles.VerifyAgainstPackage(intakeReportPath, intakePkgPath);

    string alteredIntakePath = Path.Combine(root, "altered-source-intake.json");
    string intakeJson = File.ReadAllText(intakeReportPath);
    File.WriteAllText(alteredIntakePath, intakeJson.Replace("Synthetic Test Game", "Tampered Test Game", StringComparison.Ordinal));
    bool alteredIntakeRejected = false;
    try { _ = intakeFiles.VerifyAgainstPackage(alteredIntakePath, intakePkgPath); }
    catch (InvalidDataException) { alteredIntakeRejected = true; }
    if (!alteredIntakeRejected)
        throw new Exception("PKG source intake verification accepted a tampered title identity.");

    Console.WriteLine("PS4 PKG raw-entry fingerprint checks passed.");
}
finally
{
    Directory.Delete(root, recursive: true);
}

static byte[] BuildSfo(params (string Key, string Value)[] values)
{
    using var keys = new MemoryStream();
    using var data = new MemoryStream();
    var records = new List<(ushort KeyOffset, uint ValueOffset, byte[] Bytes)>();
    foreach ((string key, string value) in values)
    {
        ushort keyOffset = checked((ushort)keys.Position);
        keys.Write(Encoding.UTF8.GetBytes(key));
        keys.WriteByte(0);
        byte[] valueBytes = Encoding.UTF8.GetBytes(value + "\0");
        uint valueOffset = checked((uint)data.Position);
        data.Write(valueBytes);
        records.Add((keyOffset, valueOffset, valueBytes));
    }

    int keyTableOffset = 20 + records.Count * 16;
    int dataTableOffset = checked(keyTableOffset + (int)keys.Length);
    byte[] result = new byte[checked(dataTableOffset + (int)data.Length)];
    result[0] = 0x00; result[1] = 0x50; result[2] = 0x53; result[3] = 0x46;
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 0x00000101);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)keyTableOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), (uint)dataTableOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)records.Count);
    for (int i = 0; i < records.Count; i++)
    {
        int offset = 20 + i * 16;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), records[i].KeyOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2), 0x0204);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 4), (uint)records[i].Bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8), (uint)records[i].Bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 12), records[i].ValueOffset);
    }
    keys.ToArray().CopyTo(result, keyTableOffset);
    data.ToArray().CopyTo(result, dataTableOffset);
    return result;
}

static byte[] BuildPkg(params (uint Id, uint Flags, byte[] Payload)[] entries)
{
    const int header = 0x5A0;
    const int recordSize = 0x20;
    int payloadStart = checked(header + entries.Length * recordSize);
    int total = checked(payloadStart + entries.Sum(entry => entry.Payload.Length));
    byte[] data = new byte[total];
    data[0] = 0x7F; data[1] = (byte)'C'; data[2] = (byte)'N'; data[3] = (byte)'T';
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x0C), (uint)entries.Length);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x10), (uint)entries.Length);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x16), checked((ushort)entries.Length));
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x18), header);
    Encoding.ASCII.GetBytes("UP0000-CUSA00001_00-EXAMPLE000000001").CopyTo(data, 0x40);
    BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(0x430), (ulong)data.Length);
    int offset = payloadStart;
    for (int i = 0; i < entries.Length; i++)
    {
        int record = header + i * recordSize;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record), entries[i].Id);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record + 8), entries[i].Flags);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record + 0x10), (uint)offset);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(record + 0x14), (uint)entries[i].Payload.Length);
        entries[i].Payload.CopyTo(data, offset);
        offset += entries[i].Payload.Length;
    }
    return data;
}
